using System;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using Blocksters.Terrain.renderer;
using HarmonyLib;
using UnityEngine;

namespace BlockStoryGraphics
{
    // Lower water surface (EXPERIMENTAL): like Minecraft, the top of water (and other liquids) sits a little below the
    // block top. The shore gets a small step down to the water, and the water's side walls meet the lowered surface.
    // The game builds a liquid face with MeshBuilder.AddFace (submesh LIQUIDMAT); right after it, the corners on the
    // top edge are moved down when the water there is open to the air. Faces can share corners with earlier faces of
    // the same plane: a corner is moved only once (it is compared with the block-top height first).
    // Water that stays at full height (under a block - a dock, a boat - or under more water) has no top face of its
    // own: where an open, lowered surface meets it, a thin water wall closes the gap (else the sky showed through).
    // Applies to chunks built after the switch (move away and back, or reload the world).
    [HarmonyPatch(typeof(MeshBuilder), nameof(MeshBuilder.AddFace))]
    internal static class LowWater
    {
        internal static bool Enabled;
        internal const float Drop = 0.125f;
        private const int VertexBudget = 60000;

        private static readonly AccessTools.FieldRef<MeshBuilder, Chunk> ChunkRef = AccessTools.FieldRefAccess<MeshBuilder, Chunk>("chunk");
        private static readonly AccessTools.FieldRef<MeshBuilder, Vector3[]> VertexRef = AccessTools.FieldRefAccess<MeshBuilder, Vector3[]>("vertexBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, Vector2[]> UvRef = AccessTools.FieldRefAccess<MeshBuilder, Vector2[]>("uvBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, Color32[]> ColorRef = AccessTools.FieldRefAccess<MeshBuilder, Color32[]>("colorBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, int[][]> TriRef = AccessTools.FieldRefAccess<MeshBuilder, int[][]>("trianglesBuffer");
        private static readonly AccessTools.FieldRef<MeshBuilder, int[]> TriCountRef = AccessTools.FieldRefAccess<MeshBuilder, int[]>("trianglesCount");
        private static readonly AccessTools.FieldRef<MeshBuilder, int> CountRef = AccessTools.FieldRefAccess<MeshBuilder, int>("vertexCount");
        private static bool _failed, _logged;

        private static void Postfix(MeshBuilder __instance, int bx, int by, int bz, Vector3i v0, Vector3i v1, Vector3i v2, Vector3i v3, Surface s, SurfaceLight light, int face)
        {
            if (!Enabled || _failed || s.Material != Surface.LIQUIDMAT || face == 1) return;
            try { Lower(__instance, bx, bz, v0, v1, v2, v3, s, light, face); }
            catch (Exception e) { _failed = true; Plugin.Log.LogWarning("Lower water: " + e.Message + " - turned off"); }
        }

        private static bool IsLiquid(Chunk chunk, int x, int y, int z)
        {
            var t = chunk[x, y, z].type;
            return t != null && (t.liquid || t.underwaterBlock);
        }

        // the liquid cell under (x, y, z) is open to the air there: the game gives it a top face (WaterBlock.GetSurface)
        private static bool OpenAbove(Chunk chunk, int x, int y, int z)
        {
            var t = chunk[x, y, z].type;
            return t == null || !(t.underwaterBlock || t.cullOthers || t.liquid || t.solid);
        }

        private static void Lower(MeshBuilder mb, int bx, int bz, Vector3i v0, Vector3i v1, Vector3i v2, Vector3i v3, Surface s, SurfaceLight light, int face)
        {
            var chunk = ChunkRef(mb);
            if (chunk == null) return;
            int[] tris = TriRef(mb)[Surface.LIQUIDMAT];
            int tc = TriCountRef(mb)[Surface.LIQUIDMAT];
            if (tc < 6) return;
            var verts = VertexRef(mb);
            int top = Mathf.Max(Mathf.Max(v0.Y, v1.Y), Mathf.Max(v2.Y, v3.Y));
            if (top < 1 || top > 32) return;
            // a side wall goes down only where its water has a (lowered) surface: not under a block, not under water
            if (face != 0 && !OpenAbove(chunk, bx, top, bz)) return;
            int i0 = tris[tc - 6];
            Drop1(verts, i0, v0.Y, top);
            Drop1(verts, tris[tc - 5], v1.Y, top);
            Drop1(verts, tris[tc - 4], v2.Y, top);
            Drop1(verts, tris[tc - 1], v3.Y, top);
            if (face == 0) CloseGaps(mb, chunk, v0, v1, v2, v3, s, light, top, i0);
            if (!_logged) { _logged = true; Plugin.Log.LogInfo("Lower water: liquid surfaces of new chunks sit " + Drop + " under the block top"); }
        }

        private static void Drop1(Vector3[] verts, int i, int y, int top)
        {
            if (y != top || i < 0 || i >= verts.Length) return;
            var p = verts[i];
            if (Mathf.Abs(p.y - top) > 0.001f) return;          // already moved (a shared corner)
            p.y = top - Drop;
            verts[i] = p;
        }

        // along the edges of a lowered top face: next to water that keeps its full height, a wall of water from the
        // lowered surface up to the block top, facing the open water
        private static void CloseGaps(MeshBuilder mb, Chunk chunk, Vector3i v0, Vector3i v1, Vector3i v2, Vector3i v3, Surface s, SurfaceLight light, int top, int i0)
        {
            int xa = Mathf.Min(Mathf.Min(v0.X, v1.X), Mathf.Min(v2.X, v3.X)), xb = Mathf.Max(Mathf.Max(v0.X, v1.X), Mathf.Max(v2.X, v3.X));
            int za = Mathf.Min(Mathf.Min(v0.Z, v1.Z), Mathf.Min(v2.Z, v3.Z)), zb = Mathf.Max(Mathf.Max(v0.Z, v1.Z), Mathf.Max(v2.Z, v3.Z));
            int y = top - 1;
            var uv = UvRef(mb)[i0];
            var uv3 = mb.uv3Buffer[i0];
            float lo = top - Drop;
            for (int z = za; z < zb; z++)
            {
                if (Covered(chunk, xa - 1, y, z)) Wall(mb, s, light, uv, uv3, 3, new Vector3(xa, lo, z), new Vector3(xa, top, z), new Vector3(xa, top, z + 1), new Vector3(xa, lo, z + 1));
                if (Covered(chunk, xb, y, z)) Wall(mb, s, light, uv, uv3, 2, new Vector3(xb, lo, z + 1), new Vector3(xb, top, z + 1), new Vector3(xb, top, z), new Vector3(xb, lo, z));
            }
            for (int x = xa; x < xb; x++)
            {
                if (Covered(chunk, x, y, za - 1)) Wall(mb, s, light, uv, uv3, 5, new Vector3(x + 1, lo, za), new Vector3(x + 1, top, za), new Vector3(x, top, za), new Vector3(x, lo, za));
                if (Covered(chunk, x, y, zb)) Wall(mb, s, light, uv, uv3, 4, new Vector3(x, lo, zb), new Vector3(x, top, zb), new Vector3(x + 1, top, zb), new Vector3(x + 1, lo, zb));
            }
        }

        // a liquid cell whose surface stays at full height
        private static bool Covered(Chunk chunk, int x, int y, int z) => IsLiquid(chunk, x, y, z) && !OpenAbove(chunk, x, y + 1, z);

        // a quad written straight into the builder (like the game's faces of that direction: v0 v1 v2, v0 v2 v3)
        private static void Wall(MeshBuilder mb, Surface s, SurfaceLight light, Vector2 uv, Vector2 uv3, int face, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int count = CountRef(mb);
            if (count + 4 > VertexBudget) return;
            var verts = VertexRef(mb);
            var uvs = UvRef(mb);
            var cols = ColorRef(mb);
            var n = BlockFace.normal[face];
            Color32 lo = RYBUtil.Pack(light.ll, n.X, n.Y, n.Z), hi = RYBUtil.Pack(light.ul, n.X, n.Y, n.Z);
            verts[count] = a; verts[count + 1] = b; verts[count + 2] = c; verts[count + 3] = d;
            cols[count] = lo; cols[count + 1] = hi; cols[count + 2] = hi; cols[count + 3] = lo;
            for (int k = 0; k < 4; k++) { uvs[count + k] = uv; mb.uv3Buffer[count + k] = uv3; mb.uv2Buffer[count + k] = Vector2.zero; }
            int[] tris = TriRef(mb)[Surface.LIQUIDMAT];
            int tc = TriCountRef(mb)[Surface.LIQUIDMAT];
            if (tc + 6 > tris.Length) return;
            tris[tc] = count; tris[tc + 1] = count + 1; tris[tc + 2] = count + 2;
            tris[tc + 3] = count; tris[tc + 4] = count + 2; tris[tc + 5] = count + 3;
            TriCountRef(mb)[Surface.LIQUIDMAT] = tc + 6;
            CountRef(mb) = count + 4;
        }
    }
}
