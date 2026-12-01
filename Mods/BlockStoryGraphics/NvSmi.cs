using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace BlockStoryGraphics
{
    // GPU clock, power, load and the reasons the clock is held back, from NVIDIA's nvidia-smi (10 samples a second),
    // while a benchmark runs. 4.28.2: turning off whole effects did not change the frame time at all - either a
    // setting did not take, or the laptop GPU lowers its clock when it has less to do. The clock per phase tells.
    internal static class NvSmi
    {
        internal static volatile bool Have;
        internal static volatile float Mhz, Watts, Util, Temp;
        internal static volatile int Reasons;
        private static Process _p;
        private static int _users;
        private static bool _missing, _hooked;

        internal static void Acquire()
        {
            if (++_users == 1) Start();
        }

        internal static void Release()
        {
            if (_users > 0 && --_users == 0) Stop();
        }

        private static void Start()
        {
            if (_p != null || _missing) return;
            try
            {
                string exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
                if (!File.Exists(exe)) { _missing = true; Plugin.Log.LogInfo("nvidia-smi not found: no GPU clock readings"); return; }
                var psi = new ProcessStartInfo(exe,
                    "--query-gpu=clocks.gr,power.draw,utilization.gpu,temperature.gpu,clocks_throttle_reasons.active --format=csv,noheader,nounits -lms 100")
                { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                _p = new Process { StartInfo = psi };
                _p.OutputDataReceived += (s, e) => Parse(e.Data);
                _p.Start();
                _p.BeginOutputReadLine();
                if (!_hooked) { _hooked = true; Application.quitting += Stop; }
            }
            catch (Exception e) { _missing = true; _p = null; Plugin.Log.LogWarning("nvidia-smi: " + e.Message); }
        }

        private static void Stop()
        {
            try { if (_p != null && !_p.HasExited) _p.Kill(); } catch { }
            try { _p?.Dispose(); } catch { }
            _p = null;
            Have = false;
        }

        private static float Num(string s)
            => float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;

        private static void Parse(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            var a = line.Split(',');
            if (a.Length < 5) return;
            Mhz = Num(a[0]); Watts = Num(a[1]); Util = Num(a[2]); Temp = Num(a[3]);
            string r = a[4].Trim();
            if (r.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) r = r.Substring(2);
            try { Reasons = (int)(Convert.ToInt64(r, 16) & 0x7FFFFFFF); } catch { Reasons = 0; }
            Have = Mhz > 0f;
        }

        // why the clock is below its maximum (nvidia-smi clocks_event_reasons bits)
        internal static string ReasonText(int r)
        {
            if (r == 0) return "none";
            var s = new System.Text.StringBuilder();
            void Add(int bit, string name) { if ((r & bit) != 0) s.Append(s.Length > 0 ? "+" : "").Append(name); }
            Add(0x1, "idle"); Add(0x2, "app-clocks"); Add(0x4, "power-cap"); Add(0x8, "hw-slowdown"); Add(0x10, "sync-boost");
            Add(0x20, "thermal(sw)"); Add(0x40, "thermal(hw)"); Add(0x80, "power-brake"); Add(0x100, "display");
            return s.Length > 0 ? s.ToString() : "0x" + r.ToString("x");
        }
    }
}
