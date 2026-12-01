using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using UnityEngine;
using UnityEngine.Profiling;

namespace BlockStoryGraphics
{
    // "DEBUG" category (everything off by default): a performance log in a CSV file next to the BepInEx log,
    // technical details of the render state, and a small on-screen readout.
    internal static class DebugLog
    {
        internal static bool LogOn, Details, Overlay, Status;
        internal static int View;
        internal static readonly string[] ViewNames = { "Off", "Caustics", "Block Light raw | smooth", "Point Lights", "Surfaces", "Liquids",
                                                        "Sun Shadows", "Ambient Occlusion", "Game Light" };
        internal static int TextPct = 100;
        private static string _status = "";
        private static float _stNext;
        private static GUIStyle _stStyle, _benchStyle;
        internal static int IntervalSec = 5;

        private static readonly float[] Frames = new float[4096];
        private static int _count;
        private static float _start = -1f;
        private static string _path;
        private static readonly Stopwatch ModWatch = new Stopwatch();
        private static double _modMs;
        private static int _modFrames;
        // on-screen readout
        private static float _ovNext, _ovFps, _ovMs, _ovMax, _ovLow;
        private static float _ovAcc, _ovMaxAcc; private static int _ovN;
        private static GUIStyle _style;

        internal static void BeginMod() { ModWatch.Restart(); }
        internal static void EndMod() { ModWatch.Stop(); _modMs += ModWatch.Elapsed.TotalMilliseconds; _modFrames++; }

        // GPU time of the frame (Unity's FrameTimingManager; 0 when the game was built without frame timing stats)
        private static readonly FrameTiming[] Timing = new FrameTiming[1];
        private static double _gpuSum; private static int _gpuN; private static float _ovGpu;
        private static double _ovGpuSum; private static int _ovGpuN;

        private static void SampleGpu()
        {
            try
            {
                // captured once per frame by GpuBench (a second capture in the same frame comes back empty)
                if (GpuBench.LatestOk && GpuBench.Latest.gpuFrameTime > 0.0)
                {
                    _gpuSum += GpuBench.Latest.gpuFrameTime; _gpuN++;
                    _ovGpuSum += GpuBench.Latest.gpuFrameTime; _ovGpuN++;
                }
            }
            catch { }
        }

        internal static void Update()
        {
            Shader.SetGlobalFloat("_BS_DebugView", Gfx.Advanced ? Mathf.Clamp(View, 0, ViewNames.Length - 1) : 0f);
            GpuProf.Update();
            BenchTour.Update();
            GpuBench.Update();
            TestArea.Update();
            if (Status && Time.unscaledTime >= _stNext) { _stNext = Time.unscaledTime + 0.5f; _status = BuildStatus(); }
            if (Status && Input.GetKeyDown(KeyCode.F7)) Plugin.Log.LogInfo("Debug status (F7):\n" + StripTags(BuildStatus()));
            float dt = Time.unscaledDeltaTime;
            if (Overlay || LogOn) SampleGpu();
            if (Overlay)
            {
                _ovAcc += dt; _ovN++; _ovMaxAcc = Mathf.Max(_ovMaxAcc, dt);
                if (Time.unscaledTime >= _ovNext)
                {
                    _ovNext = Time.unscaledTime + 0.5f;
                    if (_ovN > 0) { _ovMs = _ovAcc / _ovN * 1000f; _ovFps = _ovN / Mathf.Max(_ovAcc, 1e-4f); _ovMax = _ovMaxAcc * 1000f; }
                    _ovGpu = _ovGpuN > 0 ? (float)(_ovGpuSum / _ovGpuN) : 0f; _ovGpuSum = 0; _ovGpuN = 0;
                    _ovAcc = 0f; _ovN = 0; _ovMaxAcc = 0f;
                }
            }
            if (!LogOn) { _start = -1f; _count = 0; return; }
            if (_start < 0f) { _start = Time.unscaledTime; _count = 0; _modMs = 0; _modFrames = 0; _gpuSum = 0; _gpuN = 0; }
            if (_count < Frames.Length) Frames[_count++] = dt;
            if (Time.unscaledTime - _start >= Mathf.Clamp(IntervalSec, 1, 60)) { Write(); _start = Time.unscaledTime; _count = 0; _modMs = 0; _modFrames = 0; _gpuSum = 0; _gpuN = 0; }
        }

