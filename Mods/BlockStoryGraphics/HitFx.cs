using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Hit effects: when the player hits a mob, a small burst that fits what was hit -
    // sparks on armour and metal, bone chips on skeletons, dark blood on flesh, wool on sheep, embers on fire
    // creatures, ice shards, ghostly wisps, ichor on bugs, droplets on sea creatures. Sparks and embers are additive
    // and bright, so bloom catches them.
    internal static class HitFx
    {
        internal static bool Enabled = true;

        private enum Kind { Flesh, Bone, Metal, Stone, Fire, Ice, Spirit, Wool, Bug, Water, Plant }

        private static ParticleSystem _sparks, _chips, _puffs, _glows;
        private static readonly Dictionary<string, Kind> Cache = new Dictionary<string, Kind>();
        private static float _lastHit;

        private static Kind Classify(string rawName)
        {
            string n = (rawName ?? "").ToLowerInvariant();
            if (Cache.TryGetValue(n, out var k)) return k;
            bool Has(params string[] s) { foreach (var x in s) if (n.Contains(x)) return true; return false; }
            if (Has("skeleton", "undead", "bone")) k = Kind.Bone;
            else if (Has("knight", "warrior", "viking", "mech", "armor", "armour", "robot", "boss", "paladin", "guard")) k = Kind.Metal;
            else if (Has("lava", "ember", "barlog", "balrog", "phoenix", "fire", "magma", "infernal", "devil")) k = Kind.Fire;
            else if (Has("ice", "snow", "glacir", "frost", "yeti")) k = Kind.Ice;
            else if (Has("spirit", "wisp", "whisp", "ghost", "shadow", "wizard", "mage", "umbr", "dream", "seraph", "phantom", "soul")) k = Kind.Spirit;
            else if (Has("golem", "stone", "rock", "turtle", "ammonite", "crab")) k = Kind.Stone;
            else if (Has("sheep")) k = Kind.Wool;
            else if (Has("spider", "scorpion", "worm", "bug", "beetle", "wasp", "tentacl")) k = Kind.Bug;
            else if (Has("fish", "shark", "dolphin", "squid", "jelly", "manowar", "octopus", "orca", "whale", "beluga", "marlin",
                         "seal", "stingray", "ray", "megalodon", "tylosaurus", "liopleurodon", "dunkleosteus", "gulper", "fangtooth",
                         "urchin", "starfish", "sunfish", "amberjack", "kraken")) k = Kind.Water;
            else if (Has("mushroom", "treant", "plant", "spore")) k = Kind.Plant;
            else if (Has("dragon", "wyrm", "wyvern", "basilisk", "hydra")) k = Kind.Stone;    // hard scales: chips + a few sparks
            else k = Kind.Flesh;
            Cache[n] = k;
            return k;
        }

        internal static void OnPlayerHit(HealthBase target, float fraction)
        {
            if (!Enabled || !Gfx.Advanced || target == null) return;
            var cam = Camera.main;
            if (cam == null) return;
            if (Time.unscaledTime - _lastHit < 0.03f) return;      // multi-hit weapons: one burst per frame or two
            _lastHit = Time.unscaledTime;
            Ensure();

            Vector3 p = HitPoint(target, cam, out Vector3 normal);
            float power = Mathf.Clamp(0.7f + fraction * 4f, 0.7f, 1.6f);
            Kind kind = Classify(target.gameObject.name);

            switch (kind)
            {
                case Kind.Metal:
                    Sparks(p, normal, (int)(16 * power), new Color(1f, 0.72f, 0.32f), 5.5f);
                    Flash(p, new Color(1f, 0.8f, 0.5f), 0.55f);
                    break;
                case Kind.Bone:
                    Chips(p, normal, (int)(10 * power), new Color(0.88f, 0.85f, 0.76f), 3f, 0.05f);
                    Sparks(p, normal, (int)(6 * power), new Color(1f, 0.75f, 0.4f), 4.5f);     // rusty helmets
                    Puffs(p, (int)(3 * power), new Color(0.75f, 0.72f, 0.65f, 0.35f), 0.18f);
                    break;
                case Kind.Stone:
                    Chips(p, normal, (int)(12 * power), new Color(0.45f, 0.43f, 0.4f), 3.2f, 0.055f);
                    Puffs(p, (int)(4 * power), new Color(0.55f, 0.52f, 0.48f, 0.4f), 0.22f);
                    Sparks(p, normal, (int)(4 * power), new Color(1f, 0.7f, 0.35f), 4f);
                    break;
                case Kind.Fire:
                    Embers(p, (int)(18 * power), new Color(1f, 0.42f, 0.08f));
                    Flash(p, new Color(1f, 0.5f, 0.15f), 0.7f);
                    break;
                case Kind.Ice:
                    Chips(p, normal, (int)(12 * power), new Color(0.72f, 0.88f, 1f), 3.5f, 0.045f);
                    Glints(p, (int)(6 * power), new Color(0.6f, 0.85f, 1f));
                    break;
                case Kind.Spirit:
                    Wisps(p, (int)(12 * power), new Color(0.55f, 0.35f, 1f));
                    break;
                case Kind.Wool:
                    Puffs(p, (int)(7 * power), new Color(0.95f, 0.94f, 0.9f, 0.85f), 0.12f);
                    break;
                case Kind.Bug:
                    Chips(p, normal, (int)(12 * power), new Color(0.42f, 0.5f, 0.08f), 3f, 0.04f);
                    break;
                case Kind.Water:
                    Chips(p, normal, (int)(12 * power), new Color(0.6f, 0.78f, 0.95f, 0.7f), 3f, 0.04f);
                    break;
                case Kind.Plant:
                    Puffs(p, (int)(6 * power), new Color(0.75f, 0.7f, 0.5f, 0.6f), 0.14f);
                    break;
                default:
                    Chips(p, normal, (int)(12 * power), new Color(0.32f, 0.02f, 0.02f), 3.2f, 0.04f);    // dark blood
                    break;
            }
        }

        // where the blow landed: the crosshair ray if it hits the mob, otherwise its body facing the player
        private static Vector3 HitPoint(HealthBase target, Camera cam, out Vector3 normal)
        {
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            normal = -cam.transform.forward;
            try
            {
                foreach (var h in Physics.RaycastAll(ray, 12f, ~0, QueryTriggerInteraction.Collide))
                    if (h.collider != null && h.collider.transform.IsChildOf(target.transform))
                    {
                        normal = h.normal.sqrMagnitude > 0.5f ? h.normal : normal;
                        return h.point;
                    }
            }
            catch { }
            Bounds b = new Bounds(target.transform.position + Vector3.up, Vector3.one);
            var col = target.GetComponentInChildren<Collider>();
            if (col != null) b = col.bounds;
            Vector3 c = b.center;
            Vector3 toCam = cam.transform.position - c; toCam.y = 0f;
            float r = Mathf.Min(b.extents.x, b.extents.z);
            return c + (toCam.sqrMagnitude > 1e-4f ? toCam.normalized * r * 0.8f : Vector3.zero);
        }

        // firearms: a short spray of bright sparks at the muzzle, and sparks + a puff where a bullet hits
        internal static void MuzzleSparks(Vector3 p, Vector3 fwd, bool rapid)
        {
            if (!Enabled || !Gfx.Advanced) return;
            Ensure();
            Sparks(p, fwd, rapid ? 3 : 7, new Color(1f, 0.75f, 0.35f), 7f);
        }

        internal static void ImpactSparks(Vector3 p, Vector3 n)
        {
            if (!Enabled || !Gfx.Advanced) return;
            Ensure();
            Sparks(p, n, 9, new Color(1f, 0.7f, 0.32f), 5f);
            Chips(p, n, 5, new Color(0.4f, 0.38f, 0.35f), 2.5f, 0.035f);
            Puffs(p, 2, new Color(0.6f, 0.58f, 0.55f, 0.35f), 0.15f);
        }

        // ---------------------------------------------------------------- emitters
        private static void Emit(ParticleSystem ps, Vector3 pos, Vector3 vel, float size, float life, Color col)
        {
            var e = new ParticleSystem.EmitParams
            {
                position = pos, velocity = vel, startSize = size, startLifetime = life, startColor = col,
                applyShapeToPosition = false,
            };
            ps.Emit(e, 1);
        }

        private static Vector3 Spray(Vector3 normal, float spread)
        {
            var v = (normal + UnityEngine.Random.insideUnitSphere * spread);
            return v.sqrMagnitude > 1e-4f ? v.normalized : normal;
        }

        private static void Sparks(Vector3 p, Vector3 n, int count, Color c, float speed)
        {
            for (int i = 0; i < count; i++)
                Emit(_sparks, p, Spray(n, 1.1f) * speed * UnityEngine.Random.Range(0.5f, 1.3f) + Vector3.up * 1.2f,
                     UnityEngine.Random.Range(0.018f, 0.035f), UnityEngine.Random.Range(0.15f, 0.42f),
                     Color.Lerp(c, Color.white, UnityEngine.Random.Range(0f, 0.35f)));
        }

        private static void Chips(Vector3 p, Vector3 n, int count, Color c, float speed, float size)
        {
            for (int i = 0; i < count; i++)
                Emit(_chips, p, Spray(n, 1.0f) * speed * UnityEngine.Random.Range(0.4f, 1.1f) + Vector3.up * 1.5f,
                     size * UnityEngine.Random.Range(0.6f, 1.4f), UnityEngine.Random.Range(0.4f, 0.85f),
                     Color.Lerp(c, c * 0.7f, UnityEngine.Random.value));
        }

        private static void Puffs(Vector3 p, int count, Color c, float size)
        {
            for (int i = 0; i < count; i++)
                Emit(_puffs, p + UnityEngine.Random.insideUnitSphere * 0.15f, UnityEngine.Random.insideUnitSphere * 0.9f + Vector3.up * 0.3f,
                     size * UnityEngine.Random.Range(0.7f, 1.5f), UnityEngine.Random.Range(0.7f, 1.3f), c);
        }

        private static void Embers(Vector3 p, int count, Color c)
        {
            for (int i = 0; i < count; i++)
                Emit(_glows, p + UnityEngine.Random.insideUnitSphere * 0.2f, UnityEngine.Random.insideUnitSphere * 2.2f + Vector3.up * 1.4f,
                     UnityEngine.Random.Range(0.03f, 0.07f), UnityEngine.Random.Range(0.5f, 1.1f),
                     Color.Lerp(c, new Color(1f, 0.8f, 0.3f), UnityEngine.Random.value * 0.5f));
        }

        private static void Glints(Vector3 p, int count, Color c)
        {
            for (int i = 0; i < count; i++)
                Emit(_glows, p + UnityEngine.Random.insideUnitSphere * 0.25f, UnityEngine.Random.insideUnitSphere * 0.6f,
                     UnityEngine.Random.Range(0.04f, 0.08f), UnityEngine.Random.Range(0.2f, 0.45f), c);
        }

        private static void Wisps(Vector3 p, int count, Color c)
        {
            for (int i = 0; i < count; i++)
                Emit(_glows, p + UnityEngine.Random.insideUnitSphere * 0.3f, UnityEngine.Random.insideUnitSphere * 0.8f + Vector3.up * 0.6f,
                     UnityEngine.Random.Range(0.08f, 0.16f), UnityEngine.Random.Range(0.6f, 1.2f),
                     Color.Lerp(c, new Color(0.3f, 0.8f, 1f), UnityEngine.Random.value * 0.4f));
        }

        private static void Flash(Vector3 p, Color c, float size)
        {
            Emit(_glows, p, Vector3.zero, size, 0.08f, c);
        }

        // ---------------------------------------------------------------- particle systems
        private static void Ensure()
        {
            if (_sparks != null) return;
            var add = Ambient.MakeMat(new[] { "Legacy Shaders/Particles/Additive", "Particles/Additive", "Sprites/Default" }, Ambient.Dot(32, 1.6f));
            var alpha = Ambient.MakeMat(new[] { "Legacy Shaders/Particles/Alpha Blended", "Particles/Alpha Blended", "Sprites/Default" }, Ambient.Dot(32, 6f));
            var soft = Ambient.MakeMat(new[] { "Legacy Shaders/Particles/Alpha Blended", "Particles/Alpha Blended", "Sprites/Default" }, Ambient.Dot(64, 1.8f));

            _sparks = Make("MegaGfx_HitSparks", add, 400, 1.3f);
            var sr = _sparks.GetComponent<ParticleSystemRenderer>();
            sr.renderMode = ParticleSystemRenderMode.Stretch;
            sr.velocityScale = 0.045f;
            sr.lengthScale = 1f;
            var sc = _sparks.colorOverLifetime; sc.enabled = true; sc.color = FadeOut(new Color(1f, 1f, 1f), new Color(1f, 0.35f, 0.1f));

            _chips = Make("MegaGfx_HitChips", alpha, 400, 2f);
            var cc = _chips.colorOverLifetime; cc.enabled = true; cc.color = FadeOut(Color.white, Color.white);

            _puffs = Make("MegaGfx_HitPuffs", soft, 150, -0.05f);
            var pl = _puffs.limitVelocityOverLifetime; pl.enabled = true; pl.limit = 0.3f; pl.dampen = 0.15f;
            var pc = _puffs.colorOverLifetime; pc.enabled = true; pc.color = FadeOut(Color.white, Color.white);
            var ps = _puffs.sizeOverLifetime; ps.enabled = true; ps.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.6f));

            _glows = Make("MegaGfx_HitGlows", add, 300, -0.15f);
            var gl = _glows.limitVelocityOverLifetime; gl.enabled = true; gl.limit = 1f; gl.dampen = 0.08f;
            var gc = _glows.colorOverLifetime; gc.enabled = true; gc.color = FadeOut(Color.white, new Color(1f, 0.6f, 0.4f));
        }

        private static ParticleSystem Make(string name, Material mat, int max, float gravity)
        {
            var go = new GameObject(name);
            Object.DontDestroyOnLoad(go);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var m = ps.main;
            m.loop = true;
            m.simulationSpace = ParticleSystemSimulationSpace.World;
            m.maxParticles = max;
            m.playOnAwake = false;
            m.gravityModifier = gravity;
            var em = ps.emission; em.rateOverTime = 0f;
            var sh = ps.shape; sh.enabled = false;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.material = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play();
            return ps;
        }

        private static ParticleSystem.MinMaxGradient FadeOut(Color from, Color to)
        {
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(from, 0f), new GradientColorKey(to, 1f) },
                      new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.6f), new GradientAlphaKey(0f, 1f) });
            return new ParticleSystem.MinMaxGradient(g);
        }
    }

    // Mob hit by the player (melee, arrows, bullets, spells): only real damage, not poison/fire ticks.
    [HarmonyPatch(typeof(Health), nameof(Health.Attacked),
        new[] { typeof(float), typeof(HealthBase), typeof(InvBaseItem), typeof(InvEffect.Identifier), typeof(bool) })]
    internal static class MobHitPatch
    {
        private static void Prefix(Health __instance, out float __state)
        {
            __state = -1f;
            try { __state = __instance.GetHealth(); } catch { }
        }

        private static void Postfix(Health __instance, float adj, HealthBase from, bool timed, float __state)
        {
            try
            {
                if (timed || adj >= 0f || !(from is PlayerHealth) || __state < 0f) return;
                float now = __instance.GetHealth();
                if (now >= __state - 0.001f && !__instance.IsDead()) return;     // blocked, immune, teammate...
                float max = Mathf.Max(1f, __instance.GetMaxHealth());
                HitFx.OnPlayerHit(__instance, Mathf.Clamp01((__state - now) / max));
            }
            catch (Exception e) { Plugin.Log.LogWarning("Hit effect: " + e.Message); }
        }
    }
}
