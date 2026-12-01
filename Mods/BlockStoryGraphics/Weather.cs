using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // The game's weather, read for the mod's look:
    //  * Overcast (cloudiness) and Sunny drive the weather mood (Atmos.Compose) and soften sun shadows/rays
    //  * RainIntensity drives the shader rain (Hidden/BlockStory/Weather); while it is drawn, the game's own rain
    //    particles are hidden (their sound and everything else keep working)
    internal static class Weather
    {
        internal static bool ShaderRain = true;
        internal static int DensityPct = 100, MoodPct = 100;
        internal static float RainIntensity { get; private set; }   // 0..1, precipitation of the current kind
        internal static int Kind { get; private set; }               // 0 rain, 1 snow, 2 sand
        internal static float WetRain => Kind == 0 ? RainIntensity : 0f;
        private static readonly ParticleSystemRenderer[] _gameFx = new ParticleSystemRenderer[3];
        internal static float Overcast { get; private set; }        // 0 clear .. 1 heavy clouds
        internal static bool Forced;                                // BenchTour: fixed rain / clouds
        internal static float ForcedRain, ForcedOvercast;
        internal static Vector2 Wind { get; private set; }          // m/s along world x/z, like the game's rain
        internal static int LastDrawn = -1000;                      // frame the shader rain was last drawn
        internal static bool Drawing => Time.frameCount - LastDrawn < 20;
        internal static bool CloudsOn = true, ShaftsOn = true;
        internal static int ShaftPct = 100;
        internal static float Cloudiness => _wc != null ? _wc.finalCloudiness : 0f;
        internal static float Humidity => _wc != null ? _wc.finalHumidity : 0.5f;
        internal static int DramaPct = 100;
        internal static int CloudsLastDrawn = -1000;
        private static Vector2 _drift;
        private static GameObject _cloudRoot;
        private static Renderer[] _gameClouds;
        private static bool _cloudsHidden;
        private static float _nextCloudScan;
        internal static bool CloudShadows = true;
        private static float _cloudBase;
        private static bool _baseInit;

        // ---------------------------------------------------------------- rain drops (world-space particles)
        private static ParticleSystem _drops;
        private static Material _dropMat;
        private static Vector3 _lastCam;
        private static bool _dropsLogged;

        private static void UpdateRainDrops(Camera cam)
        {
            bool on = ShaderRain && Gfx.Advanced && cam != null && PostFx.RainDropShader != null && PostFx.RainDropShader.isSupported;
            float k = on && Kind == 0 ? RainIntensity * Mathf.Clamp(DensityPct / 100f, 0f, 2f) : 0f;
            if (k < 0.003f)
            {
                if (_drops != null) { var em0 = _drops.emission; em0.rateOverTime = 0f; }
                return;
            }
            try
            {
                if (_drops == null) BuildDrops();
                var t = cam.transform;
                Vector3 cp = t.position;
                Vector3 camVel = Time.deltaTime > 0f ? (cp - _lastCam) / Time.deltaTime : Vector3.zero;
                if (camVel.sqrMagnitude > 900f) camVel = Vector3.zero;          // teleport
                _lastCam = cp;
                const float fall = 11f, height = 16f;
                Vector2 wind = Wind * 0.6f;
                if (wind.magnitude > 5f) wind = wind.normalized * 5f;           // rain leans, never flies sideways
                float life = (height + 5f) / fall;
                // emitter above the player, a little ahead of where they walk and upwind
                _drops.transform.position = cp + Vector3.up * height + camVel * (life * 0.5f) - new Vector3(wind.x, 0f, wind.y) * (life * 0.5f);
                var main = _drops.main;
                main.startLifetime = life;
                var vel = _drops.velocityOverLifetime;
                vel.x = new ParticleSystem.MinMaxCurve(wind.x);
                vel.y = new ParticleSystem.MinMaxCurve(-fall);
                vel.z = new ParticleSystem.MinMaxCurve(wind.y);
                var em = _drops.emission;
                em.rateOverTime = 6500f * Mathf.Min(k, 1.6f);
                var day = DayTimeManager.instance;
                Color sky = RenderSettings.fogColor;
                Color sunc = day != null ? day.realSun : Color.white;
                Color c = Color.Lerp(sky, sunc, 0.35f) * 1.05f;
                Color nightC = new Color(0.34f, 0.38f, 0.46f) * (0.75f + 0.35f * Sky.MoonIllum);
                c = new Color(Mathf.Max(c.r, nightC.r), Mathf.Max(c.g, nightC.g), Mathf.Max(c.b, nightC.b)) * (1f + 4f * Atmos.Current.flash);
                c.a = 0.32f + 0.18f * Mathf.Clamp01(k);
                Shader.SetGlobalColor("_BS_RainDrop", c);
                LastDrawn = Time.frameCount;
                if (!_dropsLogged) { _dropsLogged = true; Plugin.Log.LogInfo("Rain drops: world-space particles"); }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Rain drops: " + e.Message + " - back to the game's rain");
                ShaderRain = false;
            }
        }

        private static void BuildDrops()
        {
            // a thin soft streak
            var tex = new Texture2D(8, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "BlockStory RainDrop" };
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 8; x++)
                {
                    float dx = (x - 3.5f) / 3.5f, v = y / 63f;
                    float a = Mathf.Exp(-dx * dx * 3f) * Mathf.Sin(v * Mathf.PI);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            tex.Apply(false, true);
            _dropMat = new Material(PostFx.RainDropShader) { mainTexture = tex, hideFlags = HideFlags.HideAndDontSave };

            var go = new GameObject("MegaGfx_RainDrops");
            Object.DontDestroyOnLoad(go);
            _drops = go.AddComponent<ParticleSystem>();
            _drops.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var m = _drops.main;
            m.loop = true;
            m.duration = 5f;
            m.playOnAwake = false;
            m.simulationSpace = ParticleSystemSimulationSpace.World;
            m.maxParticles = 16000;
            m.startSpeed = 0f;
            m.startSize = new ParticleSystem.MinMaxCurve(0.008f, 0.013f);
            m.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 1f, 1f, 0.55f), new Color(1f, 1f, 1f, 1f));
            var sh = _drops.shape;
            sh.shapeType = ParticleSystemShapeType.Box;
            sh.scale = new Vector3(44f, 0.5f, 44f);
            var vel = _drops.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(0f);
            vel.y = new ParticleSystem.MinMaxCurve(-11f);
            vel.z = new ParticleSystem.MinMaxCurve(0f);
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.05f;
            r.lengthScale = 1f;
            r.cameraVelocityScale = 0f;
            r.sortMode = ParticleSystemSortMode.None;
            r.minParticleSize = 0f;
            r.maxParticleSize = 0.25f;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.material = _dropMat;
            _drops.Play();
        }

        private static WeatherController _wc;
        private static float _nextFind;
        private static bool _logged;
        private static ParticleSystemRenderer _rainRenderer;
        private static readonly AccessTools.FieldRef<WeatherController, float> ParticlesPercent =
            AccessTools.FieldRefAccess<WeatherController, float>("particlesPercent");

        internal static void Update()
        {
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            if (_wc == null && Time.unscaledTime > _nextFind)
            {
                _nextFind = Time.unscaledTime + 2f;
                _wc = Object.FindAnyObjectByType<WeatherController>();
            }
            float rain = 0f, cloud = 0f;
            if (_wc != null)
            {
                try
                {
                    cloud = _wc.finalCloudiness;
                    var effs = new[] { _wc.rain != null ? _wc.rain.effect : null, _wc.snow != null ? _wc.snow.effect : null, _wc.sand != null ? _wc.sand.effect : null };
                    int kind = -1;
                    for (int i = 0; i < 3; i++)
                        if (WeatherController.isWeather && effs[i] != null && effs[i].activeInHierarchy) { kind = i; break; }
                    if (kind >= 0) { rain = Mathf.Clamp01(ParticlesPercent(_wc)); if (kind != Kind && RainIntensity < 0.05f) Kind = kind; }
                    float ws = _wc.rain != null ? _wc.rain.windStrength : 8f;
                    Wind = new Vector2(_wc.wind.x, _wc.wind.z) * ws;

                    // the game's rain / snow / sand particles: hidden while ours are on screen
                    bool hide = ShaderRain && Gfx.Advanced && Drawing;
                    for (int i = 0; i < 3; i++)
                    {
                        if (effs[i] == null) continue;
                        if (_gameFx[i] == null || _gameFx[i].gameObject != effs[i]) _gameFx[i] = effs[i].GetComponent<ParticleSystemRenderer>();
                        bool h = hide && i == Kind && (i == 0 || Precip.Enabled);
                        if (_gameFx[i] != null && _gameFx[i].enabled == h) _gameFx[i].enabled = !h;
                    }
                    if (kind >= 0 && kind != Kind) rain = 0f;            // the old kind fades out first
                    bool raining = rain > 0f;
                    if (!_logged && raining)
                    {
                        _logged = true;
                        Plugin.Log.LogInfo($"Weather: rain {rain:0.00}, cloudiness {cloud:0.00}, humidity {_wc.finalHumidity:0.00}, wind {Wind}");
                    }
                }
                catch (Exception e) { Plugin.Log.LogWarning("Weather: " + e.Message); _wc = null; }
            }
            // the benchmark sets the weather of the mod's effects (the game's own weather is left alone)
            if (Forced) { RainIntensity = ForcedRain; Overcast = ForcedOvercast; if (ForcedRain > 0f) Kind = 0; return; }
            // drops appear and stop over a few seconds, clouds roll in slowly
            RainIntensity = Mathf.MoveTowards(RainIntensity, rain, dt / 3f);
            float over = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.35f, 0.85f, cloud));
            Overcast = Mathf.MoveTowards(Overcast, over, dt / 6f);
        }

        // light for clouds and water glitter (the sun by day, the moon dimly by night), the cloud layer, and hiding
        // the game's own clouds while the mod's are on screen
        internal static void UpdateSky(Camera cam)
        {
            var day = DayTimeManager.instance;
            Vector3 dir = Vector3.up;
            float strength = 0f;
            bool sun = true;
            Color lc = Color.white;
            if (day != null)
            {
                if (day.sunLight != null && day.sunLight.enabled && day.sunLight.intensity > 0.01f)
                {
                    dir = -day.sunLight.transform.forward; strength = Mathf.Clamp01(day.sunLight.intensity); lc = day.realSun;
                }
                else if (day.moonLight != null && day.moonLight.enabled && day.moonLight.intensity > 0.01f)
                {
                    dir = -day.moonLight.transform.forward; strength = 0.25f * Mathf.Clamp01(day.moonLight.intensity);
                    sun = false; lc = new Color(0.55f, 0.65f, 0.85f);
                }
            }
            if (dir.y <= 0f) strength = 0f;
            Shader.SetGlobalVector("_BS_Glint", new Vector4(dir.x, dir.y, dir.z, (sun ? 1f : -1f) * strength * (1f - 0.9f * Overcast)));
            Shader.SetGlobalColor("_BS_GlintColor", lc);
            // light shafts: the same light, a thin haze everywhere (the valley fog adds to it in the shader)
            float shaftK = strength * (1f - 0.85f * Overcast) * (sun ? 1f : 0.6f) * ShaftPct / 100f;
            Shader.SetGlobalVector("_BS_Shaft", new Vector4(dir.x, dir.y, dir.z, shaftK));
            Color shc = lc; shc.a = 0.0016f * (1f + 0.6f * RainIntensity);
            if (Atmos.Current.underwater) { shc.r *= 0.5f; shc.g *= 0.85f; }
            Shader.SetGlobalColor("_BS_ShaftCol", shc);

            bool on = CloudsOn && Gfx.Advanced && Atmos.OnSurface && cam != null;
            float drama = DramaPct / 100f;
            float cloud = _wc != null ? _wc.finalCloudiness : 0.35f;
            float dtg = Mathf.Min(0.1f, Time.deltaTime);
            // drift with the game's wind (a few metres per second, like real clouds)
            Vector2 w = _wc != null ? new Vector2(_wc.wind.x, _wc.wind.z) : new Vector2(1f, 0.3f);
            if (w.sqrMagnitude < 0.0001f) w = new Vector2(1f, 0.3f);
            float windK = _wc != null ? Mathf.Clamp(_wc.windStrength, 0.5f, 10f) : 2f;
            _drift += w.normalized * (2f + 1.2f * windK) * dtg;
            if (Mathf.Abs(_drift.x) > 60000f || Mathf.Abs(_drift.y) > 60000f) _drift = Vector2.zero;
            // the slab sits at a world height that only slowly follows the player (flying up brings you closer)
            if (cam != null)
            {
                float want = cam.transform.position.y + 150f;
                if (!_baseInit) { _cloudBase = want; _baseInit = true; }
                _cloudBase = Mathf.MoveTowards(_cloudBase, want, Time.unscaledDeltaTime * 3f);
            }
            float coverage = Mathf.Lerp(0.16f, 0.96f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.15f, 1f, cloud)));
            float density = Mathf.Lerp(0.9f, 1.7f, Mathf.InverseLerp(0.4f, 1f, cloud)) * (0.8f + 0.2f * drama);
            float thickness = Mathf.Lerp(90f, 170f, Mathf.InverseLerp(0.3f, 1f, cloud));
            int steps = CloudRenderer.EffQuality >= 3 ? 32 : CloudRenderer.EffQuality == 2 ? 24 : 16;
            Shader.SetGlobalVector("_BS_Cloud0", new Vector4(coverage, density, _cloudBase, on ? 1f : 0f));
            Shader.SetGlobalVector("_BS_Cloud1", new Vector4(_drift.x, _drift.y, Time.time, drama));
            Shader.SetGlobalVector("_BS_Cloud2", new Vector4(thickness, steps, 35f, CloudShadows ? 0.55f : 0f));
            Shader.SetGlobalVector("_BS_CloudSun", new Vector4(dir.x, dir.y, dir.z, strength));
            if (cam != null)
            {
                const float size = 8000f;
                float cell = size / 256f;
                Vector3 cp = cam.transform.position;
                Shader.SetGlobalVector("_BS_CloudMapP", new Vector4(Mathf.Round(cp.x / cell) * cell, Mathf.Round(cp.z / cell) * cell, size, 1f / size));
                Shader.SetGlobalVector("_BS_CloudCam", cp);
            }
            Color fog = RenderSettings.fogColor;
            Color sunC = day != null ? day.realSun : Color.white;
            float golden = sun ? Mathf.Clamp01(1f - Mathf.Abs(dir.y - 0.12f) / 0.2f) : 0f;
            Color lit = sun ? Color.Lerp(sunC * 1.5f, new Color(1.4f, 0.72f, 0.4f) * Mathf.Max(0.3f, sunC.maxColorComponent), golden * 0.65f)
                            : lc * 0.5f;
            Color dark = Color.Lerp(fog * 0.55f, new Color(0.09f, 0.095f, 0.11f), Mathf.Clamp01(0.2f * drama + 0.45f * RainIntensity + 0.2f * Overcast));
            Color amb = fog * Mathf.Lerp(0.95f, 0.7f, Mathf.Clamp01(drama * 0.5f)) + new Color(0.04f, 0.06f, 0.12f) * (sun ? strength : 0.2f);
            amb.a = Atmos.Current.flash;
            Shader.SetGlobalColor("_BS_CloudLit", lit);
            Shader.SetGlobalColor("_BS_CloudDark", dark);
            Shader.SetGlobalColor("_BS_CloudAmb", amb);
            Shader.SetGlobalColor("_BS_CloudHaze", fog);
            CloudRenderer.Update(cam);
            UpdateRainDrops(cam);
            Precip.Update(cam);

            // the game's cloud dome: hidden while ours are drawn
            var root = day != null ? day.clouds : null;
            if (root != _cloudRoot || Time.unscaledTime > _nextCloudScan)
            {
                _nextCloudScan = Time.unscaledTime + 5f;
                if (root != _cloudRoot && _gameClouds != null && _cloudsHidden)
                    foreach (var r in _gameClouds) if (r != null) r.enabled = true;
                if (root != _cloudRoot) _cloudsHidden = false;
                _cloudRoot = root;
                _gameClouds = root != null ? root.GetComponentsInChildren<Renderer>(true) : null;
                if (_gameClouds != null && _cloudsHidden) foreach (var r in _gameClouds) if (r != null) r.enabled = false;
            }
            bool hide = on && Time.frameCount - CloudsLastDrawn < 20;
            if (_gameClouds != null && hide != _cloudsHidden)
            {
                foreach (var r in _gameClouds) if (r != null) r.enabled = !hide;
                _cloudsHidden = hide;
            }
        }
    }
}
