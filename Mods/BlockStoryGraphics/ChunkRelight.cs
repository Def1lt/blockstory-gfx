using System;
using System.Collections.Generic;
using System.Reflection;
using Blocksters.MathLib;
using Blocksters.terrain.util;
using Blocksters.Terrain.chunk;
using Blocksters.Terrain.generator;
using HarmonyLib;
using UnityEngine;

namespace BlockStoryGraphics
{
    // A light block placed or broken: the game spreads its light into the neighbouring chunks, but it re-meshes only
    // the edited chunk (and its neighbours only when the block sits right on the chunk's edge) - the light then
    // stopped in a straight line at the chunk border until those chunks were rebuilt for another reason. Here the
    // edited chunk and its 26 neighbours get their light spread across all their sides again (the game's own
    // LightModel3.Spread) and are marked for re-meshing, on the world's worker thread, right after the game's edit.
    internal static class ChunkRelight
    {
        internal static bool Enabled = true;
        private static readonly AccessTools.FieldRef<PriorityWorld, Chunk[,,]> ChunksRef = AccessTools.FieldRefAccess<PriorityWorld, Chunk[,,]>("chunks");
        private static readonly AccessTools.FieldRef<PriorityWorld, int> C0x = AccessTools.FieldRefAccess<PriorityWorld, int>("c0x");
        private static readonly AccessTools.FieldRef<PriorityWorld, int> C0y = AccessTools.FieldRefAccess<PriorityWorld, int>("c0y");
        private static readonly AccessTools.FieldRef<PriorityWorld, int> C0z = AccessTools.FieldRefAccess<PriorityWorld, int>("c0z");
        private static readonly AccessTools.FieldRef<PriorityWorld, BGWorker> WorkerRef = AccessTools.FieldRefAccess<PriorityWorld, BGWorker>("worker");
        private static readonly AccessTools.FieldRef<PriorityWorld, ILightModel> LightRef = AccessTools.FieldRefAccess<PriorityWorld, ILightModel>("lightModel");
        private static readonly MethodInfo Follow = AccessTools.Method(typeof(PriorityWorld), "QueueFollowPlayer");
        private static bool _failed, _logged;
        internal static int Count;                  // for the status readout

        internal static void Queue(IWorld world, Vector3i p)
        {
            if (!Enabled || _failed || !(world is PriorityWorld pw)) return;
            try
            {
                var worker = WorkerRef(pw);
                if (worker == null) return;
                worker.submit(() => Job(pw, p));
            }
            catch (Exception e) { _failed = true; Plugin.Log.LogWarning("Light block relight: " + e.Message + " - turned off"); }
        }

        private static void Job(PriorityWorld pw, Vector3i p)
        {
            try
            {
                var chunks = ChunksRef(pw);
                var lm = LightRef(pw);
                if (chunks == null || lm == null) return;
                int cx = (p.X >> 5) - C0x(pw), cy = (p.Y >> 5) - C0y(pw), cz = (p.Z >> 5) - C0z(pw);
                const ChunkSide all = ChunkSide.East | ChunkSide.West | ChunkSide.North | ChunkSide.South | ChunkSide.Up | ChunkSide.Down;
                int n = 0;
                // the edited chunk first (its light goes out), then the ring around it
                for (int pass = 0; pass < 2; pass++)
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dz = -1; dz <= 1; dz++)
                            {
                                bool centre = dx == 0 && dy == 0 && dz == 0;
                                if (centre != (pass == 0)) continue;
                                int x = cx + dx, y = cy + dy, z = cz + dz;
                                if (x < 0 || y < 0 || z < 0 || x >= chunks.GetLength(0) || y >= chunks.GetLength(1) || z >= chunks.GetLength(2)) continue;
                                var c = chunks[x, y, z];
                                if (c == null) continue;
                                c.dirtyNeighbor = all;
                                lm.Spread(c);
                                c.dirtyNeighbor = ChunkSide.None;
                                c.dirty = true;
                                n++;
                            }
                Follow?.Invoke(pw, null);
                Count++;
                if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Light block edit: light spread again over {n} chunks around it and re-meshed"); }
            }
            catch (Exception e) { _failed = true; Plugin.Log.LogWarning("Light block relight: " + e.Message + " - turned off"); }
        }
    }
}
