using UnityEngine;

namespace BlockStoryGraphics
{
    // Fog lying in the lowlands and over water: thick in the morning, light by day, some at night and after rain.
    // A layer whose density falls off with height above the "floor" of the landscape around the player (a low
    // percentile of the ground and water heights in the voxel volume), so it fills valleys and lies on lakes while hills
    // stick out of it. Computed analytically in the lighting composite (VoxelLighting.shader) - no extra pass.
    internal static class ValleyFog
    {
        internal static bool Enabled = true;
        internal static int DensityPct = 100;
        internal static float Floor { get; private set; } = float.NaN;

        private static float _density, _prevElev, _rising = 1f, _nextRise;

        internal static void SetFloor(float worldY)
        {
            Floor = float.IsNaN(Floor) ? worldY : Mathf.Lerp(Floor, worldY, 0.35f);
        }

        internal static void Update(Camera cam)
        {
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            var day = DayTimeManager.instance;
            bool on = Enabled && Gfx.Advanced && Atmos.OnSurface && cam != null && day != null && !float.IsNaN(Floor);

            float target = 0f;
            if (on)
            {
                Vector3 sun = Sky.PathOn ? Sky.SunDir : (day.sunLight != null ? -day.sunLight.transform.forward : Vector3.up);
                float e = sun.y;
                if (Time.unscaledTime > _nextRise)
                {
                    _nextRise = Time.unscaledTime + 1f;
                    if (Mathf.Abs(e - _prevElev) > 1e-4f) _rising = e > _prevElev ? 1f : 0f;
                    _prevElev = e;
                }
                // morning mist right after sunrise, a little in the evening, a light haze at night, almost none at noon
                float low = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.02f, 0.5f, e));
                float morning = e > -0.12f ? low * Mathf.Lerp(0.35f, 1f, _rising) : 0f;
                float night = Atmos.Night;
                float k = Mathf.Max(morning, 0.45f * night) + 0.12f;
                float hum = Mathf.Clamp01(Weather.Humidity);
                k *= Mathf.Lerp(0.35f, 1.25f, hum);                       // dry places (deserts) hardly get any
                k += 0.6f * Reflections.Wetness;                          // after rain
                target = 0.014f * k * DensityPct / 100f;
            }
            _density = Mathf.MoveTowards(_density, target, dt * 0.002f);

            Shader.SetGlobalVector("_BS_ValleyFog", new Vector4(_density, float.IsNaN(Floor) ? 0f : Floor + 1f, 5f, Time.time));
            if (day == null) return;
            Color fog = RenderSettings.fogColor;
            float sunL = day.realSun.maxColorComponent;
            Color baseC = Color.Lerp(fog, new Color(0.78f, 0.8f, 0.84f) * Mathf.Max(0.15f, sunL), 0.55f);
            Shader.SetGlobalColor("_BS_ValleyFogCol", baseC);
            Vector3 s = Sky.PathOn ? Sky.SunDir : (day.sunLight != null ? -day.sunLight.transform.forward : Vector3.up);
            Color sc = day.realSun * 1.3f;
            sc.a = s.y > -0.05f ? Mathf.Clamp01(1f - Weather.Overcast) : 0f;
            Shader.SetGlobalColor("_BS_ValleyFogSunCol", sc);
            Shader.SetGlobalVector("_BS_ValleyFogSun", new Vector4(s.x, s.y, s.z, 0f));
        }
    }
}
