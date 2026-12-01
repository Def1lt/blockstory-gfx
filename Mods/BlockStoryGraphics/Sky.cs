using System;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Sun and moon paths, moon phases, the shader moon and water caustics.
    //  * Paths: the game turns the sun around a horizontal axis (an observer on the equator, the sun always through
    //    the zenith). The mod tilts that axis (latitude) and adds a slow seasonal swing (declination), so the sun rises
    //    and sets a little further north or south every day and then back; the stars turn with the same tilt.
    //  * Moon: the moon painted in the game's night texture is removed (a patched copy of the texture); the shader
    //    moon has phases (a cycle of N game days) and moves like the real one: it lags the sun by its phase angle,
    //    so a full moon rises at dusk, a crescent hangs near the sun. Its light follows the phase.
    //  * Caustics: strength for the lighting shader - sun on clear days (fading out with clouds), a bright moon only
    //    with a clear sky.
    internal static class Sky
    {
        internal static bool PathOn = true, MoonOn = true, CausticsOn = true;
        internal static int TiltDeg = 25, SeasonDays = 24, MoonDays = 8, CausticPct = 100;
        internal const float DeclinationDeg = 20f, MoonRadius = 0.042f;

        internal static float MoonIllum { get; private set; } = 1f;     // 0 new .. 1 full
        internal static Vector3 SunDir { get; private set; } = Vector3.up;
        internal static Vector3 MoonDir { get; private set; } = Vector3.down;
        internal static float CausticNow;            // > 0 sun, < 0 moon (strength) - status readout

        private static readonly AccessTools.FieldRef<DayTimeManager, bool> InSpace = AccessTools.FieldRefAccess<DayTimeManager, bool>("inSpace");
        private static readonly Func<DayTimeManager, bool> InRealm =
            AccessTools.MethodDelegate<Func<DayTimeManager, bool>>(AccessTools.Method(typeof(DayTimeManager), "InRealm"));

        private static Texture _origNight;
        private static Texture2D _patchedNight;
        private static Material _nightMat;
        private static bool _logged, _patchFailed;

        // ---------------------------------------------------------------- after the game placed sun, moon and stars
        internal static void AfterGameUpdate(DayTimeManager day)
        {
            if (day == null || !Gfx.Advanced || (!PathOn && !MoonOn)) return;
            try
            {
                if (InRealm(day) || InSpace(day)) return;
                float time = day.time;
                float x = (time - Mathf.Floor(time)) * 360f * Mathf.Deg2Rad;      // the game's hour angle
                float tilt = PathOn ? TiltDeg : 0f;
                float decl = PathOn ? DeclinationDeg * Mathf.Sin(2f * Mathf.PI * Frac(time / Mathf.Max(1, SeasonDays))) : 0f;
                Quaternion R = Quaternion.Euler(0f, 0f, tilt);                    // lifts the celestial pole (X) by the tilt
                Vector3 pole = R * Vector3.right;

                Vector3 S = R * Equatorial(x, decl);
                // moon: lags the sun by its phase angle (full moon opposite the sun), its declination swings the other way
                float phase = MoonOn ? Frac(time / Mathf.Max(1, MoonDays) + 0.5f) : 0.5f;
                float e = phase * 2f * Mathf.PI;
                Vector3 M = R * Equatorial(x - e, decl * Mathf.Cos(e));
                MoonIllum = 0.5f - 0.5f * Mathf.Cos(e);
                SunDir = S; MoonDir = M;

                if (day.sunLight != null) day.sunLight.transform.rotation = Quaternion.LookRotation(-S, pole);
                if (day.moonLight != null)
                {
                    day.moonLight.transform.rotation = Quaternion.LookRotation(-M, pole);
                    if (MoonOn && day.moonLight.enabled)
                        day.moonLight.intensity *= (0.12f + 0.88f * MoonIllum) * Mathf.Clamp01(M.y * 6f + 0.1f);
                }
                if (PathOn)
                {
                    if (day.skyMaterial != null) day.skyMaterial.SetVector("_SunDir", -S);   // the game's sun glow
                    if (day.sphereSky != null) day.sphereSky.localRotation = R * Quaternion.Euler(time * 360f, 0f, 0f);
                }
                if (!_logged)
                {
                    _logged = true;
                    Plugin.Log.LogInfo($"Sky paths: tilt {tilt:0}, declination {decl:0.0}, moon phase {phase:0.00} (lit {MoonIllum:0.00})");
                }
            }
            catch (Exception ex) { Plugin.Log.LogWarning("Sky paths: " + ex.Message); PathOn = false; MoonOn = false; }
        }

        // direction towards a body on the game's equatorial circle (hour angle x) at declination decl (degrees)
        private static Vector3 Equatorial(float x, float declDeg)
        {
            float d = declDeg * Mathf.Deg2Rad;
            Vector3 s0 = -new Vector3(0f, Mathf.Cos(x), Mathf.Sin(x));
            return (Mathf.Cos(d) * s0 + Mathf.Sin(d) * Vector3.right).normalized;
        }

        private static float Frac(float v) => v - Mathf.Floor(v);

        // ---------------------------------------------------------------- every frame: shader data
        internal static void Update(Camera cam)
        {
            var day = DayTimeManager.instance;
            bool moonOn = MoonOn && Gfx.Advanced && day != null;
            UpdateNightTexture(day, moonOn);

            float night = Atmos.Night;
            Vector3 S = moonOn || PathOn ? SunDir : (day != null && day.sunLight != null ? -day.sunLight.transform.forward : Vector3.up);
            Vector3 M = moonOn ? MoonDir : -S;
            Shader.SetGlobalVector("_BS_Moon", new Vector4(M.x, M.y, M.z, MoonRadius));
            Shader.SetGlobalVector("_BS_MoonSun", new Vector4(S.x, S.y, S.z, night));
            Color mc = new Color(0.9f, 0.93f, 1f) * Mathf.Lerp(0.3f, 1.15f, night);
            mc.a = moonOn ? 1f : 0f;
            Shader.SetGlobalColor("_BS_MoonCol", mc);

            // caustics
            float cloud = Weather.Cloudiness;
            float pct = CausticsOn && Gfx.Advanced ? CausticPct / 100f : 0f;
            Vector4 c = Vector4.zero;
            Color col = Color.white;
            if (pct > 0f && day != null)
            {
                if (day.sunLight != null && day.sunLight.enabled && day.sunLight.intensity > 0.01f && S.y > 0f)
                {
                    float k = Mathf.Clamp01(day.sunLight.intensity) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.15f, 0.4f, cloud)))
                              * Mathf.Clamp01(S.y * 4f) * pct;
                    c = new Vector4(S.x, S.y, S.z, k);
                    col = day.realSun;
                }
                else if (M.y > 0f)
                {
                    float moonStrength = day.moonLight != null && day.moonLight.enabled ? Mathf.Clamp01(day.moonLight.intensity * 2f) : 0.5f;
                    float k = moonStrength * (moonOn ? MoonIllum : 1f) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 0.45f, cloud)))
                              * Mathf.Clamp01(M.y * 4f) * 0.4f * pct;
                    c = new Vector4(M.x, M.y, M.z, -k);
                    col = new Color(0.6f, 0.7f, 0.95f) * 0.8f;
                }
            }
            Shader.SetGlobalVector("_BS_Caustic", c);
            CausticNow = c.w;
            Shader.SetGlobalColor("_BS_CausticCol", col);
            Shader.SetGlobalVector("_BS_Caustic2", new Vector4(Time.time, Atmos.Current.underwater ? 1f : 0f, 0f, 0f));
        }

        // ---------------------------------------------------------------- the night texture without its painted moon
        private static void UpdateNightTexture(DayTimeManager day, bool moonOn)
        {
            if (NightSky.StarsActive) return;          // the procedural night sky (Extras.cs) owns _NightTex then
            var mat = day != null ? day.skyMaterial : null;
            if (mat == null || !mat.HasProperty("_NightTex")) return;
            var cur = mat.GetTexture("_NightTex");
            if (!moonOn)
            {
                if (_patchedNight != null && cur == _patchedNight && _origNight != null) mat.SetTexture("_NightTex", _origNight);
                return;
            }
            if (cur == _patchedNight && _patchedNight != null) return;
            if (_patchFailed) return;
            if (_patchedNight == null || cur != _origNight)
            {
                if (_patchedNight != null) Object.Destroy(_patchedNight);
                _origNight = cur;
                _patchedNight = BuildPatched(cur);
                if (_patchedNight == null) { _patchFailed = true; return; }
            }
            _nightMat = mat;
            mat.SetTexture("_NightTex", _patchedNight);
        }

        // copies the texture and paints over the moon (centre at uv 0.6346, 0.8332, radius ~70/2048) with nearby stars
        private static Texture2D BuildPatched(Texture src)
        {
            try
            {
                int w = src.width, h = src.height;
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
                Graphics.Blit(src, rt);
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = "night_sky (no moon)" };
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);

                var px = tex.GetPixels32();
                float sc = w / 2048f;
                float cx = 0.6346f * w, cy = 0.8332f * h, R = 94f * sc, feather = 16f * sc;
                int dx = Mathf.RoundToInt(-190f * sc), dy = Mathf.RoundToInt(-50f * sc);
                for (int y = Mathf.Max(0, (int)(cy - R - 2)); y < Mathf.Min(h, (int)(cy + R + 2)); y++)
                    for (int x = Mathf.Max(0, (int)(cx - R - 2)); x < Mathf.Min(w, (int)(cx + R + 2)); x++)
                    {
                        float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        if (d >= R) continue;
                        float t = Mathf.Clamp01((R - d) / feather);
                        int sx = Mathf.Clamp(x + dx, 0, w - 1), sy = Mathf.Clamp(y + dy, 0, h - 1);
                        px[y * w + x] = Color32.Lerp(px[y * w + x], px[sy * w + sx], t * t * (3f - 2f * t));
                    }
                tex.SetPixels32(px);
                tex.Apply(true, false);
                tex.wrapMode = src.wrapMode;
                tex.filterMode = src.filterMode;
                tex.anisoLevel = Mathf.Max(1, src.anisoLevel);
                Plugin.Log.LogInfo($"Night sky: painted moon removed ({w}x{h})");
                return tex;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Night sky patch: " + e.Message); return null; }
        }
    }

    [HarmonyPatch(typeof(DayTimeManager), "Update")]
    internal static class SkyPathPatch
    {
        private static void Postfix(DayTimeManager __instance) => Sky.AfterGameUpdate(__instance);
    }
}