        private static void Write()
        {
            try
            {
                if (_count == 0) return;
                float sum = 0f, max = 0f;
                for (int i = 0; i < _count; i++) { sum += Frames[i]; if (Frames[i] > max) max = Frames[i]; }
                var sorted = new float[_count];
                Array.Copy(Frames, sorted, _count);
                Array.Sort(sorted);
                // 1% low: the average frame rate of the slowest 1% of frames
                int n1 = Mathf.Max(1, _count / 100);
                float slow = 0f;
                for (int i = _count - n1; i < _count; i++) slow += sorted[i];
                float avgMs = sum / _count * 1000f, fps = _count / Mathf.Max(sum, 1e-4f), low1 = n1 / Mathf.Max(slow, 1e-4f);
                float p99 = sorted[Mathf.Clamp((int)(_count * 0.99f), 0, _count - 1)] * 1000f;
                double modMs = _modFrames > 0 ? _modMs / _modFrames : 0;
                string gpu = _gpuN > 0 ? (_gpuSum / _gpuN).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "n/a";

                if (_path == null)
                {
                    _path = Path.Combine(BepInEx.Paths.BepInExRootPath, "MegaGfx_performance.csv");
                    bool fresh = !File.Exists(_path);
                    File.AppendAllText(_path, "# session " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + Hardware.Gpu + " | " + Hardware.Api + Environment.NewLine);
                    File.AppendAllText(_path, "time,fps,frame_ms,frame_max_ms,frame_p99_ms,low1pct_fps,gpu_ms,mod_cpu_ms,render,api,texture_mem_mb,unity_mem_mb,mono_mb,details" + Environment.NewLine);
                    Plugin.Log.LogInfo("Performance log: " + _path);
                }
                long tex = (long)(Texture.currentTextureMemory / (1024 * 1024));
                long unity = Profiler.GetTotalAllocatedMemoryLong() / (1024 * 1024);
                long mono = Profiler.GetMonoUsedSizeLong() / (1024 * 1024);
                string det = Details ? DetailsText() : "";
                var line = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0},{1:0.0},{2:0.00},{3:0.00},{4:0.00},{5:0.0},{13},{6:0.000},\"{7}\",{8},{9},{10},{11},\"{12}\"",
                    DateTime.Now.ToString("HH:mm:ss"), fps, avgMs, max * 1000f, p99, low1, modMs, RenderScale.Describe(),
                    SystemInfo.graphicsDeviceType, tex, unity, mono, det, gpu);
                File.AppendAllText(_path, line + Environment.NewLine);
                if (Details) Plugin.Log.LogInfo($"[perf] {fps:0} fps, {avgMs:0.0} ms (max {max * 1000f:0.0}, 1% low {low1:0}), GPU {gpu} ms, mod {modMs:0.00} ms, {det}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Performance log: " + e.Message); LogOn = false; }
        }

        private static string DetailsText()
        {
            var sb = new StringBuilder();
            sb.Append("method=").Append(Temporal.Names[Temporal.Mode]);
            sb.Append(" auto=").Append(AutoQuality.Level);
            sb.Append(" clouds=").Append(CloudRenderer.Active ? "q" + CloudRenderer.EffQuality : "off");
            sb.Append(" halfResLight=").Append(AutoQuality.HalfResLighting);
            sb.Append(" msaa=").Append(QualitySettings.antiAliasing);
            sb.Append(" vsync=").Append(QualitySettings.vSyncCount).Append(" fpsCap=").Append(Application.targetFrameRate);
            sb.Append(" advanced=").Append(Gfx.Advanced);
            if (GpuProf.Enabled) sb.Append(GpuProf.Csv());
            sb.Append(GpuBench.Csv());
            return sb.ToString();
        }

        // what the mod's systems are doing right now (Debug tab: Effect Status); F7 writes it into the log
        private static string BuildStatus()
        {
            var sb = new StringBuilder();
            try
            {
                var meta = (BepInEx.BepInPlugin)Attribute.GetCustomAttribute(typeof(Plugin), typeof(BepInEx.BepInPlugin));
                var cam = Camera.main;
                sb.Append("<b>Block Story Graphics ").Append(meta != null ? meta.Version.ToString() : "?").Append("</b> · game ").Append(Application.version)
                  .Append(" · Unity ").Append(Application.unityVersion);
                sb.Append("\n").Append(SystemInfo.graphicsDeviceType).Append(" · ").Append(SystemInfo.graphicsDeviceName).Append(" · ")
                  .Append(Screen.width).Append('x').Append(Screen.height).Append(" · ").Append(RenderScale.Describe());
                sb.Append(PostFx.BrokenShaders.Length > 0 ? "\n<b>SHADERS NOT LOADED: " + PostFx.BrokenShaders + "</b>" : "\nShaders: all loaded");
                if (!Gfx.Advanced) { sb.Append("\nAdvanced Graphics is OFF: the mod's effects are off"); return sb.ToString(); }
                sb.Append("\nRender: ").Append(Temporal.Names[Temporal.Mode]).Append(" · MSAA ").Append(QualitySettings.antiAliasing).Append("x · post AA ")
                  .Append(PostFx.Aa).Append(" · HDR ").Append(cam != null && cam.allowHDR ? "on" : "off").Append(" · FPS cap ")
                  .Append(Application.targetFrameRate <= 0 ? "off" : Application.targetFrameRate.ToString()).Append(" · vsync ").Append(QualitySettings.vSyncCount)
                  .Append(" · auto quality ").Append(AutoQuality.Level);
                sb.Append("\nPost: ").Append(PostFx.Enabled ? "on" : "OFF").Append(" · bloom ").Append(PostFx.BloomOn ? "on" : "off").Append(" · ACES ").Append(PostFx.AcesOn ? "on" : "off")
                  .Append(" · AO ").Append(PostFx.SsaoOn ? "on" : "off").Append(" · DoF ").Append(PostFx.DofOn ? "on" : "off").Append(" · motion blur ").Append(PostFx.MotionOn ? "on" : "off")
                  .Append(" · clouds ").Append(CloudRenderer.Active ? "q" + CloudRenderer.EffQuality : "off");
                var day = DayTimeManager.instance;
                if (cam != null)
                {
                    var cp = cam.transform.position;
                    sb.Append("\nCamera: ").Append(cp.x.ToString("0")).Append(' ').Append(cp.y.ToString("0")).Append(' ').Append(cp.z.ToString("0"))
                      .Append(" · ").Append(Atmos.InHell ? "Hell" : Atmos.OnSurface ? "surface" : "not on the surface");
                    if (day != null) { float h = (day.time - Mathf.Floor(day.time)) * 24f; sb.Append(" · time ").Append(((int)h).ToString("00")).Append(':').Append(((int)((h - (int)h) * 60f)).ToString("00")); }
                    sb.Append(" · clouds ").Append(Weather.Overcast.ToString("0.00")).Append(" · ").Append(Weather.Kind == 1 ? "snow " : Weather.Kind == 2 ? "sand " : "rain ").Append(Weather.RainIntensity.ToString("0.00"));
                }
                if (DebugCam.Active) sb.Append("\n<b>").Append(DebugCam.Describe()).Append("</b>");
                sb.Append("\n").Append(GpuBench.Describe());
                sb.Append("\n").Append(LightVis.Describe());     // (Unity's render counters stay 0 in this game build)
                sb.Append("\n").Append(GpuBench.Last.Length > 0 ? GpuBench.Last : "Cost per effect: press F6 and stand still ~30 s (the FPS limit is lifted for the test)");
                if (TestArea.Last.Length > 0) sb.Append("\n").Append(TestArea.Last);
                if (BenchTour.Last.Length > 0) sb.Append("\n").Append(BenchTour.Last);
                sb.Append("\nVRAM ").Append(SystemInfo.graphicsMemorySize).Append(" MB, textures ")
                  .Append(Texture.currentTextureMemory / (1024 * 1024)).Append(" MB");
                sb.Append("\nVoxels: ");
                if (VoxelVolume.Ready) sb.Append(VoxelVolume.N).Append("^3, built in ").Append(VoxelVolume.LastBuildMs).Append(" ms, ")
                                         .Append((Time.unscaledTime - VoxelVolume.LastUpload).ToString("0")).Append(" s ago, upload ")
                                         .Append(VoxelVolume.UploadFrames).Append(" frames (max ").Append(VoxelVolume.UploadMaxMs.ToString("0.0")).Append(" ms/frame)")
                                         .Append(" · rebuilds ").Append(VoxelVolume.Builds).Append(", skipped ").Append(VoxelVolume.FarChunkLoads).Append(" far chunk loads");
                else sb.Append("not ready");
                sb.Append("\nLight blocks: ").Append(VoxelVolume.Emitters.Count).Append(" near, ").Append(LightSources.Shown)
                  .Append(ChunkRelight.Count > 0 ? " · chunks relit after " + ChunkRelight.Count + " light edits" : "")
                  .Append(" lit (").Append(LightSources.ShadowedNow).Append(" with shadows)").Append(LightSources.Enabled ? "" : " - point lights OFF");
                if (cam != null && LightSources.Shown > 0) sb.Append("\n  ").Append(LightSources.Describe(cam.transform.position, 6));
                if (VoxelVolume.BulkList.Count > 0)
                {
                    sb.Append("\nGame light only: ");
                    for (int i = 0; i < VoxelVolume.BulkList.Count && i < 6; i++) sb.Append(i > 0 ? ", " : "").Append(VoxelVolume.BulkList[i]);
                    if (VoxelVolume.BulkList.Count > 6) sb.Append(" +").Append(VoxelVolume.BulkList.Count - 6);
                }
                float ck = Sky.CausticNow;
                sb.Append("\nCaustics: ").Append(!Sky.CausticsOn ? "OFF" : ck > 0.002f ? "sun " + ck.ToString("0.00") : ck < -0.002f ? "moon " + (-ck).ToString("0.00") : "none now (night / clouds)");
                sb.Append(" · under-water pass: ").Append(Liquids.Attached ? "ON" : "off (" + Liquids.Why + ")");
                sb.Append(" · camera ").Append(Atmos.Current.underwater ? "UNDER" : "above").Append(" water");
                sb.Append("\nLiquids: ").Append(Liquids.On ? "living" : "plain").Append(" · lower water: ").Append(LowWater.Enabled ? "on (new chunks)" : "off")
                  .Append(" · water around: ").Append(VoxelVolume.HasWater ? "yes" : "no");
                sb.Append("\nGround: borders ").Append(Ground.BlendOn ? (Ground.Style > 0 ? "soft" : "pixel") : "off").Append(" · wet ").Append(Ground.WetOn ? "on" : "off")
                  .Append(" · block light smoothing on (< 45 blocks)");
                sb.Append("\n").Append(LookingAt());
                sb.Append("\nDebug view: ").Append(ViewNames[Mathf.Clamp(View, 0, ViewNames.Length - 1)]);
                sb.Append("\nKeys: F5 cost test at 60 FPS · F6 cost test · Ctrl+F6 build the test area (world seed 'flat') · Shift+F5 tour at 60 FPS · Shift+F6 benchmark tour · Ctrl+Shift+F6 tour + costs · F7 status into the log").Append(DebugCam.Allowed ? " · F8 / Insert free camera" : " · free camera: tick it in the Debug tab").Append(" · F9 photo mode");
            }
            catch (Exception e) { sb.Append("\nstatus: ").Append(e.Message); }
            return sb.ToString();
        }

        // the block under the crosshair: what it is, the game's light in front of it, how the mod treats it as a light
        private static string LookingAt()
        {
            var cam = Camera.main;
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            if (cam == null || world == null) return "Looking at: -";
            Vector3 o = cam.transform.position, d = cam.transform.forward;
            int x = Mathf.FloorToInt(o.x), y = Mathf.FloorToInt(o.y), z = Mathf.FloorToInt(o.z);
            int sx = d.x >= 0 ? 1 : -1, sy = d.y >= 0 ? 1 : -1, sz = d.z >= 0 ? 1 : -1;
            float dx = Mathf.Abs(1f / (Mathf.Abs(d.x) < 1e-6f ? 1e-6f : d.x)), dy = Mathf.Abs(1f / (Mathf.Abs(d.y) < 1e-6f ? 1e-6f : d.y)), dz = Mathf.Abs(1f / (Mathf.Abs(d.z) < 1e-6f ? 1e-6f : d.z));
            float mx = (sx > 0 ? x + 1 - o.x : o.x - x) * dx, my = (sy > 0 ? y + 1 - o.y : o.y - y) * dy, mz = (sz > 0 ? z + 1 - o.z : o.z - z) * dz;
            string through = null;
            for (int i = 0; i < 400; i++)
            {
                int px = x, py = y, pz = z;
                float tt;
                if (mx < my && mx < mz) { tt = mx; x += sx; mx += dx; } else if (my < mz) { tt = my; y += sy; my += dy; } else { tt = mz; z += sz; mz += dz; }
                if (tt > 96f) break;
                var b = world[new Vector3i(x, y, z)];
                if (b.id == 0) continue;
                var bt = BlockTypes.GetBlockType(b.id);
                if (bt == null || bt.air || !bt.visible) continue;
                if (bt.liquid) { if (through == null) through = bt.name; continue; }
                var front = world[new Vector3i(px, py, pz)];
                var e = VoxelVolume.EmitOf(b.id);
                var sb = new StringBuilder();
                sb.Append("Looking at: <b>").Append(bt.name).Append("</b> (id ").Append(b.id).Append(", data ").Append(b.data).Append(") at ")
                  .Append(x).Append(' ').Append(y).Append(' ').Append(z).Append(", ").Append(tt.ToString("0.0")).Append(" m");
                if (through != null) sb.Append(", through ").Append(through);
                sb.Append("\n  game light in front: R").Append(front.light.R).Append(" G").Append(front.light.G).Append(" B").Append(front.light.B)
                  .Append(" sky ").Append(front.light.S).Append(" · shape ").Append(bt.shape).Append(" · voxel ").Append(VoxelVolume.Classify(b.id));
                sb.Append("\n  as a light: ");
                if (!e.on) sb.Append("no");
                else sb.Append(VoxelVolume.Bulk[b.id] ? "game light only (too many around)" : "point light").Append(e.cube ? ", glowing cube" : "")
                       .Append(e.lava ? ", lava" : "").Append(", radius ").Append(e.radius.ToString("0.0")).Append(", strength ").Append(e.intensity.ToString("0.00"));
                return sb.ToString();
            }
            return "Looking at: nothing within 96 m" + (through != null ? " (through " + through + ")" : "");
        }

        internal static void OnGUI()
        {
            string prog = BenchTour.Running ? BenchTour.Progress + (GpuBench.Running ? "\n" + GpuBench.Progress : "") : GpuBench.Running ? GpuBench.Progress : "";
            if (prog.Length > 0)
            {
                float kb = Mathf.Clamp(TextPct, 50, 250) / 100f;
                if (_benchStyle == null) _benchStyle = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true };
                _benchStyle.fontSize = Mathf.Max(10, Mathf.RoundToInt(Screen.height / 50f * kb));
                var rb = new Rect(Screen.width * 0.2f, Screen.height * 0.04f, Screen.width * 0.6f, Screen.height * 0.08f);
                var sb2 = rb; sb2.x += 2; sb2.y += 2;
                var cb = GUI.color;
                rb.height *= 2f; sb2.height *= 2f;
                GUI.color = Color.black; GUI.Label(sb2, prog, _benchStyle);
                GUI.color = new Color(1f, 0.85f, 0.3f); GUI.Label(rb, prog, _benchStyle);
                GUI.color = cb;
            }
            if (Status && _status.Length > 0)
            {
                float k = Mathf.Clamp(TextPct, 50, 250) / 100f;
                if (_stStyle == null) _stStyle = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
                _stStyle.fontSize = Mathf.Max(8, Mathf.RoundToInt(Screen.height / 80f * k));
                // on the left: the settings menu covers the right side
                var rs = new Rect(12, Screen.height * 0.12f, Mathf.Min(Screen.width * 0.45f, 560f * k), Screen.height * 0.8f);
                var sh = rs; sh.x += 1; sh.y += 1;
                var c0 = GUI.color;
                GUI.color = Color.black; GUI.Label(sh, StripTags(_status), _stStyle);
                GUI.color = new Color(0.7f, 0.95f, 1f); GUI.Label(rs, _status, _stStyle);
                GUI.color = c0;
            }
            if (!Overlay) return;
            float ko = Mathf.Clamp(TextPct, 50, 250) / 100f;
            if (_style == null) _style = new GUIStyle(GUI.skin.label) { richText = true };
            _style.fontSize = Mathf.Max(9, Mathf.RoundToInt(Screen.height / 70f * ko));
            string text = $"<b>{_ovFps:0} FPS</b>  {_ovMs:0.0} ms (max {_ovMax:0.0}){(_ovGpu > 0f ? $"  GPU {_ovGpu:0.0} ms" : "")}\n{RenderScale.Describe()}\n{SystemInfo.graphicsDeviceType} · {Temporal.Names[Temporal.Mode]}";
            if (RenderScale.FsrCounters.Length > 0) text += "\n" + RenderScale.FsrCounters;
            var r = new Rect(Screen.width - 460f * ko - 10f, Screen.height * 0.12f, 450f * ko, 110f * ko);
            var shadow = r; shadow.x += 1; shadow.y += 1;
            var c = GUI.color;
            GUI.color = Color.black; GUI.Label(shadow, StripTags(text), _style);
            GUI.color = new Color(0.85f, 1f, 0.6f); GUI.Label(r, text, _style);
            GUI.color = c;
        }

        private static string StripTags(string s) => s.Replace("<b>", "").Replace("</b>", "");
    }

    // Debug free camera (Debug tab: Free Camera, F8): flies away from the player while the game keeps running (the
    // photo mode on F9 pauses it and hides the HUD). WASD, Space / Left Ctrl up and down, Shift faster, the mouse wheel
    // sets the speed. The pose goes in at Application.onBeforeRender - after every LateUpdate, before any camera
    // culls - so the helper cameras (scene depth, clouds) render the same view. The player is put back where it was
    // every frame (clicks still act where the camera looks).
    internal static class DebugCam
    {
        internal static bool Allowed;
        internal static bool Active { get; private set; }
        // the benchmark flies the camera (BenchTour): no mouse / keys, allowed without the Debug tick
        internal static bool Scripted;
        internal static void Pose(Vector3 pos, float yaw, float pitch)
        {
            if (!Active) Enter();
            if (!Active) return;
            _pos = pos; _yaw = yaw; _pitch = Mathf.Clamp(pitch, -89f, 89f);
            _rot = Quaternion.Euler(_pitch, _yaw, 0f);
        }
        internal static float Speed = 8f;
        private static Camera _cam;
        private static Transform _player;
        private static Vector3 _pos, _playerPos, _savedLocalPos;
        private static Quaternion _rot, _savedLocalRot;
        private static float _yaw, _pitch;
        private static bool _hooked;

        internal static void Update()
        {
            if (Active && ((!Allowed && !Scripted) || !Gfx.Advanced || PhotoMode.Active)) Exit();
            if (Scripted) return;
            // F8 may never reach the game (laptop Fn keys, overlay tools): Insert does the same
            if (Allowed && Gfx.Advanced && !PhotoMode.Active && (Input.GetKeyDown(KeyCode.F8) || Input.GetKeyDown(KeyCode.Insert)))
            { if (Active) Exit(); else Enter(); }
            if (!Active) return;
            if (_cam == null) { Exit(); return; }
            float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
            if (Cursor.lockState == CursorLockMode.Locked || !Cursor.visible)
            {
                _yaw += Input.GetAxisRaw("Mouse X") * 2.2f;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxisRaw("Mouse Y") * 2.2f, -89f, 89f);
            }
            _rot = Quaternion.Euler(_pitch, _yaw, 0f);
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(wheel) > 0.001f) Speed = Mathf.Clamp(Speed * (1f + wheel * 1.5f), 1f, 200f);
            float sp = Speed * (Input.GetKey(KeyCode.LeftShift) ? 4f : 1f) * dt;
            Vector3 mv = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) mv += _rot * Vector3.forward;
            if (Input.GetKey(KeyCode.S)) mv -= _rot * Vector3.forward;
            if (Input.GetKey(KeyCode.D)) mv += _rot * Vector3.right;
            if (Input.GetKey(KeyCode.A)) mv -= _rot * Vector3.right;
            if (Input.GetKey(KeyCode.Space)) mv += Vector3.up;
            if (Input.GetKey(KeyCode.LeftControl)) mv -= Vector3.up;
            _pos += mv * sp;
        }

        private static void Apply()
        {
            if (!Active || _cam == null) return;
            if (_player != null) _player.position = _playerPos;
            _cam.transform.SetPositionAndRotation(_pos, _rot);
        }

        private static void Enter()
        {
            _cam = Camera.main;
            if (_cam == null) return;
            if (!_hooked) { Application.onBeforeRender += Apply; _hooked = true; }
            var ct = _cam.transform;
            _savedLocalPos = ct.localPosition;
            _savedLocalRot = ct.localRotation;
            _pos = ct.position;
            _rot = ct.rotation;
            var e = _rot.eulerAngles;
            _yaw = e.y; _pitch = e.x > 180f ? e.x - 360f : e.x;
            _player = ct.root != ct ? ct.root : null;
            _playerPos = _player != null ? _player.position : Vector3.zero;
            Active = true;
            Plugin.Log.LogInfo("Debug free camera on (F8)" + (_player != null ? ", player '" + _player.name + "' held in place" : ""));
        }

        internal static void Exit()
        {
            if (!Active) return;
            Active = false;
            if (_cam != null) { _cam.transform.localPosition = _savedLocalPos; _cam.transform.localRotation = _savedLocalRot; }
            _cam = null;
            _player = null;
            Plugin.Log.LogInfo("Debug free camera off");
        }

        internal static string Describe() => Active ? $"FREE CAMERA (F8 to leave) · speed {Speed:0} (mouse wheel) · {_pos.x:0} {_pos.y:0} {_pos.z:0}" : "";
    }
}
