using System;
using System.Threading;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Sun shadows beyond the voxel volume (it covers ~110 blocks): a height map of the land around the camera
    // (256 x 256 texels, 2 blocks each = 512 blocks across: the highest solid or leaf block of each column), built on a
    // background thread. The lighting shader marches it towards the sun for pixels the voxels do not reach (hills,
    // cliffs, big trees and buildings shade the land far away), up to "Block Shadow Distance".
    internal static class FarShadows
    {
        internal const int Size = 256, Cell = 2;
        private static Texture2D _tex;
        private static float[] _buf, _ready;
        private static volatile bool _building, _hasNew;
        private static Vector2Int _origin, _builtOrigin;
        private static float _builtTop, _top;
        private static Vector3 _builtAt = new Vector3(1e9f, 0, 0);
        private static float _next;
        private static bool _logged;

        internal static void Update(Camera cam)
        {
            float dist = VoxelVolume.ShadowDistance;
            float voxelReach = VoxelVolume.N * 0.5f - 17f;
            bool on = Gfx.Advanced && VoxelVolume.Enabled && cam != null && dist > voxelReach + 4f && AutoQuality.Level < 3;
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            if (!on || world == null) { Shader.SetGlobalFloat("_BS_FarOn", 0f); return; }

            if (_hasNew)
            {
                _hasNew = false;
                if (_tex == null)
                    _tex = new Texture2D(Size, Size, GraphicsFormat.R32_SFloat, TextureCreationFlags.None)
                    { name = "BlockStory FarHeight", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                _tex.SetPixelData(_ready, 0);
                _tex.Apply(false, false);
                _origin = _builtOrigin;
                _top = _builtTop;
                Shader.SetGlobalTexture("_BS_FarH", _tex);
                if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Far shadows: height map {Size * Cell} blocks across"); }
            }
            Vector3 p = cam.transform.position;
            if (!_building && (Time.unscaledTime > _next || (new Vector2(p.x - _builtAt.x, p.z - _builtAt.z)).sqrMagnitude > 24f * 24f || Mathf.Abs(p.y - _builtAt.y) > 24f))
            {
                _building = true;
                _next = Time.unscaledTime + 12f;
                _builtAt = p;
                var o = new Vector2Int(Mathf.FloorToInt(p.x / Cell) * Cell - Size * Cell / 2, Mathf.FloorToInt(p.z / Cell) * Cell - Size * Cell / 2);
                int y0 = Mathf.FloorToInt(p.y) + 96, y1 = Mathf.FloorToInt(p.y) - 96;
                ThreadPool.QueueUserWorkItem(_ => Build(world, o, y0, y1));
            }
            if (_tex == null) { Shader.SetGlobalFloat("_BS_FarOn", 0f); return; }
            Shader.SetGlobalFloat("_BS_FarOn", 1f);
            Shader.SetGlobalVector("_BS_FarParams", new Vector4(_origin.x, _origin.y, 1f / (Size * Cell), dist));
            Shader.SetGlobalFloat("_BS_FarTop", _top);
        }

        private static void Build(IWorld world, Vector2Int o, int yTop, int yBottom)
        {
            try
            {
                var buf = _buf != null && _buf.Length == Size * Size ? _buf : (_buf = new float[Size * Size]);
                for (int j = 0; j < Size; j++)
                    for (int i = 0; i < Size; i++)
                    {
                        int x = o.x + i * Cell + Cell / 2, z = o.y + j * Cell + Cell / 2;
                        float h = yBottom;
                        for (int y = yTop; y > yBottom; y--)
                            if (VoxelVolume.Classify(world[new Vector3i(x, y, z)].id) >= 128) { h = y + 1; break; }
                        buf[j * Size + i] = h;
                    }
                var copy = _ready != null && _ready.Length == buf.Length ? _ready : new float[buf.Length];
                Array.Copy(buf, copy, buf.Length);
                _ready = copy;
                _builtOrigin = o;
                _builtTop = yTop;
                _hasNew = true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Far shadows: " + e.Message); }
            finally { _building = false; }
        }
    }
}
