using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace BlockStoryGraphics
{
    // Benchmark tour through the test area (TestArea.cs, world seed "flat"); Debug: Effect Status on.
    //   Shift+F6        the camera flies to fixed places and looks at fixed points; at each place it goes through
    //                   noon (clear), evening, night and rain (time of day held, the mod's weather set) and measures
    //                   the frame (average and 1% low fps, CPU threads, GPU clock / power / load from nvidia-smi);
    //                   the centre place also turns the camera once around
    //   Ctrl+Shift+F6   the same, plus the cost of every effect (GpuBench) at noon in the overview, by the pool, in
    //                   the house and in the cave
    //   Shift+F5        the 32-part tour at 60 FPS for power comparisons
    //   F6 while running: stop. V-sync is lifted while it runs; time, weather, camera and the limit
    //   go back afterwards. Results: the status line, Player.log and BepInEx\MegaGfx_benchmark.txt (kept).
    internal static class BenchTour
    {
        private struct View { public string name; public Vector3 pos, look; public bool spin, cost; }
        private struct Cond { public string name; public float hour, rain, overcast; }
        private struct Seg { public int view, cond; public bool cost; }
        private struct Res
        {
            public string view, cond;
            public float fps, low1, frame, main, render, mhz, watts, util, temp, mtri;
            public long dc;
            public int reasons;
        }

        // places, relative to the corner of the test area (x, ground, z); see TestArea for what stands where
        private static readonly View[] Views =
        {
            new View { name = "overview",        pos = new Vector3(-6f, 12f, -6f),     look = new Vector3(24f, 0f, 24f), cost = true },
            new View { name = "pool",            pos = new Vector3(10.5f, 3.5f, 20.5f), look = new Vector3(10f, -3f, 9f), cost = true },
            new View { name = "under water",     pos = new Vector3(9.5f, -2.5f, 7f),    look = new Vector3(10f, -4f, 14f) },
            new View { name = "ground + tower",  pos = new Vector3(26f, 5f, 34f),       look = new Vector3(24f, 0f, 18f) },
            new View { name = "ore wall",        pos = new Vector3(12f, 1.6f, 25f),     look = new Vector3(12f, 1.5f, 30f) },
            new View { name = "house",           pos = new Vector3(31.5f, 1.6f, 25.5f), look = new Vector3(38f, 0.5f, 31f), cost = true },
            new View { name = "cave",            pos = new Vector3(12.5f, 1.6f, 36.5f), look = new Vector3(14f, 0f, 43f), cost = true },
            new View { name = "centre (spin)",   pos = new Vector3(24f, 6f, 21f),       look = new Vector3(34f, 2f, 21f), spin = true },
        };
        private static readonly Cond[] Conds =
        {
            new Cond { name = "noon",    hour = 12f },
            new Cond { name = "evening", hour = 18.5f },
            new Cond { name = "night",   hour = 0f },
            new Cond { name = "rain",    hour = 13f, rain = 1f, overcast = 1f },
        };
        private const float SettleMove = 3.2f, SettleCond = 1.6f, MeasureTime = 2.5f, SpinTime = 6f;

        internal static bool Running { get; private set; }
        internal static bool ConsumedF6 { get; private set; }
        internal static string Progress = "", Last = "";
        private static bool _full;
        private static int _tourCap;
        private static string ModeLabel => _tourCap > 0 ? "60 FPS cap" : "uncapped";
        private static readonly List<Seg> Plan = new List<Seg>();
        private static readonly List<Res> Results = new List<Res>();
        private static int _seg, _lastView;
        private static int _phase;                     // 0 settle, 1 measure, 2 cost test running
        private static float _t0;
        private static readonly List<float> SDt = new List<float>(512), SMain = new List<float>(512), SRender = new List<float>(512),
                                            SMhz = new List<float>(512), SW = new List<float>(512), SUtil = new List<float>(512);
        private static float _tempMax;
        private static readonly Dictionary<int, int> ReasonCount = new Dictionary<int, int>();
        private static float _dayTime;
        private static int _savedCap = int.MinValue, _savedVsync = -1;
        private static DateTime _started;

        internal static void Update()
        {
            bool f6 = DebugLog.Status && Input.GetKeyDown(KeyCode.F6);
            ConsumedF6 = Running && f6;
            if (Running)
            {
                if (f6) { Abort("cancelled (F6)"); return; }
                Tick();
                return;
            }
            if (!DebugLog.Status || !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) return;
            if (f6) Begin(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl), -1);
            else if (Input.GetKeyDown(KeyCode.F5)) Begin(false, 60);
        }

        private static void Say(string s) { Last = s; Plugin.Log.LogInfo(s); }

        private static void Begin(bool full, int cap)
        {
            var tl = TerrainLoader.instance;
            var day = DayTimeManager.instance;
            if (tl == null || tl.world == null || Camera.main == null || day == null) { Say("Benchmark: no world"); return; }
            if (tl.Seed != "flat") { Say($"Benchmark: only in the test world (seed 'flat'; this one: '{tl.Seed}')"); return; }
            if (!TestArea.FindOrigin()) { Say("Benchmark: build the test area first (Ctrl+F6)"); return; }
            if (!Gfx.Advanced) { Say("Benchmark: Advanced Graphics is off"); return; }
            if (GpuBench.Running) return;
            _full = full;
            _tourCap = cap;
            Plan.Clear(); Results.Clear();
            for (int v = 0; v < Views.Length; v++)
                for (int c = 0; c < Conds.Length; c++)
                {
                    Plan.Add(new Seg { view = v, cond = c });
                    if (full && c == 0 && Views[v].cost) Plan.Add(new Seg { view = v, cond = c, cost = true });
                }
            _dayTime = day.time;
            _savedCap = Application.targetFrameRate; _savedVsync = QualitySettings.vSyncCount;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = _tourCap;
            DebugCam.Scripted = true;
            Weather.Forced = true;
            NvSmi.Acquire();
            _seg = 0; _lastView = -1; _phase = 0; _t0 = Time.unscaledTime;
            _started = DateTime.Now;
            Running = true;
            Last = "";
            Plugin.Log.LogInfo($"Benchmark tour started ({ModeLabel}, {(full ? "with effect costs, " : "")}{Plan.Count} parts) at the test area {TestArea.Origin}");
        }

        private static void Tick()
        {
            if (Camera.main == null || !Gfx.Advanced || TerrainLoader.instance == null || DayTimeManager.instance == null) { Abort("the world or Advanced Graphics went away"); return; }
            var s = Plan[_seg];
            var v = Views[s.view];
            var c = Conds[s.cond];
            float now = Time.unscaledTime, t = now - _t0;
            float measureLen = v.spin ? SpinTime : MeasureTime;
            float settle = s.view != _lastView ? SettleMove : SettleCond;

            // conditions, held every frame (the game's clock keeps running otherwise)
            var day = DayTimeManager.instance;
            day.time = Mathf.Floor(_dayTime) + c.hour / 24f;
            Weather.ForcedRain = c.rain;
            Weather.ForcedOvercast = c.overcast;

            // the camera
            var o = TestArea.Origin;
            Vector3 pos = new Vector3(o.x, o.y, o.z) + v.pos, look = new Vector3(o.x, o.y, o.z) + v.look, dir = look - pos;
            float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Asin(Mathf.Clamp(dir.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (v.spin && _phase == 1) yaw += 360f * Mathf.Clamp01((t - settle) / measureLen);
            DebugCam.Pose(pos, yaw, pitch);

            Progress = $"Benchmark ({ModeLabel}) {_seg + 1}/{Plan.Count}: {v.name}, {c.name}" + (s.cost ? ", effect costs" : _phase == 0 ? " (settling)" : v.spin ? " (turning)" : "") + " - F6 stops";
            switch (_phase)
            {
                case 0:
                    if (t < settle) break;
                    if (s.cost)
                    {
                        if (!GpuBench.BeginScripted(v.name + " / " + c.name)) { Next(); break; }
                        _phase = 2;
                        break;
                    }
                    _phase = 1;
                    SDt.Clear(); SMain.Clear(); SRender.Clear(); SMhz.Clear(); SW.Clear(); SUtil.Clear(); ReasonCount.Clear(); _tempMax = 0f;
                    break;
                case 1:
                    SDt.Add(Time.unscaledDeltaTime * 1000f);
                    if (GpuBench.LatestOk)
                    {
                        if (GpuBench.Latest.cpuMainThreadFrameTime > 0.0) SMain.Add((float)GpuBench.Latest.cpuMainThreadFrameTime);
                        if (GpuBench.Latest.cpuRenderThreadFrameTime > 0.0) SRender.Add((float)GpuBench.Latest.cpuRenderThreadFrameTime);
                    }
                    if (NvSmi.Have)
                    {
                        SMhz.Add(NvSmi.Mhz); SW.Add(NvSmi.Watts); SUtil.Add(NvSmi.Util);
                        _tempMax = Mathf.Max(_tempMax, NvSmi.Temp);
                        int r = NvSmi.Reasons;
                        ReasonCount.TryGetValue(r, out int k); ReasonCount[r] = k + 1;
                    }
                    if (t >= settle + measureLen) { Store(v, c); Next(); }
                    break;
                case 2:
                    if (!GpuBench.Running) Next();
                    break;
            }
        }

        private static void Next()
        {
            _lastView = Plan[_seg].view;
            _seg++; _phase = 0; _t0 = Time.unscaledTime;
            if (_seg >= Plan.Count) Finish();
        }

        private static float Median(List<float> l)
        {
            if (l.Count == 0) return 0f;
            l.Sort();
            return l[l.Count / 2];
        }

        private static void Store(View v, Cond c)
        {
            var r = new Res { view = v.name, cond = c.name };
            if (SDt.Count > 0)
            {
                float sum = 0f;
                foreach (var x in SDt) sum += x;
                r.fps = SDt.Count * 1000f / Mathf.Max(sum, 1e-3f);
                var sorted = new List<float>(SDt);
                sorted.Sort();
                int n1 = Mathf.Max(1, sorted.Count / 100);
                float slow = 0f;
                for (int i = sorted.Count - n1; i < sorted.Count; i++) slow += sorted[i];
                r.low1 = n1 * 1000f / Mathf.Max(slow, 1e-3f);
                r.frame = sorted[sorted.Count / 2];
            }
            r.main = Median(SMain); r.render = Median(SRender);
            r.dc = GpuBench.DrawCalls; r.mtri = GpuBench.Triangles / 1e6f;
            r.mhz = Median(SMhz); r.watts = Median(SW); r.util = Median(SUtil); r.temp = _tempMax;
            int best = 0, bestN = -1;
            foreach (var kv in ReasonCount) if (kv.Value > bestN) { best = kv.Key; bestN = kv.Value; }
            r.reasons = best;
            Results.Add(r);
        }

        private static void Restore()
        {
            Running = false;
            Progress = "";
            DebugCam.Scripted = false;
            DebugCam.Exit();
            Weather.Forced = false;
            try { if (DayTimeManager.instance != null) DayTimeManager.instance.time = _dayTime; } catch { }
            if (_savedCap != int.MinValue) { Application.targetFrameRate = _savedCap; if (_savedVsync >= 0) QualitySettings.vSyncCount = _savedVsync; }
            _savedCap = int.MinValue; _savedVsync = -1;
            NvSmi.Release();
        }

        private static void Abort(string why)
        {
            if (GpuBench.Running) GpuBench.Stop("benchmark stopped");
            Restore();
            Say("Benchmark stopped: " + why);
            if (Results.Count > 0) Write(true);
        }

        private static void Finish()
        {
            Restore();
            Write(false);
        }

        private static void Write(bool partial)
        {
            float fpsSum = 0f, lowMin = float.MaxValue;
            foreach (var r in Results) { fpsSum += r.fps; lowMin = Mathf.Min(lowMin, r.low1); }
            float avg = Results.Count > 0 ? fpsSum / Results.Count : 0f;
            var sb = new StringBuilder();
            var meta = (BepInEx.BepInPlugin)Attribute.GetCustomAttribute(typeof(Plugin), typeof(BepInEx.BepInPlugin));
            sb.Append("Benchmark tour ").Append(_started.ToString("yyyy-MM-dd HH:mm")).Append(partial ? " (STOPPED, partial)" : "")
              .Append(" · Block Story Graphics ").Append(meta != null ? meta.Version.ToString() : "?")
              .Append(" · ").Append(Screen.width).Append('x').Append(Screen.height).Append(", ").Append(RenderScale.Describe())
              .Append(", ").Append(Temporal.Names[Temporal.Mode]).Append(", MSAA ").Append(QualitySettings.antiAliasing).Append('x')
              .Append(", shadows ").Append(VoxelVolume.ShadowDistance).Append(", clouds ").Append(CloudRenderer.Active ? "q" + CloudRenderer.EffQuality : "off")
              .Append(", ").Append(SystemInfo.graphicsDeviceType).Append(", ").Append(ModeLabel).Append('\n');
            sb.Append($"  average {avg:0.0} fps over {Results.Count} parts, worst 1% low {(lowMin == float.MaxValue ? 0f : lowMin):0}\n");
            sb.Append("  place            when       fps   1%low  frame   main render    MHz     W  load  temp  clock held back by\n");
            foreach (var r in Results)
                sb.Append("  ").Append(r.view.PadRight(16)).Append(' ').Append(r.cond.PadRight(8))
                  .Append(r.fps.ToString("0.0").PadLeft(7)).Append(r.low1.ToString("0").PadLeft(7))
                  .Append(r.frame.ToString("0.00").PadLeft(7)).Append(r.main.ToString("0.00").PadLeft(7)).Append(r.render.ToString("0.00").PadLeft(7))
                  .Append(r.mhz > 0f ? r.mhz.ToString("0").PadLeft(7) + r.watts.ToString("0").PadLeft(6) + (r.util.ToString("0") + "%").PadLeft(6) + r.temp.ToString("0").PadLeft(6) + "  " + NvSmi.ReasonText(r.reasons) : "   (no nvidia-smi)")
                  .Append('\n');
            string text = sb.ToString();
            Plugin.Log.LogInfo(text);
            try { File.AppendAllText(Path.Combine(BepInEx.Paths.BepInExRootPath, "MegaGfx_benchmark.txt"), text + "\n"); }
            catch (Exception e) { Plugin.Log.LogWarning("Benchmark file: " + e.Message); }
            Last = $"Benchmark{(partial ? " (partial)" : "")}: {avg:0.0} fps average over {Results.Count} parts{(_full ? ", effect costs in the log" : "")} - table in BepInEx\\MegaGfx_benchmark.txt";
        }
    }
}
