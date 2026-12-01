using System;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using FidelityFX.FSR3;

namespace BlockStoryGraphics
{
    // What the machine can do, checked once at start (and written to the log): the menu only offers what works here.
    internal static class Hardware
    {
        internal static bool Checked { get; private set; }
        internal static bool Compute, Fsr1Ok, D3D12, D3D11, RayTracing, InlineRayTracing, Nvidia, Amd, Intel, RtxCard, DlssCandidate;
        internal static int ShaderLevel, Mrt, VramMb;
        internal static string Gpu = "?", Api = "?", Report = "";

        // FSR 3.1 upscaler: compute shaders from our bundle (checked once they are loaded)
        private static Fsr3UpscalerShaders _fsr3;
        private static int _fsr3State = -1;
        internal static Fsr3UpscalerShaders Fsr3Shaders => Fsr3Ok ? _fsr3 : null;
        internal static bool Fsr3Ok
        {
            get
            {
                if (_fsr3State >= 0) return _fsr3State == 1;
                var c = PostFx.Computes;
                if (c == null) return false;
                ComputeShader Get(string n) => c.TryGetValue(n, out var s) ? s : null;
                _fsr3 = new Fsr3UpscalerShaders
                {
                    prepareInputsPass = Get("ffx_fsr3upscaler_prepare_inputs_pass"),
                    lumaPyramidPass = Get("ffx_fsr3upscaler_luma_pyramid_pass"),
                    shadingChangePyramidPass = Get("ffx_fsr3upscaler_shading_change_pyramid_pass"),
                    shadingChangePass = Get("ffx_fsr3upscaler_shading_change_pass"),
                    prepareReactivityPass = Get("ffx_fsr3upscaler_prepare_reactivity_pass"),
                    lumaInstabilityPass = Get("ffx_fsr3upscaler_luma_instability_pass"),
                    accumulatePass = Get("ffx_fsr3upscaler_accumulate_pass"),
                    sharpenPass = Get("ffx_fsr3upscaler_rcas_pass"),
                    autoGenReactivePass = Get("ffx_fsr3upscaler_autogen_reactive_pass"),
                    tcrAutoGenPass = Get("ffx_fsr3upscaler_tcr_autogen_pass"),
                    debugViewPass = Get("ffx_fsr3upscaler_debug_view_pass"),
                };
                var s3 = _fsr3;
                bool all = s3.prepareInputsPass && s3.lumaPyramidPass && s3.shadingChangePyramidPass && s3.shadingChangePass
                           && s3.prepareReactivityPass && s3.lumaInstabilityPass && s3.accumulatePass && s3.sharpenPass;
                bool ok = all && SystemInfo.supportsComputeShaders && SystemInfo.graphicsShaderLevel >= 50;
                _fsr3State = ok ? 1 : 0;
                Plugin.Log.LogInfo("FSR 3.1 upscaler: " + (ok ? "available" : all ? "not supported by this GPU/API" : "compute shaders missing in the bundle"));
                return ok;
            }
        }

        internal static void Check()
        {
            if (Checked) return;
            Checked = true;
            try
            {
                Gpu = SystemInfo.graphicsDeviceName ?? "?";
                var type = SystemInfo.graphicsDeviceType;
                Api = SystemInfo.graphicsDeviceVersion ?? type.ToString();
                D3D11 = type == GraphicsDeviceType.Direct3D11;
                D3D12 = type == GraphicsDeviceType.Direct3D12;
                ShaderLevel = SystemInfo.graphicsShaderLevel;
                Compute = SystemInfo.supportsComputeShaders;
                Mrt = SystemInfo.supportedRenderTargetCount;
                VramMb = SystemInfo.graphicsMemorySize;
                string vendor = (SystemInfo.graphicsDeviceVendor ?? "").ToLowerInvariant();
                int vid = SystemInfo.graphicsDeviceVendorID;
                Nvidia = vid == 0x10DE || vendor.Contains("nvidia");
                Amd = vid == 0x1002 || vendor.Contains("amd") || vendor.Contains("ati");
                Intel = vid == 0x8086 || vendor.Contains("intel");
                try { RayTracing = SystemInfo.supportsRayTracing; } catch { }
                try { InlineRayTracing = SystemInfo.supportsInlineRayTracing; } catch { }
                // FSR 1 needs shader model 5 (gather of single channels)
                Fsr1Ok = ShaderLevel >= 50 && (D3D11 || D3D12);
                RtxCard = Nvidia && Gpu.ToUpperInvariant().Contains("RTX");
                // DLSS / DLAA: an RTX card (tensor cores) on D3D11 or D3D12; the plugin itself is checked when it loads
                DlssCandidate = RtxCard && (D3D11 || D3D12);

                var sb = new StringBuilder();
                sb.AppendLine("Hardware check:");
                sb.AppendLine($"  GPU: {Gpu} (vendor 0x{vid:X4}, {VramMb} MB), driver API: {Api}");
                sb.AppendLine($"  Shader model {ShaderLevel / 10f:0.0}, compute {Compute}, render targets {Mrt}, max texture {SystemInfo.maxTextureSize}");
                sb.AppendLine($"  Ray tracing: {RayTracing} (inline {InlineRayTracing}){(RayTracing ? "" : D3D11 ? " - needs D3D12 (-force-d3d12)" : "")}");
                sb.AppendLine($"  CPU: {SystemInfo.processorType} ({SystemInfo.processorCount} threads), RAM {SystemInfo.systemMemorySize} MB, OS {SystemInfo.operatingSystem}");
                sb.AppendLine($"  Screen: {Screen.width}x{Screen.height} @ {Screen.currentResolution.refreshRateRatio.value:0} Hz, {Screen.fullScreenMode}");
                sb.AppendLine($"  Upscalers: FSR 1 {(Fsr1Ok ? "yes" : "no")}, FSR 3 {(Fsr3Ok ? "yes" : "no")}, DLSS/DLAA {(DlssCandidate ? "possible (RTX)" : "no (needs an NVIDIA RTX card)")}, XeSS {(D3D12 ? "possible (D3D12)" : "needs D3D12")}");
                Report = sb.ToString().TrimEnd();
                Plugin.Log.LogInfo(Report);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Hardware check: " + e.Message); }
        }
    }
}
