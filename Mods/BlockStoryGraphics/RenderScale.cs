using System;
using FidelityFX;
using FidelityFX.FSR3;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Render Scale ("RENDER METHOD"): the world camera renders at 50..200% of the screen resolution.
    //   < 100%  rendered smaller (scene, our lighting, post-processing all cheaper), brought to the screen size by
    //           AMD FSR 3.1 (temporal: jittered frames + motion vectors, a sharp and stable image), AMD FSR 1
    //           (spatial EASU + RCAS) or plain bilinear
    //   = 100%  with FSR 3: native anti-aliasing only (like DLAA)
    //   > 100%  rendered bigger and filtered down: supersampling, the same idea as DSR in the driver
    // How: while the world camera renders, its target is a texture of the render size (set in its OnPreCull). A
    // "present" camera with an empty scene, ordered right after it, draws the result onto the screen (command buffer)
    // and gives the world camera back its screen target and plain projection - so the game's mouse rays and picking
    // see the screen, and the held-item camera and the HUD (later cameras) stay at full resolution on top.
    // Frustum corner vectors (camera space, z = dist; order BL, TL, TR, BR like Camera.CalculateFrustumCorners) taken
    // from the projection matrix the camera renders with - so they include the sub-pixel jitter of FSR 3. The mod's
    // screen-space effects rebuild pixel positions from these rays; with Unity's own corners (no jitter) they were
    // offset from the jittered picture, and after FSR removed the jitter they shook.
    internal static class Frustum
    {
        private static readonly Vector4[] Ndc = { new Vector4(-1, -1, 1, 1), new Vector4(-1, 1, 1, 1), new Vector4(1, 1, 1, 1), new Vector4(1, -1, 1, 1) };

        internal static void Corners(Camera cam, float dist, Vector3[] outCorners)
        {
            var inv = cam.projectionMatrix.inverse;
            for (int i = 0; i < 4; i++)
            {
                Vector4 v = inv * Ndc[i];
                if (Mathf.Abs(v.w) < 1e-8f) { cam.CalculateFrustumCorners(new Rect(0, 0, 1, 1), dist, Camera.MonoOrStereoscopicEye.Mono, outCorners); return; }
                var p = new Vector3(v.x / v.w, v.y / v.w, -v.z / v.w);       // OpenGL view space (-z forward) -> camera local (+z)
                outCorners[i] = p.z > 1e-6f ? p * (dist / p.z) : p;
            }
        }
    }

    internal static class RenderScale
    {
        internal static int Pct = 100;                  // 50..200
        internal static int Upscaler = 1;               // 0 Bilinear, 1 FSR 1 (2 = FSR 3 through the Experimental switch)
        internal static bool Fsr3Experimental;          // EXPERIMENTAL: FSR 3.1 instead of the upscaler above
        internal static int SharpPct = 60;
        internal static bool FsrDebugView;              // Debug: AMD's FSR 3 debug view instead of the picture
        internal static int JitterMode;                 // Debug: 0 normal, 1 flip Y, 2 flip X, 3 flip both, 4 no jitter
        internal static readonly string[] JitterNames = { "Normal", "Flip Y", "Flip X", "Flip X+Y", "Off" };
        internal static readonly string[] UpscalerNames = { "Bilinear", "FSR 1" };

        internal static bool Active { get; private set; }
        internal static bool Temporal { get; private set; }     // FSR 3 running (jitter + its own anti-aliasing)
        internal static int RenderW, RenderH;

        private static Camera _main, _present;
        private static RenderTexture _rt, _mid, _mv, _out;
        private static Material _mat, _mvMat;
        private static CommandBuffer _cb;
        private static bool _hooked, _swapped, _jittered, _logged;
        private static string _builtKey;
        private static int _mode;                       // 0 FSR 1, 2 downscale, 3 bilinear, 4 FSR 3
        // FSR 3
        private static Fsr3UpscalerContext _fsr;
        private static Vector2Int _fsrDisplay, _fsrRender;
        private static readonly Fsr3Upscaler.DispatchDescription Desc = new Fsr3Upscaler.DispatchDescription();
        private static Vector2 _jitter;
        private static Matrix4x4 _prevVP;
        private static Vector3 _prevPos;
        private static bool _reset = true, _fsrFailed;
        private static readonly Vector3[] Corners = new Vector3[4];

        internal static bool Fsr3Available => !_fsrFailed && Hardware.Fsr3Ok;

        internal static void SizeFor(Camera cam, ref int w, ref int h)
        {
            if (Active && cam == _main && RenderW > 0) { w = RenderW; h = RenderH; }
        }

        internal static string Describe()
        {
            if (!Active) return "native " + Screen.width + "x" + Screen.height;
            string how = _mode == 2 ? "supersampling" : _mode == 4 ? (Pct >= 100 ? "FSR 3 native AA" : "FSR 3") : _mode == 0 ? "FSR 1" : "bilinear";
            string extra = _mode == 0 || _mode == 4 ? $", sharp {SharpPct}%" : "";
            string jit = _mode == 4 && JitterMode != 0 ? ", jitter " + JitterNames[Mathf.Clamp(JitterMode, 0, 4)] : "";
            return $"{RenderW}x{RenderH} -> {Screen.width}x{Screen.height} ({Pct}%, {how}{extra}{jit})";
        }

        internal static string UpscalerNote(int v)
        {
            if (v == 1 && Hardware.Checked && !Hardware.Fsr1Ok) return " (n/a)";
            if (Fsr3Experimental && Fsr3Available && Pct <= 100) return " -> FSR 3 (experimental)";
            if (Pct > 100 || (Pct == 100 && v != 2)) return " (idle)";

            return "";
        }

        internal static void Update(Camera main)
        {
            try { Tick(main); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Render scale: " + e + " - back to native resolution");
                if (_mode == 4) _fsrFailed = true; else Pct = 100;
                Release();
            }
        }

        private static void Tick(Camera main)
        {
            int pct = Mathf.Clamp(Pct, 50, 200);
            bool fsr3 = Fsr3Experimental && Fsr3Available && pct <= 100;
            bool want = Gfx.Advanced && (pct != 100 || fsr3) && main != null && main.isActiveAndEnabled
                        && PostFx.UpscaleShader != null && PostFx.UpscaleShader.isSupported
                        && (main.targetTexture == null || main.targetTexture == _rt)
                        && (main.clearFlags == CameraClearFlags.Skybox || main.clearFlags == CameraClearFlags.SolidColor)
                        && main.rect == new Rect(0f, 0f, 1f, 1f);
            if (!want) { Release(); return; }
            if (!_hooked) { Camera.onPreCull += OnPreCull; Camera.onPreRender += OnPreRender; _hooked = true; }

            int sw = Mathf.Max(64, Screen.width), sh = Mathf.Max(64, Screen.height);
            int w = Mathf.Max(64, Mathf.RoundToInt(sw * pct / 100f)), h = Mathf.Max(64, Mathf.RoundToInt(sh * pct / 100f));
            int mode = pct > 100 ? 2 : fsr3 ? 4 : (Upscaler == 1 && Hardware.Fsr1Ok ? 0 : 3);
            // FSR 3 is the anti-aliasing: no MSAA under it (it needs the aliased, jittered frames)
            // supersampling from ~1.4x (2x the pixels) is the anti-aliasing itself: MSAA on top only multiplies the cost
            int aa = mode == 4 || !main.allowMSAA || pct >= 141 ? 1 : Mathf.Max(1, QualitySettings.antiAliasing);
            if (_rt == null || !_rt.IsCreated() || _rt.width != w || _rt.height != h || _rt.antiAliasing != aa)
            {
                if (_main != null && _main.targetTexture == _rt) _main.targetTexture = null;
                FreeRT(ref _rt);
                _rt = new RenderTexture(w, h, 24, RenderTextureFormat.Default)
                { name = "BlockStory RenderScale", antiAliasing = aa, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                _rt.Create();
                _builtKey = null;
                _reset = true;
            }
            if (mode == 0) Ensure(ref _mid, sw, sh, RenderTextureFormat.Default, false, FilterMode.Point, "BlockStory Upscale");
            else FreeRT(ref _mid);
            if (mode == 4)
            {
                Ensure(ref _mv, w, h, RenderTextureFormat.RGHalf, false, FilterMode.Point, "BlockStory MotionVectors");
                Ensure(ref _out, sw, sh, RenderTextureFormat.ARGBHalf, true, FilterMode.Bilinear, "BlockStory FSR3 Output");
                var disp = new Vector2Int(sw, sh);
                var rend = new Vector2Int(w, h);
                if (_fsr == null || disp != _fsrDisplay || rend != _fsrRender)
                {
                    DestroyFsr();
                    _fsr = Fsr3Upscaler.CreateContext(disp, rend, Hardware.Fsr3Shaders, 0);
                    _fsrDisplay = disp; _fsrRender = rend;
                    _reset = true;
                    Plugin.Log.LogInfo($"FSR 3 upscaler ready: {w}x{h} -> {sw}x{sh}");
                }
                if (_mvMat == null && PostFx.MotionVectorsShader != null)
                    _mvMat = new Material(PostFx.MotionVectorsShader) { hideFlags = HideFlags.HideAndDontSave };
                if (_mvMat == null) throw new Exception("motion vector shader missing");
                int phases = Fsr3Upscaler.GetJitterPhaseCount(w, sw);
                Fsr3Upscaler.GetJitterOffset(out float jx, out float jy, Time.frameCount, phases);
                if (JitterMode == 4) { jx = 0f; jy = 0f; }
                _jitter = new Vector2(jx, jy);
                _jitterW = w; _jitterH = h;
            }
            else { FreeRT(ref _mv); FreeRT(ref _out); DestroyFsr(); }
            if (_mat == null) _mat = new Material(PostFx.UpscaleShader) { hideFlags = HideFlags.HideAndDontSave };

            // FSR 1 constants (FsrEasuCon / FsrRcasCon from ffx_fsr1.h; the shader reinterprets the floats as uints)
            _mat.SetVector("_OutSize", new Vector4(sw, sh, 1f / sw, 1f / sh));
            if (mode == 0)
            {
                _mat.SetVector("_EasuCon0", new Vector4((float)w / sw, (float)h / sh, 0.5f * w / sw - 0.5f, 0.5f * h / sh - 0.5f));
                _mat.SetVector("_EasuCon1", new Vector4(1f / w, 1f / h, 1f / w, -1f / h));
                _mat.SetVector("_EasuCon2", new Vector4(-1f / w, 2f / h, 1f / w, 2f / h));
                _mat.SetVector("_EasuCon3", new Vector4(0f, 4f / h, 0f, 0f));
                float stops = 4f * (1f - Mathf.Clamp01(SharpPct / 100f));
                _mat.SetVector("_RcasCon", new Vector4(Mathf.Pow(2f, -stops), 0f, 0f, 0f));
            }

            EnsurePresent(main);
            string key = $"{mode}|{w}x{h}|{sw}x{sh}|{aa}";
            if (key != _builtKey && mode != 4)
            {
                _cb.Clear();
                if (mode == 0)
                {
                    _cb.Blit(_rt, _mid, _mat, 0);
                    _cb.Blit(_mid, BuiltinRenderTextureType.CameraTarget, _mat, 1);
                }
                else _cb.Blit(_rt, BuiltinRenderTextureType.CameraTarget, _mat, mode);
            }
            if (key != _builtKey && mode == 4) _cb.Clear();
            _builtKey = key;
            bool wasTemporal = Temporal;
            _mode = mode;
            _main = main;
            RenderW = w; RenderH = h;
            Active = true;
            Temporal = mode == 4;
            if (wasTemporal != Temporal) PostFx.ApplyAa();
            if (!_logged) { _logged = true; Plugin.Log.LogInfo("Render scale on: " + Describe()); }
        }

        private static int _jitterW, _jitterH, _jitterFrame = -1, _lostLogged;
        private static Matrix4x4 _njProj;

        // the projection without the FSR jitter. Unity's camera.nonJitteredProjectionMatrix can't be trusted here:
        // setting projectionMatrix copies the jittered matrix into it as well, and motion vectors built from it
        // carried the jitter (FSR then moved its history by the jitter every frame: shaking and a soft picture).
        internal static Matrix4x4 NonJittered(Camera cam)
            => _jittered && cam == _main ? _njProj : cam.projectionMatrix;

        // FSR's sub-pixel jitter on the world camera's projection, put on right before the camera culls and renders
        // (after all game scripts: the game's camera code sets the field of view every frame, which drops a custom
        // projection set earlier). Called by whichever OnPreCull of ours comes first: the depth helper, the clouds
        // and this class all see the same jittered projection.
        private static Matrix4x4 _jitterProj;
        private static bool _paramsLogged;
        private static int _fsrBuilds, _notSwapped, _presentFrames;
        private static float _readNext;
        private static float _cntNext;
        internal static string FsrCounters = "";
        private static float _renderNear, _renderFar;
        private static int _okFrames, _fixFrames, _setFails;
        private static string _firstBy = "";
        private static float _diagNext;

        internal static void PrepareCamera(Camera cam, string by = "scale")
        {
            if (!Active || !Temporal || cam == null || cam != _main || _jitterFrame == Time.frameCount || _jitterW <= 0) return;
            _jitterFrame = Time.frameCount;
            cam.ResetProjectionMatrix();
            float jx = _jitter.x, jy = _jitter.y;
            // (Debug) the sign of the jitter applied to the projection, relative to the one reported to FSR
            float px = JitterMode == 2 || JitterMode == 3 ? -jx : jx, py = JitterMode == 1 || JitterMode == 3 ? -jy : jy;
            var nj = cam.projectionMatrix;
            _njProj = nj;
            // near and far from the matrix itself (perspective: m22 = -(f+n)/(f-n), m23 = -2fn/(f-n))
            if (Mathf.Abs(nj.m22 - 1f) > 1e-6f && Mathf.Abs(nj.m22 + 1f) > 1e-6f)
            {
                _renderNear = nj.m23 / (nj.m22 - 1f);
                _renderFar = nj.m23 / (nj.m22 + 1f);
            }
            // Unity overwrites one of the two matrices with the other one when either is set: the jittered one must be
            // set last (it is what the camera renders with); the non-jittered one comes from _njProj, not from Unity
            cam.nonJitteredProjectionMatrix = nj;
            _jitterProj = Matrix4x4.Translate(new Vector3(2f * px / _jitterW, 2f * py / _jitterH, 0f)) * nj;
            cam.projectionMatrix = _jitterProj;
            cam.useJitteredProjectionMatrixForTransparentRendering = true;
            _jittered = true;
            if (_firstBy == "") _firstBy = by;
            if (!SameJitter(cam.projectionMatrix)) _setFails++;
        }

        private static bool SameJitter(Matrix4x4 m) => Mathf.Abs(m.m02 - _jitterProj.m02) < 1e-6f && Mathf.Abs(m.m12 - _jitterProj.m12) < 1e-6f;

        // the last moment before the world camera draws: if something reset its projection after culling, the jitter
        // goes back on (and the counts go to the log every 5 s, so the log shows what happens)
        private static void OnPreRender(Camera cam)
        {
            if (!Active || !Temporal || cam != _main || !_jittered) return;
            if (SameJitter(cam.projectionMatrix)) _okFrames++;
            else { _fixFrames++; cam.projectionMatrix = _jitterProj; }
            if (Time.unscaledTime >= _diagNext)
            {
                _diagNext = Time.unscaledTime + 5f;
                // only when something is wrong, or with "Technical Details in the Log" (Debug tab)
                if (_fixFrames == 0 && _setFails == 0 && !DebugLog.Details) { _okFrames = 0; return; }
                Plugin.Log.LogInfo($"FSR 3 jitter check: ok {_okFrames}, re-applied before render {_fixFrames}, setter ignored {_setFails}, " +
                                   $"first set by '{_firstBy}', physical camera {cam.usePhysicalProperties}, jitter ({_jitter.x:0.000}, {_jitter.y:0.000}) px, m02 {cam.projectionMatrix.m02:0.000000}");
                _okFrames = _fixFrames = _setFails = 0;
            }
        }

        // the FSR 3 frame: motion vectors, then the upscaler, then a copy to the screen (rebuilt every frame)
        private static void BuildFsrFrame()
        {
            var cam = _main;
            if (cam == null || _fsr == null || SceneDepth.DepthTex == null) { _cb.Clear(); _cb.Blit(_rt, BuiltinRenderTextureType.CameraTarget, _mat, 3); return; }
            var vp = NonJittered(cam) * cam.worldToCameraMatrix;
            if ((cam.transform.position - _prevPos).sqrMagnitude > 64f) _reset = true;
            // near/far of the projection the frame was rendered with (the camera's properties differ by the time
            // this runs: the log showed far = 10 here, which broke FSR's depth tests and our motion vectors)
            float n = _renderNear > 0f ? _renderNear : cam.nearClipPlane, f = _renderFar > n ? _renderFar : cam.farClipPlane;
            float zx = SystemInfo.usesReversedZBuffer ? -1f + f / n : 1f - f / n, zy = SystemInfo.usesReversedZBuffer ? 1f : f / n;
            _mvMat.SetVector("_BS_MVZ", new Vector4(zx, zy, zx / f, zy / f));
            _mvMat.SetMatrix("_BS_MVCurVP", vp);
            _mvMat.SetMatrix("_BS_MVPrevVP", _reset ? vp : _prevVP);
            _mvMat.SetVector("_BS_MVCam", cam.transform.position);
            Frustum.Corners(cam, f, Corners);
            Vector3 fwd = cam.transform.forward;
            Vector4 Ray(int i) { var wv = cam.transform.TransformVector(Corners[i]); return wv / Vector3.Dot(wv, fwd); }
            _mvMat.SetVector("_BS_MVRayBL", Ray(0));
            _mvMat.SetVector("_BS_MVRayTL", Ray(1));
            _mvMat.SetVector("_BS_MVRayTR", Ray(2));
            _mvMat.SetVector("_BS_MVRayBR", Ray(3));
            _mvMat.SetTexture("_BS_MVDepth", SceneDepth.DepthTex);

            _cb.Clear();
            _cb.Blit(Texture2D.blackTexture, _mv, _mvMat, 0);
            Desc.Color = new ResourceView(_rt);
            Desc.Depth = new ResourceView(SceneDepth.DepthTex);
            Desc.MotionVectors = new ResourceView(_mv);
            Desc.Exposure = ResourceView.Unassigned;
            Desc.Reactive = ResourceView.Unassigned;
            Desc.TransparencyAndComposition = ResourceView.Unassigned;
            Desc.Output = new ResourceView(_out);
            Desc.JitterOffset = _jitter;
            Desc.MotionVectorScale = new Vector2(-RenderW, -RenderH);
            Desc.RenderSize = new Vector2Int(RenderW, RenderH);
            Desc.UpscaleSize = _fsrDisplay;
            Desc.EnableSharpening = SharpPct > 0;
            Desc.Sharpness = Mathf.Clamp01(SharpPct / 100f);
            Desc.FrameTimeDelta = Mathf.Max(Time.unscaledDeltaTime, 1e-3f);
            Desc.PreExposure = 1f;
            Desc.Reset = _reset;
            Desc.CameraNear = n;
            Desc.CameraFar = f;
            Desc.CameraFovAngleVertical = cam.fieldOfView * Mathf.Deg2Rad;
            Desc.ViewSpaceToMetersFactor = 1f;
            Desc.Flags = FsrDebugView ? Fsr3Upscaler.DispatchFlags.DrawDebugView : 0;
            if (!_paramsLogged)
            {
                _paramsLogged = true;
                Plugin.Log.LogInfo($"FSR 3 dispatch: render {Desc.RenderSize}, display {Desc.UpscaleSize}, mv scale {Desc.MotionVectorScale}, near {n} far {f}, " +
                                   $"(camera props near {cam.nearClipPlane} far {cam.farClipPlane}), fov {cam.fieldOfView:0.0}, depth '{SceneDepth.DepthTex.name}' {SceneDepth.DepthTex.width}x{SceneDepth.DepthTex.height} {SceneDepth.DepthTex.format}, " +
                                   $"color {_rt.width}x{_rt.height} {_rt.format} aa {_rt.antiAliasing}, reversedZ {SystemInfo.usesReversedZBuffer}");
            }
            if (FsrDebugView)
            {
                // test: paint the output magenta first - whatever FSR does not write stays magenta on screen
                _cb.SetRenderTarget(_out);
                _cb.ClearRenderTarget(false, true, Color.magenta);
            }
            _fsr.Dispatch(Desc, _cb);
            _cb.Blit(_out, BuiltinRenderTextureType.CameraTarget, _mat, 3);
            if (FsrDebugView && Time.unscaledTime >= _readNext && SystemInfo.supportsAsyncGPUReadback)
            {
                _readNext = Time.unscaledTime + 2f;
                int cx = _out.width / 2, cy = _out.height / 2;
                var o = _out;
                _cb.RequestAsyncReadback(_out, 0, cx, 1, cy, 1, 0, 1, r =>
                {
                    if (r.hasError) { Plugin.Log.LogInfo("FSR 3 test: readback error"); return; }
                    var px = r.GetData<ushort>();
                    float H(int i) => Mathf.HalfToFloat(px[i]);
                    Plugin.Log.LogInfo($"FSR 3 test: output centre = ({H(0):0.000}, {H(1):0.000}, {H(2):0.000}, {H(3):0.000}) (magenta 1,0,1 = nothing written)");
                });
                _cb.RequestAsyncReadback(_rt, 0, _rt.width / 2, 1, _rt.height / 2, 1, 0, 1, r =>
                {
                    if (r.hasError) return;
                    var px = r.GetData<byte>();
                    Plugin.Log.LogInfo($"FSR 3 test: input centre = ({px[0] / 255f:0.000}, {px[1] / 255f:0.000}, {px[2] / 255f:0.000})");
                });
            }
            _fsrBuilds++;
            _prevVP = vp;
            _prevPos = cam.transform.position;
            _reset = false;
        }

        // a camera with nothing to draw, right after the world camera: it presents the scaled image
        private static void EnsurePresent(Camera main)
        {
            if (_present == null)
            {
                var go = new GameObject("BlockStory PresentCamera") { hideFlags = HideFlags.HideAndDontSave };
                Object.DontDestroyOnLoad(go);
                _present = go.AddComponent<Camera>();
                _present.cullingMask = 0;
                _present.clearFlags = CameraClearFlags.Nothing;
                _present.allowHDR = false;
                _present.allowMSAA = false;
                _present.useOcclusionCulling = false;
                _present.renderingPath = RenderingPath.Forward;
                _present.depthTextureMode = DepthTextureMode.None;
                _cb = new CommandBuffer { name = "BlockStory Render Scale (present)" };
                _present.AddCommandBuffer(CameraEvent.AfterEverything, _cb);
                _builtKey = null;
            }
            // between the world camera and the next camera (held item, HUD)
            float next = float.MaxValue;
            foreach (var c in Camera.allCameras)
                if (c != main && c != _present && c.depth > main.depth && c.depth < next) next = c.depth;
            float d = next == float.MaxValue ? main.depth + 1f : (main.depth + next) * 0.5f;
            if (!Mathf.Approximately(_present.depth, d)) _present.depth = d;
            _present.transform.SetPositionAndRotation(main.transform.position, main.transform.rotation);
            _present.nearClipPlane = 0.1f;
            _present.farClipPlane = 1f;
            if (!_present.enabled) _present.enabled = true;
        }

        private static void OnPreCull(Camera cam)
        {
            if (!Active) return;
            if (cam == _present)
            {
                _presentFrames++;
                if (Time.unscaledTime >= _cntNext)
                {
                    float dt = 1f + (Time.unscaledTime - _cntNext);
                    FsrCounters = _mode == 4 ? $"present {_presentFrames}/s, fsr {_fsrBuilds}/s, no-swap {_notSwapped}/s, debug view {FsrDebugView}" : "";
                    _cntNext = Time.unscaledTime + 1f;
                    _presentFrames = _fsrBuilds = _notSwapped = 0;
                }
            }
            if (cam == _main)
            {
                PrepareCamera(cam, "scale");
                if (cam.targetTexture == null && _rt != null) { cam.targetTexture = _rt; _swapped = true; }
                // (Debug) the jitter lost between our first OnPreCull and this one: put it back
                if (Temporal && _jittered && !SameJitter(cam.projectionMatrix))
                {
                    cam.projectionMatrix = _jitterProj;
                    if (_lostLogged < 3) { _lostLogged++; Plugin.Log.LogWarning("FSR 3: jitter was reset between the culling callbacks (put back)"); }
                }
            }
            else if (cam == _present && !_swapped && _mode == 4) _notSwapped++;
            else if (cam == _present && _swapped)
            {
                // the world camera is done (image effects included)
                if (_mode == 4)
                {
                    try { BuildFsrFrame(); }
                    catch (Exception e) { Plugin.Log.LogWarning("FSR 3: " + e.Message + " - turned off"); _fsrFailed = true; _cb.Clear(); _cb.Blit(_rt, BuiltinRenderTextureType.CameraTarget, _mat, 3); }
                }
                // it gets the screen and its plain projection back before any game code runs
                if (_main != null && _main.targetTexture == _rt) _main.targetTexture = null;
                if (_jittered && _main != null) { _main.ResetProjectionMatrix(); _jittered = false; }
                _swapped = false;
            }
        }

        internal static void Release()
        {
            if (_main != null && _main.targetTexture == _rt && _rt != null) _main.targetTexture = null;
            if (_jittered && _main != null) { _main.ResetProjectionMatrix(); _jittered = false; }
            _swapped = false;
            if (_present != null) { Object.Destroy(_present.gameObject); _present = null; }
            if (_cb != null) { _cb.Release(); _cb = null; }
            FreeRT(ref _rt);
            FreeRT(ref _mid);
            FreeRT(ref _mv);
            FreeRT(ref _out);
            DestroyFsr();
            _builtKey = null;
            if (Active) Plugin.Log.LogInfo("Render scale off (native resolution)");
            bool wasTemporal = Temporal;
            Active = false;
            Temporal = false;
            if (wasTemporal) PostFx.ApplyAa();
            RenderW = RenderH = 0;
            _logged = false;
        }

        private static void DestroyFsr()
        {
            if (_fsr == null) return;
            try { _fsr.Destroy(); } catch { }
            _fsr = null;
        }

        private static void Ensure(ref RenderTexture rt, int w, int h, RenderTextureFormat f, bool uav, FilterMode filter, string name)
        {
            if (rt != null && rt.IsCreated() && rt.width == w && rt.height == h && rt.format == f) return;
            FreeRT(ref rt);
            rt = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear)
            { name = name, enableRandomWrite = uav, filterMode = filter, wrapMode = TextureWrapMode.Clamp };
            rt.Create();
            _builtKey = null;
            _reset = true;
        }

        private static void FreeRT(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Object.Destroy(rt);
            rt = null;
        }
    }
}
