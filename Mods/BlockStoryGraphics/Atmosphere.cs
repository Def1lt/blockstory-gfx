using System;
using Blocksters.MathLib;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    internal enum Zone { Surface, Underworld, Hell, Space }

    // Everything the dynamic look depends on, already smoothed. Read by PostFx every frame.
    internal struct Mood
    {
        public float exposure, saturation, contrast, temperature, tint;
        public Color filter;
        public float vignette, lowHealth, critical, grain, chroma, heat, water, flash, godRays, hell, tunnel;
        public bool underwater;
    }

    internal static class Atmos
    {
        // menu toggles
        internal static bool EyeAdaptation = true, MoonlitNights = true, DynamicMood = true, BiomeColors = true,
                             LowHealthVignette = true, UnderwaterFx = true, HeatHaze = true, Lightning = true,
                             TorchFlicker = true, FilmGrain = true;
        internal static int NightDarkness = 100, GrainStrength = 100;
        internal static float Night => _night;
        internal static float Rain => _rain;
        internal static bool InHell => _zone == Zone.Hell;
        internal static bool HitReactions = true;

        // heavy single hits on the player: >=30% tunnel vision + chroma + muffled sound, >=50% longer muffling,
        // >=70% also a hard camera shake
        private static float _prevHealth = -1f, _hitAcc, _hitStart, _shock, _muffle, _muffleTime = 1.3f, _shake;
        private static HealthBase _trackedHealth;
        private static Camera _shakeCam;
        private static Quaternion _shakeRot;
        private static Vector3 _shakePos;
        private static bool _shaken, _shakeHooked;
        internal static float Outdoors => _zone == Zone.Surface ? _skyOpen : 0f;
        internal static bool OnSurface => _zone == Zone.Surface;

        internal static Mood Current = new Mood { filter = Color.white, godRays = 1f };

        // raw state
        private static Zone _zone;
        private static bool _underwater, _inLava;
        private static float _waterAdapt;           // the eyes getting used to the water (0..1), and back to the air
        private static float _skyOpen = 1f, _health = 1f, _rain, _night, _golden;
        private static float _biomeTemp, _biomeTint, _biomeSat;
        private static float _nextSlow, _nextBiome;
        private static float _flashUntil = -10f, _flashStart;
        private static GameObject _player;
        private static HealthBase _healthComp;
        private static float sHell, sContrast;
        private static WeatherController _weather;
        private static Zone _loggedZone = (Zone)(-1);

        // smoothed outputs
        private static float sExposure, sSat, sTemp, sTint, sVig, sLowHp, sCrit, sGrain, sChroma, sHeat, sWater, sGod = 1f;
        private static Color sFilter = Color.white;

        internal static void TriggerLightning()
        {
            if (!Lightning) return;
            _flashStart = Time.time;
            _flashUntil = Time.time + 0.55f;
        }

        internal static void Update()
        {
            var cam = Camera.main;
            if (cam == null) return;
            if (Time.unscaledTime > _nextSlow) { _nextSlow = Time.unscaledTime + 0.25f; SampleState(cam); }
            if (Time.unscaledTime > _nextBiome) { _nextBiome = Time.unscaledTime + 2f; SampleBiome(cam.transform.position); }
            if ((TorchFlicker || HandLight.Enabled) && Gfx.Advanced) FlickerTorch(); else { HandLight.Now = 0f; RestoreTorch(); }
            Weather.Update();
            TrackHits();
            ApplyCritical(cam);
            ApplyShake(cam);
            Compose();
        }

        // ---------------------------------------------------------------- state sampling
        private static void SampleState(Camera cam)
        {
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            Vector3 p = cam.transform.position;
            _underwater = _inLava = false;
            _zone = Zone.Surface;
            if (world != null)
            {
                var b = world[new Vector3i(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), Mathf.FloorToInt(p.z))];
                var t = b.type;
                if (t != null)
                {
                    string n = t.name ?? "";
                    if (t.liquid) { if (n.Contains("Lava")) _inLava = true; else _underwater = true; }
                    if (t.air)
                    {
                        // the game stores the environment in the air block's data (see AirBlock.getLight)
                        switch (b.data)
                        {
                            case 2: _zone = Zone.Hell; break;
                            case 3: _zone = Zone.Underworld; break;
                            case 5: case 8: case 9: case 10: _zone = Zone.Space; break;
                        }
                    }
                }
            }
            if (p.y < -240f) _zone = Zone.Hell;
            if (_zone != _loggedZone) { _loggedZone = _zone; Plugin.Log.LogInfo("Atmosphere zone: " + _zone); }

            _skyOpen = Mathf.Lerp(_skyOpen, Ambient.SkyOpen(p), 0.6f);

            // health
            if (_player == null) { _player = GameObject.FindGameObjectWithTag("Player"); _healthComp = null; }
            if (_player != null && _healthComp == null) _healthComp = _player.GetComponentInChildren<HealthBase>();
            if (_healthComp != null)
            {
                float max = Mathf.Max(1f, _healthComp.GetMaxHealth());
                _health = Mathf.Clamp01(_healthComp.GetHealth() / max);
            }

            // weather
            if (_weather == null) _weather = Object.FindAnyObjectByType<WeatherController>();
            _rain = _weather != null ? Mathf.Clamp01(Mathf.InverseLerp(_weather.weatherThreshold, 1f, _weather.humidity)) : 0f;

            // time of day
            float sunUp = 0.5f;
            var day = DayTimeManager.instance;
            if (day != null && day.sunLight != null) sunUp = -day.sunLight.transform.forward.y;
            _night = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.08f, 0.12f, sunUp));
            _golden = sunUp > -0.05f ? Mathf.Clamp01(1f - Mathf.Abs(sunUp - 0.1f) / 0.18f) : 0f;
        }

        // Ground under/around the player decides a very light biome tint.
        private static void SampleBiome(Vector3 p)
        {
            _biomeTemp = _biomeTint = _biomeSat = 0f;
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            if (world == null || _zone != Zone.Surface) return;
            int samples = 0;
            float temp = 0, tint = 0, sat = 0;
            for (int dx = -12; dx <= 12; dx += 6)
                for (int dz = -12; dz <= 12; dz += 6)
                {
                    int x = Mathf.FloorToInt(p.x) + dx, z = Mathf.FloorToInt(p.z) + dz;
                    for (int y = Mathf.FloorToInt(p.y) + 4; y > p.y - 16; y--)
                    {
                        var t = world[new Vector3i(x, y, z)].type;
                        if (t == null || t.air) continue;
                        string n = (t.name ?? "").ToLowerInvariant();
                        samples++;
                        if (n.Contains("sand")) { temp += 7; sat += 3; }
                        else if (n.Contains("snow") || n.Contains("ice")) { temp -= 9; sat -= 6; }
                        else if (n.Contains("swamp") || n.Contains("mud")) { tint -= 8; sat -= 8; temp -= 2; }
                        else if (n.Contains("jungle")) { sat += 6; tint -= 3; }
                        else if (n.Contains("devil") || n.Contains("lava")) { temp += 10; }
                        break;
                    }
                }
            if (samples == 0) return;
            _biomeTemp = temp / samples; _biomeTint = tint / samples; _biomeSat = sat / samples;
        }

        // ---------------------------------------------------------------- composing the look
        private static void Compose()
        {
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            bool surface = _zone == Zone.Surface;
            float outdoors = surface ? _skyOpen : 0f;
            float water = UnderwaterFx && _underwater ? 1f : 0f;
            // diving in, the water looks dark at first and the eyes open up over a few seconds; coming out, the air
            // dazzles for a moment
            _waterAdapt = Mathf.MoveTowards(_waterAdapt, water, dt / (water > 0.5f ? 5f : 1.8f));
            float adaptEv = water > 0.5f ? -0.45f + 0.6f * _waterAdapt : 0.55f * _waterAdapt;
            float hell = _zone == Zone.Hell || _inLava ? 1f : 0f;

            float moon = MoonlitNights ? _night * outdoors * (NightDarkness / 100f) : 0f;
            float rain = DynamicMood ? _rain * outdoors : 0f;
            float golden = DynamicMood ? _golden * outdoors : 0f;
            float hurt = DynamicMood ? Mathf.Clamp01((0.6f - _health) / 0.6f) : 0f;
            float lowHp = LowHealthVignette ? Mathf.Clamp01((0.35f - _health) / 0.35f) : 0f;
            float critical = LowHealthVignette && Gfx.Advanced && _healthComp != null && !_healthComp.IsDead() ? Mathf.Clamp01((0.14f - _health) / 0.08f) : 0f;
            float biome = BiomeColors && surface ? 0.6f : 0f;     // deliberately subtle

            float shock = Mathf.Clamp01(_shock);
            // weather mood: a clear day is a little brighter and warmer, clouds make it grey, a storm gloomy
            float moodK = DynamicMood && surface ? Weather.MoodPct / 100f : 0f;
            float over = Weather.Overcast * moodK * Mathf.Lerp(0.5f, 1f, outdoors);
            float storm = Mathf.Max(rain, Weather.RainIntensity * outdoors) * moodK;
            float sunny = (1f - Weather.Overcast) * (1f - _night) * outdoors * moodK;
            float exposure = -0.75f * moon - 0.3f * water + adaptEv + 0.6f * hell - 0.25f * shock
                             + 0.12f * sunny - 0.22f * over - 0.18f * storm;
            float sat = -22f * moon + 6f * golden - 30f * hurt + biome * _biomeSat - 15f * water + 12f * hell - 35f * shock
                        + 8f * sunny - 16f * over - 12f * storm;
            float temp = -22f * moon + 10f * golden + biome * _biomeTemp + 24f * hell - 10f * water
                         + 3f * sunny - 5f * over - 4f * storm;
            float contrast = 6f * sunny - 8f * over;
            if (Sky.MoonOn && Gfx.Advanced) exposure += moon * (Sky.MoonIllum - 0.55f) * 0.35f;
            float tint = biome * _biomeTint;
            Color filter = Color.Lerp(Color.white, new Color(0.78f, 0.86f, 1f), moon);
            filter *= Color.Lerp(Color.white, new Color(0.62f, 0.86f, 0.9f), water);
            filter *= Color.Lerp(Color.white, new Color(1f, 0.8f, 0.6f), hell);                 // fire
            filter *= Color.Lerp(Color.white, new Color(0.93f, 0.96f, 1f), over);
            filter *= Color.Lerp(Color.white, new Color(0.9f, 0.94f, 1.02f), storm);

            float grain = FilmGrain ? (0.28f + 0.22f * _night * (surface ? 1f : 0.5f) + 0.1f * (1f - _skyOpen)) * (GrainStrength / 100f) : 0f;
            float chroma = 0.12f * lowHp + 0.3f * critical + 0.15f * water + 0.65f * shock;
            float heat = HeatHaze ? hell : 0f;
            float vig = 0.12f * water;
            float god = (1f - water) * (surface ? 1f : 0f) * (1f - _night) * (1f - 0.85f * Weather.Overcast);

            float k = 1f - Mathf.Exp(-dt * 2.5f);              // ~0.4 s to settle
            sExposure = Mathf.Lerp(sExposure, exposure, k);
            sSat = Mathf.Lerp(sSat, sat, k);
            sTemp = Mathf.Lerp(sTemp, temp, k);
            sContrast = Mathf.Lerp(sContrast, contrast, k);
            sTint = Mathf.Lerp(sTint, tint, k);
            sFilter = Color.Lerp(sFilter, filter, k);
            sGrain = Mathf.Lerp(sGrain, grain, k);
            sChroma = Mathf.Lerp(sChroma, chroma, k);
            sHeat = Mathf.Lerp(sHeat, heat, k);
            float kw = 1f - Mathf.Exp(-dt * 8f);               // entering/leaving water is quick
            sWater = Mathf.Lerp(sWater, water, kw);
            sVig = Mathf.Lerp(sVig, vig, kw);
            sLowHp = Mathf.Lerp(sLowHp, lowHp, k);
            sCrit = Mathf.Lerp(sCrit, critical, 1f - Mathf.Exp(-dt * 1.5f));
            sGod = Mathf.Lerp(sGod, god, kw);
            sHell = Mathf.Lerp(sHell, hell, k);

            // lightning: two quick flickers, then a fade
            float flash = 0f;
            if (Time.time < _flashUntil)
            {
                float t = Time.time - _flashStart;
                flash = Mathf.Exp(-t * 9f) + 0.6f * Mathf.Exp(-Mathf.Abs(t - 0.22f) * 25f);
                flash *= outdoors > 0.2f ? 1f : 0.3f;
            }

            Current = new Mood
            {
                exposure = sExposure, saturation = sSat, temperature = sTemp, tint = sTint, filter = sFilter, contrast = sContrast,
                grain = sGrain, chroma = sChroma, heat = sHeat, water = sWater, vignette = sVig, lowHealth = sLowHp, critical = sCrit,
                flash = flash, godRays = sGod, underwater = _underwater && UnderwaterFx, hell = sHell, tunnel = shock,
            };
        }

        // ---------------------------------------------------------------- near death: muffled hearing, wider view
        private static AudioLowPassFilter _lowPass;
        private static AudioListener _listener;
        private static Camera _fovCam;
        private static float _fovBase = -1f, _fovWritten = -1f;

        private static void ApplyCritical(Camera cam)
        {
            float c = Current.critical;
            float audio = Mathf.Max(c, Mathf.Clamp01(_muffle));
            try
            {
                if (_listener == null || !_listener.isActiveAndEnabled) _listener = Object.FindAnyObjectByType<AudioListener>();
                var listener = _listener;
                if (listener != null)
                {
                    if (_lowPass == null || _lowPass.gameObject != listener.gameObject)
                    {
                        _lowPass = listener.GetComponent<AudioLowPassFilter>() ?? listener.gameObject.AddComponent<AudioLowPassFilter>();
                        _lowPass.lowpassResonanceQ = 1f;
                    }
                    _lowPass.enabled = audio > 0.01f;
                    _lowPass.cutoffFrequency = Mathf.Lerp(22000f, 750f, audio);
                }
            }
            catch { }

            if (_fovCam != cam) { _fovCam = cam; _fovBase = -1f; _fovWritten = -1f; }
            float cur = cam.fieldOfView;
            if (!Mathf.Approximately(cur, _fovWritten)) _fovBase = cur;      // the game (or the FOV setting) changed it
            if (_fovBase <= 0f) return;
            if (c > 0.001f)
            {
                float v = _fovBase + 7f * c + 0.8f * c * Mathf.Sin(Time.time * 3.2f);
                cam.fieldOfView = v;
                _fovWritten = v;
            }
            else if (_fovWritten > 0f)
            {
                cam.fieldOfView = _fovBase;
                _fovWritten = -1f;
            }
        }

        // ---------------------------------------------------------------- heavy hits
        private static void TrackHits()
        {
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            _shock = Mathf.Max(0f, _shock - dt / 1.6f);
            _muffle = Mathf.Max(0f, _muffle - dt / _muffleTime);
            _shake = Mathf.Max(0f, _shake - dt / 0.9f);
        }

        // called by PlayerHitPatch for real damage (PlayerHealth.Attacked), never for a lower max health
        internal static void OnPlayerDamaged(float lost, float max)
        {
            if (lost <= 0f || max <= 0f) return;
            if (Time.time - _hitStart > 0.3f) { _hitAcc = 0f; _hitStart = Time.time; }    // one blow = damage within 0.3 s
            _hitAcc += lost;
            float f = _hitAcc / max;
            if (HitReactions && Gfx.Advanced && f >= 0.3f)
            {
                _shock = Mathf.Max(_shock, Mathf.Lerp(0.65f, 1f, Mathf.InverseLerp(0.3f, 0.7f, f)));
                if (f >= 0.5f) { _muffle = 1f; _muffleTime = 4.5f; }
                else if (_muffle < 0.7f) { _muffle = 0.7f; _muffleTime = 1.3f; }
                if (f >= 0.7f) _shake = 1f;
            }
        }

        private static void ApplyShake(Camera cam)
        {
            if (!_shakeHooked) { Camera.onPostRender += RestoreShake; _shakeHooked = true; }
            if (_shake <= 0.001f || cam == null) return;
            float s = _shake * _shake;
            float t = Time.unscaledTime * 38f;
            _shakeCam = cam;
            _shakeRot = cam.transform.localRotation;
            _shakePos = cam.transform.localPosition;
            _shaken = true;
            var e = new Vector3(Mathf.PerlinNoise(t, 0.3f) - 0.5f, Mathf.PerlinNoise(0.7f, t) - 0.5f, Mathf.PerlinNoise(t, t * 0.5f) - 0.5f);
            cam.transform.localRotation = _shakeRot * Quaternion.Euler(e.x * 9f * s, e.y * 9f * s, e.z * 5f * s);
            cam.transform.localPosition = _shakePos + new Vector3(e.y, e.x, 0f) * 0.09f * s;
        }

        private static void RestoreShake(Camera cam)
        {
            if (!_shaken || cam != _shakeCam || cam == null) return;
            cam.transform.localRotation = _shakeRot;
            cam.transform.localPosition = _shakePos;
            _shaken = false;
        }

        // ---------------------------------------------------------------- torch flicker
        // The held torch's light is a shader uniform on the terrain materials (_TorchIntensity, set by PlayerLight).
        private static float _torchBase = -1f, _torchWritten = -1f;
        private static bool _loggedProps;

        private static void FlickerTorch()
        {
            var day = DayTimeManager.instance;
            var mats = day != null ? day.groundMaterials : null;
            if (mats == null || mats.Length == 0 || mats[0] == null || !mats[0].HasProperty("_TorchIntensity")) return;
            if (!_loggedProps) { _loggedProps = true; LogTerrainProperties(mats[0]); }
            float cur = mats[0].GetFloat("_TorchIntensity");
            if (!Mathf.Approximately(cur, _torchWritten)) _torchBase = cur;   // the game changed it (equip/unequip)
            if (_torchBase <= 0f) { HandLight.Now = 0f; return; }
            float t = Time.time;
            float n = Mathf.PerlinNoise(t * 6.5f, 0.3f) * 0.6f + Mathf.PerlinNoise(t * 17f, 4.1f) * 0.4f;
            float v = _torchBase * (TorchFlicker ? 0.9f + 0.16f * n : 1f);
            HandLight.Now = v;
            float w = HandLight.Active ? v * HandLight.Fill : v;       // most of it comes from the hand light (with shadows)
            foreach (var m in mats) if (m != null) m.SetFloat("_TorchIntensity", w);
            _torchWritten = w;
        }

        private static void RestoreTorch()
        {
            if (_torchBase <= 0f || _torchWritten < 0f) return;
            var mats = DayTimeManager.instance != null ? DayTimeManager.instance.groundMaterials : null;
            if (mats != null) foreach (var m in mats) if (m != null && m.HasProperty("_TorchIntensity")) m.SetFloat("_TorchIntensity", _torchBase);
            _torchWritten = -1f;
        }

        private static void LogTerrainProperties(Material m)
        {
            try
            {
                var sh = m.shader;
                var names = new System.Collections.Generic.List<string>();
                for (int i = 0; i < sh.GetPropertyCount(); i++) names.Add(sh.GetPropertyName(i));
                Plugin.Log.LogInfo($"Terrain shader '{sh.name}' properties: {string.Join(", ", names)}");
            }
            catch { }
        }
    }

    // Lightning: the game starts these coroutines when a bolt strikes.
    [HarmonyPatch(typeof(Thunder), "DoSkyThunder")]
    internal static class SkyThunderPatch { private static void Prefix() => Atmos.TriggerLightning(); }

    [HarmonyPatch(typeof(Thunder), "DoGroundThunder")]
    internal static class GroundThunderPatch { private static void Prefix() => Atmos.TriggerLightning(); }

    // ---------------------------------------------------------------- screen waves (heat haze / under water)
    [Serializable]
    [PostProcess(typeof(ScreenWavesRenderer), PostProcessEvent.BeforeStack, "BlockStory/Screen Waves", false)]
    public sealed class ScreenWaves : PostProcessEffectSettings
    {
        public FloatParameter amplitude = new FloatParameter { value = 0f };
        public FloatParameter frequency = new FloatParameter { value = 40f };
        public FloatParameter speed = new FloatParameter { value = 1f };
        public FloatParameter mode = new FloatParameter { value = 0f };

        public override bool IsEnabledAndSupported(PostProcessRenderContext context)
            => enabled.value && amplitude.value > 0.00005f && PostFx.WavesShader != null && PostFx.WavesShader.isSupported;
    }

    public sealed class ScreenWavesRenderer : PostProcessEffectRenderer<ScreenWaves>
    {
        private static readonly int WavesId = Shader.PropertyToID("_Waves");
        private static readonly int TimeId = Shader.PropertyToID("_WaveTime");

        public override void Render(PostProcessRenderContext context)
        {
            var sheet = context.propertySheets.Get(PostFx.WavesShader);
            sheet.properties.SetVector(WavesId, new Vector4(settings.amplitude.value, settings.frequency.value, settings.speed.value, settings.mode.value));
            sheet.properties.SetFloat(TimeId, Time.time);
            context.command.BlitFullscreenTriangle(context.source, context.destination, sheet, 0);
        }
    }

    [HarmonyPatch(typeof(PlayerHealth), nameof(PlayerHealth.Attacked),
        new[] { typeof(float), typeof(HealthBase), typeof(InvBaseItem), typeof(InvEffect.Identifier), typeof(bool) })]
    internal static class PlayerHitPatch
    {
        private static void Prefix(PlayerHealth __instance, out float __state)
        {
            __state = -1f;
            try { __state = __instance.GetHealth(); } catch { }
        }

        private static void Postfix(PlayerHealth __instance, float adj, float __state)
        {
            try
            {
                if (adj >= 0f || __state < 0f || __instance.IsDead()) return;
                float now = __instance.GetHealth();
                if (now < __state - 0.001f) Atmos.OnPlayerDamaged(__state - now, Mathf.Max(1f, __instance.GetMaxHealth()));
            }
            catch { }
        }
    }
}
