using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Snow and sand storms, like the mod's rain: world-space particles around the player (the player walks through
    // them), hidden under roofs and tree crowns by Hidden/BlockStory/RainDrop, and the game's own snow/sand particles
    // hidden while these are drawn. While it snows, the tops of blocks under the open sky slowly turn white
    // (patchy at first) and melt after the snowfall (VoxelLighting.shader, _BS_Snow).
    internal static class Precip
    {
        internal static bool SnowCoverOn = true;
        internal static float SnowCover { get; private set; }

        private static ParticleSystem _snow, _sand;
        private static Material _snowMat, _sandMat;
        private static Vector3 _lastCam;
        private static bool _logged;

        internal static bool Enabled = false;     // snow and sand: the game's own particles (too heavy for what they add)

        internal static void Update(Camera cam)
        {
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            if (!Enabled)
            {
                SnowCover = 0f;
                Shader.SetGlobalVector("_BS_Snow", Vector4.zero);
                if (_snow != null) { var e0 = _snow.emission; e0.rateOverTime = 0f; }
                if (_sand != null) { var e1 = _sand.emission; e1.rateOverTime = 0f; }
                return;
            }
            bool snowing = Weather.Kind == 1 && Weather.RainIntensity > 0.02f;
            float target = SnowCoverOn && Gfx.Advanced && snowing ? Mathf.Clamp01(0.35f + Weather.RainIntensity) : 0f;
            SnowCover = Mathf.MoveTowards(SnowCover, target, dt * (target > SnowCover ? 1f / 60f : 1f / (Weather.Kind == 1 ? 240f : 50f)));
            Shader.SetGlobalVector("_BS_Snow", new Vector4(SnowCover, 0f, 0f, 0f));

            bool on = Weather.ShaderRain && Gfx.Advanced && cam != null && PostFx.RainDropShader != null && PostFx.RainDropShader.isSupported;
            float k = on ? Weather.RainIntensity * Mathf.Clamp(Weather.DensityPct / 100f, 0f, 2f) : 0f;
            float kSnow = Weather.Kind == 1 ? k : 0f, kSand = Weather.Kind == 2 ? k : 0f;
            try
            {
                if (cam != null)
                {
                    Vector3 cp = cam.transform.position;
                    Vector3 camVel = Time.deltaTime > 0f ? (cp - _lastCam) / Time.deltaTime : Vector3.zero;
                    if (camVel.sqrMagnitude > 900f) camVel = Vector3.zero;
                    _lastCam = cp;
                    UpdateSnow(cp, camVel, kSnow);
                    UpdateSand(cp, camVel, kSand);
                }
                if (kSnow > 0.003f || kSand > 0.003f)
                {
                    Weather.LastDrawn = Time.frameCount;
                    if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Precipitation: {(kSnow > 0 ? "snow" : "sand")} particles"); }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Snow/sand: " + e.Message + " - back to the game's particles");
                Weather.ShaderRain = false;
            }
        }

        private static void UpdateSnow(Vector3 cp, Vector3 camVel, float k)
        {
            if (k < 0.003f) { if (_snow != null) { var e0 = _snow.emission; e0.rateOverTime = 0f; } return; }
            if (_snow == null) _snow = Build("MegaGfx_Snow", ref _snowMat, Flake(), ParticleSystemRenderMode.Billboard, 45000);
            const float fall = 1.7f, height = 9f;
            Vector2 wind = Weather.Wind * 0.3f;
            if (wind.magnitude > 4f) wind = wind.normalized * 4f;
            float life = (height + 4f) / fall;
            _snow.transform.position = cp + Vector3.up * height + camVel * (life * 0.4f) - new Vector3(wind.x, 0f, wind.y) * (life * 0.5f);
            var m = _snow.main;
            m.startLifetime = life;
            m.startSize = new ParticleSystem.MinMaxCurve(0.035f, 0.08f);
            var v = _snow.velocityOverLifetime;
            v.x = new ParticleSystem.MinMaxCurve(wind.x);
            v.y = new ParticleSystem.MinMaxCurve(-fall * 1.25f, -fall * 0.75f);
            v.z = new ParticleSystem.MinMaxCurve(wind.y);
            var em = _snow.emission;
            // heavier snowfall: many more flakes
            float kk = Mathf.Min(k, 1.6f);
            em.rateOverTime = 700f + 5200f * Mathf.Pow(kk, 1.3f);
            var day = DayTimeManager.instance;
            Color light = Color.Lerp(RenderSettings.fogColor, day != null ? day.realSun : Color.white, 0.55f);
            // at night the flakes still catch the moonlight
            float lum = Mathf.Max(0.5f + 0.2f * Sky.MoonIllum * Atmos.Night, light.maxColorComponent);
            Color c = new Color(0.95f, 0.97f, 1f) * lum * (1f + 3f * Atmos.Current.flash);
            c.a = Mathf.Lerp(0.7f, 0.95f, Mathf.Clamp01(kk));
            _snowMat.SetColor("_DropColor", c);
        }

        private static void UpdateSand(Vector3 cp, Vector3 camVel, float k)
        {
            if (k < 0.003f) { if (_sand != null) { var e0 = _sand.emission; e0.rateOverTime = 0f; } return; }
            if (_sand == null) _sand = Build("MegaGfx_Sand", ref _sandMat, Streak(), ParticleSystemRenderMode.Stretch, 50000);
            Vector2 w = Weather.Wind;
            if (w.sqrMagnitude < 0.01f) w = new Vector2(1f, 0.2f);
            Vector2 dir = w.normalized;
            float speed = Mathf.Clamp(w.magnitude * 1.2f, 7f, 16f);
            const float life = 2.0f;
            // the cloud of grains comes from upwind and flies past the player
            _sand.transform.position = cp + Vector3.up * 3f + camVel * (life * 0.5f) - new Vector3(dir.x, 0f, dir.y) * (speed * life * 0.5f);
            var m = _sand.main;
            m.startLifetime = life;
            m.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.028f);
            var v = _sand.velocityOverLifetime;
            v.x = new ParticleSystem.MinMaxCurve(dir.x * speed * 0.8f, dir.x * speed * 1.2f);
            v.y = new ParticleSystem.MinMaxCurve(-0.6f, 0.4f);
            v.z = new ParticleSystem.MinMaxCurve(dir.y * speed * 0.8f, dir.y * speed * 1.2f);
            var em = _sand.emission;
            // a desert storm gets very thick
            float kk = Mathf.Min(k, 1.6f);
            em.rateOverTime = 2500f + 19000f * Mathf.Pow(kk, 1.2f);
            var day = DayTimeManager.instance;
            float l = day != null ? Mathf.Max(0.38f, day.realSun.maxColorComponent) : 1f;
            Color c = new Color(0.86f, 0.7f, 0.48f) * l;
            c.a = Mathf.Lerp(0.45f, 0.75f, Mathf.Clamp01(kk));
            _sandMat.SetColor("_DropColor", c);
        }

        private static ParticleSystem Build(string name, ref Material mat, Texture2D tex, ParticleSystemRenderMode mode, int max)
        {
            mat = new Material(PostFx.RainDropShader) { mainTexture = tex, hideFlags = HideFlags.HideAndDontSave };
            var go = new GameObject(name);
            Object.DontDestroyOnLoad(go);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var m = ps.main;
            m.loop = true; m.duration = 5f; m.playOnAwake = false;
            m.simulationSpace = ParticleSystemSimulationSpace.World;
            m.maxParticles = max;
            m.startSpeed = 0f;
            m.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 1f, 1f, 0.6f), Color.white);
            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Box;
            sh.scale = mode == ParticleSystemRenderMode.Billboard ? new Vector3(44f, 0.5f, 44f) : new Vector3(30f, 8f, 30f);
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(0f); vel.y = new ParticleSystem.MinMaxCurve(0f); vel.z = new ParticleSystem.MinMaxCurve(0f);
            if (mode == ParticleSystemRenderMode.Billboard)
            {
                // flakes drift and swirl
                var n = ps.noise; n.enabled = true; n.strength = 0.55f; n.frequency = 0.35f; n.scrollSpeed = 0.25f; n.damping = true;
                n.quality = ParticleSystemNoiseQuality.Low;
            }
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = mode;
            if (mode == ParticleSystemRenderMode.Stretch) { r.velocityScale = 0.035f; r.lengthScale = 1f; }
            r.cameraVelocityScale = 0f;
            r.sortMode = ParticleSystemSortMode.None;
            r.minParticleSize = 0f;
            r.maxParticleSize = 0.25f;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.material = mat;
            ps.Play();
            return ps;
        }

        private static Texture2D Flake()
        {
            const int s = 16;
            var t = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "BlockStory SnowFlake" };
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float dx = (x - 7.5f) / 7.5f, dy = (y - 7.5f) / 7.5f;
                    float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
                }
            t.Apply(false, true);
            return t;
        }

        private static Texture2D Streak()
        {
            var t = new Texture2D(8, 32, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "BlockStory SandStreak" };
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 8; x++)
                {
                    float dx = (x - 3.5f) / 3.5f, v = y / 31f;
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Exp(-dx * dx * 3f) * Mathf.Sin(v * Mathf.PI)));
                }
            t.Apply(false, true);
            return t;
        }
    }
}
