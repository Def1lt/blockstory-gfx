using System;
using System.Reflection;
using System.Threading;
using Blocksters.Terrain.chunk;
using Blocksters.Terrain.renderer;
using HarmonyLib;

namespace BlockStoryGraphics
{
    // Leaves (and other transparent blocks: cactus, ice, glass) are merged by the game into large rectangles. Wind
    // sways every vertex on its own, so where a corner of one rectangle sits in the middle of another one's edge
    // (a T-junction) the leaves open hairline cracks that flicker against the sky. Giving each transparent face its
    // own surface id stops the merging: every face becomes a block-sized quad and shares its corners with its
    // neighbours. Only Hue bits 6+ are used for that - the game reads Hue & 0x3F for the colour.
    [HarmonyPatch]
    internal static class NoLeafMergePatch
    {
        internal static bool Enabled = true;
        private static int _n;

        private static MethodBase TargetMethod() =>
            AccessTools.Method(AccessTools.TypeByName("Blocksters.Terrain.renderer.SurfaceRun"), "Add");

        private static void Prefix(ref Surface s)
        {
            if (!Enabled || s.Material != Surface.TRANSPARENTMAT || !s.Visible) return;
            int n = Interlocked.Increment(ref _n) & 0x3FF;
            s.Hue = (ushort)((s.Hue & 0x3F) | (n << 6));
        }
    }

    // Safety net for the extra quads: the game's AddFace does not check the vertex buffer (131072 vertices,
    // 262144 indices per material); a face that would not fit is skipped instead of breaking the whole chunk.
    [HarmonyPatch(typeof(MeshBuilder), nameof(MeshBuilder.AddFace))]
    internal static class MeshCapacityPatch
    {
        private static readonly AccessTools.FieldRef<MeshBuilder, int> VertexCount = AccessTools.FieldRefAccess<MeshBuilder, int>("vertexCount");
        private static readonly AccessTools.FieldRef<MeshBuilder, int[]> TriCount = AccessTools.FieldRefAccess<MeshBuilder, int[]>("trianglesCount");
        private static bool _logged;

        private static bool Prefix(MeshBuilder __instance)
        {
            try
            {
                if (VertexCount(__instance) + 4 > MeshBuilder.VertexCapacity - 16) return Skip();
                foreach (var c in TriCount(__instance)) if (c + 6 > 262144 - 32) return Skip();
            }
            catch { }
            return true;
        }

        private static bool Skip()
        {
            if (!_logged) { _logged = true; Plugin.Log.LogWarning("A chunk mesh is full - extra faces skipped"); }
            return false;
        }
    }
}
