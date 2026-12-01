using System;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using Blocksters.Terrain.renderer;
using HarmonyLib;
using UnityEngine;

namespace BlockStoryGraphics
{
    // "Fluffy" leaves (EXPERIMENTAL): a cloak of leaves thrown over the crowns. Extra geometry goes into the same chunk
    // mesh, the same leaf submesh and so the game's own leaf material: texture, colour, light, fog and wind sway are
    // exactly the game's; the leafy look comes from the outline only.
    //   - cap: on an exposed top face, a lobed layer just above it that reaches a little over the block edges
    //   - fringe: from the top edge of an exposed side face (only where no leaves are above), leaves hanging down in
    //     tips, leaning outward - like drooping branches
    // Bottom faces get nothing. The game projects the leaf texture along the axis stored in the vertex colour; the cap
    // and the fringe use their face's axis, so the texture continues the face.
    // The game skips shaped blocks (slopes, stairs, branches) once a chunk mesh holds 65536 vertices: the leaves stop
    // well before that (their first version filled forest chunks up and left holes in slopes).
    // Applies to chunks built after the switch (move away and back, or reload the world).
    [HarmonyPatch(typeof(MeshBuilder), nameof(MeshBuilder.AddFace))]
    internal static class FluffyLeaves
    {
        internal static bool Enabled;
        internal static int SizePct = 140;          // how far the leaves hang / reach (100..200)
        internal static int DensityPct = 100;       // share of the faces that get them

        private const int VertexBudget = 40000;     // never past this many vertices in a chunk mesh
        private const int CapLobes = 7;             // cap outline: 2 points per lobe
        private const int Tips = 4;                 // fringe tips per side face

