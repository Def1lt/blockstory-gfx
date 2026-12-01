using UnityEngine;

namespace BlockStoryGraphics
{
    // Small looks for the lighting composite and the weather pass (shader globals):
    //  _BS_Looks: x = autumn colours, y = block relief, z = wet mobs, w = under water
    //  _BS_ScreenDrops: x = drops on the lens, y = screen aspect, z = time
    // EXPERIMENTAL ground looks in the lighting composite: _BS_Ground x = soft borders between ground blocks (width),
    // y = wet ground by open water (strength),
    // z = border style (0 pixel steps, 1 soft noisy gradient)
    internal static class Ground
    {
        internal static bool BlendOn, WetOn;
        internal static int BlendPct = 60, WetPct = 100, Style;

        internal static void Update()
        {
            bool adv = Gfx.Advanced && VoxelVolume.Ready;
            Shader.SetGlobalVector("_BS_Ground", new Vector4(adv && BlendOn ? Mathf.Clamp(BlendPct, 0, 100) / 100f : 0f,
                adv && WetOn ? Mathf.Clamp(WetPct, 0, 200) / 100f : 0f, Style > 0 ? 1f : 0f, 0f));
        }
    }

    internal static class Looks
    {
        internal static bool AutumnOn = true, ReliefOn = true, WetMobsOn = true, ScreenDropsOn = true, LensDirtOn = true;
        internal static float ScreenDrops { get; private set; }
        private static bool _wasUnder;
        private static Texture2D _dirt;

        internal static void Update(Camera cam)
        {
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            bool adv = Gfx.Advanced;
            var day = DayTimeManager.instance;

            // autumn: the falling part of the seasonal cycle of the sun's path (Sky)
            float autumn = 0f;
            if (adv && AutumnOn && day != null && Sky.PathOn)
            {
                float phase = Frac(day.time / Mathf.Max(1, Sky.SeasonDays));
                float x = (phase - 0.55f) / 0.13f;
                autumn = Mathf.Exp(-x * x);
            }
            bool under = Atmos.Current.underwater;
            Shader.SetGlobalVector("_BS_Looks", new Vector4(autumn, adv && ReliefOn ? 1f : 0f,
                adv && WetMobsOn && Atmos.OnSurface ? Reflections.Wetness : 0f, adv && AmbientExtra.UnderwaterOn && under ? 1f : 0f));

            // raindrops on the lens: looking up into the rain, or coming out of the water
            float target = 0f;
            if (adv && ScreenDropsOn && cam != null)
            {
                if (_wasUnder && !under) ScreenDrops = 0.85f;
                float up = Mathf.Clamp01((cam.transform.forward.y - 0.1f) * 3f);
                if (Weather.Kind == 0 && Weather.RainIntensity > 0.05f && Atmos.Outdoors > 0.5f && !under) target = up * Weather.RainIntensity;
            }
            _wasUnder = under;
            ScreenDrops = target > 0.001f ? Mathf.Min(0.9f, ScreenDrops + dt * 0.35f * target) : Mathf.Max(0f, ScreenDrops - dt * (under ? 1f : 0.06f));
            if (!adv || !ScreenDropsOn) ScreenDrops = 0f;
            float aspect = cam != null ? cam.aspect : 1.78f;
            Shader.SetGlobalVector("_BS_ScreenDrops", new Vector4(ScreenDrops, aspect, Time.unscaledTime, 0f));
        }

        private static float Frac(float v) => v - Mathf.Floor(v);

        // dust and smudges on the lens, lit by bloom around bright lights
        internal static Texture2D LensDirt()
        {
            if (_dirt != null) return _dirt;
            const int S = 256;
            _dirt = new Texture2D(S, S, TextureFormat.RGBA32, false) { name = "BlockStory LensDirt", wrapMode = TextureWrapMode.Clamp };
            var px = new Color[S * S];
            var rnd = new System.Random(1337);
            // soft smudges
            for (int k = 0; k < 26; k++)
            {
                float cx = (float)rnd.NextDouble() * S, cy = (float)rnd.NextDouble() * S, r = 10f + (float)rnd.NextDouble() * 40f, a = 0.08f + (float)rnd.NextDouble() * 0.18f;
                Stamp(px, S, cx, cy, r, a, 1.5f);
            }
            // small dust specks and rings
            for (int k = 0; k < 140; k++)
            {
                float cx = (float)rnd.NextDouble() * S, cy = (float)rnd.NextDouble() * S, r = 1f + (float)rnd.NextDouble() * 4f, a = 0.2f + (float)rnd.NextDouble() * 0.5f;
                Stamp(px, S, cx, cy, r, a, 3f);
            }
            for (int i = 0; i < px.Length; i++) { float v = Mathf.Clamp01(px[i].r); px[i] = new Color(v, v * 0.97f, v * 0.92f, 1f); }
            _dirt.SetPixels(px);
            _dirt.Apply(true, true);
            return _dirt;
        }

        private static void Stamp(Color[] px, int S, float cx, float cy, float r, float a, float sharp)
        {
            int x0 = Mathf.Max(0, (int)(cx - r)), x1 = Mathf.Min(S - 1, (int)(cx + r)), y0 = Mathf.Max(0, (int)(cy - r)), y1 = Mathf.Min(S - 1, (int)(cy + r));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / r;
                    if (d >= 1f) continue;
                    px[y * S + x].r += a * Mathf.Pow(1f - d, sharp);
                }
        }
    }
}
