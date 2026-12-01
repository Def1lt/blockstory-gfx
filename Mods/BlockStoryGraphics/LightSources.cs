using System;
using System.Collections.Generic;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using UnityEngine;

namespace BlockStoryGraphics
{
    // Picks the light blocks around the player that the lighting pass turns into real point lights (with block
    // shadows for the four strongest) and halos: torches, candles, lamps, crystals, glowing plants, lava.
    // Also passes the game's held light, so the re-lighting accounts for it.
    internal static class LightSources
    {
        internal const int Max = 16;
        internal static bool Enabled = true;          // point lights from light blocks
        internal static int GlowPct = 100, ColorPct = 100, FalloffPct = 135;

        private static readonly Vector4[] Pos = new Vector4[Max], Col = new Vector4[Max];
        private static readonly List<(float score, VoxelVolume.Emitter e, VoxelVolume.EmitInfo info)> Cand = new List<(float, VoxelVolume.Emitter, VoxelVolume.EmitInfo)>();
        private static readonly Dictionary<ushort, int> PerType = new Dictionary<ushort, int>();
        private static float _nextPick;
        private static int _count;

        // A chosen light fades in, a dropped one fades out (it switched on and off at once, so the light jumped while
        // walking); a light already shown is kept a little longer (its score counts 35% more), so two of similar
        // strength do not swap back and forth.
        private sealed class Lit
        {
            public Vector3 pos;
            public float radius, halo, score, w, vis, sw, sk;
            public Color col;
            public bool want, visNow = true, lava, cube, swWant;
            public ushort id;
        }
        private static readonly Dictionary<Vector3, Lit> Lights = new Dictionary<Vector3, Lit>();
        private static readonly List<Lit> Order = new List<Lit>();
        private static readonly List<Vector3> Dead = new List<Vector3>();
        private static readonly List<Lit> ShadowPick = new List<Lit>();
        private static readonly Vector4[] Sh = new Vector4[Max];
        private const int Shadowed = 4;             // lights with block shadows (the strongest)
        private const float ShadowFade = 0.3f;
        private const float FadeIn = 0.35f, FadeOut = 0.25f;
        private static float _nextVis;

        internal static void Repick() => _nextPick = 0f;
        internal static int Count => _count;                    // lights shown now (LightVis)
        internal static Vector4 PosOf(int k) => Pos[k];           // xyz position, w radius (< 0: a glowing cube)
        internal static int Shown, ShadowedNow;                 // for the status readout

        // the strongest lights shown now, for the status readout
        internal static string Describe(Vector3 cp, int max)
        {
            var sb = new System.Text.StringBuilder();
            int n = Mathf.Min(Mathf.Min(_count, Order.Count), max);
            for (int i = 0; i < n; i++)
            {
                var l = Order[i];
                string nm = "?";
                try { nm = BlockTypes.GetBlockType(l.id).name; } catch { }
                sb.Append(i > 0 ? ", " : "").Append(nm).Append(' ').Append((l.pos - cp).magnitude.ToString("0.0")).Append(" m");
                if (l.sw > 0.5f) sb.Append(" (shadows)");
            }
            return sb.ToString();
        }

