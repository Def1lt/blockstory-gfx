using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using FloatParameter = UnityEngine.Rendering.PostProcessing.FloatParameter;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Full-scene depth for post-processing.
    // Block Story's block shader has no ShadowCaster pass, so blocks never appear in Unity's _CameraDepthTexture
    // (only mobs/NPCs do). A hidden helper camera re-renders the scene with a depth-only replacement shader and the
    // result is bound as _CameraDepthTexture right before the post-processing command buffers run.
    internal static class SceneDepth
    {
        internal static bool Enabled = true;
        internal static bool SkipRender;              // GpuBench only
        internal static bool Active => Enabled && _main != null && _rt != null && _rendered;
        internal static bool HasGBuffer => _gbuf != null && _mrtOk;
        internal static RenderTexture DepthTex => _rt;
        internal static RenderTexture OpaqueDepthTex => _mrtOk ? _odepth : null;     // the same without liquids

        private static Camera _main, _depthCam;
        private static RenderTexture _rt, _gbuf, _glight, _odepth;
        private static RenderBuffer[] _mrt;
        private static bool _mrtOk = true, _scanLogged;
        private static CommandBuffer _cbOpaque, _cbImage;
        private static bool _hooked, _rendered, _logged;

        internal static void Ensure(Camera main, PostProcessLayer layer)
        {
            if (!Enabled || PostFx.DepthShader == null || !PostFx.DepthShader.isSupported) { Detach(); return; }
            if (!_hooked) { Camera.onPreCull += OnPreCull; _hooked = true; }
            if (_main == main && _cbOpaque != null) return;

            Detach();                 // _main is null now, so EnsureTarget only (re)creates the texture
            EnsureTarget(main);
            _main = main;
            AttachBuffers();
            // PostProcessLayer re-adds its own buffers on enable: toggling it puts ours first on the same camera events
            if (layer != null && layer.enabled) { layer.enabled = false; layer.enabled = true; }
            if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Scene depth attached to '{main.name}' ({_rt.width}x{_rt.height})"); }
        }

        internal static void Detach()
        {
            if (_main != null)
            {
                if (_cbOpaque != null) _main.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, _cbOpaque);
                if (_cbImage != null) _main.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, _cbImage);
            }
            _cbOpaque = _cbImage = null;
            _main = null;
            _rendered = false;
        }

        private static void EnsureTarget(Camera cam)
        {
            int w = Mathf.Max(1, cam.pixelWidth), h = Mathf.Max(1, cam.pixelHeight);
            RenderScale.SizeFor(cam, ref w, ref h);          // the world camera's render size (Render Scale)
            if (_rt != null && _rt.width == w && _rt.height == h) return;
            if (_rt != null) { _rt.Release(); Object.Destroy(_rt); }
            if (_gbuf != null) { _gbuf.Release(); Object.Destroy(_gbuf); }
            if (_glight != null) { _glight.Release(); Object.Destroy(_glight); }
            if (_odepth != null) { _odepth.Release(); Object.Destroy(_odepth); }
            _rt = new RenderTexture(w, h, 24, RenderTextureFormat.RFloat)
            {
                name = "BlockStory SceneDepth", filterMode = FilterMode.Point, useMipMap = false, antiAliasing = 1,
            };
            _rt.Create();
            // surface data of blocks (normal code, sky light, torch light, sun luminance) - see SceneDepth.shader
            _gbuf = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = "BlockStory SceneGBuffer", filterMode = FilterMode.Point, useMipMap = false, antiAliasing = 1,
            };
            _gbuf.Create();
            // the game's block light per colour channel (for coloured lighting)
            _glight = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = "BlockStory SceneBlockLight", filterMode = FilterMode.Point, useMipMap = false, antiAliasing = 1,
            };
            _glight.Create();
            // depth of everything but liquids (the bottom under the water: caustics, deep water - Liquids.cs)
            _odepth = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat)
            {
                name = "BlockStory SceneDepthNoLiquid", filterMode = FilterMode.Point, useMipMap = false, antiAliasing = 1,
            };
            _odepth.Create();
            _mrt = new[] { _rt.colorBuffer, _gbuf.colorBuffer, _glight.colorBuffer, _odepth.colorBuffer };
            Shader.SetGlobalTexture("_BS_ODepth", _odepth);
            Shader.SetGlobalTexture("_BS_GBuffer", _gbuf);
            Shader.SetGlobalTexture("_BS_GLight", _glight);
            if (_main != null) { var m = _main; Detach(); _main = m; AttachBuffers(); }
        }

        private static void AttachBuffers()
        {
            var texel = new Vector4(1f / _rt.width, 1f / _rt.height, _rt.width, _rt.height);
            _cbOpaque = new CommandBuffer { name = "BlockStory SceneDepth (opaque)" };
            _cbOpaque.SetGlobalTexture("_CameraDepthTexture", _rt);
            _cbOpaque.SetGlobalVector("_CameraDepthTexture_TexelSize", texel);
            _cbOpaque.SetGlobalTexture("_BS_GBuffer", _gbuf);
            _cbOpaque.SetGlobalTexture("_BS_GLight", _glight);
            _cbImage = new CommandBuffer { name = "BlockStory SceneDepth (image)" };
            _cbImage.SetGlobalTexture("_CameraDepthTexture", _rt);
            _cbImage.SetGlobalVector("_CameraDepthTexture_TexelSize", texel);
            _main.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, _cbOpaque);
            _main.AddCommandBuffer(CameraEvent.BeforeImageEffects, _cbImage);
        }

        // Plants (UBuild/Cross) and leaves (UBuild/Earth_Leaves) take their atlas tile through _MainTex_ST.
        // If a material does not look like an atlas, that kind is left solid (leaves) or out of the depth (plants).
        // Tag every block material with _BS_Kind (read by Hidden/BlockStory/SceneDepth): 1 plants, 2 transparent
        // blocks, 3 solid blocks, 4 models. Chunk fade/far copies appear later, so this runs every few seconds.
        private static int _tagged;
        private static bool _tagLogged;
        internal static void TagMaterials()
        {
            try
            {
                int n = 0, plants = 0, transp = 0;
                foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                {
                    if (m == null || m.shader == null) continue;
                    string sh = m.shader.name;
                    if (sh.StartsWith("Custom/SphereSkybox"))
                    {
                        if (m.GetFloat("_BS_Kind") != 9f) m.SetFloat("_BS_Kind", 9f);   // sky dome: never a surface
                        continue;
                    }
                    if (!sh.StartsWith("UBuild/")) continue;
                    float kind = sh == "UBuild/Cross" ? 1f
                               : sh.StartsWith("UBuild/Earth_Transparent") || sh.StartsWith("UBuild/Earth_Leaves") ? 2f
                               : sh.StartsWith("UBuild/Earth") ? 3f
                               : sh.StartsWith("UBuild/Model") ? 4f
                               : sh == "UBuild/Water" ? 5f : 0f;
                    if (kind == 0f) continue;
                    if (kind == 4f && string.IsNullOrEmpty(m.GetTag("RenderType", false)))
                        m.SetOverrideTag("RenderType", "TransparentCutout");   // so the replacement render draws them
                    if (m.GetFloat("_BS_Kind") != kind) m.SetFloat("_BS_Kind", kind);
                    n++;
                    if (kind == 1f) plants++;
                    if (kind == 2f) transp++;
                }
                if (!_tagLogged && n > 0 || n >= 2 * _tagged + 50)
                {
                    _tagLogged = true;
                    Plugin.Log.LogInfo($"Block materials tagged: {n} (plants {plants}, transparent blocks {transp})");
                }
                if (n >= 2 * _tagged + 50 || _tagged == 0) _tagged = n;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Material tagging: " + e.Message); }
        }

        internal static void ScanMaterials()
        {
            try
            {
                var mats = DayTimeManager.instance != null ? DayTimeManager.instance.groundMaterials : null;
                if (mats == null) return;
                float cross = 0f, leaves = 0f;
                var sb = new System.Text.StringBuilder();
                foreach (var m in mats)
                {
                    if (m == null || m.shader == null) continue;
                    string sh = m.shader.name;
                    Vector2 sc = m.HasProperty("_MainTex") ? m.GetTextureScale("_MainTex") : Vector2.one;
                    Vector2 of = m.HasProperty("_MainTex") ? m.GetTextureOffset("_MainTex") : Vector2.zero;
                    bool atlas = sc.x > 0.001f && sc.x < 0.6f && Mathf.Abs(sc.y) > 0.001f && Mathf.Abs(sc.y) < 0.6f;
                    if (sh == "UBuild/Cross" && atlas) cross = 1f;
                    if (sh == "UBuild/Earth_Leaves" && atlas) leaves = 1f;     // TransparentTerrain (leaves, ice, glass) stays solid
                    sb.Append($" [{m.name}: {sh} st=({sc.x:0.####},{sc.y:0.####},{of.x:0.####},{of.y:0.####})]");
                }
                Shader.SetGlobalVector("_BS_CutoutMode", new Vector4(cross, leaves, 0f, 0f));
                // chunk layers never go into the character shadow map
                int terrain = 0;
                foreach (var cl in Object.FindObjectsByType<ChunkLoader>(FindObjectsSortMode.None))
                {
                    terrain |= 1 << cl.gameObject.layer;
                    foreach (var r in cl.GetComponentsInChildren<Renderer>(true)) terrain |= 1 << r.gameObject.layer;
                    break;
                }
                CharShadowMap.SetTerrainLayers(terrain);
                if (!_scanLogged) { _scanLogged = true; Plugin.Log.LogInfo($"Block materials: plants alpha-test={cross > 0} leaves alpha-test={leaves > 0} terrain layers=0x{terrain:X}"); }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Material scan: " + e.Message); }
        }

        private static void OnPreCull(Camera cam)
        {
            if (cam != _main || !Enabled || PostFx.DepthShader == null) return;
            RenderScale.PrepareCamera(cam, "depth");  // the FSR jitter first: this depth must match the picture
            if (SkipRender && _rendered) return;      // GpuBench: the cost of drawing the scene again (last frame's G-buffer stays)
            try
            {
                EnsureTarget(cam);
                if (_depthCam == null)
                {
                    var go = new GameObject("BlockStory DepthCamera") { hideFlags = HideFlags.HideAndDontSave };
                    Object.DontDestroyOnLoad(go);
                    _depthCam = go.AddComponent<Camera>();
                    _depthCam.enabled = false;
                    // GPU time of the helper camera (Debug: Effect Status)
                    var b = new CommandBuffer { name = "BS SceneGBuffer begin" };
                    b.BeginSample("BS SceneGBuffer");
                    var e = new CommandBuffer { name = "BS SceneGBuffer end" };
                    e.EndSample("BS SceneGBuffer");
                    _depthCam.AddCommandBuffer(CameraEvent.BeforeForwardOpaque, b);
                    _depthCam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, e);
                }
                _depthCam.CopyFrom(cam);
                _depthCam.enabled = false;
                _depthCam.projectionMatrix = cam.projectionMatrix;      // includes the FSR jitter (Render Scale)
                if (_mrtOk)
                {
                    _depthCam.targetTexture = null;
                    _depthCam.SetTargetBuffers(_mrt, _rt.depthBuffer);
                }
                else _depthCam.targetTexture = _rt;
                _depthCam.clearFlags = CameraClearFlags.SolidColor;
                _depthCam.backgroundColor = SystemInfo.usesReversedZBuffer ? Color.clear : Color.white;   // "far"
                _depthCam.allowHDR = false;
                _depthCam.allowMSAA = false;
                _depthCam.depthTextureMode = DepthTextureMode.None;
                _depthCam.renderingPath = RenderingPath.Forward;
                _depthCam.useOcclusionCulling = false;
                try { _depthCam.RenderWithShader(PostFx.DepthShader, "RenderType"); }
                catch (Exception e) when (_mrtOk)
                {
                    // no multiple render targets: keep depth only (voxel lighting then stays off)
                    Plugin.Log.LogWarning("Scene G-buffer not supported, depth only: " + e.Message);
                    _mrtOk = false;
                    _depthCam.targetTexture = _rt;
                    _depthCam.RenderWithShader(PostFx.DepthShader, "RenderType");
                }
                _rendered = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Scene depth render failed, turning it off: " + e.Message);
                Enabled = false;
                Detach();
            }
        }
    }

    // ---------------------------------------------------------------- screen-space sun shadows
    [Serializable]
    [PostProcess(typeof(SunShadowsRenderer), PostProcessEvent.BeforeTransparent, "BlockStory/Sun Shadows", false)]
    public sealed class SunShadows : PostProcessEffectSettings
    {
        public FloatParameter strength = new FloatParameter { value = 0.38f };
        public FloatParameter maxDistance = new FloatParameter { value = 22f };
        public FloatParameter thickness = new FloatParameter { value = 2.5f };
        public FloatParameter steps = new FloatParameter { value = 22f };

        public override bool IsEnabledAndSupported(PostProcessRenderContext context)
            => enabled.value && strength.value > 0.005f && SceneDepth.Active
               && PostFx.ShadowsShader != null && PostFx.ShadowsShader.isSupported;
    }

    public sealed class SunShadowsRenderer : PostProcessEffectRenderer<SunShadows>
    {
        private static readonly int MaskId = Shader.PropertyToID("_BS_SunShadowMask");
        private static readonly int BlurId = Shader.PropertyToID("_BS_SunShadowBlur");
        private static readonly int ShadowMaskId = Shader.PropertyToID("_ShadowMask");
        private readonly Vector3[] _corners = new Vector3[4];

        public override DepthTextureMode GetCameraFlags() => DepthTextureMode.Depth;

        public override void Render(PostProcessRenderContext context)
        {
            var cmd = context.command;
            var cam = context.camera;
            var day = DayTimeManager.instance;
            if (day == null || day.sunLight == null)
            {
                cmd.BlitFullscreenTriangle(context.source, context.destination);
                return;
            }

            var sheet = context.propertySheets.Get(PostFx.ShadowsShader);
            var p = sheet.properties;
            Vector3 fwd = cam.transform.forward;
            Frustum.Corners(cam, cam.farClipPlane, _corners);
            Vector3 Ray(int i) { var w = cam.transform.TransformVector(_corners[i]); return w / Vector3.Dot(w, fwd); }
            p.SetVector("_RayBL", Ray(0));
            p.SetVector("_RayTL", Ray(1));
            p.SetVector("_RayTR", Ray(2));
            p.SetVector("_RayBR", Ray(3));
            p.SetVector("_CamPos", cam.transform.position);
            p.SetVector("_CamFwd", fwd);
            p.SetVector("_LightDir", -day.sunLight.transform.forward.normalized);
            p.SetMatrix("_ViewProj", cam.projectionMatrix * cam.worldToCameraMatrix);
            p.SetVector("_Params", new Vector4(settings.maxDistance.value, settings.thickness.value, settings.strength.value, settings.steps.value));
            p.SetVector("_ScreenSize", new Vector4(context.width, context.height, 1f / context.width, 1f / context.height));

            cmd.GetTemporaryRT(MaskId, context.width, context.height, 0, FilterMode.Bilinear, RenderTextureFormat.R8);
            cmd.GetTemporaryRT(BlurId, context.width, context.height, 0, FilterMode.Bilinear, RenderTextureFormat.R8);
            cmd.BlitFullscreenTriangle(context.source, MaskId, sheet, 0);
            cmd.BlitFullscreenTriangle(MaskId, BlurId, sheet, 1);
            cmd.SetGlobalTexture(ShadowMaskId, BlurId);
            cmd.BlitFullscreenTriangle(context.source, context.destination, sheet, 2);
            cmd.ReleaseTemporaryRT(MaskId);
            cmd.ReleaseTemporaryRT(BlurId);
        }
    }
}
