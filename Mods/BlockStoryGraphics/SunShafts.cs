using System;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace BlockStoryGraphics
{
    // Screen-space god rays as a Post Processing Stack v2 custom effect.
    [Serializable]
    [PostProcess(typeof(SunShaftsRenderer), PostProcessEvent.BeforeStack, "BlockStory/Sun Shafts", false)]
    public sealed class SunShafts : PostProcessEffectSettings
    {
        public FloatParameter intensity = new FloatParameter { value = 1f };
        public ColorParameter tint = new ColorParameter { value = new Color(1f, 0.88f, 0.68f) };
        public FloatParameter skyDepth = new FloatParameter { value = 0.15f };       // linear01 depth where "sky" starts
        public FloatParameter threshold = new FloatParameter { value = 0.55f };      // sky brightness that starts a ray
        public FloatParameter radius = new FloatParameter { value = 0.6f };          // how far from the sun rays start
        public FloatParameter length = new FloatParameter { value = 0.85f };         // ray length (fraction of the way to the sun)

        public override bool IsEnabledAndSupported(PostProcessRenderContext context)
            => enabled.value && intensity.value > 0f && PostFx.ShaftsShader != null && PostFx.ShaftsShader.isSupported;
    }

    public sealed class SunShaftsRenderer : PostProcessEffectRenderer<SunShafts>
    {
        private static readonly int MaskId = Shader.PropertyToID("_BS_ShaftMask");
        private static readonly int BlurId = Shader.PropertyToID("_BS_ShaftBlur");
        private static readonly int SunPosId = Shader.PropertyToID("_SunPos");
        private static readonly int ParamsId = Shader.PropertyToID("_Params");
        private static readonly int TintId = Shader.PropertyToID("_Tint");
        private static readonly int ShaftTexId = Shader.PropertyToID("_ShaftTex");

        public override DepthTextureMode GetCameraFlags() => DepthTextureMode.Depth;

        public override void Render(PostProcessRenderContext context)
        {
            var cmd = context.command;
            var cam = context.camera;
            if (!SunInfo(cam, out var sunVp, out float visibility) || visibility <= 0.001f)
            {
                cmd.BlitFullscreenTriangle(context.source, context.destination);
                return;
            }

            var sheet = context.propertySheets.Get(PostFx.ShaftsShader);
            var p = sheet.properties;
            float aspect = (float)context.width / Mathf.Max(1, context.height);
            p.SetVector(SunPosId, new Vector4(sunVp.x, sunVp.y, visibility, aspect));
            p.SetVector(TintId, new Vector4(settings.tint.value.r, settings.tint.value.g, settings.tint.value.b, settings.intensity.value));

            int w = Mathf.Max(1, context.width / 4), h = Mathf.Max(1, context.height / 4);
            cmd.GetTemporaryRT(MaskId, w, h, 0, FilterMode.Bilinear, context.sourceFormat);
            cmd.GetTemporaryRT(BlurId, w, h, 0, FilterMode.Bilinear, context.sourceFormat);

            p.SetVector(ParamsId, new Vector4(settings.skyDepth.value, settings.threshold.value, settings.radius.value, 0f));
            cmd.BlitFullscreenTriangle(context.source, MaskId, sheet, 0);

            // three radial blur passes with growing reach -> long smooth rays
            float step = settings.length.value;
            p.SetVector(ParamsId, new Vector4(settings.skyDepth.value, settings.threshold.value, settings.radius.value, step * 0.35f));
            cmd.BlitFullscreenTriangle(MaskId, BlurId, sheet, 1);
            p.SetVector(ParamsId, new Vector4(settings.skyDepth.value, settings.threshold.value, settings.radius.value, step * 0.6f));
            cmd.BlitFullscreenTriangle(BlurId, MaskId, sheet, 1);
            p.SetVector(ParamsId, new Vector4(settings.skyDepth.value, settings.threshold.value, settings.radius.value, step));
            cmd.BlitFullscreenTriangle(MaskId, BlurId, sheet, 1);

            cmd.SetGlobalTexture(ShaftTexId, BlurId);
            cmd.BlitFullscreenTriangle(context.source, context.destination, sheet, 2);

            cmd.ReleaseTemporaryRT(MaskId);
            cmd.ReleaseTemporaryRT(BlurId);
        }

        // Where the sun is on screen and how strongly its rays should show.
        private static bool SunInfo(Camera cam, out Vector2 vp, out float visibility)
        {
            vp = default; visibility = 0f;
            var day = DayTimeManager.instance;
            if (day == null || day.sunLight == null || cam == null) return false;
            Vector3 toSun = -day.sunLight.transform.forward;
            float aboveHorizon = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.05f, 0.12f, toSun.y));
            Vector3 v = cam.WorldToViewportPoint(cam.transform.position + toSun * 1000f);
            if (v.z <= 0f) return false;
            vp = new Vector2(v.x, v.y);
            float facing = Mathf.Clamp01(Vector3.Dot(cam.transform.forward, toSun));
            float onScreen = 1f - Mathf.Clamp01((Mathf.Max(Mathf.Abs(v.x - 0.5f), Mathf.Abs(v.y - 0.5f)) - 0.5f) / 0.6f);
            visibility = aboveHorizon * facing * onScreen;
            return true;
        }
    }
}