        internal static void Update(Camera cam)
        {
            bool on = Gfx.Advanced && cam != null;
            float strength = on && Enabled && AutoQuality.Level < 4 ? 1f : 0f;
            Shader.SetGlobalVector("_BS_Light", new Vector4(strength, (ColorPct - 100) / 100f * 0.8f, on ? GlowPct / 100f : 0f, FalloffPct / 100f));
            PlayerTorch();
            if (!on || (!Enabled && GlowPct <= 0)) { Lights.Clear(); _count = 0; Publish(); return; }

            Vector3 cp = cam.transform.position;
            if (Time.unscaledTime > _nextPick)
            {
                _nextPick = Time.unscaledTime + 0.2f;
                Pick(cp);
            }
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            bool test = Time.unscaledTime > _nextVis;
            if (test) _nextVis = Time.unscaledTime + 0.1f;

            Order.Clear();
            Dead.Clear();
            foreach (var kv in Lights)
            {
                var l = kv.Value;
                l.w = Mathf.MoveTowards(l.w, l.want ? 1f : 0f, dt / (l.want ? FadeIn : FadeOut));
                if (l.w <= 0f && !l.want) Dead.Add(kv.Key); else Order.Add(l);
            }
            foreach (var k in Dead) Lights.Remove(k);
            Order.Sort((x, y) => x.want != y.want ? (x.want ? -1 : 1) : y.score.CompareTo(x.score));
            _count = Mathf.Min(Order.Count, Max);
            Shown = _count;
            // Block shadows for the strongest few. They used to go to whichever lights were first in the list, and a
            // light that dropped out lost its shadows at once - the light jumped while walking. Now a light keeps
            // them unless another one is clearly stronger (x1.5), and they fade in / out (a new light starts with them).
            ShadowPick.Clear();
            for (int i = 0; i < Order.Count; i++)
            {
                var l = Order[i];
                if (i >= _count) { l.swWant = false; continue; }
                l.sk = l.score * l.w * (l.swWant ? 1.5f : 1f);
                ShadowPick.Add(l);
            }
            ShadowPick.Sort((x, y) => y.sk.CompareTo(x.sk));
            for (int i = 0; i < ShadowPick.Count; i++)
            {
                var l = ShadowPick[i];
                l.swWant = i < Shadowed;
                if (l.swWant && l.w < 0.2f) l.sw = 1f;
                l.sw = Mathf.MoveTowards(l.sw, l.swWant ? 1f : 0f, dt / ShadowFade);
            }
            ShadowedNow = 0;
            for (int i = 0; i < _count; i++) if (Order[i].sw > 0.5f) ShadowedNow++;
            for (int i = 0; i < _count; i++)
            {
                var l = Order[i];
                if (test) l.visNow = world == null || Visible(world, cp, l.pos);
                l.vis = Mathf.MoveTowards(l.vis, l.visNow ? 1f : 0f, dt * 6f);
                Pos[i] = new Vector4(l.pos.x, l.pos.y, l.pos.z, l.cube ? -l.radius : l.radius);    // < 0: a glowing cube
                Sh[i] = new Vector4(l.sw, 0f, 0f, 0f);
                float k = l.w;
                if (l.lava && Liquids.On) k *= 0.86f + 0.14f * Mathf.Sin(Time.time * 1.3f + l.pos.x * 0.37f + l.pos.z * 0.61f);   // lava breathes
                Col[i] = new Vector4(l.col.r * k, l.col.g * k, l.col.b * k, l.halo * l.vis * k);
            }
            Publish();
        }

        private static bool Enclosed(IWorld world, Vector3 pos)
        {
            int x = Mathf.FloorToInt(pos.x), y = Mathf.FloorToInt(pos.y), z = Mathf.FloorToInt(pos.z);
            return VoxelVolume.Classify(world[new Vector3i(x + 1, y, z)].id) >= 255 && VoxelVolume.Classify(world[new Vector3i(x - 1, y, z)].id) >= 255
                && VoxelVolume.Classify(world[new Vector3i(x, y + 1, z)].id) >= 255 && VoxelVolume.Classify(world[new Vector3i(x, y - 1, z)].id) >= 255
                && VoxelVolume.Classify(world[new Vector3i(x, y, z + 1)].id) >= 255 && VoxelVolume.Classify(world[new Vector3i(x, y, z - 1)].id) >= 255;
        }

