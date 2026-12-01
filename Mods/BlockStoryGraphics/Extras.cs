using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // ---------------------------------------------------------------- auto quality
    // With a target FPS set, the heaviest effects step down while the game runs below it and come back when it is
    // well above: 1 light shafts off, 2 clouds at low quality, 3 block shadows to 56 blocks, 4 character shadow map and
    // light-block shadows off. The menu values themselves are not changed.
    internal static class AutoQuality
    {
        internal static int TargetFps = 0;          // 0 = off
        internal static bool HalfResLighting = false;
        internal static int Level { get; private set; }
        private static float _fps = 60f, _below, _above;
        private static int _logged = -1;

        internal static void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f && dt < 0.5f) _fps = Mathf.Lerp(_fps, 1f / dt, 0.05f);
            if (TargetFps <= 0 || !Gfx.Advanced) { Level = 0; _below = _above = 0f; return; }
            if (_fps < TargetFps * 0.92f) { _below += dt; _above = 0f; }
            else if (_fps > TargetFps * 1.18f) { _above += dt; _below = 0f; }
            else { _below = Mathf.Max(0f, _below - dt); _above = Mathf.Max(0f, _above - dt); }
            if (_below > 2.5f && Level < 4) { Level++; _below = 0f; }
            if (_above > 8f && Level > 0) { Level--; _above = 0f; }
            if (Level != _logged) { _logged = Level; Plugin.Log.LogInfo($"Auto quality: level {Level} (fps {_fps:0}, target {TargetFps})"); }
        }
    }

    // ---------------------------------------------------------------- light in the hand with shadows
    // The game lights the world around the player with a shadowless term in the block shader (_TorchIntensity).
    // Most of it moves to a point light at the hand (with block shadows, swaying while walking); a third stays as fill.
    internal static class HandLight
    {
        internal static bool Enabled = true;
        internal const float Fill = 0.35f;
        internal static bool Active => Enabled && Gfx.Advanced;
        internal static float Now;                  // the game's torch intensity this frame (before the fill scale)
        private static Vector3 _lastCam;
        private static float _walk;

        internal static void Update(Camera cam)
        {
            if (!Active || cam == null || Now <= 0.001f) return;
            var mats = DayTimeManager.instance != null ? DayTimeManager.instance.groundMaterials : null;
            if (mats == null || mats.Length == 0 || mats[0] == null || !mats[0].HasProperty("_TorchColor")) return;
            Color tc = mats[0].GetColor("_TorchColor");
            float extra = Mathf.Max(0.5f, mats[0].GetFloat("_TorchExtraDistance"));
            var t = cam.transform;
            Vector3 cp = t.position;
            float speed = Time.deltaTime > 0f ? new Vector2(cp.x - _lastCam.x, cp.z - _lastCam.z).magnitude / Time.deltaTime : 0f;
            _lastCam = cp;
            _walk += Time.deltaTime * Mathf.Clamp(speed, 0f, 8f) * 1.6f;
            Vector3 bob = t.up * (Mathf.Sin(_walk * 2f) * 0.035f) + t.right * (Mathf.Sin(_walk) * 0.03f);
            Vector3 pos = cp + t.right * 0.38f - t.up * 0.22f + t.forward * 0.45f + bob;
            float near = Now / extra;                                          // the game's light right at the player
            Color c = new Color(tc.r, tc.g, tc.b) * (near * (1f - Fill) * 1.15f);
            DynamicLights.Hold(pos, c, 7f * Mathf.Sqrt(extra));
        }
    }

    // ---------------------------------------------------------------- glowing eyes in the dark
    internal static class MobEyes
    {
        internal static bool Enabled = false;
        private static ParticleSystem _ps;
        // the real head of each mob (a bone whose name has "head"); null = none found, that mob gets no eyes
        private static readonly Dictionary<Transform, Transform> Heads = new Dictionary<Transform, Transform>();

        private static Transform HeadOf(Transform root)
        {
            if (Heads.TryGetValue(root, out var h)) return h;
            if (Heads.Count > 256) Heads.Clear();
            h = null;
            foreach (var c in root.GetComponentsInChildren<Transform>(true))
            {
                string n = c.name.ToLowerInvariant();
                if (n.Contains("head") && !n.Contains("headlight") && !n.Contains("end")) { h = c; break; }
            }
            Heads[root] = h;
            return h;
        }
        private static ParticleSystem.Particle[] _buf = new ParticleSystem.Particle[64];
        private static readonly Dictionary<string, Color> Kinds = new Dictionary<string, Color>
        {
            { "wolf", new Color(1f, 0.85f, 0.25f) }, { "werewo", new Color(1f, 0.5f, 0.1f) }, { "spider", new Color(1f, 0.12f, 0.08f) },
            { "skeleton", new Color(0.45f, 0.75f, 1f) }, { "undead", new Color(0.45f, 0.75f, 1f) }, { "goblin", new Color(1f, 0.75f, 0.2f) },
            { "bobcat", new Color(0.7f, 1f, 0.3f) }, { "panther", new Color(0.7f, 1f, 0.3f) }, { "tiger", new Color(0.8f, 1f, 0.35f) },
            { "chupacabra", new Color(1f, 0.2f, 0.1f) }, { "shadow", new Color(0.7f, 0.3f, 1f) }, { "raptor", new Color(1f, 0.7f, 0.15f) },
            { "bat", new Color(1f, 0.25f, 0.15f) }, { "scorpion", new Color(1f, 0.35f, 0.1f) }, { "rat", new Color(1f, 0.3f, 0.2f) },
            { "fox", new Color(1f, 0.8f, 0.3f) }, { "jackal", new Color(1f, 0.8f, 0.3f) }, { "basilisk", new Color(0.6f, 1f, 0.2f) },
        };
        private static readonly Dictionary<string, Color> Cache = new Dictionary<string, Color>();

        private static bool KindOf(string name, out Color c)
        {
            if (Cache.TryGetValue(name, out c)) return c.a > 0f;
            string n = name.ToLowerInvariant();
            c = Color.clear;
            foreach (var kv in Kinds) if (n.Contains(kv.Key)) { c = kv.Value; c.a = 1f; break; }
            Cache[name] = c;
            return c.a > 0f;
        }

        internal static void Update(Camera cam)
        {
            bool dark = Atmos.Night > 0.45f || !Atmos.OnSurface || Atmos.Outdoors < 0.3f;
            if (!Enabled || !Gfx.Advanced || cam == null || !dark)
            {
                if (_ps != null && _ps.particleCount > 0) _ps.Clear();
                return;
            }
            if (_ps == null) Build();
            Vector3 cp = cam.transform.position;
            int n = 0;
            foreach (var b in CharShadows.Bodies())
            {
                if (n + 2 > _buf.Length) break;
                var t = b.t;
                if (t == null || !KindOf(t.gameObject.name, out Color col)) continue;
                Vector3 toCam = cp - t.position;
                float d2 = toCam.sqrMagnitude;
                if (d2 > 40f * 40f || d2 < 1f) continue;
                if (Vector3.Dot(t.forward, toCam.normalized) < 0.25f) continue;      // eyes only from the front
                // eyes on the real head bone, a little to the front of it (no head bone: no eyes, no guessing)
                var hb = HeadOf(t);
                if (hb == null) continue;
                float half = Mathf.Clamp(b.r * 0.32f, 0.04f, 0.12f);
                Vector3 centre = hb.position + t.forward * Mathf.Clamp(b.r * 0.45f, 0.05f, 0.3f);
                Color c = col * 2.6f; c.a = 1f;
                float size = Mathf.Clamp(b.r * 0.22f, 0.035f, 0.08f);
                for (int s = -1; s <= 1; s += 2)
                {
                    var p = new ParticleSystem.Particle
                    {
                        position = centre + t.right * (half * s),
                        startSize = size, startColor = c, remainingLifetime = 1f, startLifetime = 1f,
                    };
                    _buf[n++] = p;
                }
            }
            _ps.SetParticles(_buf, n);
        }

        private static void Build()
        {
            var go = new GameObject("MegaGfx_MobEyes");
            Object.DontDestroyOnLoad(go);
            _ps = go.AddComponent<ParticleSystem>();
            _ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var m = _ps.main; m.loop = true; m.playOnAwake = false; m.simulationSpace = ParticleSystemSimulationSpace.World; m.maxParticles = 64;
            m.startSpeed = 0f;
            var em = _ps.emission; em.rateOverTime = 0f;
            var sh = _ps.shape; sh.enabled = false;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.material = Ambient.MakeMat(new[] { "Legacy Shaders/Particles/Additive", "Particles/Additive", "Sprites/Default" }, Ambient.Dot(32, 2.2f));
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            _ps.Play();
        }
    }

    // ---------------------------------------------------------------- particles under water and in Hell
    internal static class AmbientExtra
    {
        internal static bool UnderwaterOn = true, HellOn = true;
        private static ParticleSystem _motes, _ash, _embers;

        internal static void Update(Camera cam)
        {
            if (cam == null) return;
            Vector3 cp = cam.transform.position;
            bool water = UnderwaterOn && Gfx.Advanced && Atmos.Current.underwater;
            bool hell = HellOn && Gfx.Advanced && Atmos.InHell;
            if (water && _motes == null) _motes = Make("MegaGfx_WaterMotes", true, 700, new Vector3(16f, 10f, 16f));
            if (hell && _ash == null) { _ash = Make("MegaGfx_Ash", false, 900, new Vector3(30f, 14f, 30f)); _embers = Make("MegaGfx_Embers", true, 220, new Vector3(26f, 6f, 26f)); }
            Drive(_motes, water, cp, 140f, new Color(0.75f, 0.92f, 0.95f, 0.35f), new Color(0.6f, 0.85f, 0.9f, 0.2f), 0.02f, 0.05f, 6f, 10f, Vector3.up * 0.03f);
            Drive(_ash, hell, cp + Vector3.up * 4f, 110f, new Color(0.35f, 0.33f, 0.32f, 0.7f), new Color(0.2f, 0.19f, 0.18f, 0.6f), 0.03f, 0.07f, 7f, 12f, Vector3.down * 0.35f);
            Drive(_embers, hell, cp - Vector3.up * 1f, 22f, new Color(2.6f, 0.9f, 0.2f, 1f), new Color(2f, 0.5f, 0.1f, 1f), 0.025f, 0.05f, 2.5f, 4.5f, Vector3.up * 0.8f);
        }

        private static void Drive(ParticleSystem ps, bool on, Vector3 pos, float rate, Color c1, Color c2, float s1, float s2, float l1, float l2, Vector3 vel)
        {
            if (ps == null) return;
            var em = ps.emission; em.rateOverTime = on ? rate : 0f;
            if (!on) return;
            ps.transform.position = pos;
            var m = ps.main;
            m.startColor = new ParticleSystem.MinMaxGradient(c1, c2);
            m.startSize = new ParticleSystem.MinMaxCurve(s1, s2);
            m.startLifetime = new ParticleSystem.MinMaxCurve(l1, l2);
            var v = ps.velocityOverLifetime;
            v.x = new ParticleSystem.MinMaxCurve(vel.x); v.y = new ParticleSystem.MinMaxCurve(vel.y); v.z = new ParticleSystem.MinMaxCurve(vel.z);
        }

        private static ParticleSystem Make(string name, bool additive, int max, Vector3 box)
        {
            var go = new GameObject(name);
            Object.DontDestroyOnLoad(go);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var m = ps.main; m.loop = true; m.playOnAwake = false; m.simulationSpace = ParticleSystemSimulationSpace.World; m.maxParticles = max; m.startSpeed = 0f;
            var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = box;
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(0f); vel.y = new ParticleSystem.MinMaxCurve(0f); vel.z = new ParticleSystem.MinMaxCurve(0f);
            var n = ps.noise; n.enabled = true; n.strength = 0.25f; n.frequency = 0.4f; n.scrollSpeed = 0.2f; n.quality = ParticleSystemNoiseQuality.Low;
            var col = ps.colorOverLifetime; col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(1f, 0.75f), new GradientAlphaKey(0f, 1f) });
            col.color = new ParticleSystem.MinMaxGradient(g);
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.material = additive
                ? Ambient.MakeMat(new[] { "Legacy Shaders/Particles/Additive", "Particles/Additive", "Sprites/Default" }, Ambient.Dot(32, 1.6f))
                : Ambient.MakeMat(new[] { "Legacy Shaders/Particles/Alpha Blended", "Particles/Alpha Blended", "Sprites/Default" }, Ambient.Dot(32, 3f));
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            var em = ps.emission; em.rateOverTime = 0f;
            ps.Play();
            return ps;
        }
    }

    // ---------------------------------------------------------------- night sky: aurora (cold lands) and shooting stars
    internal static class NightSky
    {
        internal static bool AuroraOn = true, MeteorsOn = true;
        // EXPERIMENTAL: the procedural night sky (Clouds.hlsl NightSky) replaces the stars of the game's sky texture
        internal static bool StarsOn, PlanetsOn = true;
        internal static int StarPct = 100, DensityPct = 100;
        internal static bool StarsActive => StarsOn && Gfx.Advanced;
        private static readonly Dictionary<Material, Texture> Original = new Dictionary<Material, Texture>();
        private static readonly Dictionary<Texture, Texture2D> Plain = new Dictionary<Texture, Texture2D>();
        private static float _nextSkyMat;
        private static bool _starsLogged;

        // the game's night texture -> one texture of its average colour (the sky keeps its tone, loses its stars)
        private static Texture2D PlainOf(Texture src)
        {
            if (Plain.TryGetValue(src, out var t) && t != null) return t;
            var rt = RenderTexture.GetTemporary(64, 32, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(src, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tmp = new Texture2D(64, 32, TextureFormat.RGBA32, false);
            tmp.ReadPixels(new Rect(0, 0, 64, 32), 0, 0);
            tmp.Apply(false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            var px = tmp.GetPixels();
            Object.Destroy(tmp);
            Color sum = Color.clear;
            foreach (var p in px) sum += p;
            sum /= Mathf.Max(1, px.Length);
            var c = new Color(sum.r * 0.8f, sum.g * 0.8f, sum.b * 0.85f, 1f);
            t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "MegaGfx NightSkyBase", hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply(false, true);
            Plain[src] = t;
            return t;
        }

        private static void UpdateSkyMaterials(bool replace)
        {
            if (Time.unscaledTime < _nextSkyMat) return;
            _nextSkyMat = Time.unscaledTime + 3f;
            try
            {
                if (replace)
                {
                    foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                    {
                        if (m == null || m.shader == null || !m.shader.name.StartsWith("Custom/SphereSkybox") || !m.HasProperty("_NightTex")) continue;
                        var cur = m.GetTexture("_NightTex");
                        if (cur == null || (cur is Texture2D c2 && c2.name == "MegaGfx NightSkyBase")) continue;
                        Original[m] = cur;
                        m.SetTexture("_NightTex", PlainOf(cur));
                        if (!_starsLogged) { _starsLogged = true; Plugin.Log.LogInfo($"Night sky: procedural stars on (game texture '{cur.name}' {cur.width}x{cur.height} replaced by its average colour)"); }
                    }
                }
                else if (Original.Count > 0)
                {
                    foreach (var kv in Original) if (kv.Key != null && kv.Value != null) kv.Key.SetTexture("_NightTex", kv.Value);
                    Original.Clear();
                }
            }
            catch (System.Exception e) { Plugin.Log.LogWarning("Night sky: " + e.Message); StarsOn = false; }
        }

        private static void UpdateStars()
        {
            bool on = StarsActive && Atmos.OnSurface;
            UpdateSkyMaterials(StarsActive);
            float strength = 0f;
            var day = DayTimeManager.instance;
            var cam = Camera.main;
            if (on && day != null && day.sunLight != null && cam != null)
            {
                float sunUp = -day.sunLight.transform.forward.y;
                // the sun ~2 degrees under the horizon: the first bright stars; ~13 degrees: the full sky
                float night = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.03f, -0.22f, sunUp));
                Shader.SetGlobalVector("_BS_NightSky2", new Vector4(night, 0f, 0f, 0f));
                strength = night * (1f - 0.9f * Weather.Overcast) * Mathf.Clamp(StarPct, 0, 200) / 100f;
                Shader.SetGlobalMatrix("_BS_StarRot", Matrix4x4.Rotate(Quaternion.Inverse(day.sunLight.transform.rotation)));
                float pix = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);
                Shader.SetGlobalVector("_BS_NightSky", new Vector4(strength, Mathf.Clamp(DensityPct, 25, 200) / 100f, Time.time, pix));
                UpdatePlanets(day.time);
            }
            else Shader.SetGlobalVector("_BS_NightSky", Vector4.zero);
        }

        // Venus, Jupiter, Saturn, Mars in star space (the sun's frame: the sun at (0, 0, -1), the sky turning around
        // +Y). A planet "east" of the sun by its elongation sets after the sun; each moves along the sun's path at its
        // own pace over the game days. Venus swings to 46 degrees either side (evening / morning star); all are lost
        // in the sun's glare close to it; Mars is brightest opposite the sun.
        private static readonly Vector4[] PlanetBuf = new Vector4[4];
        private static void UpdatePlanets(float t)
        {
            if (!PlanetsOn) { for (int i = 0; i < 4; i++) PlanetBuf[i] = Vector4.zero; }
            else
            {
                float venus = 46f * Mathf.Sin(2f * Mathf.PI * t / 9.3f + 0.8f);
                PlanetBuf[0] = Planet(venus, 2.5f, 7f * Glare(venus));
                float jupiter = 360f * Frac(t / 15.7f + 0.55f);
                PlanetBuf[1] = Planet(jupiter, -1.2f, 4.5f * Glare(jupiter));
                float saturn = 360f * Frac(t / 13.1f + 0.2f);
                PlanetBuf[2] = Planet(saturn, 2.0f, 2.4f * Glare(saturn));
                float mars = 360f * Frac(t / 27.4f + 0.85f);
                float opp = 0.5f - 0.5f * Mathf.Cos(mars * Mathf.Deg2Rad);
                PlanetBuf[3] = Planet(mars, -2.2f, (1.2f + 2.4f * opp * opp) * Glare(mars));
            }
            Shader.SetGlobalVectorArray("_BS_Planets", PlanetBuf);
        }
        private static float Frac(float v) => v - Mathf.Floor(v);
        private static float Glare(float elongDeg) => Mathf.Clamp01((Mathf.Abs(Mathf.DeltaAngle(0f, elongDeg)) - 9f) / 10f);
        private static Vector4 Planet(float elongDeg, float latDeg, float bright)
        {
            float a = elongDeg * Mathf.Deg2Rad, b = latDeg * Mathf.Deg2Rad;
            return new Vector4(Mathf.Sin(a) * Mathf.Cos(b), Mathf.Sin(b), -Mathf.Cos(a) * Mathf.Cos(b), bright);
        }
        private static float _aurora, _nextMeteor = 20f, _meteorStart = -10f, _meteorDur = 1f;
        private static Vector3 _mS, _mE;

        private static bool ColdBiome()
        {
            try
            {
                var day = DayTimeManager.instance;
                var nav = day != null ? day.terrainNavigator : null;
                if (nav == null) return false;
                string b = nav.biome.ToString().ToLowerInvariant();
                return b.Contains("thundra") || b.Contains("tundra") || b.Contains("eskimo") || b.StartsWith("ice") || b.Contains("snow");
            }
            catch { return false; }
        }

        internal static void Update()
        {
            UpdateStars();
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            bool clear = Weather.Overcast < 0.35f && Atmos.OnSurface && Gfx.Advanced;
            float night = Mathf.Clamp01((Atmos.Night - 0.6f) / 0.4f);
            float target = AuroraOn && clear && ColdBiome() ? night * (1f - Weather.Overcast * 2f) : 0f;
            _aurora = Mathf.MoveTowards(_aurora, Mathf.Max(0f, target), dt * 0.05f);
            Shader.SetGlobalVector("_BS_Aurora", new Vector4(_aurora, Time.time, 0f, 0f));

            float now = Time.time;
            if (MeteorsOn && clear && night > 0.5f && now > _nextMeteor)
            {
                _nextMeteor = now + UnityEngine.Random.Range(12f, 40f);
                float az = UnityEngine.Random.Range(0f, Mathf.PI * 2f), el = UnityEngine.Random.Range(0.45f, 1.1f);
                _mS = new Vector3(Mathf.Cos(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Sin(az) * Mathf.Cos(el));
                Vector3 side = Vector3.Cross(_mS, Vector3.up).normalized;
                Vector3 dir = (side * UnityEngine.Random.Range(-1f, 1f) - Vector3.up * UnityEngine.Random.Range(0.4f, 1f)).normalized;
                _mE = (_mS + dir * UnityEngine.Random.Range(0.25f, 0.45f)).normalized;
                _meteorStart = now;
                _meteorDur = UnityEngine.Random.Range(0.5f, 1.1f);
            }
            float prog = (now - _meteorStart) / _meteorDur;
            Shader.SetGlobalVector("_BS_Meteor", new Vector4(_mS.x, _mS.y, _mS.z, prog >= 0f && prog <= 1f ? prog : -1f));
            Shader.SetGlobalVector("_BS_Meteor2", new Vector4(_mE.x, _mE.y, _mE.z, 1.6f));
        }
    }

    // ---------------------------------------------------------------- photo mode (F9)
    // The game pauses (time scale 0), the HUD and the hands disappear, the camera flies freely:
    // WASD + Space/Ctrl (Shift faster), mouse look, mouse wheel = focus distance (depth of field), F9 again to leave.
    internal static class PhotoMode
    {
        internal static bool Active { get; private set; }
        internal static float Focus = 8f;
        private static Camera _cam;
        private static Vector3 _pos, _savedLocalPos;
        private static Quaternion _savedLocalRot;
        private static float _yaw, _pitch, _savedScale;
        private static readonly List<Camera> Hidden = new List<Camera>();
        private static Quaternion _rot;
        private static bool _hooked;

        // the game's camera scripts may move the camera after us: the pose is applied right before it renders
        private static void OnPreCull(Camera c)
        {
            if (Active && c == _cam && c != null) c.transform.SetPositionAndRotation(_pos, _rot);
        }

        internal static void Update()
        {
            if (Input.GetKeyDown(KeyCode.F9)) { if (Active) Exit(); else Enter(); }
        }

        internal static void LateUpdate()
        {
            if (!Active) return;
            if (_cam == null) { Exit(); return; }
            float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
            _yaw += Input.GetAxisRaw("Mouse X") * 2.2f;
            _pitch = Mathf.Clamp(_pitch - Input.GetAxisRaw("Mouse Y") * 2.2f, -89f, 89f);
            var rot = Quaternion.Euler(_pitch, _yaw, 0f);
            float speed = (Input.GetKey(KeyCode.LeftShift) ? 14f : 4f) * dt;
            Vector3 mv = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) mv += rot * Vector3.forward;
            if (Input.GetKey(KeyCode.S)) mv -= rot * Vector3.forward;
            if (Input.GetKey(KeyCode.D)) mv += rot * Vector3.right;
            if (Input.GetKey(KeyCode.A)) mv -= rot * Vector3.right;
            if (Input.GetKey(KeyCode.Space)) mv += Vector3.up;
            if (Input.GetKey(KeyCode.LeftControl)) mv -= Vector3.up;
            _pos += mv * speed;
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(wheel) > 0.001f) Focus = Mathf.Clamp(Focus * (1f + wheel * 1.5f), 0.5f, 200f);
            _rot = rot;
            _cam.transform.SetPositionAndRotation(_pos, rot);
        }

        private static void Enter()
        {
            _cam = Camera.main;
            if (_cam == null || !Gfx.Advanced) return;
            Active = true;
            if (!_hooked) { Camera.onPreCull += OnPreCull; _hooked = true; }
            _savedScale = Time.timeScale;
            Time.timeScale = 0f;
            _savedLocalPos = _cam.transform.localPosition;
            _savedLocalRot = _cam.transform.localRotation;
            _pos = _cam.transform.position;
            var e = _cam.transform.eulerAngles;
            _yaw = e.y; _pitch = e.x > 180f ? e.x - 360f : e.x;
            _rot = _cam.transform.rotation;
            Hidden.Clear();
            foreach (var c in Camera.allCameras)
                if (c != null && c != _cam && c.enabled && c.targetTexture == null) { c.enabled = false; Hidden.Add(c); }
            Plugin.Log.LogInfo($"Photo mode on ({Hidden.Count} HUD cameras hidden)");
        }

        private static void Exit()
        {
            Active = false;
            Time.timeScale = _savedScale > 0f ? _savedScale : 1f;
            foreach (var c in Hidden) if (c != null) c.enabled = true;
            Hidden.Clear();
            if (_cam != null) { _cam.transform.localPosition = _savedLocalPos; _cam.transform.localRotation = _savedLocalRot; }
            _cam = null;
            Plugin.Log.LogInfo("Photo mode off");
        }
    }
}
