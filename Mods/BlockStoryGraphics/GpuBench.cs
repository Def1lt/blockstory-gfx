using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Profiling;
using UnityEngine;

namespace BlockStoryGraphics
{
    // Cost of every effect (Debug: Effect Status on, F6). The game is a release build: Unity's per-pass GPU samples stay
    // empty there (4.27.2 showed "no data"); FrameTimingManager gives the whole frame: GPU, render thread, main thread.
    // So each effect that is on is turned off for a moment and the frame with / without it is compared (medians of 40
    // frames; the "with" is measured right before every "without", so slow changes of the scene cancel out).
    // 4.28.0 compared only the GPU time and got ~0 for everything, even for MSAA and the whole voxel lighting: the frame
    // is not limited by the GPU there. Now the real frame time and both CPU threads are compared too, a check step
    // (render scale 50 %) shows whether the GPU matters at all, and the readout names what limits the frame.
    // The player must stand still meanwhile. Nothing is saved: the settings go back through the receivers the menu uses.
    internal static class GpuBench
    {
        // apply: a switch of the mod itself instead of a menu receiver; saving: an optimisation (shown as "saves")
        private struct Step { public string label, fn; public bool isInt, saving; public int off, orig; public Action<int> apply; }
        private struct Res { public string label; public float gpu, frame, render, main, mhzOn, mhzOff; }

        // (label, toggle key): measured when the toggle is on
        private static readonly (string label, string key)[] ToggleSteps =
        {
            ("sun shadows", Opt.KSunShadows),
            ("voxel AO", Opt.KSsao),
            ("screen AO", Opt.KScreenAo),
            ("character shadows", Opt.KCharShadows),
            ("light blocks", Opt.KLightBlocks),
            ("reflections", Opt.KRefl),
            ("wet surfaces", Opt.KWet),
            ("caustics", Opt.KCaustics),
            ("living liquids", Opt.KLiquids),
            ("ground borders", Opt.KGroundBlend),
            ("wet ground", Opt.KWetGround),
            ("seam fix", Opt.KSeams),
            ("block relief", Opt.KRelief),
            ("volumetric clouds", Opt.KClouds),
            ("cloud shadows", Opt.KCloudShadows),
            ("light shafts", Opt.KShafts),
            ("god rays", Opt.KGodRays),
            ("valley fog", Opt.KValleyFog),
            ("shader rain", Opt.KShaderRain),
            ("night sky", Opt.KStars),
            ("bloom", Opt.KBloom),
            ("DoF", Opt.KDof),
            ("motion blur", Opt.KMotion),
        };
        // (label, slider key, value meaning "off")
        private static readonly (string label, string key, int off)[] SliderSteps =
        {
            ("post AA", Opt.KPostAa, 0),
            ("MSAA", Opt.KMsaa, 0),
        };

        // 4.28.2 measured 40 frames (~0.4 s): +-0.3 ms of noise; now ~0.8 s per phase
        private const int SettleOn = 15, SettleOff = 30, Measure = 80;
        private static readonly List<Step> Plan = new List<Step>();
        private static readonly List<float> SGpu = new List<float>(96), SFrame = new List<float>(96), SRender = new List<float>(96), SMain = new List<float>(96), SMhz = new List<float>(96);
        internal static string Place = "";           // set by the benchmark tour
        private static readonly List<Res> Results = new List<Res>();
        private static readonly FrameTiming[] Timing = new FrameTiming[1];
        private static int _step = -1, _phase, _frames, _guard;
        private static Res _with, _withSum;
        private static int _withN;
        private static Vector3 _camPos, _camFwd;
        private static bool _moved;
        // F5 uses the same sampling plan at 60 FPS; F6 and scripted cost tests run uncapped.
        private static int _testCap;
        private static string TestKey => _testCap > 0 ? "F5" : "F6";
        private static int _savedCap = int.MinValue, _savedVsync = -1;

        internal static bool Running => _step >= 0;
        internal static string Last = "";            // result for the status readout
        internal static string Progress = "";        // shown on screen while it runs

        // ---------------------------------------------------------------- frame timing, captured once per frame
        internal static FrameTiming Latest;
        internal static bool LatestOk;
        private static float _eGpu, _eRender, _eMain, _eWait, _eFrame;

