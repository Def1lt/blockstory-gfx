using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace BlockStoryGraphics
{
    // GPU time per effect (Debug tab: Effect Status shows it, the performance log writes it with "Technical Details").
    // The mod's passes are wrapped in profiler samples (CommandBuffer.BeginSample); Unity's Recorder reads their GPU
    // time of the last finished frame. The game's own world drawing and the PPv2 stacks have samples of their own.
    internal static class GpuProf
    {
        // Off: Block Story is a release build, the samples come back empty there (4.27.2: "no data"). GpuBench (F6)
        // measures the cost of each effect instead. Kept for a development build of the game.
        internal static bool Allowed = false;
        internal static bool Enabled => Allowed && (DebugLog.Status || DebugLog.Details) && SystemInfo.supportsGpuRecorder;

        // (sample name, label shown); the order is the order of the readout
        private static readonly (string name, string label)[] Samples =
        {
            ("Render.OpaqueGeometry", "world"),
            ("Render.TransparentGeometry", "water+transp"),
            ("BS SceneGBuffer", "G-buffer"),
            ("BS Clouds", "clouds"),
            ("BS UnderWater", "caustics"),
            ("BS LightMarch", "shadows+AO"),
            ("BS LightBlur", "light blur"),
            ("BS LightResolve", "light reuse"),
            ("BS Shafts", "shafts"),
            ("BS Composite", "composite"),
            ("BS Reflections", "reflections"),
            ("BS Weather", "rain/clouds-2d"),
            ("BuiltinStack", "post stack"),
            ("FinalPass", "final"),
        };
        private static Recorder[] _rec;
        private static readonly float[] Ms = new float[Samples.Length];
        private static bool _on;

        internal static void Begin(CommandBuffer cmd, string name) { if (_on) cmd.BeginSample(name); }
        internal static void End(CommandBuffer cmd, string name) { if (_on) cmd.EndSample(name); }

        internal static void Update()
        {
            bool want = Enabled;
            if (want && _rec == null)
            {
                _rec = new Recorder[Samples.Length];
                for (int i = 0; i < Samples.Length; i++) { _rec[i] = Recorder.Get(Samples[i].name); _rec[i].enabled = true; }
            }
            if (_rec != null)
                for (int i = 0; i < Samples.Length; i++)
                {
                    if (_rec[i].enabled != want) _rec[i].enabled = want;
                    if (!want) continue;
                    float ms = _rec[i].gpuElapsedNanoseconds / 1e6f;
                    Ms[i] = Ms[i] <= 0f ? ms : Mathf.Lerp(Ms[i], ms, 0.08f);
                }
            _on = want;
        }

        internal static string Describe()
        {
            if (!SystemInfo.supportsGpuRecorder) return "GPU per effect: not supported here";
            if (!_on) return "";
            var sb = new StringBuilder("GPU ms:");
            float sum = 0f;
            for (int i = 0; i < Samples.Length; i++)
            {
                if (Ms[i] < 0.05f) continue;
                sb.Append(' ').Append(Samples[i].label).Append(' ').Append(Ms[i].ToString("0.0"));
                sum += Ms[i];
            }
            if (sum < 0.05f) return "GPU per effect: no data (the game may not report GPU samples)";
            return sb.ToString();
        }

        internal static string Csv()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Samples.Length; i++) sb.Append(' ').Append(Samples[i].label.Replace(' ', '_')).Append('=').Append(Ms[i].ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
