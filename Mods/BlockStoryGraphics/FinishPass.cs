using System;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;
using FloatParameter = UnityEngine.Rendering.PostProcessing.FloatParameter;

namespace BlockStoryGraphics
{
    // Fine tuning of the final image: the sliders of the "FINE TUNING" category.
    // Exposure, highlights, shadows, midtones, temperature and tint go into the PPv2 colour grading (PostFx);
    // sharpness and vibrance are this last pass.
    internal static class Tuning
    {
        internal static int Exposure, Highlights, Shadows, Midtones, Temperature, Tint, Vibrance, Sharpness = 35, FpsLimit;
        private static int _appliedLimit = -1, _savedVsync = -1;

        internal static void ApplyFpsLimit()
        {
            if (BenchTour.Running || GpuBench.Running || FpsLimit == _appliedLimit) return;
            _appliedLimit = FpsLimit;
            if (FpsLimit > 0)
            {
                if (_savedVsync < 0) _savedVsync = QualitySettings.vSyncCount;
                QualitySettings.vSyncCount = 0;           // the frame-rate cap is ignored with v-sync on
                Application.targetFrameRate = FpsLimit;
            }
            else
            {
                Application.targetFrameRate = -1;
                if (_savedVsync >= 0) { QualitySettings.vSyncCount = _savedVsync; _savedVsync = -1; }
            }
            Plugin.Log.LogInfo(FpsLimit > 0 ? $"FPS limit {FpsLimit}" : "FPS limit off");
        }

        private static float _nextCheck;
        internal static void Enforce()
        {
            if (BenchTour.Running || GpuBench.Running || FpsLimit <= 0 || Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 2f;
            if (Application.targetFrameRate != FpsLimit || QualitySettings.vSyncCount != 0)
            {
                if (QualitySettings.vSyncCount != 0) _savedVsync = QualitySettings.vSyncCount;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = FpsLimit;
            }
        }
    }

    [Serializable]
    [PostProcess(typeof(FinishPassRenderer), PostProcessEvent.AfterStack, "BlockStory/Finish", false)]
    public sealed class FinishPass : PostProcessEffectSettings
    {
        public FloatParameter sharpness = new FloatParameter { value = 0f };
        public FloatParameter vibrance = new FloatParameter { value = 0f };

        public override bool IsEnabledAndSupported(PostProcessRenderContext context)
            => enabled.value && (sharpness.value > 0.001f || Mathf.Abs(vibrance.value) > 0.001f)
               && PostFx.FinishShader != null && PostFx.FinishShader.isSupported;
    }

    public sealed class FinishPassRenderer : PostProcessEffectRenderer<FinishPass>
    {
        private static readonly int FinishId = Shader.PropertyToID("_Finish");
        private static readonly int TexelId = Shader.PropertyToID("_FinishTexel");

        public override void Render(PostProcessRenderContext context)
        {
            var sheet = context.propertySheets.Get(PostFx.FinishShader);
            sheet.properties.SetVector(FinishId, new Vector4(settings.sharpness.value, settings.vibrance.value, 0f, 0f));
            sheet.properties.SetVector(TexelId, new Vector4(1f / Mathf.Max(1, context.width), 1f / Mathf.Max(1, context.height), context.width, context.height));
            context.command.BlitFullscreenTriangle(context.source, context.destination, sheet, 0);
        }
    }
}
