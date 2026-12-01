using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using Blocksters.Terrain.renderer;
using HarmonyLib;
using UnityEngine.Experimental.Rendering;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;
using RenderTargetIdentifier = UnityEngine.Rendering.RenderTargetIdentifier;
using FloatParameter = UnityEngine.Rendering.PostProcessing.FloatParameter;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // A 3D occupancy texture of the blocks around the camera (0 = empty, 128 = leaves, 255 = solid),
    // rebuilt on a background thread and uploaded to the GPU. Used for exact voxel shadows and smooth voxel AO.
    // Size follows "Block Shadow Distance" (shadows fade out ~17 blocks before the edge of the volume).
    // Block colours for reflections are stored as palette indices (1 byte per voxel) + a 256-entry palette.
    internal static class VoxelVolume
    {
        internal static int N { get; private set; } = 208;
        internal static int ShadowDistance = 80;
        internal static bool Enabled = true;
        internal static bool Ready => _tex != null && _uploadedOnce;
        internal static Vector3Int Origin { get; private set; }

        private static Texture3D _tex, _colorTex, _skyTex;
        private static byte[] _skyBuf;
        private static int[] _skyQ;

        // Sky light from the voxels (0..15): open above the highest block of each column, flooding sideways and down
        // into covered space, one step less per block (like the game's). The game keeps the full sky light in a room
        // built where the sky used to be open (its light update sees the neighbours' 15 as sources), so a closed room
        // stayed lit; the lighting uses the lower of the two.
        private static void BuildSky(byte[] occ, byte[] top, int n)
        {
            int nn = n * n, n3 = nn * n;
            var sky = _skyBuf != null && _skyBuf.Length == n3 ? _skyBuf : (_skyBuf = new byte[n3]);
            if (_skyQ == null) _skyQ = new int[1 << 22];
            var q = _skyQ;
            int qm = q.Length - 1, head = 0, tail = 0;
            for (int z = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                {
                    int row = (z * n + y) * n, col = z * n;
                    for (int x = 0; x < n; x++) sky[row + x] = (byte)(y >= top[col + x] ? 15 : 0);
                }
            for (int z = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                {
                    int row = (z * n + y) * n;
                    for (int x = 0; x < n; x++)
                    {
                        int i = row + x;
                        if (sky[i] != 0 || occ[i] >= 255) continue;
                        if ((x > 0 && sky[i - 1] == 15) || (x < n - 1 && sky[i + 1] == 15) || (z > 0 && sky[i - nn] == 15) || (z < n - 1 && sky[i + nn] == 15))
                        {
                            sky[i] = 14;
                            if (tail - head < q.Length) { q[tail & qm] = i; tail++; }
                        }
                    }
                }
            while (head < tail)
            {
                int i = q[head & qm]; head++;
                int v = sky[i] - 1;
                if (v <= 0) continue;
                int x = i % n, y = (i / n) % n, z = i / nn;
                for (int k = 0; k < 6; k++)
                {
                    int j;
                    if (k == 0) { if (x == 0) continue; j = i - 1; }
                    else if (k == 1) { if (x == n - 1) continue; j = i + 1; }
                    else if (k == 2) { if (y == 0) continue; j = i - n; }
                    else if (k == 3) { if (y == n - 1) continue; j = i + n; }
                    else if (k == 4) { if (z == 0) continue; j = i - nn; }
                    else { if (z == n - 1) continue; j = i + nn; }
                    if (occ[j] >= 255 || sky[j] >= v) continue;
                    sky[j] = (byte)v;
                    if (tail - head < q.Length) { q[tail & qm] = j; tail++; }
                }
            }
            // solid cells take the brightest open neighbour: the filtered lookup must not darken faces next to walls
            for (int z = 1; z < n - 1; z++)
                for (int y = 1; y < n - 1; y++)
                {
                    int row = (z * n + y) * n;
                    for (int x = 1; x < n - 1; x++)
                    {
                        int i = row + x;
                        if (occ[i] < 255) continue;
                        int m = 0;
                        if (occ[i - 1] < 255 && sky[i - 1] > m) m = sky[i - 1];
                        if (occ[i + 1] < 255 && sky[i + 1] > m) m = sky[i + 1];
                        if (occ[i - n] < 255 && sky[i - n] > m) m = sky[i - n];
                        if (occ[i + n] < 255 && sky[i + n] > m) m = sky[i + n];
                        if (occ[i - nn] < 255 && sky[i - nn] > m) m = sky[i - nn];
                        if (occ[i + nn] < 255 && sky[i + nn] > m) m = sky[i + nn];
                        sky[i] = (byte)m;
                    }
                }
        }
        private static Texture2D _rainTex, _paletteTex, _coldTex;
        private static byte[] _occBuf, _colBuf, _topBuf, _coldBuf;
        private static float[] _coldTmp, _coldTmp2;
        private static float _fogFloorBuilt = float.NaN;
        private static readonly int[] Hist = new int[257];

        // the low ground of the area (20th percentile of ground / water heights in a coarse grid) - the fog lies there
        private static float GroundPercentile(IWorld world, Vector3Int origin, int n, byte[] top)
        {
            System.Array.Clear(Hist, 0, Hist.Length);
            int total = 0;
            for (int z = 0; z < n; z += 4)
                for (int x = 0; x < n; x += 4)
                {
                    int h = top[z * n + x];
                    // water on top of the column counts as ground (lakes, rivers)
                    for (int y = n - 1; y >= h; y--)
                    {
                        var t = BlockTypes.GetBlockType(world[new Vector3i(origin.x + x, origin.y + y, origin.z + z)].id);
                        if (t != null && t.liquid) { h = y + 1; break; }
                    }
                    if (h <= 0) continue;
                    Hist[Mathf.Min(h, 256)]++;
                    total++;
                }
            if (total < 16) return float.NaN;
            int want = total / 5, acc = 0;
            for (int i = 0; i < Hist.Length; i++) { acc += Hist[i]; if (acc >= want) return origin.y + i; }
            return float.NaN;
        }
        private static readonly byte[] ColdCache = new byte[65536];
        private static readonly bool[] ColdKnown = new bool[65536];

        // snow, ice, frozen ground: the places where snow may settle on the blocks around
        private static bool IsCold(ushort id)
        {
            if (ColdKnown[id]) return ColdCache[id] != 0;
            bool c = false;
            try
            {
                var t = BlockTypes.GetBlockType(id);
                string n = t != null ? (t.name ?? "").ToLowerInvariant() : "";
                c = !n.Contains("glass") && Has(n, "snow", "ice", "frost", "frozen", "glaci", "tundra", "permafrost");
            }
            catch { }
            ColdCache[id] = (byte)(c ? 1 : 0);
            ColdKnown[id] = true;
            return c;
        }

        // columns with cold blocks, spread a few blocks around (separable box blur), 0..255
        private static void BuildColdMask(byte[] cold, int n)
        {
            const int R = 7;
            if (_coldTmp == null || _coldTmp.Length != n * n) { _coldTmp = new float[n * n]; _coldTmp2 = new float[n * n]; }
            for (int z = 0; z < n; z++)
            {
                float acc = 0;
                for (int x = -R; x < n + R; x++)
                {
                    int xa = x + R, xr = x - R - 1;
                    if (xa < n && xa >= 0) acc += cold[z * n + xa];
                    if (xr >= 0 && xr < n) acc -= cold[z * n + xr];
                    if (x >= 0 && x < n) _coldTmp[z * n + x] = acc;
                }
            }
            for (int x = 0; x < n; x++)
            {
                float acc = 0;
                for (int z = -R; z < n + R; z++)
                {
                    int za = z + R, zr = z - R - 1;
                    if (za < n && za >= 0) acc += _coldTmp[za * n + x];
                    if (zr >= 0 && zr < n) acc -= _coldTmp[zr * n + x];
                    if (z >= 0 && z < n) _coldTmp2[z * n + x] = acc;
                }
            }
            float norm = 1f / ((2 * R + 1) * (2 * R + 1));
            for (int i = 0; i < n * n; i++) cold[i] = (byte)Mathf.Clamp(_coldTmp2[i] * norm * 4f * 255f, 0f, 255f);
        }
        private static readonly Color32[] Palette = new Color32[256];
        private static Vector3Int _builtOrigin;
        private static int _builtN;
        private static ulong _builtHash, _uploadedHash;
        private static volatile bool _building, _hasNew;
        private static bool _uploadedOnce, _logged, _paletteDirty;
        private static float _nextRebuild;
        private static readonly byte[] ClassCache = new byte[65536];
        private static readonly bool[] ClassKnown = new bool[65536];
        private static long _lastBuildMs;
        // colour + surface class per block type, for reflections (rgb = average texture colour, a = class * 36):
        // 1 soft (grass, dirt, sand), 2 wood, 3 stone/brick/metal, 4 ice/glass, 5 water, 6 other liquids
        private static readonly uint[] ColorCache = new uint[65536];
        private static readonly int[] ColorVer = new int[65536];
        private static readonly byte[] PalIndex = new byte[65536];
        private static readonly int[] PalVer = new int[65536];
        private static int _palCount = 1, _palVersion = 1;
        private static readonly AccessTools.FieldRef<BlockType, Surface[]> SurfacesRef = AccessTools.FieldRefAccess<BlockType, Surface[]>("surfaces");

        // EXPERIMENTAL ground looks (Ground): per palette slot r = how much it darkens when wet, g = ground group * 16
        // (grass 1, dirt 2, sand 3, gravel 4, snow 5, ash 6; 0 = no soft borders); per column (_WetMask): r = wetness by
        // open water, g = level of that water (y - origin), b = size of that water body (share of water around it)
        private static readonly Color32[] GroundPal = new Color32[256];
        private static Texture2D _groundTex, _wetTex, _emitTex;
        private static readonly Color32[] EmitPal = new Color32[256];       // light colour x strength of light blocks
        // Glowing inclusions: the texture of a light block (ore, crystal) split into its two main colours (k-means on
        // the atlas tile): the "stone" (the larger group) and the "inclusions". Only the group that matches the light
        // glows (both for a block that is crystal all over). Rows 1 and 2 of _VoxelEmit: colour / tile average x 0.5,
        // a = 0 no data, 128 data (group dark), 255 data (group glows).
        private static readonly Color32[] StonePal = new Color32[256], InclPal = new Color32[256];
        private static readonly Color32[] EmitRows = new Color32[256 * 4];
        // row 3: the light a light block puts on its own faces in the game ((level - 1) / 15 per channel): the mod
        // takes it out again, so only the glowing part of the texture shines, not the whole block
        private static Color32 OwnLightOf(ushort id)
        {
            try
            {
                var t = BlockTypes.GetBlockType(id);
                if (t == null || !EmitOf(id).on) return new Color32(0, 0, 0, 0);
                var L = t.light;
                byte Ch(byte v) => (byte)(Mathf.Clamp01((v - 1) / 15f) * 255f);
                return new Color32(Ch(L.R), Ch(L.G), Ch(L.B), 255);
            }
            catch { return new Color32(0, 0, 0, 0); }
        }
        private static readonly ushort[] SlotId = new ushort[256];
        private static readonly Dictionary<ushort, Color32[]> InclCache = new Dictionary<ushort, Color32[]>();
        private static readonly List<string> InclLog = new List<string>();

        private static Material EarthMaterial()
        {
            var mats = DayTimeManager.instance != null ? DayTimeManager.instance.groundMaterials : null;
            if (mats == null) return null;
            foreach (var m in mats)
                if (m != null && m.shader != null && m.shader.name == "UBuild/Earth" && m.mainTexture != null) return m;
            return null;
        }

        private static float Lum(Vector3 c) => c.x * 0.299f + c.y * 0.587f + c.z * 0.114f;

        // null: no usable texture; false: try again later (atlas not loaded yet)
        // The tile is read at full resolution (a blurred small copy made the edges of the inclusions look like a group
        // of their own) and grouped by hue (r/sum, g/sum) with a weak brightness term - the game's relief shading
        // changes the brightness of the texels but not their hue.
        private static bool InclusionOf(ushort id, out Color32[] res)
        {
            if (InclCache.TryGetValue(id, out res)) return true;
            res = null;
            var mat = EarthMaterial();
            if (mat == null) return false;
            try
            {
                var t = BlockTypes.GetBlockType(id);
                var surf = t != null ? SurfacesRef(t) : null;
                if (surf == null || surf.Length < 3 || surf[2].Texture < 0) { InclCache[id] = null; return true; }
                int tex = surf[2].Texture;
                var atlas = mat.mainTexture;
                Vector2 sc = mat.GetTextureScale("_MainTex"), of = mat.GetTextureOffset("_MainTex");
                int size = Mathf.Clamp(Mathf.RoundToInt(atlas.width * Mathf.Abs(sc.x)), 16, 128);
                var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                rt.filterMode = FilterMode.Point;
                Graphics.Blit(atlas, rt, sc, new Vector2((tex & 7) * sc.x + of.x, (tex >> 3) * sc.y + of.y));
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var tt = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
                tt.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tt.Apply(false);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                var px = tt.GetPixels32();
                Object.Destroy(tt);

                float tr = 1f, tg = 1f, tb = 1f;
                if (surf.Length > 0)
                {
                    int enc = RYBUtil.RGBEnc2[surf[0].Hue & 0x3F];
                    tr = ((enc >> 8) & 15) / 15f; tg = ((enc >> 4) & 15) / 15f; tb = (enc & 15) / 15f;
                }
                var cols = new Vector3[px.Length];
                Vector3 avg = Vector3.zero;
                for (int i = 0; i < px.Length; i++) { cols[i] = new Vector3(px[i].r * tr, px[i].g * tg, px[i].b * tb) / 255f; avg += cols[i]; }
                avg /= Mathf.Max(1, px.Length);
                float avgL = Mathf.Max(Lum(avg), 0.02f);
                // feature: hue (r/sum, g/sum) + brightness relative to the tile x 0.25 (the shader measures the same)
                var f = new Vector3[cols.Length];
                Vector3 favg = Vector3.zero;
                for (int i = 0; i < cols.Length; i++)
                {
                    var c = cols[i];
                    float s = c.x + c.y + c.z + 0.003f;
                    f[i] = new Vector3(c.x / s, c.y / s, 0.25f * Mathf.Clamp01(Lum(c) / avgL * 0.5f));
                    favg += f[i];
                }
                favg /= Mathf.Max(1, f.Length);
                // k-means, k = 2: from the average and the feature farthest from it
                Vector3 a = favg, b = favg;
                float far = -1f;
                foreach (var c in f) { float d = (c - favg).sqrMagnitude; if (d > far) { far = d; b = c; } }
                int na = 0, nb = 0;
                for (int it = 0; it < 12; it++)
                {
                    Vector3 sa = Vector3.zero, sb = Vector3.zero;
                    na = nb = 0;
                    foreach (var c in f)
                        if ((c - a).sqrMagnitude <= (c - b).sqrMagnitude) { sa += c; na++; } else { sb += c; nb++; }
                    if (na > 0) a = sa / na;
                    if (nb > 0) b = sb / nb;
                }
                if (nb > na) { var tmp = a; a = b; b = tmp; int tn = na; na = nb; nb = tn; }   // a = stone (the larger group)

                // which group carries the light: the one whose hue leans further towards the light's hue (both when
                // both lean that way about as much: a block that is crystal all over); for a white light the brighter
                var em = EmitOf(id).color;
                float es = em.r + em.g + em.b + 0.003f;
                var neutral = new Vector2(1f / 3f, 1f / 3f);
                var eDir = new Vector2(em.r / es, em.g / es) - neutral;
                float sA, sB;
                if (eDir.magnitude > 0.03f) { var dn = eDir.normalized; sA = Vector2.Dot(new Vector2(a.x, a.y) - neutral, dn); sB = Vector2.Dot(new Vector2(b.x, b.y) - neutral, dn); }
                else { sA = a.z; sB = b.z; }
                bool gi = sB >= sA, gs = !gi;
                float lo = Mathf.Min(sA, sB), hi = Mathf.Max(sA, sB);
                if (lo > 0.05f && lo > 0.6f * hi) gs = gi = true;
                if ((new Vector2(a.x - b.x, a.y - b.y)).magnitude < 0.02f && Mathf.Abs(a.z - b.z) < 0.03f) gs = gi = true;   // one material
                Color32 Enc(Vector3 c, bool glow) => new Color32((byte)(Mathf.Clamp01(c.x) * 255f), (byte)(Mathf.Clamp01(c.y) * 255f),
                                                                 (byte)(Mathf.Clamp01(c.z * 4f) * 255f), (byte)(glow ? 255 : 128));
                res = new[] { Enc(a, gs), Enc(b, gi) };
                InclCache[id] = res;
                InclLog.Add($"{t.name} ({100 * nb / Mathf.Max(1, na + nb)}% inclusions, {(gs && gi ? "all glows" : gi ? "inclusions glow" : "stone glows")})");
            }
            catch (Exception e) { InclCache[id] = null; Plugin.Log.LogWarning("Light block texture: " + e.Message); }
            return true;
        }

        private static Color32 EmitColorOf(ushort id)
        {
            var e = EmitOf(id);
            if (!e.on) return new Color32(0, 0, 0, 0);
            float k = Mathf.Clamp01(e.intensity);
            return new Color32((byte)(Mathf.Clamp01(e.color.r) * k * 255f), (byte)(Mathf.Clamp01(e.color.g) * k * 255f), (byte)(Mathf.Clamp01(e.color.b) * k * 255f), 255);
        }
        private static byte[] _wetBuf, _waterTopBuf;
        private static float[] _wDist, _wA, _wLvl, _wTmp, _wTmp2;
        private static readonly ConcurrentQueue<string> GroundNames = new ConcurrentQueue<string>();

        private static Color32 GroundOf(ushort id)
        {
            byte wet = 0, grp = 0;
            try
            {
                var t = BlockTypes.GetBlockType(id);
                if (t != null && !t.air && t.underwaterBlock && !t.liquid) return new Color32(0, 0, 32, 255);   // plants in the water: water
                if (t != null && !t.air && t.liquid)
                {
                    // the kind of liquid for the living-liquids look: 1 water, 2 lava, 3 acid / toxic, 4 others (mud, oil...)
                    string ln = (t.name ?? "").ToLowerInvariant();
                    int kind = Has(ln, "lava", "magma") ? 2 : Has(ln, "acid", "toxic", "poison", "slime") ? 3 : ln.Contains("water") || ln.Contains("spawner") ? 1 : 4;
                    GroundNames.Enqueue($"{t.name}(liquid {kind})");
                    return new Color32(0, 0, (byte)(kind * 32), 255);
                }
                if (t != null && !t.air && !t.liquid && t.visible && t.solid)
                {
                    string n = (t.name ?? "").ToLowerInvariant();
                    bool natural = t.shape == BlockType.Shape.Cube && !n.Contains("stone")
                                   && !Has(n, "brick", "plank", "tile", "half", "stair", "triangle", "vertical", "fence", "door", "clock", "box", "wall", "pillar", "lamp");
                    int cls = (int)(ColorOf(id) >> 24) / 36;
                    if (Has(n, "leaves", "leaf", "bush", "ice", "glass", "crystal")) wet = 0;
                    else if (natural && n.Contains("sand")) { wet = 255; grp = 3; }
                    else if (natural && Has(n, "gravel", "pebble")) { wet = 200; grp = 4; }
                    else if (natural && Has(n, "dirt", "soil", "mud", "earth", "clay", "swamp", "peat", "podzol", "farmland", "humus")) { wet = 215; grp = 2; }
                    else if (natural && Has(n, "grass", "moss", "lawn", "turf")) { wet = 120; grp = 1; }
                    else if (natural && n.Contains("snow")) { wet = 0; grp = 5; }
                    else if (natural && n.Contains("ash")) { wet = 200; grp = 6; }
                    else if (cls == 3) wet = (byte)(Has(n, "brick", "tile", "metal", "iron", "steel", "gold", "bronze", "copper", "silver") ? 50 : 115);
                    else if (cls == 2) wet = 80;
                    else if (cls == 1) wet = 70;
                    if (grp != 0 || wet >= 200) GroundNames.Enqueue($"{t.name}(g{grp} wet {wet * 100 / 255}%)");
                }
            }
            catch { }
            return new Color32(wet, (byte)(grp * 16), 0, 255);
        }

        private static void BoxBlur(float[] a, float[] tmp, int n, int R)
        {
            for (int z = 0; z < n; z++)
            {
                float acc = 0;
                int row = z * n;
                for (int x = -R; x < n + R; x++)
                {
                    int xa = x + R, xr = x - R - 1;
                    if (xa >= 0 && xa < n) acc += a[row + xa];
                    if (xr >= 0 && xr < n) acc -= a[row + xr];
                    if (x >= 0 && x < n) tmp[row + x] = acc;
                }
            }
            float norm = 1f / ((2 * R + 1) * (2 * R + 1));
            for (int x = 0; x < n; x++)
            {
                float acc = 0;
                for (int z = -R; z < n + R; z++)
                {
                    int za = z + R, zr = z - R - 1;
                    if (za >= 0 && za < n) acc += tmp[za * n + x];
                    if (zr >= 0 && zr < n) acc -= tmp[zr * n + x];
                    if (z >= 0 && z < n) a[z * n + x] = acc * norm;
                }
            }
        }

        private static void Relax(int i, int j, float step)
        {
            float d = _wDist[j] + step;
            if (d < _wDist[i]) { _wDist[i] = d; _wLvl[i] = _wLvl[j]; _wA[i] = _wA[j]; }
        }

        // wet ground by open water: distance to the nearest open water column (two chamfer passes), carrying the level of
        // that water and the size of its water body; more water around = wetter and the dampness reaches further
        private static void BuildWetMask(byte[] wtop, byte[] top, int n)
        {
            int nn = n * n;
            if (_wDist == null || _wDist.Length != nn) { _wDist = new float[nn]; _wA = new float[nn]; _wLvl = new float[nn]; _wTmp = new float[nn]; _wTmp2 = new float[nn]; }
            if (_wetBuf == null || _wetBuf.Length != nn * 4) _wetBuf = new byte[nn * 4];
            for (int i = 0; i < nn; i++)
            {
                bool w = wtop[i] > 0 && wtop[i] >= top[i];          // the water lies on top of the column: sea, lake, river
                _wTmp[i] = w ? 1f : 0f;
                _wDist[i] = w ? 0f : 1e9f;
                _wLvl[i] = w ? wtop[i] : 0f;
            }
            BoxBlur(_wTmp, _wTmp2, n, 7);                           // share of water columns in 15 x 15 around
            for (int i = 0; i < nn; i++) _wA[i] = _wDist[i] == 0f ? _wTmp[i] : 0f;
            const float D1 = 1f, D2 = 1.41421f;
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    int i = z * n + x;
                    if (x > 0) Relax(i, i - 1, D1);
                    if (z > 0)
                    {
                        Relax(i, i - n, D1);
                        if (x > 0) Relax(i, i - n - 1, D2);
                        if (x < n - 1) Relax(i, i - n + 1, D2);
                    }
                }
            for (int z = n - 1; z >= 0; z--)
                for (int x = n - 1; x >= 0; x--)
                {
                    int i = z * n + x;
                    if (x < n - 1) Relax(i, i + 1, D1);
                    if (z < n - 1)
                    {
                        Relax(i, i + n, D1);
                        if (x < n - 1) Relax(i, i + n + 1, D2);
                        if (x > 0) Relax(i, i + n - 1, D2);
                    }
                }
            for (int i = 0; i < nn; i++)
            {
                float d = _wDist[i], A = _wA[i], wet = 0f;
                if (d < 16f)
                {
                    float I = Mathf.Clamp01(0.3f + 1.6f * A), L = 0.7f + 5f * A;
                    wet = d <= 0f ? 1f : I * Mathf.Exp(-Mathf.Max(0f, d - 1f) / L);
                }
                _wetBuf[i * 4] = (byte)Mathf.Clamp(wet * 255f, 0f, 255f);
                _wetBuf[i * 4 + 1] = (byte)(d < 16f ? Mathf.Clamp(_wLvl[i], 0f, 255f) : 0f);
                _wetBuf[i * 4 + 2] = (byte)Mathf.Clamp(A * 255f, 0f, 255f);
                _wetBuf[i * 4 + 3] = 255;
            }
        }

        // light blocks in the volume (filled by the builder, handed to LightSources after the upload)
        internal struct Emitter { public Vector3 pos; public ushort id; }
        internal static List<Emitter> Emitters = new List<Emitter>();
        private static List<Emitter> _emitBuilt;
        private static bool _emitFullLogged;
        // cube: a solid glowing block (crystal, ore, lantern) - it lights from its surface, not from a point inside it
        internal struct EmitInfo { public bool on, lava, cube; public Color color; public float intensity, radius, halo; }

        // A glowing material found by the hundreds around the player (a cave of faintly glowing stone, crystal walls)
        // is no point light: the game's own flood light carries its glow. As point lights it gave a few random spots
        // (6 per type) that jumped from block to block while walking. Lava stays (lakes keep their nearest lights).
        internal static readonly bool[] Bulk = new bool[65536];
        internal static readonly List<string> BulkList = new List<string>();     // names, for the status readout
        internal static long LastBuildMs;
        internal static float LastUpload;
        private static readonly ConcurrentQueue<string> BulkNames = new ConcurrentQueue<string>();
        private static int BulkLimit(EmitInfo e) => e.intensity < 0.6f ? 250 : 1500;
        private static readonly EmitInfo[] EmitCache = new EmitInfo[65536];
        private static readonly bool[] EmitKnown = new bool[65536];

        internal static EmitInfo EmitOf(ushort id)
        {
            if (EmitKnown[id]) return EmitCache[id];
            var e = new EmitInfo();
            try
            {
                var t = BlockTypes.GetBlockType(id);
                if (t != null && !t.air)
                {
                    var L = t.light;
                    float r = L.R, g = L.G, b = L.B, m = Mathf.Max(r, Mathf.Max(g, b));
                    string n = (t.name ?? "").ToLowerInvariant();
                    bool lava = n.Contains("lava");
                    if (t.liquid && !lava && m < 8f) m = 0f;            // water's faint glow (0, 4, 4): not a light block
                    if (m > 0f || lava)
                    {
                        e.on = true;
                        e.color = m > 0f ? new Color(r / m, g / m, b / m) : new Color(1f, 0.42f, 0.12f);
                        e.intensity = Mathf.Clamp(m / 15f * Mathf.Clamp(t.lightIntencity, 0.3f, 1.3f), 0.2f, 1.3f);
                        e.radius = 3f + m / 15f * 8f;
                        e.halo = 0.6f;
                        e.lava = lava;
                        e.cube = t.shape == BlockType.Shape.Cube && Classify(id) >= 255;
                        if (n.Contains("torch") && !n.Contains("electric")) { e.color = new Color(1f, 0.7f, 0.4f); e.intensity = 1f; e.radius = 10f; e.halo = 1f; }
                        else if (n.Contains("candle")) { e.color = new Color(1f, 0.76f, 0.48f); e.intensity = 0.42f; e.radius = 6f; e.halo = 0.55f; }
                        else if (lava) { e.color = new Color(1f, 0.42f, 0.12f); e.intensity = 0.85f; e.radius = 7f; e.halo = 0.2f; }
                        else if (n.Contains("electric") || n.Contains("lamp") || n.Contains("lantern") || n.Contains("sulph"))
                        { e.color = new Color(1f, 0.88f, 0.62f); e.intensity = 0.9f; e.radius = 9f; e.halo = 0.8f; }
                        else if (n.Contains("grass") || n.Contains("flower") || n.Contains("mushroom")) { e.intensity *= 0.55f; e.radius *= 0.6f; e.halo = 0.35f; }
                    }
                }
            }
            catch { }
            EmitCache[id] = e;
            EmitKnown[id] = true;
            return e;
        }

        // ---------------------------------------------------------------- instant updates when a block changes
        // The world fires BlockPlacedEvent the moment a block is set (before the game rebuilds the chunk): that one cell
        // of the voxel textures is patched right away (GPU copy of a 1x1x1 texel), so shadows follow at once; a full
        // rebuild from the world follows shortly and the recent edits are re-applied on top of it.
        private struct Change { public Vector3i p; public ushort id; public float time; }
        private static IWorld _hookedWorld;
        private static readonly ConcurrentQueue<Change> Pending = new ConcurrentQueue<Change>();
        private static readonly List<Change> Recent = new List<Change>();
        private static byte[] _topLive;
        private static readonly List<Texture3D> Stage3 = new List<Texture3D>();
        private static readonly List<Texture2D> Stage2 = new List<Texture2D>();
        private static int _stage3Used, _stage2Used, _stageFrame = -1;
        private static readonly byte[] One = new byte[1];
        private static float _builtStart, _builtStartPending;

        private static void OnBlockPlaced(Vector3i coord, Block block) => Pending.Enqueue(new Change { p = coord, id = block.id });
        private static volatile bool _chunkLoaded;
        internal static int Builds, FarChunkLoads, UploadCount;
        internal static bool SkipAir = true;         // rays skip the empty air above the land (same result, faster)
        // The game loads chunks much farther out than the voxels reach: such a chunk changes nothing here (the volume
        // reads the world again anyway once the camera has moved 8 blocks). Before, every chunk load anywhere set off
        // a full rebuild 1.5 s later - while walking that was a rebuild (and an upload) every few seconds.
        private static void OnChunkLoaded(Chunk chunk, int priority)
        {
            try
            {
                if (chunk != null && _uploadedOnce)
                {
                    var o = Origin; int n = N; var c = chunk.Origin;
                    if (c.X + 32 <= o.x - 8 || c.X >= o.x + n + 8 || c.Y + 32 <= o.y - 8 || c.Y >= o.y + n + 8 ||
                        c.Z + 32 <= o.z - 8 || c.Z >= o.z + n + 8) { FarChunkLoads++; return; }
                }
            }
            catch { }
            _chunkLoaded = true;
        }
        internal static bool HasWater { get; private set; }
        private static bool _waterBuilt;

        private static void Hook(IWorld world)
        {
            if (world == _hookedWorld) return;
            try { if (_hookedWorld != null) _hookedWorld.BlockPlacedEvent -= OnBlockPlaced; } catch { }
            world.BlockPlacedEvent += OnBlockPlaced;
            try { if (_hookedWorld != null) _hookedWorld.ChunkLoadedEvent -= OnChunkLoaded; } catch { }
            world.ChunkLoadedEvent += OnChunkLoaded;
            _hookedWorld = world;
        }

        private static void ApplyPending(IWorld world)
        {
            if (Pending.IsEmpty) return;
            float now = Time.unscaledTime;
            bool canCopy = SystemInfo.copyTextureSupport != UnityEngine.Rendering.CopyTextureSupport.None;
            int count = 0;
            while (Pending.TryDequeue(out var c))
            {
                c.time = now;
                Recent.Add(c);
                if (++count <= 160 && canCopy && _uploadedOnce) ApplyOne(world, c);
                if (count <= 400 && PatchEmitter(c)) ChunkRelight.Queue(world, c.p);
            }
            // big edits (explosions) get a quick full rebuild; small ones a full rebuild soon, read from the world
            _nextRebuild = Mathf.Min(_nextRebuild, now + (count > 160 || !canCopy ? 0.25f : 3f));
            Recent.RemoveAll(r => now - r.time > 8f);     // build (~2.5 s) + staged upload: edits since the build began must still be there
        }

        private static void ApplyOne(IWorld world, Change c)
        {
            int n = _tex != null ? _tex.width : 0;
            int x = c.p.X - Origin.x, y = c.p.Y - Origin.y, z = c.p.Z - Origin.z;
            if (n == 0 || x < 0 || y < 0 || z < 0 || x >= n || y >= n || z >= n) return;
            byte occ = Classify(c.id);
            byte pal = PalVer[c.id] == _palVersion ? PalIndex[c.id] : (byte)0;
            CopyVoxel(_tex, x, y, z, occ);
            if (_colorTex != null) CopyVoxel(_colorTex, x, y, z, pal);
            LightVis.Edited(c.p.X, c.p.Y, c.p.Z);
            if (occ != 0 && _tileLive != null && _tileTex != null && _tileTex.width == n >> 3)
            {
                // a block above the highest one of its 8x8 columns: rays must not skip over it any more
                int tn = n >> 3, tix = x >> 3, tiz = z >> 3, tIdx = tiz * tn + tix;
                byte h = (byte)Mathf.Min(y + 1, 255);
                if (tIdx < _tileLive.Length && h > _tileLive[tIdx])
                {
                    _tileLive[tIdx] = h;
                    var s2 = Stage2D();
                    One[0] = h;
                    s2.SetPixelData(One, 0);
                    s2.Apply(false, false);
                    Graphics.CopyTexture(s2, 0, 0, 0, 0, 1, 1, _tileTex, 0, 0, tix, tiz);
                    if (h > _topAllLive) { _topAllLive = h; Shader.SetGlobalFloat("_BS_VoxTopAll", h); }
                }
            }
            if (_topLive == null || _topLive.Length != n * n || _rainTex == null || world == null) return;
            int ti = z * n + x, top = _topLive[ti], newTop = top;
            if (occ >= 128) { if (y + 1 > top) newTop = y + 1; }
            else if (y + 1 == top)
            {
                newTop = 0;
                for (int yy = y - 1; yy >= 0; yy--)
                    if (Classify(world[new Vector3i(c.p.X, Origin.y + yy, c.p.Z)].id) >= 128) { newTop = yy + 1; break; }
            }
            if (newTop == top) return;
            _topLive[ti] = (byte)newTop;
            var s = Stage2D();
            One[0] = (byte)newTop;
            s.SetPixelData(One, 0);
            s.Apply(false, false);
            Graphics.CopyTexture(s, 0, 0, 0, 0, 1, 1, _rainTex, 0, 0, x, z);
        }

        private static void CopyVoxel(Texture3D dst, int x, int y, int z, byte v)
        {
            var s = Stage3D();
            One[0] = v;
            s.SetPixelData(One, 0);
            s.Apply(false, false);
            Graphics.CopyTexture(s, 0, 0, 0, 0, 1, 1, dst, z, 0, x, y);
        }

        private static void NewStageFrame()
        {
            if (_stageFrame == Time.frameCount) return;
            _stageFrame = Time.frameCount;
            _stage3Used = _stage2Used = 0;
        }

        private static Texture3D Stage3D()
        {
            NewStageFrame();
            if (_stage3Used >= Stage3.Count) Stage3.Add(new Texture3D(1, 1, 1, TextureFormat.R8, false) { hideFlags = HideFlags.HideAndDontSave });
            return Stage3[_stage3Used++];
        }

        private static Texture2D Stage2D()
        {
            NewStageFrame();
            if (_stage2Used >= Stage2.Count) Stage2.Add(new Texture2D(1, 1, TextureFormat.R8, false) { hideFlags = HideFlags.HideAndDontSave });
            return Stage2[_stage2Used++];
        }

        // a light block placed or broken: the point light comes / goes at once (not with the next full rebuild)
        private static bool PatchEmitter(Change c)
        {
            var p = new Vector3(c.p.X + 0.5f, c.p.Y + 0.5f, c.p.Z + 0.5f);
            bool changed = false;
            for (int i = Emitters.Count - 1; i >= 0; i--)
                if (Emitters[i].pos == p) { Emitters.RemoveAt(i); changed = true; }
            if (c.id != 0 && !Bulk[c.id] && EmitOf(c.id).on) { Emitters.Add(new Emitter { pos = p, id = c.id }); changed = true; }
            if (changed) LightSources.Repick();
            return changed || (c.id != 0 && EmitOf(c.id).on);
        }

        private static void ReapplyRecent()
        {
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            {
                float sinceE = _builtStart - 1.5f;
                foreach (var c in Recent) if (c.time >= sinceE) PatchEmitter(c);
            }
            if (SystemInfo.copyTextureSupport == UnityEngine.Rendering.CopyTextureSupport.None) return;
            float since = _builtStart - 1.5f;
            foreach (var c in Recent) if (c.time >= since) ApplyOne(world, c);
        }

        internal static int SizeFor(int distance) => Mathf.Clamp(Mathf.CeilToInt((2 * distance + 34) / 16f) * 16, 96, 256);

        private static bool Has(string n, params string[] parts) { foreach (var p in parts) if (n.Contains(p)) return true; return false; }

        private static uint ColorOf(ushort id)
        {
            int ver = Reflections.TileVersion + 1;
            if (ColorVer[id] == ver) return ColorCache[id];
            uint packed = 0;
            try
            {
                var t = BlockTypes.GetBlockType(id);
                if (t != null && !t.air)
                {
                    string n = (t.name ?? "").ToLowerInvariant();
                    int cls;
                    if (t.liquid) cls = n.Contains("water") || n.Contains("spawner") ? 5 : 6;      // spawners in the water: water
                    else if (t.underwaterBlock) cls = 5;     // sea grass, kelp...: the game draws water around them (caustics, depth)
                    else if (Has(n, "ice", "glass", "crystal")) cls = 4;
                    else if (Has(n, "stone", "cobble", "brick", "marble", "granite", "basalt", "obsidian", "slate", "concrete",
                                 "metal", "iron", "steel", "gold", "bronze", "pyrite", "copper", "silver", "rock", "tile",
                                 "quartz", "pavement", "road", "bedrock", "pyramid")) cls = 3;
                    else if (Has(n, "wood", "plank", "log", "bark", "timber")) cls = 2;
                    else cls = 1;
                    Color32 c = Reflections.TileColor(t.MainTexture);
                    float tr = 1f, tg = 1f, tb = 1f;
                    var surf = SurfacesRef(t);
                    if (surf != null && surf.Length > 0)
                    {
                        int enc = RYBUtil.RGBEnc2[surf[0].Hue & 0x3F];
                        tr = ((enc >> 8) & 15) / 15f; tg = ((enc >> 4) & 15) / 15f; tb = (enc & 15) / 15f;
                    }
                    uint r = (uint)Mathf.Clamp(c.r * tr, 0, 255), g = (uint)Mathf.Clamp(c.g * tg, 0, 255), b = (uint)Mathf.Clamp(c.b * tb, 0, 255);
                    packed = r | (g << 8) | (b << 16) | ((uint)(cls * 36) << 24);
                }
            }
            catch { }
            ColorCache[id] = packed;
            ColorVer[id] = ver;
            return packed;
        }

        // palette slot of a block type (0 = nothing); worker thread only
        private static byte PaletteOf(ushort id)
        {
            if (PalVer[id] == _palVersion) return PalIndex[id];
            uint c = ColorOf(id);
            byte idx = 0;
            if (c != 0)
            {
                if (_palCount >= 255) { _palVersion++; _palCount = 1; }          // full: start over (rare)
                idx = (byte)_palCount++;
                Palette[idx] = new Color32((byte)c, (byte)(c >> 8), (byte)(c >> 16), (byte)(c >> 24));
                GroundPal[idx] = GroundOf(id);
                EmitPal[idx] = EmitColorOf(id);
                SlotId[idx] = id;
                StonePal[idx] = InclPal[idx] = new Color32(0, 0, 0, 0);
                _paletteDirty = true;
            }
            PalIndex[id] = idx;
            PalVer[id] = _palVersion;
            return idx;
        }

        internal static void Update()
        {
            if (!Enabled || !Gfx.Advanced) return;
            var cam = Camera.main;
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            if (cam == null || world == null) return;

            Hook(world);
            if (_hasNew && !_uploading) Upload();
            if (_uploading) ContinueUpload();
            ApplyPending(world);
            if (_chunkLoaded) { _chunkLoaded = false; _nextRebuild = Mathf.Min(_nextRebuild, Time.unscaledTime + 1.5f); }

            int wantN = SizeFor(AutoQuality.Level >= 3 ? Mathf.Min(ShadowDistance, 56) : ShadowDistance);
            if (wantN != N && !_building && !_hasNew && !_uploading)
            {
                N = wantN;
                _occBuf = _colBuf = _topBuf = null;
                _uploadedOnce = false;
            }

            Vector3 p = cam.transform.position;
            var center = new Vector3Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), Mathf.FloorToInt(p.z));
            var wanted = new Vector3Int((center.x - N / 2) & ~3, (center.y - N / 2) & ~3, (center.z - N / 2) & ~3);
            bool moved = (wanted - Origin).sqrMagnitude > 8 * 8;
            if (!_building && !_hasNew && !_uploading && (moved || Time.unscaledTime > _nextRebuild || !_uploadedOnce))
            {
                _building = true;
                Builds++;
                _nextRebuild = Time.unscaledTime + 8f;      // safety net: edits are patched at once, loaded chunks trigger a rebuild
                var origin = wanted;
                int n = N;
                float startT = Time.unscaledTime;
                ThreadPool.QueueUserWorkItem(_ => Build(world, origin, n, startT));
            }
        }

        internal static byte Classify(ushort id)
        {
            if (ClassKnown[id]) return ClassCache[id];
            byte v = 0;
            var t = BlockTypes.GetBlockType(id);
            if (t != null && !t.air && !t.liquid && t.visible)
            {
                string n = t.name ?? "";
                if (t.shape == BlockType.Shape.Cross)
                    v = n.Contains("Candle") || n.Contains("Chain") ? (byte)0 : (byte)64;   // grass, flowers, bushes: soft tuft
                else if (t.shape == BlockType.Shape.Fence) v = 96;                         // fence post
                else if (t.fastReplace) v = 0;
                else if (t.shape == BlockType.Shape.Cube)
                {
                    if (n.Contains("Leaves") || n.Contains("Bush")) v = 128;
                    else if (n.Contains("Glass") || n.Contains("Ice")) v = 0;
                    else if (t.solid) v = 255;
                }
                else if (t.shape >= BlockType.Shape.Stair) v = 255;    // stairs, slabs, slopes: close enough to a block
            }
            ClassCache[id] = v;
            ClassKnown[id] = true;
            return v;
        }

        private static void Build(IWorld world, Vector3Int origin, int n, float startT)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var data = _occBuf != null && _occBuf.Length == n * n * n ? _occBuf : (_occBuf = new byte[n * n * n]);   // reused: the upload copies them
                var col = _colBuf != null && _colBuf.Length == n * n * n ? _colBuf : (_colBuf = new byte[n * n * n]);
                var top = _topBuf != null && _topBuf.Length == n * n ? _topBuf : (_topBuf = new byte[n * n]);     // highest solid/leaf block per column (y + 1)
                Array.Clear(top, 0, top.Length);
                var cold = _coldBuf != null && _coldBuf.Length == n * n ? _coldBuf : (_coldBuf = new byte[n * n]);
                Array.Clear(cold, 0, cold.Length);
                var wtop = _waterTopBuf != null && _waterTopBuf.Length == n * n ? _waterTopBuf : (_waterTopBuf = new byte[n * n]);   // highest water per column (y + 1)
                Array.Clear(wtop, 0, wtop.Length);
                var tany = _topAnyBuf != null && _topAnyBuf.Length == n * n ? _topAnyBuf : (_topAnyBuf = new byte[n * n]);     // highest filled cell of any kind (y + 1)
                Array.Clear(tany, 0, tany.Length);
                var emit = new List<Emitter>();
                var emitCount = new Dictionary<ushort, int>();
                bool water = false;
                ulong hash = 1469598103934665603UL ^ (ulong)(origin.x * 73856093 ^ origin.y * 19349663 ^ origin.z * 83492791) ^ (ulong)n;
                for (int z = 0; z < n; z++)
                    for (int y = 0; y < n; y++)
                    {
                        int row = (z * n + y) * n;
                        for (int x = 0; x < n; x++)
                        {
                            var b = world[new Vector3i(origin.x + x, origin.y + y, origin.z + z)];
                            byte occ = Classify(b.id);
                            data[row + x] = occ;
                            if (occ >= 128) top[z * n + x] = (byte)(y + 1);
                            if (occ != 0) tany[z * n + x] = (byte)(y + 1 > 255 ? 255 : y + 1);
                            if (b.id != 0 && cold[z * n + x] == 0 && IsCold(b.id)) cold[z * n + x] = 1;
                            byte pi = PaletteOf(b.id);
                            if (b.id != 0 && (ColorOf(b.id) >> 24) == 180) { water = true; wtop[z * n + x] = (byte)Mathf.Min(y + 1, 255); }
                            if (b.id != 0 && emit.Count < 200000 && Math.Abs(x - n / 2) <= 64 && Math.Abs(y - n / 2) <= 64 && Math.Abs(z - n / 2) <= 64 && EmitOf(b.id).on)
                            {
                                emit.Add(new Emitter { pos = new Vector3(origin.x + x + 0.5f, origin.y + y + 0.5f, origin.z + z + 0.5f), id = b.id });
                                emitCount.TryGetValue(b.id, out int ec);
                                emitCount[b.id] = ec + 1;
                            }
                            col[row + x] = pi;
                            hash = (hash ^ (ulong)(occ | (pi << 8))) * 1099511628211UL;
                        }
                    }
                {
                    int tn = n >> 3;
                    var tiles = _tileBuf != null && _tileBuf.Length == tn * tn ? _tileBuf : (_tileBuf = new byte[tn * tn]);
                    Array.Clear(tiles, 0, tiles.Length);
                    byte all = 0;
                    for (int z = 0; z < n; z++)
                        for (int x = 0; x < n; x++)
                        {
                            byte h = tany[z * n + x];
                            int ti = (z >> 3) * tn + (x >> 3);
                            if (h > tiles[ti]) tiles[ti] = h;
                            if (h > all) all = h;
                        }
                    _topAllBuilt = all;
                }
                _builtOrigin = origin;
                _builtN = n;
                _builtStartPending = startT;
                _builtHash = hash;
                _waterBuilt = water;
                foreach (var kv in emitCount)
                {
                    var info = EmitOf(kv.Key);
                    // a margin: a type near the limit must not switch back and forth while walking
                    bool bulk = !info.lava && kv.Value > (Bulk[kv.Key] ? BulkLimit(info) * 0.8f : BulkLimit(info));
                    if (bulk && !Bulk[kv.Key])
                    {
                        string nm = "?";
                        try { nm = BlockTypes.GetBlockType(kv.Key).name; } catch { }
                        BulkNames.Enqueue($"{nm} ({kv.Value} around)");
                    }
                    Bulk[kv.Key] = bulk;
                }
                emit.RemoveAll(e => Bulk[e.id]);
                if (emit.Count > 6000)
                {
                    // the nearest ones (lava lakes in Hell)
                    var c0 = new Vector3(origin.x + n / 2, origin.y + n / 2, origin.z + n / 2);
                    emit.Sort((a, b) => (a.pos - c0).sqrMagnitude.CompareTo((b.pos - c0).sqrMagnitude));
                    emit.RemoveRange(6000, emit.Count - 6000);
                }
                _emitBuilt = emit;
                BuildColdMask(cold, n);
                _fogFloorBuilt = GroundPercentile(world, origin, n, top);
                BuildSky(data, top, n);
                BuildWetMask(wtop, top, n);
                _lastBuildMs = sw.ElapsedMilliseconds;
                LastBuildMs = _lastBuildMs;
                _hasNew = true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Voxel volume build: " + e.Message); }
            finally { _building = false; }
        }

        private static void Upload()
        {
            _hasNew = false;
            if (_emitBuilt != null)
            {
                if (_emitBuilt.Count >= 6000 && !_emitFullLogged) { _emitFullLogged = true; Plugin.Log.LogWarning("Light blocks: more than 6000 around the player, the farthest are left out"); }
                while (BulkNames.TryDequeue(out var bn))
                {
                    Plugin.Log.LogInfo("Light blocks: '" + bn + "' glows through the game's light only (too many for point lights)");
                    int cut = bn.IndexOf(" (", StringComparison.Ordinal);
                    string nm = cut > 0 ? bn.Substring(0, cut) : bn;
                    if (!BulkList.Contains(nm)) BulkList.Add(nm);
                }
                Emitters = _emitBuilt;
                _emitBuilt = null;
                // edits made while it was being built (the build may have read the world before them)
                float sinceE = _builtStartPending - 1.5f;
                foreach (var c in Recent) if (c.time >= sinceE) PatchEmitter(c);
                LightSources.Repick();
            }
            int n = _builtN;
            if (n != N) return;                                        // size changed meanwhile: wait for the next build
            if (_paletteDirty || _paletteTex == null)
            {
                _paletteDirty = false;
                if (_paletteTex == null)
                    _paletteTex = new Texture2D(256, 1, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None)
                    { name = "BlockStory VoxelPalette", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                _paletteTex.SetPixels32(Palette);
                _paletteTex.Apply(false, false);
                Shader.SetGlobalTexture("_VoxelPalette", _paletteTex);
                if (_groundTex == null)
                    _groundTex = new Texture2D(256, 1, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None)
                    { name = "BlockStory VoxelGround", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                _groundTex.SetPixels32(GroundPal);
                _groundTex.Apply(false, false);
                Shader.SetGlobalTexture("_VoxelGround", _groundTex);
                if (_emitTex == null)
                    _emitTex = new Texture2D(256, 4, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None)
                    { name = "BlockStory VoxelEmit", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                bool later = false;
                for (int i = 1; i < 256; i++)
                {
                    if (EmitPal[i].a == 255 && StonePal[i].a == 0)
                    {
                        if (!InclusionOf(SlotId[i], out var inc)) later = true;
                        else if (inc != null) { StonePal[i] = inc[0]; InclPal[i] = inc[1]; }
                    }
                    EmitRows[i] = EmitPal[i]; EmitRows[256 + i] = StonePal[i]; EmitRows[512 + i] = InclPal[i];
                    EmitRows[768 + i] = EmitPal[i].a == 255 ? OwnLightOf(SlotId[i]) : new Color32(0, 0, 0, 0);
                }
                if (later) _paletteDirty = true;               // the atlas is not there yet: again with the next upload
                if (InclLog.Count > 0) { Plugin.Log.LogInfo("Light blocks, glowing part of the texture: " + string.Join(", ", InclLog)); InclLog.Clear(); }
                _emitTex.SetPixels32(EmitRows);
                _emitTex.Apply(false, false);
                Shader.SetGlobalTexture("_VoxelEmit", _emitTex);
                if (!GroundNames.IsEmpty)
                {
                    var names = new List<string>();
                    while (GroundNames.TryDequeue(out var gn)) names.Add(gn);
                    Plugin.Log.LogInfo("Ground looks: " + string.Join(", ", names));
                }
            }
            if (_uploadedOnce && _builtHash == _uploadedHash && _builtOrigin == Origin && _tex != null && _tex.width == n) return;   // nothing changed
            BeginStaged(n);
        }

        // ---------------------------------------------------------------- upload spread over frames
        // The whole volume in one frame (3 x 16 MB at 256^3: occupancy, colours, sky) was a 25-40 ms hitch every few
        // seconds while walking. Now it goes into a second set of textures, 2 x 16 slices per frame, and the two sets are
        // swapped once everything is there - the shaders never see a half-filled volume. The cost is one more set in video
        // memory (3 x 16 MB) and 1/4 s until a new volume shows; block edits still patch the visible set at once.
        private static Texture3D _texB, _colorTexB, _skyTexB;
        private static readonly Texture3D[] UpStage = new Texture3D[2];
        private const int StageDepth = 16, SlabsPerFrame = 2;
        private static int _upN, _upPart, _upZ, _upFrames;
        private static float _upMax;
        private static bool _uploading, _upSky;
        internal static int UploadFrames;
        internal static float UploadMaxMs;
        // highest filled cell per 8x8 columns (y + 1): rays that go up skip the empty air above it (shader March)
        private static Texture2D _tileTex;
        private static byte[] _tileBuf, _tileLive, _topAnyBuf;
        private static byte _topAllBuilt, _topAllLive;

        // a GPU-only volume (no copy in RAM): filled by CopyTexture from the staging slices
        private static Texture3D NewVolume(int n, string name, FilterMode f)
        {
            var t = new Texture3D(n, n, n, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
            { name = name, filterMode = f, wrapMode = TextureWrapMode.Clamp };
            t.Apply(false, true);
            return t;
        }

        private static void EnsureVolume(ref Texture3D t, int n, string name, FilterMode f)
        {
            if (t != null && t.width == n) return;
            if (t != null) Object.Destroy(t);
            t = NewVolume(n, name, f);
        }

        private static void BeginStaged(int n)
        {
            EnsureVolume(ref _texB, n, "BlockStory Voxels", FilterMode.Point);
            EnsureVolume(ref _colorTexB, n, "BlockStory VoxelColors", FilterMode.Point);
            _upSky = _skyBuf != null && _skyBuf.Length == n * n * n;
            if (_upSky) EnsureVolume(ref _skyTexB, n, "BlockStory VoxelSky", FilterMode.Bilinear);
            for (int k = 0; k < UpStage.Length; k++)
                if (UpStage[k] == null || UpStage[k].width != n)
                {
                    if (UpStage[k] != null) Object.Destroy(UpStage[k]);
                    UpStage[k] = new Texture3D(n, n, StageDepth, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
                    { name = "BlockStory VoxelStage", hideFlags = HideFlags.HideAndDontSave };
                }
            _upN = n; _upPart = 0; _upZ = 0; _upFrames = 0; _upMax = 0f;
            _uploading = true;
            ContinueUpload();
        }

        private static void ContinueUpload()
        {
            var sw = Stopwatch.StartNew();
            int n = _upN, n3 = n * n * n, parts = _upSky ? 3 : 2;
            if (n != N || _occBuf == null || _occBuf.Length != n3 || _colBuf == null || _colBuf.Length != n3) { _uploading = false; return; }
            try
            {
                for (int k = 0; k < SlabsPerFrame && _upPart < parts; k++)
                {
                    byte[] src = _upPart == 0 ? _occBuf : _upPart == 1 ? _colBuf : _skyBuf;
                    Texture3D dst = _upPart == 0 ? _texB : _upPart == 1 ? _colorTexB : _skyTexB;
                    var st = UpStage[k];
                    st.SetPixelData(src, 0, _upZ * n * n);
                    st.Apply(false, false);
                    for (int j = 0; j < StageDepth; j++) Graphics.CopyTexture(st, j, 0, 0, 0, n, n, dst, _upZ + j, 0, 0, 0);
                    _upZ += StageDepth;
                    if (_upZ >= n) { _upZ = 0; _upPart++; }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Voxel volume upload: " + e.Message);
                _uploading = false;
                return;
            }
            _upFrames++;
            _upMax = Mathf.Max(_upMax, (float)sw.Elapsed.TotalMilliseconds);
            if (_upPart >= parts) FinishUpload(n);
        }

        private static void Swap(ref Texture3D a, ref Texture3D b) { var t = a; a = b; b = t; }

        private static void FinishUpload(int n)
        {
            _uploading = false;
            UploadCount++;
            Swap(ref _tex, ref _texB);
            Swap(ref _colorTex, ref _colorTexB);
            if (_upSky) Swap(ref _skyTex, ref _skyTexB);
            // after a change of size the old set is of no use: the next upload makes a new one
            if (_texB != null && _texB.width != n) { Object.Destroy(_texB); _texB = null; }
            if (_colorTexB != null && _colorTexB.width != n) { Object.Destroy(_colorTexB); _colorTexB = null; }
            if (_skyTexB != null && _skyTexB.width != n) { Object.Destroy(_skyTexB); _skyTexB = null; }
            UploadFrames = _upFrames;
            UploadMaxMs = _upMax;

            if (_coldTex == null || _coldTex.width != n)
            {
                if (_rainTex != null) Object.Destroy(_rainTex);
                if (_coldTex != null) Object.Destroy(_coldTex);
                _coldTex = new Texture2D(n, n, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
                { name = "BlockStory ColdMask", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                _rainTex = new Texture2D(n, n, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
                { name = "BlockStory RainHeight", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            }
            _rainTex.SetPixelData(_topBuf, 0);
            _rainTex.Apply(false, false);
            _coldTex.SetPixelData(_coldBuf, 0);
            _coldTex.Apply(false, false);
            if (_upSky)
            {
                Shader.SetGlobalTexture("_VoxelSky", _skyTex);
                Shader.SetGlobalFloat("_BS_VoxelSkyOn", 1f);
            }
            int tn = n >> 3;
            if (_tileBuf != null && _tileBuf.Length == tn * tn)
            {
                if (_tileTex == null || _tileTex.width != tn)
                {
                    if (_tileTex != null) Object.Destroy(_tileTex);
                    _tileTex = new Texture2D(tn, tn, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
                    { name = "BlockStory VoxelTopMax", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                }
                _tileTex.SetPixelData(_tileBuf, 0);
                _tileTex.Apply(false, false);
                _tileLive = (byte[])_tileBuf.Clone();
                _topAllLive = _topAllBuilt;
                Shader.SetGlobalTexture("_VoxelTopMax", _tileTex);
                Shader.SetGlobalFloat("_BS_VoxTopAll", _topAllLive);
                Shader.SetGlobalFloat("_BS_TopMaxOn", SkipAir ? 1f : 0f);
            }
            if (_wetBuf != null && _wetBuf.Length == n * n * 4)
            {
                if (_wetTex == null || _wetTex.width != n)
                {
                    if (_wetTex != null) Object.Destroy(_wetTex);
                    _wetTex = new Texture2D(n, n, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None)
                    { name = "BlockStory WetMask", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                }
                _wetTex.SetPixelData(_wetBuf, 0);
                _wetTex.Apply(false, false);
                Shader.SetGlobalTexture("_WetMask", _wetTex);
            }
            Shader.SetGlobalTexture("_ColdMask", _coldTex);
            _uploadedHash = _builtHash;
            LastUpload = Time.unscaledTime;
            HasWater = _waterBuilt;
            if (!float.IsNaN(_fogFloorBuilt)) ValleyFog.SetFloor(_fogFloorBuilt);
            _builtStart = _builtStartPending;
            _topLive = (byte[])_topBuf.Clone();
            Shader.SetGlobalTexture("_RainHeight", _rainTex);
            Shader.SetGlobalTexture("_VoxelColorTex", _colorTex);
            Origin = _builtOrigin;
            Shader.SetGlobalTexture("_VoxelTex", _tex);
            Shader.SetGlobalVector("_VoxelOrigin", new Vector4(Origin.x, Origin.y, Origin.z, 0));
            Shader.SetGlobalFloat("_VoxelSize", n);
            _uploadedOnce = true;
            ReapplyRecent();
            if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Voxel volume {n}^3 ready (built in {_lastBuildMs} ms on a background thread)"); }
        }
    }

    // ---------------------------------------------------------------- character shadows
    // Mobs, NPCs and the player as capsules (from their model bounds). The voxel lighting shader casts soft sun
    // shadows from them and darkens the ground right under them; the game's round projector blobs are then switched off.
    internal static class CharShadows
    {
        internal const int Max = 16;
        internal static bool Enabled = true;
        internal static int LastFrame = -1000;                 // last frame the lighting effect used the capsules
        internal static int NearCount = 1;                     // characters near the camera (0: no shadow map needed)
        internal static bool Active => Enabled && Time.frameCount - LastFrame < 30;
        internal static readonly Vector4[] A = new Vector4[Max], B = new Vector4[Max];

        private const int ModelLayer = 16;                     // Shadow.KeepShadowOffOwnModel puts model renderers here
        private sealed class Entry
        {
            public Shadow s;
            public Vector3 a, b;     // capsule ends in the character's (unscaled) local frame
            public float r;
            public bool ok;
            public float next;
        }
        private static readonly Dictionary<Shadow, Entry> Map = new Dictionary<Shadow, Entry>();
        private static readonly List<Shadow> Dead = new List<Shadow>();
        private static readonly List<(float d, Vector3 a, Vector3 b, float r)> Near = new List<(float, Vector3, Vector3, float)>();

        internal static IEnumerable<(Transform t, Vector3 a, Vector3 b, float r)> Bodies()
        {
            foreach (var e in Map.Values)
                if (e.s != null && e.ok && e.s.isActiveAndEnabled) yield return (e.s.transform, e.a, e.b, e.r);
        }

        internal static void SetShadows(Shadow[] shadows)
        {
            var seen = new HashSet<Shadow>(shadows);
            foreach (var s in shadows)
                if (s != null && !Map.ContainsKey(s)) Map[s] = new Entry { s = s };
            Dead.Clear();
            foreach (var kv in Map) if (kv.Key == null || !seen.Contains(kv.Key)) Dead.Add(kv.Key);
            foreach (var d in Dead) Map.Remove(d);
        }

        private static void Measure(Entry e)
        {
            e.next = Time.unscaledTime + 2f;
            e.ok = false;
            var t = e.s.transform;
            bool any = false;
            Bounds wb = default;
            foreach (var r in t.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled) continue;
                bool skinned = r is SkinnedMeshRenderer;
                if (!skinned && !(r is MeshRenderer && r.gameObject.layer == ModelLayer)) continue;
                var rb = r.bounds;
                if (rb.size.sqrMagnitude < 1e-4f || rb.size.sqrMagnitude > 400f) continue;
                CharShadowMap.AddCharacterLayer(r.gameObject.layer);
                if (!any) { wb = rb; any = true; } else wb.Encapsulate(rb);
            }
            if (!any) return;
            // box in the character's frame (rotation only, so sizes stay in world units)
            var inv = Quaternion.Inverse(t.rotation);
            Vector3 min = Vector3.one * float.MaxValue, max = Vector3.one * float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3((i & 1) == 0 ? wb.min.x : wb.max.x, (i & 2) == 0 ? wb.min.y : wb.max.y, (i & 4) == 0 ? wb.min.z : wb.max.z);
                var l = inv * (c - t.position);
                min = Vector3.Min(min, l); max = Vector3.Max(max, l);
            }
            var size = max - min;
            var center = (min + max) * 0.5f;
            int axis = size.y >= size.x && size.y >= size.z ? 1 : size.x >= size.z ? 0 : 2;
            float d2 = size[axis], d0 = size[(axis + 1) % 3], d1 = size[(axis + 2) % 3];
            float rad = Mathf.Clamp(0.22f * (d0 + d1), 0.1f, 0.7f);
            float half = Mathf.Max(0f, d2 * 0.5f - rad);
            var dir = Vector3.zero; dir[axis] = 1f;
            e.a = center - dir * half;
            e.b = center + dir * half;
            e.r = rad;
            e.ok = true;
        }

        // Nearest characters -> A/B arrays; returns how many are used.
        internal static int Fill(Vector3 cam)
        {
            if (Perf.ShadowDistance <= 0) return 0;               // "Character Shadow Distance: Off"
            float maxDist = Mathf.Max(8f, Perf.ShadowDistance);
            float max2 = maxDist * maxDist;
            Near.Clear();
            foreach (var e in Map.Values)
            {
                if (e.s == null || !e.s.isActiveAndEnabled) continue;
                var t = e.s.transform;
                float d = (t.position - cam).sqrMagnitude;
                if (d > max2) continue;
                if (Time.unscaledTime > e.next) Measure(e);
                if (!e.ok)
                {
                    // first-person player: the body is not drawn, so stand a capsule under the camera instead
                    var flat = t.position - cam; flat.y = 0f;
                    if (flat.sqrMagnitude < 1.5f * 1.5f)
                        Near.Add((0f, new Vector3(cam.x, cam.y - 1.42f, cam.z), new Vector3(cam.x, cam.y - 0.45f, cam.z), 0.28f));
                    continue;
                }
                var rot = t.rotation;
                Near.Add((d, t.position + rot * e.a, t.position + rot * e.b, e.r));
            }
            if (Near.Count > Max) Near.Sort((x, y) => x.d.CompareTo(y.d));
            int n = Mathf.Min(Max, Near.Count);
            NearCount = n;
            for (int i = 0; i < Max; i++)
            {
                if (i < n)
                {
                    var c = Near[i];
                    A[i] = new Vector4(c.a.x, c.a.y, c.a.z, c.r);
                    B[i] = new Vector4(c.b.x, c.b.y, c.b.z, 0f);
                }
                else A[i] = B[i] = Vector4.zero;
            }
            return n;
        }
    }

    // ---------------------------------------------------------------- voxel shadows + voxel AO
    [Serializable]
    // BeforeStack: after transparent-queue blocks (leaves, cactus, ice are alpha-blended in that queue)
    [PostProcess(typeof(VoxelLightingRenderer), PostProcessEvent.BeforeStack, "BlockStory/Voxel Lighting", false)]
    public sealed class VoxelLighting : PostProcessEffectSettings
    {
        public FloatParameter shadowStrength = new FloatParameter { value = 0.4f };
        public FloatParameter aoStrength = new FloatParameter { value = 0.8f };
        public FloatParameter shadowSteps = new FloatParameter { value = 64f };
        public FloatParameter charShadow = new FloatParameter { value = 0.7f };
        public FloatParameter pixelShadows = new FloatParameter { value = 0f };
        public FloatParameter fixSeams = new FloatParameter { value = 1f };
        public FloatParameter reflections = new FloatParameter { value = 1f };
        public FloatParameter wetness = new FloatParameter { value = 0f };
        public FloatParameter waterRefl = new FloatParameter { value = 1f };
        public FloatParameter rain = new FloatParameter { value = 0f };
        public FloatParameter clouds = new FloatParameter { value = 0f };
        public FloatParameter shafts = new FloatParameter { value = 0f };
        public FloatParameter halfRes = new FloatParameter { value = 0f };

        public override bool IsEnabledAndSupported(PostProcessRenderContext context)
            => enabled.value && (shadowStrength.value > 0.005f || aoStrength.value > 0.005f || charShadow.value > 0.005f || fixSeams.value > 0.5f || reflections.value > 0.005f || rain.value > 0.003f || clouds.value > 0.5f)
               && SceneDepth.Active && SceneDepth.HasGBuffer && VoxelVolume.Ready
               && PostFx.VoxelShader != null && PostFx.VoxelShader.isSupported && SystemInfo.graphicsShaderLevel >= 45;
    }

    public sealed class VoxelLightingRenderer : PostProcessEffectRenderer<VoxelLighting>
    {
        private static readonly int ComputeId = Shader.PropertyToID("_BS_VoxelLight");
        private static readonly int BlurId = Shader.PropertyToID("_BS_VoxelLightBlur");
        private static readonly int ResultId = Shader.PropertyToID("_VoxelLightTex");
        private static readonly int LitId = Shader.PropertyToID("_BS_VoxelLit");
        private static readonly int VP2Id = Shader.PropertyToID("_BS_VP2");
        private static readonly int Lit2Id = Shader.PropertyToID("_BS_VoxelLit2");
        private static readonly int ShaftAId = Shader.PropertyToID("_BS_ShaftA"), ShaftBId = Shader.PropertyToID("_BS_ShaftB"), ShaftTexId = Shader.PropertyToID("_BS_ShaftTex");
        private static readonly int LightFullId = Shader.PropertyToID("_BS_LightFull"), LightHistId = Shader.PropertyToID("_BS_LightHist"), ShaftHistId = Shader.PropertyToID("_BS_ShaftHist");
        private readonly Vector3[] _corners = new Vector3[4];
        internal static bool DbgSkipLight, DbgSkipComposite, DbgSkipPointLights;     // GpuBench only
        private static readonly int PLTexId = Shader.PropertyToID("_BS_PLTex"), PLOnId = Shader.PropertyToID("_BS_PLTexOn"),
                                    LightId = Shader.PropertyToID("_BS_Light"), DynCountId = Shader.PropertyToID("_BS_DynCount");
        // history of the temporal render methods: ping-pong pairs (read last frame's, write this frame's)
        private readonly RenderTexture[] _lightHist = new RenderTexture[2], _shaftHist = new RenderTexture[2];
        private int _lightIdx, _shaftIdx, _lastFrame = -10, _lastMode = -1;
        private bool _lightValid, _shaftValid;
        private Matrix4x4 _prevVP = Matrix4x4.identity;
        private Vector3 _prevPos;

        public override void Release()
        {
            for (int k = 0; k < 2; k++) { Temporal.Free(ref _lightHist[k]); Temporal.Free(ref _shaftHist[k]); }
            base.Release();
        }

        public override DepthTextureMode GetCameraFlags() => DepthTextureMode.Depth;

        public override void Render(PostProcessRenderContext context)
        {
            var cmd = context.command;
            var cam = context.camera;
            var day = DayTimeManager.instance;
            Vector3 L = day != null && day.sunLight != null ? -day.sunLight.transform.forward.normalized : Vector3.up;

            var sheet = context.propertySheets.Get(PostFx.VoxelShader);
            // the debug views live in their own variant of the composite (4.29.2: fewer registers without them)
            if (DebugLog.View > 0) sheet.EnableKeyword("BS_DEBUG_VIEW"); else sheet.DisableKeyword("BS_DEBUG_VIEW");
            // caustics in the composite only where the pass before the water does not draw them (camera under water,
            // or that pass is off); the shader's own test (_BS_UnderOn, _BS_Caustic2.y) stays as it was
            if (!Liquids.Attached || Atmos.Current.underwater || DebugLog.View > 0) sheet.EnableKeyword("BS_COMP_CAUSTICS");
            else sheet.DisableKeyword("BS_COMP_CAUSTICS");
            var p = sheet.properties;
            Vector3 fwd = cam.transform.forward;
            Frustum.Corners(cam, cam.farClipPlane, _corners);
            Vector3 Ray(int i) { var w = cam.transform.TransformVector(_corners[i]); return w / Vector3.Dot(w, fwd); }
            p.SetVector("_RayBL", Ray(0));
            p.SetVector("_RayTL", Ray(1));
            p.SetVector("_RayTR", Ray(2));
            p.SetVector("_RayBR", Ray(3));
            p.SetVector("_CamPos", cam.transform.position);
            p.SetVector("_CamFwd", fwd);
            p.SetVector("_LightDir", L);
            p.SetVector("_Params", new Vector4(settings.shadowStrength.value, settings.aoStrength.value, settings.shadowSteps.value, settings.charShadow.value));
            int caps = settings.charShadow.value > 0.005f ? CharShadows.Fill(cam.transform.position) : 0;
            p.SetVectorArray("_CapsA", CharShadows.A);
            p.SetVectorArray("_CapsB", CharShadows.B);
            p.SetFloat("_CapsCount", caps);
            CharShadows.LastFrame = Time.frameCount;
            p.SetVector("_Params2", new Vector4(settings.pixelShadows.value, settings.fixSeams.value, 0f, 0f));
            bool map = CharShadowMap.Ready && CharShadowMap.Tex != null;
            p.SetTexture("_CharShadowTex", map ? (Texture)CharShadowMap.Tex : Texture2D.blackTexture);
            p.SetMatrix("_CharShadowMatrix", CharShadowMap.Matrix);
            p.SetVector("_CharShadowParams", new Vector4(CharShadowMap.Res, CharShadowMap.Bias, map ? 1f : 0f, 1.2f));
            p.SetVector("_ScreenSize", new Vector4(context.width, context.height, 1f / context.width, 1f / context.height));

            // render method: reuse of the previous frame (only right after it, same method, no jump of the camera)
            int mode = Temporal.Mode;
            bool pixel = settings.pixelShadows.value > 0.5f;
            bool shafts = settings.shafts.value > 0.005f;
            bool tLight = mode > 0 && Temporal.Lighting && !pixel;
            bool tShaft = mode > 0 && Temporal.Shafts && shafts;
            bool cont = _lastFrame == Time.frameCount - 1 && _lastMode == mode && (cam.transform.position - _prevPos).sqrMagnitude < 64f;
            // half resolution (not with blocky shadows: they must stay sharp); Balanced/Performance always
            int div = (settings.halfRes.value > 0.5f || (tLight && mode >= 2)) && !pixel ? 2 : 1;
            int lw = Mathf.Max(16, context.width / div), lh = Mathf.Max(9, context.height / div);
            int sw = Mathf.Max(16, context.width / 4), shh = Mathf.Max(9, context.height / 4);
            bool lightOk = false, shaftOk = false;
            if (tLight)
            {
                bool fresh = Temporal.Ensure(ref _lightHist[0], context.width, context.height, RenderTextureFormat.ARGBHalf, "BlockStory LightHistory A")
                           | Temporal.Ensure(ref _lightHist[1], context.width, context.height, RenderTextureFormat.ARGBHalf, "BlockStory LightHistory B");
                lightOk = cont && _lightValid && !fresh;
            }
            else { Temporal.Free(ref _lightHist[0]); Temporal.Free(ref _lightHist[1]); }
            if (tShaft)
            {
                bool fresh = Temporal.Ensure(ref _shaftHist[0], sw, shh, RenderTextureFormat.RGHalf, "BlockStory ShaftHistory A")
                           | Temporal.Ensure(ref _shaftHist[1], sw, shh, RenderTextureFormat.RGHalf, "BlockStory ShaftHistory B");
                shaftOk = cont && _shaftValid && !fresh;
            }
            else { Temporal.Free(ref _shaftHist[0]); Temporal.Free(ref _shaftHist[1]); }
            Vector2 jit = tLight && div == 2 ? Temporal.HalfResJitter(context.width, context.height) : Vector2.zero;
            p.SetVector("_BS_TJit", new Vector4(jit.x, jit.y, tLight ? Temporal.Noise : 0f, tLight && mode == 3 ? 1f : 2f));
            p.SetVector("_BS_TAcc", new Vector4(Temporal.Weight, lightOk ? 1f : 0f, shaftOk ? 1f : 0f, 0f));
            p.SetMatrix("_BS_PrevVP", _prevVP);
            p.SetVector("_LightTexel", new Vector4(1f / lw, 1f / lh, div, 0f));
            cmd.SetGlobalFloat(LightFullId, 0f);
            cmd.GetTemporaryRT(ComputeId, lw, lh, 0, FilterMode.Point, RenderTextureFormat.ARGB32);
            cmd.GetTemporaryRT(BlurId, lw, lh, 0, FilterMode.Bilinear, RenderTextureFormat.ARGB32);
            if (DbgSkipLight)
            {
                // GpuBench: the shadow / AO passes left out (everything fully lit meanwhile)
                cmd.SetGlobalTexture(ResultId, Texture2D.whiteTexture);
                cmd.SetGlobalFloat(LightFullId, 1f);
            }
            else
            {
            GpuProf.Begin(cmd, "BS LightMarch");
            cmd.BlitFullscreenTriangle(context.source, ComputeId, sheet, 0);
            GpuProf.End(cmd, "BS LightMarch");
            GpuProf.Begin(cmd, "BS LightBlur");
            cmd.BlitFullscreenTriangle(ComputeId, BlurId, sheet, 1);
            GpuProf.End(cmd, "BS LightBlur");
            cmd.SetGlobalTexture(ResultId, BlurId);
            if (tLight)
            {
                // previous light found again + fresh light -> full resolution result, also next frame's history
                var dst = _lightHist[_lightIdx];
                cmd.SetGlobalTexture(LightHistId, _lightHist[1 - _lightIdx]);
                GpuProf.Begin(cmd, "BS LightResolve");
                cmd.BlitFullscreenTriangle(BlurId, dst, sheet, 6);
                GpuProf.End(cmd, "BS LightResolve");
                cmd.SetGlobalTexture(ResultId, dst);
                cmd.SetGlobalFloat(LightFullId, 1f);
                _lightIdx = 1 - _lightIdx;
            }
            }
            // volumetric light shafts (quarter resolution), read by the composite
            p.SetFloat("_BS_ShaftOn", shafts ? 1f : 0f);
            if (shafts)
            {
                p.SetVector("_BS_ShaftTexel", new Vector4(1f / sw, 1f / shh, Temporal.ShaftSteps, tShaft ? Temporal.Noise : 0f));
                GpuProf.Begin(cmd, "BS Shafts");
                cmd.GetTemporaryRT(ShaftAId, sw, shh, 0, FilterMode.Bilinear, RenderTextureFormat.RHalf);
                cmd.GetTemporaryRT(ShaftBId, sw, shh, 0, FilterMode.Bilinear, RenderTextureFormat.RHalf);
                cmd.BlitFullscreenTriangle(context.source, ShaftAId, sheet, 4);
                cmd.BlitFullscreenTriangle(ShaftAId, ShaftBId, sheet, 5);
                if (tShaft)
                {
                    var dst = _shaftHist[_shaftIdx];
                    cmd.SetGlobalTexture(ShaftHistId, _shaftHist[1 - _shaftIdx]);
                    cmd.BlitFullscreenTriangle(ShaftBId, dst, sheet, 7);
                    cmd.SetGlobalTexture(ShaftTexId, dst);
                    _shaftIdx = 1 - _shaftIdx;
                }
                else cmd.SetGlobalTexture(ShaftTexId, ShaftBId);
                GpuProf.End(cmd, "BS Shafts");
            }
            // chain: composite -> reflections -> rain (each optional), through temporary targets
            bool refl = settings.reflections.value > 0.005f;
            p.SetMatrix(VP2Id, cam.projectionMatrix * cam.worldToCameraMatrix);
            bool rainOn = settings.rain.value > 0.003f || Looks.ScreenDrops > 0.01f, cloudsOn = settings.clouds.value > 0.5f;
            bool rain = (rainOn || cloudsOn) && PostFx.WeatherShader != null && PostFx.WeatherShader.isSupported;
            RenderTargetIdentifier cur = context.source;
            bool usedLit = false, usedLit2 = false;
            RenderTargetIdentifier Next(bool last, bool second)
            {
                if (last) return context.destination;
                if (second) { if (!usedLit2) { cmd.GetTemporaryRT(Lit2Id, context.width, context.height, 0, FilterMode.Bilinear, context.sourceFormat); usedLit2 = true; } return Lit2Id; }
                if (!usedLit) { cmd.GetTemporaryRT(LitId, context.width, context.height, 0, FilterMode.Bilinear, context.sourceFormat); usedLit = true; }
                return LitId;
            }
            var t0 = Next(!refl && !rain, false);
            // light of the light blocks and flashes in its own pass (pass 11), read by the composite; not run at all
            // when there is no such light around
            var lightV = Shader.GetGlobalVector(LightId);
            bool plOn = !DbgSkipComposite && !DbgSkipPointLights && ((lightV.x > 0.001f && LightSources.Count > 0) || Shader.GetGlobalFloat(DynCountId) > 0.5f);
            cmd.SetGlobalFloat(PLOnId, plOn ? 1f : 0f);
            if (plOn)
            {
                cmd.GetTemporaryRT(PLTexId, context.width, context.height, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);
                cmd.BlitFullscreenTriangle(context.source, PLTexId, sheet, 11);
                cmd.SetGlobalTexture(PLTexId, PLTexId);
            }
            GpuProf.Begin(cmd, "BS Composite");
            if (DbgSkipComposite) cmd.BlitFullscreenTriangle(cur, t0);         // GpuBench: the composite left out
            else cmd.BlitFullscreenTriangle(cur, t0, sheet, 2);
            GpuProf.End(cmd, "BS Composite");
            if (plOn) cmd.ReleaseTemporaryRT(PLTexId);
            cur = t0;
            if (refl)
            {
                p.SetMatrix("_BS_ViewProj", cam.projectionMatrix * cam.worldToCameraMatrix);
                p.SetVector("_BS_Refl", new Vector4(settings.reflections.value, settings.wetness.value, Time.time, Atmos.Current.underwater || settings.waterRefl.value < 0.5f ? 1f : 0f));
                var t1 = Next(!rain, true);
                GpuProf.Begin(cmd, "BS Reflections");
                cmd.BlitFullscreenTriangle(cur, t1, sheet, 3);
                GpuProf.End(cmd, "BS Reflections");
                cur = t1;
            }
            if (rain)
            {
                var ws = context.propertySheets.Get(PostFx.WeatherShader);
                var wp = ws.properties;
                wp.SetVector("_RayBL", Ray(0));
                wp.SetVector("_RayTL", Ray(1));
                wp.SetVector("_RayTR", Ray(2));
                wp.SetVector("_RayBR", Ray(3));
                wp.SetVector("_CamPos", cam.transform.position);
                wp.SetVector("_CamFwd", fwd);
                var wind = Weather.Wind;
                // the wind only tilts the rain: its part across the view, limited to about 30 degrees
                Vector3 right = cam.transform.right; right.y = 0f;
                float across = right.sqrMagnitude > 1e-4f ? Vector2.Dot(wind, new Vector2(right.x, right.z).normalized) : 0f;
                across = Mathf.Clamp(across * 0.6f, -5f, 5f);
                wp.SetVector("_Rain", new Vector4(settings.rain.value, Time.time, across, 0f));
                var dayW = DayTimeManager.instance;
                Color sky = RenderSettings.fogColor;
                Color sunc = dayW != null ? dayW.realSun : Color.white;
                int pk = Weather.Kind;
                Color drop = pk == 2 ? new Color(0.88f, 0.7f, 0.46f) * Mathf.Max(0.3f, sunc.maxColorComponent)
                           : pk == 1 ? Color.Lerp(sky, Color.white * Mathf.Max(0.4f, sunc.maxColorComponent), 0.5f) * 1.1f
                           : Color.Lerp(sky, sunc, 0.4f) * 1.15f;
                drop.a = Atmos.Current.flash;
                wp.SetColor("_RainColor", drop);
                float pixelAngle = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, context.height);
                float veilK = pk == 2 ? 2.4f + 2.2f * Mathf.Clamp01(Weather.RainIntensity) : pk == 1 ? 0.6f + 0.8f * Mathf.Clamp01(Weather.RainIntensity) : 1f;
                wp.SetVector("_Rain2", new Vector4(pixelAngle, veilK, pk == 0 ? 1f : 0f, Mathf.Clamp(Weather.DensityPct / 100f, 0.3f, 1.6f)));
                GpuProf.Begin(cmd, "BS Weather");
                cmd.BlitFullscreenTriangle(cur, context.destination, ws, 0);
                GpuProf.End(cmd, "BS Weather");
                if (rainOn) Weather.LastDrawn = Time.frameCount;
                if (cloudsOn) Weather.CloudsLastDrawn = Time.frameCount;
            }
            if (shafts) { cmd.ReleaseTemporaryRT(ShaftAId); cmd.ReleaseTemporaryRT(ShaftBId); }
            if (usedLit) cmd.ReleaseTemporaryRT(LitId);
            if (usedLit2) cmd.ReleaseTemporaryRT(Lit2Id);
            cmd.ReleaseTemporaryRT(ComputeId);
            cmd.ReleaseTemporaryRT(BlurId);

            _prevVP = RenderScale.NonJittered(cam) * cam.worldToCameraMatrix;
            _prevPos = cam.transform.position;
            _lastFrame = Time.frameCount;
            _lastMode = mode;
            _lightValid = tLight;
            _shaftValid = tShaft;
        }
    }
}
