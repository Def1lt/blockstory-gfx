using System;
using System.Collections.Generic;
using System.IO;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using UnityEngine;

namespace BlockStoryGraphics
{
    // A fixed test scene for comparing versions (Debug: Effect Status on, Ctrl+F6). Only in a world made with the seed
    // "flat" (the game's ChunkGeneratorFlat), never in a real world. It is built from the player's position towards +X
    // and +Z (48 x 48 blocks) through IWorld.Modify - the game's own bulk edit, so light and meshes are done by the game
    // and the world saves it like any building. Built again, it first clears the space above the ground.
    // What is in it: a pool on sand (water, caustics, wet sand), patches of sand / dirt / gravel / snow (ground borders),
    // a tower with an arm (long sun shadows), a tree (leaves), a house of planks with glass and torches inside, a wall
    // of glowing ores, a closed dark cave with torches, lava and a glowing mushroom, a glass and ice wall, and gold
    // markers in the ground where to stand for F6 (A: the corner, B: by the pool, C: in the house, D: in the cave).
    internal static class TestArea
    {
        internal const int Size = 48, Height = 18;
        internal static string Last = "";
        internal static bool HasOrigin;
        internal static Vector3Int Origin;                 // corner of the area: x, ground level, z
        private static string FilePath => Path.Combine(BepInEx.Paths.BepInExRootPath, "MegaGfx_testarea.txt");

        // the last area built (this session, or the last line of the file)
        internal static bool FindOrigin()
        {
            if (HasOrigin) return true;
            try
            {
                if (!File.Exists(FilePath)) return false;
                var lines = File.ReadAllLines(FilePath);
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    int k = lines[i].IndexOf("origin ", StringComparison.Ordinal);
                    if (k < 0) continue;
                    var a = lines[i].Substring(k + 7).Split(' ');
                    if (a.Length >= 3 && int.TryParse(a[0], out int x) && int.TryParse(a[1], out int y) && int.TryParse(a[2], out int z))
                    { Origin = new Vector3Int(x, y, z); HasOrigin = true; return true; }
                }
            }
            catch { }
            return false;
        }