        private static void Capture()
        {
            LatestOk = false;
            try
            {
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, Timing) > 0) { Latest = Timing[0]; LatestOk = Latest.cpuFrameTime > 0.0 || Latest.gpuFrameTime > 0.0; }
            }
            catch { }
            if (!LatestOk) return;
            const float k = 0.05f;
            _eGpu = Ema(_eGpu, (float)Latest.gpuFrameTime, k);
            _eRender = Ema(_eRender, (float)Latest.cpuRenderThreadFrameTime, k);
            _eMain = Ema(_eMain, (float)Latest.cpuMainThreadFrameTime, k);
            _eWait = Ema(_eWait, (float)Latest.cpuMainThreadPresentWaitTime, k);
            _eFrame = Ema(_eFrame, (float)Latest.cpuFrameTime, k);
        }
        private static float Ema(float e, float v, float k) => v <= 0f ? e : e <= 0f ? v : e + (v - e) * k;

        // what limits the frame (status readout)
        internal static string Describe()
        {
            if (_eFrame <= 0f && _eGpu <= 0f) return "Frame timing: not available";
            // the main thread's time does not include its wait for the frame to be shown (main + wait = frame)
            float mainWork = _eMain;
            int cap = Application.targetFrameRate;
            string lim;
            if (cap > 0 && _eFrame > 0.95f * 1000f / cap && _eWait > 1.5f) lim = $"the FPS LIMIT ({cap}) - the hardware has time to spare";
            else if (QualitySettings.vSyncCount > 0 && _eWait > 1.5f) lim = "V-SYNC";
            else lim = _eGpu >= _eRender && _eGpu >= mainWork ? "GPU" : _eRender >= mainWork ? "RENDER THREAD (CPU: draw calls)" : "MAIN THREAD (CPU: game logic)";
            return $"Frame {_eFrame:0.0} ms: main thread {_eMain:0.0} (waits {_eWait:0.0}) · render thread {_eRender:0.0} · GPU {_eGpu:0.0} → limited by {lim}";
        }
        // draw calls / triangles of the frame (Unity's render counters, they work in release builds)
        private static ProfilerRecorder _dc, _sp, _tri, _vtx;
        private static bool _recTried;
        private static void Recorders()
        {
            if (_recTried) return;
            _recTried = true;
            try
            {
                _dc = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
                _sp = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
                _tri = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
                _vtx = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count");
            }
            catch (Exception e) { Plugin.Log.LogInfo("Render counters: " + e.Message); }
        }
        internal static long DrawCalls { get { Recorders(); return _dc.Valid ? _dc.LastValue : 0; } }
        internal static long Triangles { get { Recorders(); return _tri.Valid ? _tri.LastValue : 0; } }
        internal static string SceneStats()
        {
            Recorders();
            if (!_dc.Valid || _dc.LastValue <= 0) return "Scene: render counters not available";
            long sp = _sp.Valid ? _sp.LastValue : 0, vtx = _vtx.Valid ? _vtx.LastValue : 0;
            return "Scene per frame (all cameras): " + _dc.LastValue + " draw calls, " + sp + " set-pass, "
                   + (_tri.LastValue / 1e6).ToString("0.00") + " M triangles, " + (vtx / 1e6).ToString("0.00") + " M vertices";
        }

        internal static string Csv()
            => string.Format(System.Globalization.CultureInfo.InvariantCulture, " main_ms={0:0.00} main_wait_ms={1:0.00} render_thread_ms={2:0.00} gpu_ms={3:0.00}", _eMain, _eWait, _eRender, _eGpu);

        internal static void Update()
        {
            if (DebugLog.Status || DebugLog.Overlay || DebugLog.LogOn || Running || BenchTour.Running) Capture();
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);   // Ctrl+F6: test area
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);      // Shift+F6: tour
            if (DebugLog.Status && !ctrl && !shift && !BenchTour.Running && !BenchTour.ConsumedF6)
            {
                bool f5 = Input.GetKeyDown(KeyCode.F5);
                if (f5 || Input.GetKeyDown(KeyCode.F6))
                {
                    if (Running) { Abort(f5 ? "cancelled (F5)" : "cancelled (F6)"); return; }
                    Place = "";
                    Begin(f5 ? 60 : -1);
                }
            }
            if (!Running) return;
            var cam = Camera.main;
            if (cam == null || Gfx.Instance == null || !Gfx.Advanced) { Abort("the camera or the world went away"); return; }
            // in the benchmark tour the free camera holds the pose (the game moves the camera back to the player between frames)
            if (Place.Length == 0 && ((cam.transform.position - _camPos).sqrMagnitude > 0.25f || Vector3.Dot(cam.transform.forward, _camFwd) < 0.999f)) _moved = true;
            if (++_guard > 30000) { Abort("took too long"); return; }

            var s = Plan[_step];
            Progress = $"GPU cost test {(_testCap > 0 ? "(60 FPS) " : "")}{_step + 1}/{Plan.Count}: {s.label} {(_phase >= 2 ? "OFF" : "on")} - stand still ({TestKey} cancels)";
            switch (_phase)
            {
                case 0:
                    if (++_frames >= SettleOn) { _phase = 1; _frames = 0; ClearSamples(); }
                    break;
                case 1:
                    if (Sample())
                    {
                        _with = Medians();
                        _withSum.gpu += _with.gpu; _withSum.frame += _with.frame; _withSum.render += _with.render; _withSum.main += _with.main; _withN++;
                        Set(s, s.off);
                        _phase = 2; _frames = 0;
                    }
                    break;
                case 2:
                    if (++_frames >= SettleOff) { _phase = 3; _frames = 0; ClearSamples(); }
                    break;
                case 3:
                    if (Sample())
                    {
                        var w = Medians();
                        // an optimisation: the frame with it is faster, the saving is "without - with"
                        float sg = s.saving ? -1f : 1f;
                        Results.Add(new Res
                        {
                            label = s.saving ? "SAVED by " + s.label : s.label,
                            gpu = sg * (_with.gpu - w.gpu), frame = sg * (_with.frame - w.frame),
                            render = sg * (_with.render - w.render), main = sg * (_with.main - w.main),
                            mhzOn = _with.mhzOn, mhzOff = w.mhzOn,
                        });
                        Set(s, s.orig);
                        _step++; _phase = 0; _frames = 0;
                        if (_step >= Plan.Count) Finish();
                    }
                    break;
            }
        }

        private static void ClearSamples() { SGpu.Clear(); SFrame.Clear(); SRender.Clear(); SMain.Clear(); SMhz.Clear(); }

        // true when enough frames are in
        private static bool Sample()
        {
            SFrame.Add(Time.unscaledDeltaTime * 1000f);
            if (NvSmi.Have) SMhz.Add(NvSmi.Mhz);
            if (LatestOk)
            {
                if (Latest.gpuFrameTime > 0.0) SGpu.Add((float)Latest.gpuFrameTime);
                if (Latest.cpuRenderThreadFrameTime > 0.0) SRender.Add((float)Latest.cpuRenderThreadFrameTime);
                if (Latest.cpuMainThreadFrameTime > 0.0) SMain.Add((float)Latest.cpuMainThreadFrameTime);
            }
            return SFrame.Count >= Measure;
        }

        private static float Median(List<float> l)
        {
            if (l.Count == 0) return 0f;
            l.Sort();
            return l[l.Count / 2];
        }
        private static Res Medians() => new Res { gpu = Median(SGpu), frame = Median(SFrame), render = Median(SRender), main = Median(SMain), mhzOn = Median(SMhz) };
        internal static bool BeginScripted(string place) { Place = place; Begin(); return Running; }

        private static void Set(Step s, int v)
        {
            try
            {
                if (s.apply != null) { s.apply(v); return; }
                if (s.isInt) Gfx.Instance.SendMessage(s.fn, v, SendMessageOptions.RequireReceiver);
                else Gfx.Instance.SendMessage(s.fn, v != 0, SendMessageOptions.RequireReceiver);
                PostFx.Apply();
            }
            catch (Exception e) { Plugin.Log.LogWarning("GPU cost test: " + s.label + ": " + e.Message); }
        }

        private static void Begin(int cap = -1)
        {
            var cam = Camera.main;
            if (cam == null || Gfx.Instance == null) return;
            Plan.Clear(); Results.Clear();
            foreach (var (label, key) in ToggleSteps)
            {
                string fn = null; bool def = false;
                foreach (var t in Opt.Toggles) if (t.key == key) { fn = t.fn; def = t.def; break; }
                if (fn == null || PlayerPrefs.GetInt(key, def ? 1 : 0) == 0) continue;
                Plan.Add(new Step { label = label, fn = fn, isInt = false, off = 0, orig = 1 });
            }
            foreach (var (label, key, off) in SliderSteps)
            {
                foreach (var sl in Opt.Sliders)
                {
                    if (sl.key != key) continue;
                    int cur = Mathf.Clamp(PlayerPrefs.GetInt(key, sl.def), sl.min, sl.max);
                    if (cur != off) Plan.Add(new Step { label = label, fn = sl.fn, isInt = true, off = off, orig = cur });
                    break;
                }
            }
            // the optimisation of 4.28: rays skip the empty air above the land (1 = skip on, as normal)
            if (VoxelVolume.SkipAir && PlayerPrefs.GetInt(Opt.KSunShadows, 1) != 0)
                Plan.Add(new Step { label = "air skip in shadow rays", saving = true, off = 0, orig = 1,
                                    apply = v => Shader.SetGlobalFloat("_BS_TopMaxOn", v != 0 ? 1f : 0f) });
            // 4.29: the light visibility cache
            if (LightVis.Enabled && PlayerPrefs.GetInt(Opt.KLightBlocks, 1) != 0)
                Plan.Add(new Step { label = "light cache", saving = true, off = 0, orig = 1, apply = v => LightVis.Enabled = v != 0 });
            // the two big passes of the voxel lighting on their own (4.29.0: the lighting without the light blocks
            // still cost 2.2..3.3 ms of the frame)
            if (SceneDepth.Enabled)
            {
                Plan.Add(new Step { label = "lighting: shadows + AO pass", off = 0, orig = 1, apply = v => VoxelLightingRenderer.DbgSkipLight = v == 0 });
                Plan.Add(new Step { label = "lighting: local lights (pass 11)", off = 0, orig = 1, apply = v => VoxelLightingRenderer.DbgSkipPointLights = v == 0 });
                Plan.Add(new Step { label = "lighting: composite pass", off = 0, orig = 1, apply = v => VoxelLightingRenderer.DbgSkipComposite = v == 0 });
            }
            // a setting that is off: what turning it on would save
            if (!AutoQuality.HalfResLighting)
                Plan.Add(new Step { label = "half-res lighting would save", fn = "MegaGfx_HalfRes", isInt = false, off = 1, orig = 0 });
            // drawing the scene a second time for the G-buffer (the last frame's G-buffer is used meanwhile)
            if (SceneDepth.Enabled)
                Plan.Add(new Step { label = "G-buffer render (scene again)", off = 0, orig = 1, apply = v => SceneDepth.SkipRender = v == 0 });
            // check: a quarter of the pixels must make the GPU much faster; if the frame stays the same, the GPU is
            // not what limits it
            foreach (var sl in Opt.Sliders)
                if (sl.key == Opt.KRenderScale)
                {
                    int cur = Mathf.Clamp(PlayerPrefs.GetInt(sl.key, sl.def), sl.min, sl.max);
                    if (cur > 50) Plan.Add(new Step { label = "CHECK render scale 50%", fn = sl.fn, isInt = true, off = 50, orig = cur });
                    break;
                }
            // last: the helper camera (G-buffer) - without it all of the voxel lighting is off too
            if (SceneDepth.Enabled) Plan.Add(new Step { label = "G-buffer + all voxel lighting", fn = "MegaGfx_Depth", isInt = false, off = 0, orig = 1 });
            // and the whole post-processing of the mod (voxel lighting, clouds, bloom, ...): the mod's total cost
            if (PostFx.Enabled) Plan.Add(new Step { label = "ALL post-processing", fn = "MegaGfx_Post", isInt = false, off = 0, orig = 1 });
            if (Plan.Count == 0) return;
            _savedCap = Application.targetFrameRate; _savedVsync = QualitySettings.vSyncCount;
            QualitySettings.vSyncCount = 0;
            _testCap = cap;
            Application.targetFrameRate = cap;
            _step = 0; _phase = 0; _frames = 0; _guard = 0; _withSum = default; _withN = 0; _moved = false;
            _camPos = cam.transform.position; _camFwd = cam.transform.forward;
            Last = "";
            NvSmi.Acquire();
            Plugin.Log.LogInfo($"GPU cost test started: {Plan.Count} steps" + (Place.Length > 0 ? " at " + Place : ""));
        }

        internal static void Stop(string why) { if (Running) Abort(why); }

        private static void Abort(string why)
        {
            // put back the setting of the step that is off right now
            if (_step >= 0 && _step < Plan.Count && _phase >= 2) Set(Plan[_step], Plan[_step].orig);
            _step = -1; Progress = "";
            RestoreCap();
            NvSmi.Release();
            Last = "GPU cost test stopped: " + why;
            Plugin.Log.LogInfo(Last);
        }

        private static string ModVersion()
        {
            var meta = (BepInEx.BepInPlugin)Attribute.GetCustomAttribute(typeof(Plugin), typeof(BepInEx.BepInPlugin));
            return meta != null ? meta.Version.ToString() : "?";
        }

        private static string F(float v) => v.ToString("+0.00;-0.00;0.00", System.Globalization.CultureInfo.InvariantCulture).PadLeft(7);

        private static void RestoreCap()
        {
            if (_savedCap == int.MinValue) return;
            Application.targetFrameRate = _savedCap;
            if (_savedVsync >= 0) QualitySettings.vSyncCount = _savedVsync;
            _savedCap = int.MinValue; _savedVsync = -1;
        }

        private static void Finish()
        {
            _step = -1; Progress = "";
            int capWas = _savedCap;
            RestoreCap();
            NvSmi.Release();
            // the frame time is what the player gets; the GPU time of the game (D3D12) did not even follow the render
            // scale in 4.28.1, it is only listed
            Results.Sort((a, b) => b.frame.CompareTo(a.frame));
            int n = Mathf.Max(1, _withN);
            var avg = new Res { gpu = _withSum.gpu / n, frame = _withSum.frame / n, render = _withSum.render / n, main = _withSum.main / n };
            var sb = new StringBuilder();
            sb.Append("Cost test (").Append(TestKey).Append(", ms of frame / GPU): frame ").Append(avg.frame.ToString("0.0")).Append(" / GPU ").Append(avg.gpu.ToString("0.0"));
            int shown = 0;
            foreach (var r in Results)
            {
                if (shown++ >= 8) break;
                sb.Append(" · ").Append(r.label).Append(' ').Append(r.frame.ToString("0.0")).Append('/').Append(r.gpu.ToString("0.0"));
            }
            if (_moved) sb.Append(" · <b>the camera moved: numbers unreliable</b>");
            sb.Append(" (full table in the log)");
            Last = sb.ToString();

            var log = new StringBuilder();
            log.Append("GPU cost test ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" (")
               .Append(Screen.width).Append('x').Append(Screen.height).Append(", ").Append(RenderScale.Describe()).Append(", ")
               .Append(Temporal.Names[Temporal.Mode]).Append(", MSAA ").Append(QualitySettings.antiAliasing).Append("x, camera ")
               .Append(_camPos.ToString("0")).Append(Place.Length > 0 ? ", place " + Place : "").Append(_moved ? ", MOVED" : "")
               .Append(_testCap > 0 ? ", FPS limit 60" : ", FPS limit off").Append(" for the test (was ").Append(capWas).Append(')').Append(", seed ").Append(TerrainLoader.instance != null ? TerrainLoader.instance.Seed ?? "?" : "?").Append(")\n")
               .Append("  with everything on: frame ").Append(avg.frame.ToString("0.00")).Append(" ms, GPU ").Append(avg.gpu.ToString("0.00"))
               .Append(", render thread ").Append(avg.render.ToString("0.00")).Append(", main thread ").Append(avg.main.ToString("0.00")).Append('\n')
               .Append("  ").Append("effect (saving when off)".PadRight(32)).Append("  frame    GPU  render   main   GPU MHz on > off\n");
            foreach (var r in Results)
                log.Append("  ").Append(r.label.PadRight(32)).Append(F(r.frame)).Append(F(r.gpu)).Append(F(r.render)).Append(F(r.main))
                   .Append(r.mhzOn > 0f ? "   " + r.mhzOn.ToString("0").PadLeft(5) + " > " + r.mhzOff.ToString("0") : "").Append('\n');
            Plugin.Log.LogInfo(log.ToString());
            try
            {
                // every test is kept here (Player.log starts anew with every game start)
                File.AppendAllText(Path.Combine(BepInEx.Paths.BepInExRootPath, "MegaGfx_gpucost.txt"),
                    "Block Story Graphics " + ModVersion() + "\n" + log + "\n");
            }
            catch (Exception e) { Plugin.Log.LogWarning("GPU cost test file: " + e.Message); }
        }
    }
}
