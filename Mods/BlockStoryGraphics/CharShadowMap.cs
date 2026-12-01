using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Real-shape sun shadows of mobs, NPCs and the player: a hidden orthographic camera looks along the sun and
    // renders only the character layers (depth only, Hidden/BlockStory/SceneDepth for everything) around the player.
    // In first person the game switches the player's body model off; it is switched on again on a layer the main
    // camera does not draw, so it only shows up in this map (the shadow then has arms, legs and the held item).
    internal static class CharShadowMap
    {
        internal const int Res = 2048;
        internal static bool Enabled = true;            // follows "Character Shadows (soft)"
        internal static float SunK;                     // set by PostFx: 0 = no sun shadows now
        internal static bool Ready { get; private set; }
        internal static RenderTexture Tex { get; private set; }
        internal static Matrix4x4 Matrix { get; private set; }
        internal static float HalfSize = 24f;
        internal static float Bias => 0.05f / Far;      // 5 cm in device depth units (orthographic: linear)

        private const float Far = 140f, Back = 70f;
        private static Camera _cam;
        private static bool _hooked, _logged;
        private static int _charMask, _terrainMask, _hiddenLayer = -2;
        private static CameraToggle _toggle;
        private static float _nextFind;
        private static GameObject _forcedModel;
        private static bool _modelLogged, _bodyActive;
        private static readonly List<Collider> OffColliders = new List<Collider>();
        private static Renderer[] _viewModel;
        private static float _nextViewModel;
        private static readonly List<Renderer> HiddenNow = new List<Renderer>();
        private static Renderer[] _modelRenderers;
        private static float _nextRenderers;
        private static readonly Dictionary<GameObject, int> OrigLayers = new Dictionary<GameObject, int>();

        internal static void AddCharacterLayer(int layer) { if (layer >= 0 && layer < 32) _charMask |= 1 << layer; }
        internal static void SetTerrainLayers(int mask) { _terrainMask = mask; }

        internal static void Hook()
        {
            if (_hooked) return;
            Camera.onPreCull += OnPreCull;
            _hooked = true;
        }

        private static void OnPreCull(Camera cam)
        {
            if (_cam != null && cam == _cam) return;
            var main = Camera.main;
            if (cam != main) return;
            Ready = false;
            try
            {
                bool want = Enabled && Gfx.Advanced && AutoQuality.Level < 4 && CharShadows.Enabled && SunK > 0.005f && Perf.ShadowDistance > 0;
                UpdatePlayerModel(main, want);
                if (!want || CharShadows.NearCount == 0) return;
                var day = DayTimeManager.instance;
                if (day == null || day.sunLight == null) return;
                var sun = day.sunLight.transform;

                int mask = (_charMask | (_hiddenLayer >= 0 ? 1 << _hiddenLayer : 0)) & ~_terrainMask & ~(1 << 5);
                if (mask == 0) return;
                Ensure();

                HalfSize = Mathf.Clamp(Perf.ShadowDistance * 0.85f, 16f, 44f);
                Quaternion rot = sun.rotation;
                // keep the map steady: move it in whole texels only
                Vector3 ls = Quaternion.Inverse(rot) * main.transform.position;
                float texel = 2f * HalfSize / Res;
                ls.x = Mathf.Round(ls.x / texel) * texel;
                ls.y = Mathf.Round(ls.y / texel) * texel;
                Vector3 center = rot * ls;
                _cam.transform.SetPositionAndRotation(center - sun.forward * Back, rot);
                _cam.orthographic = true;
                _cam.orthographicSize = HalfSize;
                _cam.aspect = 1f;
                _cam.nearClipPlane = 0.1f;
                _cam.farClipPlane = Far;
                _cam.cullingMask = mask;
                _cam.clearFlags = CameraClearFlags.SolidColor;
                _cam.backgroundColor = SystemInfo.usesReversedZBuffer ? Color.clear : Color.white;
                _cam.targetTexture = Tex;
                HideViewModel(main);
                try { _cam.RenderWithShader(PostFx.DepthShader, ""); }      // every renderer, depth only
                finally { ShowViewModel(); }
                Matrix = GL.GetGPUProjectionMatrix(_cam.projectionMatrix, false) * _cam.worldToCameraMatrix;
                Ready = true;
                if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Character shadow map ready ({Res}x{Res}, layers 0x{mask:X}, hidden player layer {_hiddenLayer})"); }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Character shadow map: " + e.Message + " - turning it off");
                Enabled = false;
                UpdatePlayerModel(main, false);
            }
        }

        private static void Ensure()
        {
            if (Tex == null)
            {
                Tex = new RenderTexture(Res, Res, 24, RenderTextureFormat.RFloat)
                {
                    name = "BlockStory CharShadowMap", filterMode = FilterMode.Point, useMipMap = false, antiAliasing = 1,
                };
                Tex.Create();
            }
            if (_cam == null)
            {
                var go = new GameObject("BlockStory CharShadowCamera") { hideFlags = HideFlags.HideAndDontSave };
                Object.DontDestroyOnLoad(go);
                _cam = go.AddComponent<Camera>();
                _cam.enabled = false;
                _cam.allowHDR = false;
                _cam.allowMSAA = false;
                _cam.depthTextureMode = DepthTextureMode.None;
                _cam.renderingPath = RenderingPath.Forward;
                _cam.useOcclusionCulling = false;
            }
        }

        // ---------------------------------------------------------------- first-person body for the shadow
        private static CameraToggle FindToggle()
        {
            // the component can sit on an inactive object, so look at inactive ones too
            var player = GameObject.FindGameObjectWithTag("Player");
            if (player != null)
            {
                var t = player.GetComponentInChildren<CameraToggle>(true);
                if (t == null && player.transform.root != player.transform) t = player.transform.root.GetComponentInChildren<CameraToggle>(true);
                if (t != null) return t;
            }
            foreach (var t in Object.FindObjectsByType<CameraToggle>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t != null && t.gameObject.scene.IsValid()) return t;
            return null;
        }

        private static string PathOf(Transform t)
        {
            var s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        private static void UpdatePlayerModel(Camera main, bool want)
        {
            _bodyActive = false;
            if (Time.unscaledTime > _nextFind)
            {
                _nextFind = Time.unscaledTime + 3f;
                if (_toggle == null) _toggle = FindToggle();
                if (!_modelLogged)
                {
                    _modelLogged = true;
                    var mm = _toggle != null ? _toggle.manPlayerModel : null;
                    Plugin.Log.LogInfo(_toggle == null ? "Player body: CameraToggle not found - first-person shadow uses the held item and a capsule"
                        : $"Player body: '{(mm != null ? PathOf(mm.transform) : "none")}' (toggle active={_toggle.gameObject.activeInHierarchy}, model active={(mm != null && mm.activeInHierarchy)})");
                }
            }
            var model = _toggle != null ? _toggle.manPlayerModel : null;
            if (model == null) return;
            bool third = _toggle.thirdPersonCamera != null && _toggle.thirdPersonCamera.activeInHierarchy;
            if (third || !want)
            {
                RestoreModel(third);
                return;
            }
            if (_hiddenLayer == -2) _hiddenLayer = FindHiddenLayer(main);
            if (_hiddenLayer < 0) return;
            if (((main.cullingMask >> _hiddenLayer) & 1) != 0) main.cullingMask &= ~(1 << _hiddenLayer);
            if (!model.activeSelf)
            {
                model.SetActive(true);
                _forcedModel = model;
                // the body's hit boxes must not exist in first person
                OffColliders.Clear();
                foreach (var c in model.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) { c.enabled = false; OffColliders.Add(c); }
            }
            if (!model.activeInHierarchy) return;          // its parent is off: nothing to draw
            _bodyActive = true;
            if (_modelRenderers == null || Time.unscaledTime > _nextRenderers)
            {
                _modelRenderers = model.GetComponentsInChildren<Renderer>(true);
                _nextRenderers = Time.unscaledTime + 3f;
            }
            foreach (var r in _modelRenderers)
            {
                if (r == null) continue;
                var go = r.gameObject;
                if (go.layer == _hiddenLayer) continue;
                if (!OrigLayers.ContainsKey(go)) OrigLayers[go] = go.layer;
                go.layer = _hiddenLayer;
            }
        }

        private static void RestoreModel(bool third)
        {
            foreach (var kv in OrigLayers) if (kv.Key != null) kv.Key.layer = kv.Value;
            OrigLayers.Clear();
            foreach (var c in OffColliders) if (c != null) c.enabled = true;
            OffColliders.Clear();
            if (_forcedModel != null && !third) _forcedModel.SetActive(false);    // the game keeps it off in first person
            _forcedModel = null;
            _modelRenderers = null;
        }

        // first-person weapon and arms hang in front of the camera; with the body in the map they would add a second,
        // floating shadow of the held item
        private static void HideViewModel(Camera main)
        {
            HiddenNow.Clear();
            if (!_bodyActive || main == null) return;
            if (_viewModel == null || Time.unscaledTime > _nextViewModel)
            {
                _nextViewModel = Time.unscaledTime + 1f;
                var root = _toggle != null && _toggle.firstPersonCamera != null ? _toggle.firstPersonCamera.transform : main.transform;
                if (!main.transform.IsChildOf(root) && root != main.transform) root = main.transform;
                _viewModel = root.GetComponentsInChildren<Renderer>(false);
            }
            foreach (var r in _viewModel)
                if (r != null && r.enabled && (_forcedModel == null || !r.transform.IsChildOf(_forcedModel.transform)))
                {
                    r.enabled = false;
                    HiddenNow.Add(r);
                }
        }

        private static void ShowViewModel()
        {
            foreach (var r in HiddenNow) if (r != null) r.enabled = true;
            HiddenNow.Clear();
        }

        // an unnamed layer the main camera can safely skip
        private static int FindHiddenLayer(Camera main)
        {
            for (int i = 31; i >= 8; i--)
                if (string.IsNullOrEmpty(LayerMask.LayerToName(i)) && ((main.cullingMask >> i) & 1) == 0) return i;
            for (int i = 31; i >= 8; i--)
                if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
            return -1;
        }
    }
}
