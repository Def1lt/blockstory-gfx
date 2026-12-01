using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Volumetric clouds (Hidden/BlockStory/Clouds) drawn into the main camera right after the opaque pass and the
    // sky (CameraEvent.BeforeForwardAlpha): water, rain and particles are drawn in front of them as usual.
    // Every frame: the coverage map around the camera, the ray march at reduced resolution, the composite over the sky.
    internal static class CloudRenderer
    {
        internal static int Quality = 2;            // 1 low, 2 medium, 3 high
        internal static bool Active { get; private set; }
        internal static int EffQuality => AutoQuality.Level >= 2 ? 1 : Quality;

        private static Camera _cam;
        private static CommandBuffer _cb, _prep;     // _prep: off-screen passes, run before the camera renders
        private static Material _mat;
        private static RenderTexture _map, _vol, _res, _hist;      // _res/_hist: temporal render methods only
        private static bool _builtTemporal, _histOk;
        private static int _lastFrame = -10;
        private static Matrix4x4 _prevVP = Matrix4x4.identity;
        private static int _volW, _volH, _builtQuality;
        private static Texture _depthRef;
        private static bool _builtClouds;
        private static Texture2D _clear;
        private static bool _hooked, _logged;
        private static readonly Vector3[] Corners = new Vector3[4];

        internal static void Update(Camera main)
        {
            bool clouds = Weather.CloudsOn;
            bool on = (clouds || Sky.MoonOn || NightSky.StarsActive) && Gfx.Advanced && Atmos.OnSurface && main != null
                      && PostFx.CloudShader != null && PostFx.CloudShader.isSupported && SceneDepth.Active && SceneDepth.DepthTex != null;
            if (!on) { Detach(); return; }
            try
            {
                if (!_hooked) { Camera.onPreCull += OnPreCull; _hooked = true; }
                if (_mat == null) _mat = new Material(PostFx.CloudShader) { hideFlags = HideFlags.HideAndDontSave };
                if (_map == null)
                {
                    _map = new RenderTexture(256, 256, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear)
                    { name = "BlockStory CloudMap", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                    _map.Create();
                    Shader.SetGlobalTexture("_BS_CloudMap", _map);
                }
                int div = EffQuality >= 3 ? 2 : EffQuality == 2 ? 3 : 4;
                int w = Mathf.Max(64, main.pixelWidth / div), h = Mathf.Max(36, main.pixelHeight / div);
                if (_vol == null || _volW != w || _volH != h)
                {
                    if (_vol != null) { _vol.Release(); Object.Destroy(_vol); }
                    _vol = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                    { name = "BlockStory CloudVolume", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                    _vol.Create();
                    _volW = w; _volH = h;
                    Detach();
                }
                bool temporal = clouds && Temporal.Mode > 0 && Temporal.Clouds;
                if (temporal != _builtTemporal) Detach();
                if (temporal)
                {
                    if (Temporal.Ensure(ref _res, w, h, RenderTextureFormat.ARGBHalf, "BlockStory CloudResolved")
                        | Temporal.Ensure(ref _hist, w, h, RenderTextureFormat.ARGBHalf, "BlockStory CloudHistory")) Detach();
                }
                else { Temporal.Free(ref _res); Temporal.Free(ref _hist); }
                if (_cam != main || _cb == null || _builtQuality != EffQuality || _depthRef != SceneDepth.DepthTex || _builtClouds != clouds || _builtTemporal != temporal)
                {
                    Detach();
                    _cb = new CommandBuffer { name = "BlockStory Clouds" };
                    _cb.BeginSample("BS Clouds");
                    // the coverage map, the ray march and the temporal resolve render into our own textures: they run
                    // before the camera starts (OnPreCull), so the camera pass itself never switches render targets
                    // (switching back to the camera target lost its depth / MSAA state on D3D12)
                    _prep = new CommandBuffer { name = "BlockStory Clouds (off-screen)" };
                    _prep.BeginSample("BS Clouds");
                    if (clouds)
                    {
                        _prep.SetGlobalTexture("_BS_SceneDepthTex", SceneDepth.DepthTex);
                        _prep.SetGlobalVector("_BS_CloudVolTexel", new Vector4(1f / w, 1f / h, w, h));
                        _prep.Blit(Texture2D.blackTexture, _map, _mat, 0);
                        _prep.Blit(Texture2D.blackTexture, _vol, _mat, 1);
                        _cb.SetGlobalTexture("_BS_CloudVol", _vol);
                        if (temporal)
                        {
                            // fresh pixels + the previous frame -> result (also kept as the next frame's history)
                            _prep.SetGlobalTexture("_BS_CloudVol", _vol);
                            _prep.SetGlobalTexture("_BS_CloudHist", _hist);
                            _prep.Blit(Texture2D.blackTexture, _res, _mat, 3);
                            _prep.CopyTexture(_res, _hist);
                            _cb.SetGlobalTexture("_BS_CloudVol", _res);
                        }
                    }
                    else
                    {
                        if (_clear == null)
                        {
                            _clear = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                            _clear.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
                            _clear.Apply();
                        }
                        _cb.SetGlobalTexture("_BS_CloudVol", _clear);        // moon only
                    }
                    _cb.SetGlobalTexture("_BS_SceneDepthTex", SceneDepth.DepthTex);
                    _cb.DrawProcedural(Matrix4x4.identity, _mat, 2, MeshTopology.Triangles, 3);
                    _cb.EndSample("BS Clouds");
                    _prep.EndSample("BS Clouds");
                    main.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, _cb);
                    _cam = main;
                    _builtQuality = EffQuality;
                    _depthRef = SceneDepth.DepthTex;
                    _builtClouds = clouds;
                    _builtTemporal = temporal;
                    _histOk = false;
                    if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Volumetric clouds on '{main.name}' ({w}x{h}, quality {Quality})"); }
                }
                Active = true;
                if (clouds) Weather.CloudsLastDrawn = Time.frameCount;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Clouds: " + e.Message + " - turning them off");
                Weather.CloudsOn = false;
                Detach();
            }
        }

        // the view rays of exactly the frame being rendered
        private static void OnPreCull(Camera cam)
        {
            if (cam != _cam || _cb == null) return;
            RenderScale.PrepareCamera(cam, "clouds");
            Frustum.Corners(cam, 1f, Corners);
            var t = cam.transform;
            Shader.SetGlobalVector("_BS_CRayBL", t.TransformVector(Corners[0]));
            Shader.SetGlobalVector("_BS_CRayTL", t.TransformVector(Corners[1]));
            Shader.SetGlobalVector("_BS_CRayTR", t.TransformVector(Corners[2]));
            Shader.SetGlobalVector("_BS_CRayBR", t.TransformVector(Corners[3]));
            Shader.SetGlobalVector("_BS_CloudCam", t.position);

            // temporal methods: which pixels are marched this frame, and the previous view (rotation only: the
            // clouds are far away, so the direction alone finds them again)
            var v = cam.worldToCameraMatrix;
            v.m03 = 0f; v.m13 = 0f; v.m23 = 0f;
            var vp = RenderScale.NonJittered(cam) * v;
            bool valid = _builtTemporal && _histOk && _lastFrame == Time.frameCount - 1;
            int pattern = valid && Atmos.Current.flash < 0.05f ? Temporal.CloudPattern : 1;
            float weight = !valid ? 0f : pattern > 1 ? 1f : Temporal.Mode == 1 ? Temporal.Weight * 0.9f : 0f;
            float noise = _builtTemporal && Temporal.Mode == 1 ? Temporal.Noise : 0f;
            Shader.SetGlobalVector("_BS_CloudT", new Vector4(pattern, Temporal.CloudPhase(pattern), noise, weight));
            Shader.SetGlobalMatrix("_BS_CloudPrevVP", _prevVP);
            _prevVP = vp;
            _lastFrame = Time.frameCount;
            _histOk = _builtTemporal;
            if (_prep != null && _builtClouds) Graphics.ExecuteCommandBuffer(_prep);
        }

        internal static void Detach()
        {
            if (_cam != null && _cb != null) _cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _cb);
            _cb = null;
            _prep = null;
            _cam = null;
            Active = false;
            _histOk = false;
        }
    }
}