        private static readonly AccessTools.FieldRef<MeshBuilder, Chunk> ChunkRef = AccessTools.FieldRefAccess<MeshBuilder, Chunk>("chunk");
        private static readonly AccessTools.FieldRef<MeshBuilder, Vector3[]> VertexRef = AccessTools.FieldRefAccess<MeshBuilder, Vector3[]>("vertexBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, Vector2[]> UvRef = AccessTools.FieldRefAccess<MeshBuilder, Vector2[]>("uvBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, Color32[]> ColorRef = AccessTools.FieldRefAccess<MeshBuilder, Color32[]>("colorBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, int[][]> TriRef = AccessTools.FieldRefAccess<MeshBuilder, int[][]>("trianglesBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, int[]> TriCountRef = AccessTools.FieldRefAccess<MeshBuilder, int[]>("trianglesCount");
        private static readonly AccessTools.FieldRef<MeshBuilder, int> CountRef = AccessTools.FieldRefAccess<MeshBuilder, int>("vertexCount");
        private static bool _failed, _logged;

        private static void Postfix(MeshBuilder __instance, Vector3i v0, Vector3i v1, Vector3i v2, Vector3i v3, Surface s, SurfaceLight light, int face)
        {
            if (!Enabled || _failed || s.Material != Surface.TRANSPARENTMAT || face == 1) return;
            try { AddLeaves(__instance, v0, v1, v2, v3, s, light, face); }
            catch (Exception e) { _failed = true; Plugin.Log.LogWarning("Fluffy leaves: " + e.Message + " - turned off"); }
        }

        private struct Ctx
        {
            public Vector3[] verts; public Vector2[] uvs, uv2, uv3b; public Color32[] cols; public int[] tris;
            public int count, tc;
            public Vector2 uv, uv3;
            public Vector3 o, e1, e2;               // face corner v0, edge v0->v3, edge v0->v1 (light corners)
            public SurfaceLight light;
            public Vector3i axis;
        }

        private static void AddLeaves(MeshBuilder mb, Vector3i v0, Vector3i v1, Vector3i v2, Vector3i v3, Surface s, SurfaceLight light, int face)
        {
            var chunk = ChunkRef(mb);
            if (chunk == null) return;
            int count = CountRef(mb);
            if (count > VertexBudget) return;
            var n = BlockFace.normal[face];
            var N = new Vector3(n.X, n.Y, n.Z);
            var e1 = new Vector3(v3.X - v0.X, v3.Y - v0.Y, v3.Z - v0.Z);
            var e2 = new Vector3(v1.X - v0.X, v1.Y - v0.Y, v1.Z - v0.Z);
            if (e1.sqrMagnitude > 1.01f || e2.sqrMagnitude > 1.01f) return;            // single block faces only
            var fc = new Vector3(v0.X + v1.X + v2.X + v3.X, v0.Y + v1.Y + v2.Y + v3.Y, v0.Z + v1.Z + v2.Z + v3.Z) * 0.25f;
            Vector3 bc = fc - N * 0.5f;
            int lx = Mathf.FloorToInt(bc.x), ly = Mathf.FloorToInt(bc.y), lz = Mathf.FloorToInt(bc.z);
            if (lx < 0 || ly < 0 || lz < 0 || lx > 31 || ly > 31 || lz > 31) return;
            var type = chunk[lx, ly, lz].type;
            if (type == null || !LeafHelper.IsLeafBlock(type)) return;               // not glass, ice, cactus
            bool side = face >= 2;
            if (side && ly < 31)
            {
                var above = chunk[lx, ly + 1, lz].type;
                if (above != null && LeafHelper.IsLeafBlock(above)) return;           // fringes hang from the crown's top only
            }

            uint h = Hash(chunk.wx + lx, chunk.wy + ly, chunk.wz + lz, face);
            if (h % 100 >= (uint)Mathf.Clamp(DensityPct, 0, 100)) return;

            var c = new Ctx
            {
                verts = VertexRef(mb), uvs = UvRef(mb), cols = ColorRef(mb), uv2 = mb.uv2Buffer, uv3b = mb.uv3Buffer,
                tris = TriRef(mb)[MeshBuilder.LeafSubmesh],
                count = count, tc = TriCountRef(mb)[MeshBuilder.LeafSubmesh],
                uv = new Vector2(RYBUtil.RGBEnc2[s.Hue & 0x3F] * (1f / 4096f), ((s.Texture & 7) << 5) | (s.Texture >> 3)),
                uv3 = new Vector2(type.sway ? 1f : 0f, type.swayStrength),
                o = new Vector3(v0.X, v0.Y, v0.Z), e1 = e1, e2 = e2, light = light, axis = n,
            };
            if (c.count + 32 > c.verts.Length || c.tc + 96 > c.tris.Length) return;
            float reach = Mathf.Clamp(SizePct, 100, 200) / 100f;

            if (!side) AddCap(ref c, fc, ref h, reach);
            else AddFringe(ref c, v0, v1, v2, v3, N, ref h, reach);

            CountRef(mb) = c.count;
            TriCountRef(mb)[MeshBuilder.LeafSubmesh] = c.tc;
            if (!_logged) { _logged = true; Plugin.Log.LogInfo("Fluffy leaves: leaf cloaks are added to the crowns of new chunks"); }
        }

        // a lobed layer just above the top face, reaching over its edges
        private static void AddCap(ref Ctx c, Vector3 fc, ref uint h, float reach)
        {
            const int rim = CapLobes * 2;
            float spin = Rnd(ref h) * 6.2831853f;
            float r = 0.5f * (1.08f + 0.22f * (reach - 1f));
            int start = c.count;
            Put(ref c, fc + new Vector3(0f, 0.05f, 0f));
            for (int i = 0; i < rim; i++)
            {
                float a = spin + i * (6.2831853f / rim);
                bool lobe = (i & 1) == 0;
                float k = lobe ? 1.12f + 0.18f * Rnd(ref h) : 0.86f + 0.1f * Rnd(ref h);
                // the square block: scale the circle out to the block's corners
                float sq = 1f / Mathf.Max(Mathf.Abs(Mathf.Cos(a)), Mathf.Abs(Mathf.Sin(a)));
                float rr = r * k * Mathf.Lerp(1f, sq, 0.7f);
                float droop = lobe ? -0.06f * reach : 0.02f;                       // lobe tips bend down over the edge
                Put(ref c, fc + new Vector3(Mathf.Cos(a) * rr, 0.035f + droop, Mathf.Sin(a) * rr));
            }
            for (int i = 0; i < rim; i++)
            {
                int p = start + 1 + i, q = start + 1 + (i + 1) % rim;
                Tri(ref c, start, p, q);
            }
        }

        // leaves hanging from the top edge of a side face, in tips, leaning outward
        private static void AddFringe(ref Ctx c, Vector3i v0, Vector3i v1, Vector3i v2, Vector3i v3, Vector3 N, ref uint h, float reach)
        {
            // the two top corners of the face, left to right as seen from outside
            var p = new[] { V(v0), V(v1), V(v2), V(v3) };
            float top = Mathf.Max(Mathf.Max(p[0].y, p[1].y), Mathf.Max(p[2].y, p[3].y));
            Vector3 A = Vector3.zero, B = Vector3.zero;
            int found = 0;
            foreach (var q in p) if (q.y > top - 0.01f) { if (found == 0) A = q; else B = q; found++; }
            if (found != 2) return;
            float L = 0.62f * reach;                                               // hang length
            var down = Vector3.down;
            float lean = 0.10f + 0.08f * (reach - 1f);
            Vector3 t = B - A;
            // notch depths shared by neighbouring tips (no gaps between them)
            var notch = new float[Tips + 1];
            for (int i = 0; i <= Tips; i++) notch[i] = (i == 0 || i == Tips) ? 0.18f * L : (0.3f + 0.2f * Rnd(ref h)) * L;
            Vector3 Out(float depth) => N * (0.035f + lean * (depth / Mathf.Max(L, 0.01f)));
            for (int k = 0; k < Tips; k++)
            {
                float x0 = (float)k / Tips, x1 = (float)(k + 1) / Tips;
                float xm = (x0 + x1) * 0.5f + (Rnd(ref h) - 0.5f) * 0.3f / Tips;
                float tip = (0.8f + 0.45f * Rnd(ref h)) * L;
                int b = c.count;
                Put(ref c, A + t * x0 + Out(0f) + Vector3.up * 0.03f);                      // top left
                Put(ref c, A + t * x1 + Out(0f) + Vector3.up * 0.03f);                      // top right
                Put(ref c, A + t * x1 + down * notch[k + 1] + Out(notch[k + 1]));           // notch right
                Put(ref c, A + t * xm + down * tip + Out(tip));                             // tip
                Put(ref c, A + t * x0 + down * notch[k] + Out(notch[k]));                   // notch left
                Tri(ref c, b, b + 1, b + 2);
                Tri(ref c, b, b + 2, b + 3);
                Tri(ref c, b, b + 3, b + 4);
            }
        }

        private static Vector3 V(Vector3i v) => new Vector3(v.X, v.Y, v.Z);

        // both sides
        private static void Tri(ref Ctx c, int a, int b, int d)
        {
            c.tris[c.tc++] = a; c.tris[c.tc++] = b; c.tris[c.tc++] = d;
            c.tris[c.tc++] = a; c.tris[c.tc++] = d; c.tris[c.tc++] = b;
        }

        // one vertex with the face's light at that spot (bilinear over its corners, clamped) and the face's axis
        private static void Put(ref Ctx c, Vector3 p)
        {
            Vector3 d = p - c.o;
            float s = Mathf.Clamp01(Vector3.Dot(d, c.e1) / Mathf.Max(c.e1.sqrMagnitude, 1e-4f));
            float t = Mathf.Clamp01(Vector3.Dot(d, c.e2) / Mathf.Max(c.e2.sqrMagnitude, 1e-4f));
            var lo = Color32.Lerp(c.light.ll, c.light.lr, s);
            var hi = Color32.Lerp(c.light.ul, c.light.ur, s);
            var l = Color32.Lerp(lo, hi, t);
            int i = c.count++;
            c.verts[i] = p;
            c.uvs[i] = c.uv;
            c.cols[i] = RYBUtil.Pack(l, c.axis.X, c.axis.Y, c.axis.Z);
            c.uv2[i] = Vector2.zero;
            c.uv3b[i] = c.uv3;
        }

        private static uint Hash(int x, int y, int z, int f)
        {
            uint h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(z * 83492791) ^ (uint)(f * 2654435761u);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return h == 0 ? 1u : h;
        }

        private static float Rnd(ref uint h)
        {
            h ^= h << 13; h ^= h >> 17; h ^= h << 5;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }
}