        internal static void Update()
        {
            if (!DebugLog.Status || BenchTour.ConsumedF6 || !Input.GetKeyDown(KeyCode.F6)) return;
            if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) return;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) || BenchTour.Running) return;   // Ctrl+Shift+F6: the tour
            Build();
        }

        private static void Say(string s) { Last = s; Plugin.Log.LogInfo(s); }

        private static void Build()
        {
            var tl = TerrainLoader.instance;
            var world = tl != null ? tl.world : null;
            var cam = Camera.main;
            if (tl == null || world == null || cam == null) { Say("Test area: no world"); return; }
            if (tl.Seed != "flat") { Say($"Test area: only in a world created with the seed 'flat' (this world: '{tl.Seed}')"); return; }
            if (GpuBench.Running) { Say("Test area: not while the cost test runs"); return; }
            var p = cam.transform.position;
            int ox = Mathf.FloorToInt(p.x), oz = Mathf.FloorToInt(p.z);
            // the ground: the first solid block below the player
            int gy = int.MinValue;
            for (int y = Mathf.FloorToInt(p.y) + 30; y > Mathf.FloorToInt(p.y) - 80; y--)
                if (VoxelVolume.Classify(world[new Vector3i(ox, y, oz)].id) >= 255) { gy = y + 1; break; }
            if (gy == int.MinValue) { Say("Test area: no ground found under the player"); return; }

            var d = new Dictionary<Vector3i, Block>();
            var air = new Block((ushort)0, (ushort)0);
            void Set(int x, int y, int z, BlockType t) => d[new Vector3i(ox + x, gy + y, oz + z)] = t != null ? new Block(t) : air;
            void Box(int x0, int y0, int z0, int x1, int y1, int z1, BlockType t)
            {
                for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++) Set(x, y, z, t);
            }
            void Shell(int x0, int y0, int z0, int x1, int y1, int z1, BlockType wall)
            {
                Box(x0, y0, z0, x1, y1, z1, wall);
                Box(x0 + 1, y0 + 1, z0 + 1, x1 - 1, y1 - 1, z1 - 1, null);
            }

            // clear the space above the ground (a second build starts from scratch)
            Box(0, 0, 0, Size - 1, Height, Size - 1, null);
            // ground patches for soft borders (the top layer of the ground)
            Box(18, -1, 14, 23, -1, 19, BlockTypes.Sand);
            Box(24, -1, 14, 29, -1, 19, BlockTypes.Dirt);
            Box(18, -1, 20, 23, -1, 25, BlockTypes.Gravel);
            Box(24, -1, 20, 29, -1, 25, BlockTypes.Snow);
            // pool: sand basin, water 4 deep, sea grass at the bottom
            Box(4, -6, 4, 15, -1, 15, BlockTypes.Sand);
            Box(6, -5, 6, 13, -1, 13, BlockTypes.Water);
            Set(8, -5, 8, BlockTypes.SeaGrass); Set(11, -5, 10, BlockTypes.SeaGrass);
            // tower with an arm: long shadows across the patches
            Box(20, 0, 6, 21, 14, 7, BlockTypes.Rock);
            Box(22, 14, 6, 30, 14, 7, BlockTypes.Rock);
            // tree
            Box(38, 0, 8, 38, 5, 8, BlockTypes.Bark);
            Box(35, 4, 5, 41, 7, 11, BlockTypes.OakLeaves);
            Box(38, 4, 8, 38, 5, 8, BlockTypes.Bark);
            // house of planks: glass windows, a door, torches and a candle inside, a brick roof
            Shell(30, -1, 24, 40, 5, 32, BlockTypes.Plank);
            Box(30, 5, 24, 40, 5, 32, BlockTypes.Bricks);
            Box(35, 0, 24, 35, 1, 24, null);                                  // door
            Box(32, 2, 32, 33, 3, 32, BlockTypes.Glass);                      // windows
            Box(37, 2, 32, 38, 3, 32, BlockTypes.Glass);
            Box(40, 2, 27, 40, 3, 29, BlockTypes.Glass);
            Set(32, 0, 26, BlockTypes.Torch); Set(38, 0, 30, BlockTypes.Torch);
            Set(36, 0, 29, BlockTypes.Plank); Set(36, 1, 29, BlockTypes.Candle);
            // wall of glowing ores
            var ores = new[] { BlockTypes.CoalOre, BlockTypes.PyriteOre, BlockTypes.CobaltOre, BlockTypes.AmberBricks,
                               BlockTypes.SulphureOre, BlockTypes.GreenFluorite, BlockTypes.CrystalBlockBlue, BlockTypes.Amethyst };
            for (int x = 4; x <= 19; x++) for (int y = 0; y <= 3; y++) Set(x, y, 30, ores[((x - 4) / 2 + y) % ores.Length]);
            // closed dark cave: rock shell, entrance, torches, a lava pool, a glowing mushroom, ores in the walls
            Shell(4, -1, 35, 20, 6, 46, BlockTypes.Rock);
            Box(12, 0, 35, 12, 1, 35, null);                                  // entrance
            Set(6, 0, 38, BlockTypes.Torch); Set(18, 0, 44, BlockTypes.Torch);
            Box(14, -1, 41, 15, -1, 42, BlockTypes.Lava);
            Set(8, 0, 43, BlockTypes.GlowingMushroom);
            Set(4, 2, 40, BlockTypes.PyriteOre); Set(20, 2, 39, BlockTypes.CobaltOre); Set(10, 5, 46, BlockTypes.CoalOre);
            // glass and ice wall
            Box(24, 0, 40, 27, 3, 40, BlockTypes.Glass);
            Box(28, 0, 40, 31, 3, 40, BlockTypes.Ice);
            // where to stand for F6
            Set(1, -1, 1, BlockTypes.GoldBlock);        // A: the corner, looking over everything
            Set(10, -1, 17, BlockTypes.GoldBlock);      // B: by the pool
            Set(34, -1, 28, BlockTypes.GoldBlock);      // C: in the house
            Set(12, -1, 39, BlockTypes.GoldBlock);      // D: in the cave

            try
            {
                int n = d.Count;
                world.Modify(d, () => Plugin.Log.LogInfo($"Test area: the game has placed the {n} blocks"));
                Origin = new Vector3Int(ox, gy, oz); HasOrigin = true;
                Say($"Test area: {n} blocks from {ox} {gy} {oz} towards +X +Z (48 x 48); stand on the gold blocks for F6");
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} test area origin {ox} {gy} {oz} (seed flat), markers A +1+1, B +10+17, C +34+28, D +12+39\n");
            }
            catch (Exception e) { Say("Test area: " + e.Message); }
        }
    }
}