        private static void Pick(Vector3 cp)
        {
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            Cand.Clear();
            PerType.Clear();
            var list = VoxelVolume.Emitters;
            float max2 = 48f * 48f;
            foreach (var e in list)
            {
                float d2 = (e.pos - cp).sqrMagnitude;
                if (d2 > max2) continue;
                var info = VoxelVolume.EmitOf(e.id);
                if (!info.on) continue;
                float score = info.intensity * info.radius / (d2 + 4f);
                if (Lights.TryGetValue(e.pos, out var cur) && cur.want) score *= 1.35f;
                Cand.Add((score, e, info));
            }
            Cand.Sort((a, b) => b.score.CompareTo(a.score));
            foreach (var l in Lights.Values) l.want = false;
            int n = 0;
            foreach (var c in Cand)
            {
                if (n >= Max) break;
                PerType.TryGetValue(c.e.id, out int nType);
                if (nType >= 6) continue;                       // a lava lake must not take every slot
                if (world != null && Enclosed(world, c.e.pos)) continue;   // walled in on all sides: its light goes nowhere
                PerType[c.e.id] = nType + 1;
                if (!Lights.TryGetValue(c.e.pos, out var l)) { l = new Lit { pos = c.e.pos }; Lights[c.e.pos] = l; }
                l.want = true;
                l.score = c.score;
                l.radius = c.info.radius;
                l.col = c.info.color * c.info.intensity;
                l.halo = c.info.halo * c.info.intensity;
                l.lava = c.info.lava;
                l.cube = c.info.cube;
                l.id = c.e.id;
                n++;
            }
        }

        private static void Publish()
        {
            for (int i = _count; i < Max; i++) { Pos[i] = Vector4.zero; Col[i] = Vector4.zero; Sh[i] = Vector4.zero; }
            Shader.SetGlobalVectorArray("_BS_PLS", Sh);
            Shader.SetGlobalVectorArray("_BS_PL", Pos);
            Shader.SetGlobalVectorArray("_BS_PLC", Col);
            Shader.SetGlobalFloat("_BS_PLCount", _count);
        }

        // camera -> light through the blocks (the light's own block and the camera's do not count)
        private static bool Visible(IWorld world, Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float len = d.magnitude;
            if (len < 1.5f) return true;
            d /= len;
            int x = Mathf.FloorToInt(from.x), y = Mathf.FloorToInt(from.y), z = Mathf.FloorToInt(from.z);
            int tx = Mathf.FloorToInt(to.x), ty = Mathf.FloorToInt(to.y), tz = Mathf.FloorToInt(to.z);
            int sx = d.x >= 0 ? 1 : -1, sy = d.y >= 0 ? 1 : -1, sz = d.z >= 0 ? 1 : -1;
            float dx = Mathf.Abs(1f / (Mathf.Abs(d.x) < 1e-5f ? 1e-5f : d.x)), dy = Mathf.Abs(1f / (Mathf.Abs(d.y) < 1e-5f ? 1e-5f : d.y)), dz = Mathf.Abs(1f / (Mathf.Abs(d.z) < 1e-5f ? 1e-5f : d.z));
            float mx = (sx > 0 ? x + 1 - from.x : from.x - x) * dx, my = (sy > 0 ? y + 1 - from.y : from.y - y) * dy, mz = (sz > 0 ? z + 1 - from.z : from.z - z) * dz;
            for (int i = 0; i < 64; i++)
            {
                if (mx < my && mx < mz) { x += sx; mx += dx; } else if (my < mz) { y += sy; my += dy; } else { z += sz; mz += dz; }
                if (x == tx && y == ty && z == tz) return true;
                if (VoxelVolume.Classify(world[new Vector3i(x, y, z)].id) >= 255) return false;
                if (Mathf.Min(mx, Mathf.Min(my, mz)) > len) return true;
            }
            return true;
        }

        // the game's held light (torch in hand): _TorchColor x _TorchIntensity / (distance^2 + _TorchExtraDistance)
        private static void PlayerTorch()
        {
            var mats = DayTimeManager.instance != null ? DayTimeManager.instance.groundMaterials : null;
            Vector4 v = Vector4.zero;
            if (mats != null && mats.Length > 0 && mats[0] != null && mats[0].HasProperty("_TorchIntensity"))
            {
                var m = mats[0];
                Color c = m.GetColor("_TorchColor") * m.GetFloat("_TorchIntensity");
                v = new Vector4(c.r, c.g, c.b, m.GetFloat("_TorchExtraDistance"));
            }
            Shader.SetGlobalVector("_BS_PlayerTorch", v);
        }
    }
}
