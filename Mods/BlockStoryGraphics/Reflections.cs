using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Data for the reflection pass (VoxelLighting.shader, FragReflect):
    //  * average colour of every block texture tile (for blocks hit by voxel rays: off-screen shores, trees, houses)
    //  * a cubemap of the game's own sky and clouds, re-captured every second
    //  * how wet the world is (builds up while it rains, dries slowly afterwards)
    internal static class Reflections
    {
        internal static bool Enabled = true, WetOn = true;
        internal static int StrengthPct = 100;
        internal static float Wetness { get; private set; }

        // tile colours of the block atlas, row-major from the bottom (game: tile = texture & 7, row = texture >> 3)
        internal static volatile Color32[] Tiles;
        internal static volatile int TileVersion;
        private static int _cols = 8, _rows = 20;
        private static Texture _atlas;
        private static float _nextAtlas, _nextSky;

        private static Camera _skyCam;
        private static RenderTexture _cube;
        private static int _skyLayer = -2;
        private static bool _skyLogged, _skyFailed;
        private static readonly List<GameObject> SwapObjs = new List<GameObject>();
        private static readonly List<int> SwapLayers = new List<int>();

        internal static Color32 TileColor(int tex)
        {
            var t = Tiles;
            if (t == null || tex < 0) return new Color32(128, 128, 128, 255);
            int col = tex & 7, row = tex >> 3;
            if (col >= _cols || row >= _rows) return new Color32(128, 128, 128, 255);
            return t[row * _cols + col];
        }

        internal static void Update(Camera main)
        {
            if (main == null) return;
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            float target = WetOn && Gfx.Advanced ? Mathf.Clamp01(Weather.WetRain * 1.5f) : 0f;
            Wetness = Mathf.MoveTowards(Wetness, target, dt * (target > Wetness ? 1f / 25f : 1f / 120f));

            var day = DayTimeManager.instance;
            if (day != null)
            {
                Shader.SetGlobalColor("_BS_SunColor", day.realSun);
                var fc = RenderSettings.fogColor;
                fc.a = RenderSettings.fog ? RenderSettings.fogDensity : 0f;
                Shader.SetGlobalColor("_BS_FogColor", fc);
            }
            if (!Enabled || !Gfx.Advanced) return;
            if (Time.unscaledTime > _nextAtlas) { _nextAtlas = Time.unscaledTime + 10f; UpdateAtlas(); }
            bool need = (Enabled && (VoxelVolume.HasWater || Atmos.Current.underwater)) || (WetOn && Wetness > 0.01f);
            if (need && !_skyFailed)
            {
                if (_face < 6) { CaptureSky(main, 1 << _face); _face++; }
                else if (Time.unscaledTime > _nextSky) { _nextSky = Time.unscaledTime + 2f; _face = 0; }
            }
        }

        // ---------------------------------------------------------------- average colour per atlas tile
        private static void UpdateAtlas()
        {
            try
            {
                var mats = DayTimeManager.instance != null ? DayTimeManager.instance.groundMaterials : null;
                if (mats == null) return;
                Material terrain = null;
                foreach (var m in mats)
                    if (m != null && m.shader != null && m.shader.name == "UBuild/Earth" && m.mainTexture != null) { terrain = m; break; }
                if (terrain == null) return;
                var atlas = terrain.mainTexture;
                if (atlas == _atlas && Tiles != null) return;
                Vector2 sc = terrain.GetTextureScale("_MainTex");
                int cols = Mathf.Clamp(Mathf.RoundToInt(1f / Mathf.Max(0.01f, sc.x)), 1, 64);
                int rows = Mathf.Clamp(Mathf.RoundToInt(1f / Mathf.Max(0.01f, Mathf.Abs(sc.y))), 1, 128);

                // a blit to a tiny target samples the atlas at the mip level where one texel is one whole tile
                var rt = RenderTexture.GetTemporary(cols, rows, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                rt.filterMode = FilterMode.Point;
                Graphics.Blit(atlas, rt);
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(cols, rows, TextureFormat.RGBA32, false, true);
                tex.ReadPixels(new Rect(0, 0, cols, rows), 0, 0);
                tex.Apply(false);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                var px = tex.GetPixels32();
                Object.Destroy(tex);

                _cols = cols; _rows = rows;
                Tiles = px;
                TileVersion++;
                _atlas = atlas;
                Plugin.Log.LogInfo($"Block colours for reflections: {cols}x{rows} tiles from '{atlas.name}' ({atlas.width}x{atlas.height}, mips {(atlas is Texture2D t2 ? t2.mipmapCount : 0)}), color space {QualitySettings.activeColorSpace}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Reflection block colours: " + e.Message); }
        }

        // ---------------------------------------------------------------- sky cubemap
        private static int _face = 0;
        private static void CaptureSky(Camera main, int faceMask)
        {
            var day = DayTimeManager.instance;
            if (day == null || day.sphereSky == null) return;
            try
            {
                if (_skyLayer == -2) _skyLayer = FreeLayer();
                if (_skyLayer < 0) { _skyFailed = true; Plugin.Log.LogWarning("Sky reflections: no free layer"); return; }
                if (_cube == null)
                {
                    _cube = new RenderTexture(128, 128, 16, RenderTextureFormat.ARGBHalf)
                    {
                        name = "BlockStory SkyCube", dimension = TextureDimension.Cube, useMipMap = true, autoGenerateMips = true,
                    };
                    _cube.Create();
                }
                if (_skyCam == null)
                {
                    var go = new GameObject("BlockStory SkyCamera") { hideFlags = HideFlags.HideAndDontSave };
                    Object.DontDestroyOnLoad(go);
                    _skyCam = go.AddComponent<Camera>();
                    _skyCam.enabled = false;
                }
                _skyCam.transform.SetPositionAndRotation(main.transform.position, Quaternion.identity);
                _skyCam.nearClipPlane = main.nearClipPlane;
                _skyCam.farClipPlane = main.farClipPlane;
                _skyCam.clearFlags = CameraClearFlags.SolidColor;
                _skyCam.backgroundColor = RenderSettings.fogColor;
                _skyCam.cullingMask = 1 << _skyLayer;
                _skyCam.allowHDR = true;
                _skyCam.allowMSAA = false;
                _skyCam.useOcclusionCulling = false;

                // only the sky sphere and the clouds go into the cubemap: move them to a private layer for the capture
                SwapObjs.Clear(); SwapLayers.Clear();
                void Take(GameObject root)
                {
                    if (root == null || !root.activeInHierarchy) return;
                    foreach (var r in root.GetComponentsInChildren<Renderer>(false))
                    {
                        if (!r.enabled) continue;
                        SwapObjs.Add(r.gameObject); SwapLayers.Add(r.gameObject.layer);
                        r.gameObject.layer = _skyLayer;
                    }
                }
                Take(day.sphereSky.gameObject);
                Take(day.clouds);
                if (SwapObjs.Count == 0) return;
                try { _skyCam.RenderToCubemap(_cube, faceMask); }
                finally { for (int i = 0; i < SwapObjs.Count; i++) if (SwapObjs[i] != null) SwapObjs[i].layer = SwapLayers[i]; }
                Shader.SetGlobalTexture("_BS_SkyCube", _cube);
                Shader.SetGlobalFloat("_BS_HasSky", 1f);
                if (!_skyLogged) { _skyLogged = true; Plugin.Log.LogInfo($"Sky reflections: cubemap from {SwapObjs.Count} sky renderers (layer {_skyLayer})"); }
            }
            catch (Exception e)
            {
                _skyFailed = true;
                Shader.SetGlobalFloat("_BS_HasSky", 0f);
                Plugin.Log.LogWarning("Sky reflections: " + e.Message + " - using the fog colour");
            }
        }

        // a layer no renderer uses (all of them may have names in this game)
        private static int FreeLayer()
        {
            var used = new bool[32];
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (r != null) used[r.gameObject.layer] = true;
            for (int i = 31; i >= 8; i--) if (!used[i] && string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
            for (int i = 31; i >= 8; i--) if (!used[i]) return i;
            return -1;
        }
    }
}
