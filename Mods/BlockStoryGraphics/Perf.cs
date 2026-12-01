using System;
using System.Reflection;
using System.Threading.Tasks;
using Blocksters.Terrain.chunk;
using Blocksters.Terrain.renderer;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // "Sodium-style" performance options. Nothing here changes game files; every option can be turned back.
    internal static class Perf
    {
        internal static int DefaultThreads => Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1));   // the game's own choice
        internal static int MaxThreads => Math.Max(1, Environment.ProcessorCount - 1);

        internal static int Threads = DefaultThreads;
        internal static int UploadMs = 4;         // game default: 8 ms of chunk uploads per frame
        internal static int ShadowDistance = 40;  // 0 = no mob shadows
        internal static bool FreeMeshMemory = true;

        private static readonly FieldInfo ParallelLimitField = AccessTools.Field(typeof(PriorityWorld), "ParallelLimit");
        private static readonly AccessTools.FieldRef<FGWorker, float> UploadBudget = AccessTools.FieldRefAccess<FGWorker, float>("uploadBudgetSeconds");
        private static readonly AccessTools.FieldRef<Shadow, Projector> ShadowProjector = AccessTools.FieldRefAccess<Shadow, Projector>("shadowProjector");
        private static readonly AccessTools.FieldRef<Shadow, bool> ShadowIsVehicle = AccessTools.FieldRefAccess<Shadow, bool>("isVehicle");

        private static string _last;

        // Concurrency used by world generation and chunk meshing (one shared ParallelOptions in PriorityWorld).
        internal static void ApplyThreads()
        {
            try
            {
                if (ParallelLimitField?.GetValue(null) is ParallelOptions po)
                {
                    int n = Mathf.Clamp(Threads, 1, MaxThreads);
                    if (po.MaxDegreeOfParallelism != n) po.MaxDegreeOfParallelism = n;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Threads: " + e.Message); }
        }

        // Main-thread time per frame spent uploading finished chunk meshes.
        // The game hard-codes 8 ms, longer than a whole frame at 144 FPS -> stutter while moving.
        internal static void ApplyUploadBudget()
        {
            try
            {
                foreach (var w in Object.FindObjectsByType<FGWorker>(FindObjectsSortMode.None))
                    UploadBudget(w) = Mathf.Clamp(UploadMs, 1, 16) / 1000f;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Upload budget: " + e.Message); }
        }

        // Mob blob shadows are Projectors, which redraw whole chunk meshes under every mob.
        // Keep them only near the camera, where you can actually see them.
        internal static void UpdateShadows()
        {
            try
            {
                var cam = Camera.main;
                if (cam == null) return;
                Vector3 cp = cam.transform.position;
                float max = ShadowDistance * (float)ShadowDistance;
                int on = 0, off = 0;
                var all = Object.FindObjectsByType<Shadow>(FindObjectsSortMode.None);
                CharShadows.SetShadows(all);
                bool capsules = CharShadows.Active;                       // soft character shadows replace the round blobs
                foreach (var s in all)
                {
                    var pr = ShadowProjector(s);
                    if (pr == null || ShadowIsVehicle(s)) continue;      // vehicles manage their own shadow
                    bool want = !capsules && ShadowDistance > 0 && (s.transform.position - cp).sqrMagnitude <= max;
                    if (pr.enabled != want) pr.enabled = want;
                    if (want) on++; else off++;
                }
                string state = capsules ? $"character shadows: soft capsules ({all.Length} characters), round blobs off"
                                        : $"mob shadows: {on} drawn, {off} culled (distance {ShadowDistance})";
                if (state != _last && (on + off) > 0 && Time.frameCount % 600 < 30) { _last = state; Plugin.Log.LogInfo(state); }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Shadows: " + e.Message); }
        }

        internal static void Report()
        {
            Plugin.Log.LogInfo($"Performance: threads={Mathf.Clamp(Threads, 1, MaxThreads)}/{MaxThreads} uploadBudget={UploadMs}ms mobShadowDistance={ShadowDistance} freeMeshMemory={FreeMeshMemory}");
        }
    }

    // After a chunk mesh is handed to the GPU, drop its CPU-side copy: the game never reads chunk meshes back
    // (collisions use separate box colliders), so this only frees RAM.
    [HarmonyPatch(typeof(ChunkLoader), "Load", new[] { typeof(int), typeof(int), typeof(int), typeof(Chunk), typeof(MeshParams) })]
    internal static class FreeChunkMeshPatch
    {
        private static readonly AccessTools.FieldRef<ChunkLoader, MeshFilter> Filter = AccessTools.FieldRefAccess<ChunkLoader, MeshFilter>("filter");
        private static readonly AccessTools.FieldRef<ChunkLoader, MeshFilter> FireFilter = AccessTools.FieldRefAccess<ChunkLoader, MeshFilter>("fireMeshFilter");

        private static void Postfix(ChunkLoader __instance)
        {
            if (!Perf.FreeMeshMemory) return;
            try
            {
                var m = Filter(__instance)?.sharedMesh;
                if (m != null && m.isReadable) m.UploadMeshData(true);
                var f = FireFilter(__instance)?.sharedMesh;
                if (f != null && f.isReadable) f.UploadMeshData(true);
            }
            catch (Exception e) { Plugin.Log.LogDebug("Free mesh: " + e.Message); }
        }
    }
}
