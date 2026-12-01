using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Blocksters.MathLib;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Glow of magic: the weapon in the player's hand and the effects that burn, freeze, shock... mobs.
    //  * Held item: the game draws it with its own weapon camera (no post-processing), so the mod adds a glow pass to
    //    whichever camera draws it: bright parts of the blade tinted by the item's magic (fire flickers like embers,
    //    lightning crackles, ice and dark magic pulse slowly), its emission map, a small bloom-like halo, a faint light on
    //    the world around, and a sun glint on every blade that catches the sun.
    //  * Mob effects: fire, lightning, magic, ice, poison particles get brighter colours (so bloom catches them) and
    //    burning / shocked mobs light up their surroundings.
    internal static class MagicGlow
    {
        internal static bool WeaponsOn = true, EffectsOn = true;
        internal static int WeaponPct = 100;

        private enum Kind { Metal, Fire, Ice, Lightning, Dark, Magic, Earth, Poison, Holy, Gem, Smoke }

        private struct Look
        {
            public Color tint; public float threshold, texColor, halo, glint, light, lightRadius;
            public bool flicker, crackle, pulse;
        }

        private static Look LookOf(Kind k)
        {
            switch (k)
            {
                case Kind.Fire: return new Look { tint = new Color(1f, 0.45f, 0.12f) * 2.6f, threshold = 0.25f, texColor = 0.6f, halo = 1.9f, glint = 0.4f, light = 0.9f, lightRadius = 6f, flicker = true };
                case Kind.Ice: return new Look { tint = new Color(0.45f, 0.8f, 1f) * 1.9f, threshold = 0.35f, texColor = 0.4f, halo = 1.3f, glint = 1f, light = 0.45f, lightRadius = 4.5f, pulse = true };
                case Kind.Lightning: return new Look { tint = new Color(0.6f, 0.75f, 1f) * 2.4f, threshold = 0.3f, texColor = 0.3f, halo = 1.6f, glint = 0.8f, light = 0.6f, lightRadius = 5f, crackle = true };
                case Kind.Dark: return new Look { tint = new Color(0.55f, 0.22f, 0.95f) * 1.8f, threshold = 0.25f, texColor = 0.3f, halo = 1.2f, glint = 0.5f, light = 0.3f, lightRadius = 4f, pulse = true };
                case Kind.Magic: return new Look { tint = new Color(0.7f, 0.4f, 1f) * 1.9f, threshold = 0.3f, texColor = 0.4f, halo = 1.3f, glint = 0.6f, light = 0.35f, lightRadius = 4f, pulse = true };
                case Kind.Earth: return new Look { tint = new Color(0.55f, 0.85f, 0.35f) * 1.4f, threshold = 0.4f, texColor = 0.5f, halo = 0.8f, glint = 0.4f, light = 0.2f, lightRadius = 3.5f, pulse = true };
                case Kind.Poison: return new Look { tint = new Color(0.35f, 1f, 0.25f) * 1.8f, threshold = 0.3f, texColor = 0.4f, halo = 1.2f, glint = 0.5f, light = 0.3f, lightRadius = 4f, pulse = true };
                case Kind.Holy: return new Look { tint = new Color(1f, 0.88f, 0.55f) * 1.9f, threshold = 0.4f, texColor = 0.4f, halo = 1.3f, glint = 1f, light = 0.4f, lightRadius = 5f, pulse = true };
                case Kind.Gem: return new Look { tint = Color.white * 1.5f, threshold = 0.45f, texColor = 1f, halo = 1f, glint = 1.2f, light = 0.15f, lightRadius = 3f };
                default: return new Look { tint = Color.black, threshold = 1f, texColor = 0f, halo = 0.35f, glint = 1f, light = 0f, lightRadius = 0f };
            }
        }

        private static bool Has(string n, params string[] parts) { foreach (var p in parts) if (n.Contains(p)) return true; return false; }

        private static Kind Classify(InvBaseItem item)
        {
            if (item.effects != null)
                foreach (var e in item.effects)
                    switch (e.id)
                    {
                        case InvEffect.Identifier.FireMagic: return Kind.Fire;
                        case InvEffect.Identifier.IceMagic: return Kind.Ice;
                        case InvEffect.Identifier.LightningMagic: return Kind.Lightning;
                        case InvEffect.Identifier.DarkMagic: return Kind.Dark;
                        case InvEffect.Identifier.Magic: return Kind.Magic;
                        case InvEffect.Identifier.EarthMagic: return Kind.Earth;
                        case InvEffect.Identifier.PoisonDamage: case InvEffect.Identifier.AcidDamage: case InvEffect.Identifier.AllergyDamage: return Kind.Poison;
                        case InvEffect.Identifier.HealingMagic: return Kind.Holy;
                    }
            string n = (item.name ?? "").ToLowerInvariant();
            if (Has(n, "ember", "fire", "flame", "lava", "inferno", "blaze", "magma", "hell", "burn", "phoenix", "dragon")) return Kind.Fire;
            if (Has(n, "ice", "frost", "frozen", "glaci", "snow", "winter")) return Kind.Ice;
            if (Has(n, "storm", "thunder", "lightning", "volt", "shock", "electr")) return Kind.Lightning;
            if (Has(n, "shadow", "dark", "void", "abyss", "death", "soul", "necro", "curse", "demon")) return Kind.Dark;
            if (Has(n, "holy", "divine", "angel", "sun", "light", "sacred")) return Kind.Holy;
            if (Has(n, "poison", "venom", "toxic", "acid")) return Kind.Poison;
            if (Has(n, "magic", "arcane", "mystic", "rune", "enchant", "wizard", "mage", "staff", "wand")) return Kind.Magic;
            if (Has(n, "emerald", "crystal", "ruby", "sapphire", "amethyst", "diamond", "gem", "unobtainium", "klorium", "cryptonite")) return Kind.Gem;
            return Kind.Metal;
        }

        // ---------------------------------------------------------------- held items
        // Every visible part (blade) of the item in either hand gets its own look: the game puts its own particle
        // effects on magic blades (flames, lightning, smoke), so a blade is classified by the colour of the particles
        // around it first (two blades of one pair can be fire and lightning), then by the item's magic and name.
        private sealed class Part { public Renderer r; public Kind kind; public Look look; public Material[] glow; public bool emissive; }
        private sealed class Tool { public GameObject root; public InvBaseItem item; public readonly List<Part> parts = new List<Part>(); }

        private static InvEquipment _equip;
        private static float _nextFind, _nextCheck, _sunVis, _nextSun;
        private static readonly List<Tool> Tools = new List<Tool>();
        private static readonly Dictionary<(Material, Kind), Material> GlowMats = new Dictionary<(Material, Kind), Material>();
        private static Camera _cam;
        private static CommandBuffer _cb;
        private static int _cbW, _cbH, _sig;
        private static readonly HashSet<string> Logged = new HashSet<string>();
        private static readonly int GlowId = Shader.PropertyToID("_BS_ItemGlow"), B1 = Shader.PropertyToID("_BS_ItemGlowB1"), B2 = Shader.PropertyToID("_BS_ItemGlowB2");
        private static readonly int TintId = Shader.PropertyToID("_BS_GlowTint"), ParamsId = Shader.PropertyToID("_BS_GlowParams");
        private static Material _blitMat;
        private static readonly InvBaseItem.Slot[] HandSlots = { InvBaseItem.Slot.Weapon, InvBaseItem.Slot.LeftHand };
        private static readonly float[] AnimByKind = new float[16];

        internal static void Update(Camera main)
        {
            try { UpdateWeapon(main); }
            catch (Exception e) { Plugin.Log.LogWarning("Weapon glow: " + e.Message + " - off"); WeaponsOn = false; Detach(); }
            try { UpdateEffects(main); UpdateProjectiles(main); }
            catch (Exception e) { Plugin.Log.LogWarning("Effect glow: " + e.Message + " - off"); EffectsOn = false; }
        }

        private static bool Visible(Part p) => p.r != null && p.r.enabled && p.r.gameObject.activeInHierarchy;

        private static void UpdateWeapon(Camera main)
        {
            bool on = WeaponsOn && Gfx.Advanced && WeaponPct > 0 && PostFx.ItemGlowShader != null && PostFx.ItemGlowShader.isSupported && main != null;
            if (!on) { Detach(); Tools.Clear(); return; }
            if (_equip == null && Time.unscaledTime > _nextFind) { _nextFind = Time.unscaledTime + 2f; _equip = Object.FindAnyObjectByType<InvEquipment>(); }
            if (_equip == null) { Detach(); return; }

            if (Time.unscaledTime > _nextCheck)
            {
                _nextCheck = Time.unscaledTime + 0.15f;
                foreach (var slot in HandSlots)
                {
                    var gi = _equip.GetItem(slot);
                    var item = gi != null ? gi.baseItem : null;
                    var root = ToolRoot(item != null ? item.attachment : null);
                    if (root != null && !Tools.Exists(t => t.root == root)) Tools.Add(new Tool { root = root, item = item });
                }
                // a tool stays while it is on screen (also while the game lowers it away), then it is forgotten
                Tools.RemoveAll(t => t.root == null || !t.root.activeInHierarchy);
                int sig = Signature();
                if (sig != _sig)
                {
                    _sig = sig;
                    foreach (var t in Tools) Classify(t);
                    Detach();
                }
            }

            Part first = null;
            foreach (var t in Tools) foreach (var p in t.parts) if (first == null && Visible(p)) first = p;
            if (first == null) { Detach(); return; }
            var cam = CameraFor(first.r);
            if (cam == null) { Detach(); return; }
            if (cam != _cam || _cb == null || cam.pixelWidth != _cbW || cam.pixelHeight != _cbH) Build(cam);

            // per-frame look
            float t0 = Time.time;
            for (int k = 0; k < AnimByKind.Length; k++) AnimByKind[k] = 1f;
            AnimByKind[(int)Kind.Fire] = 0.78f + 0.14f * Mathf.Sin(t0 * 11f) + 0.24f * (Mathf.PerlinNoise(t0 * 6f, 0.3f) - 0.5f);
            AnimByKind[(int)Kind.Lightning] = UnityEngine.Random.value < 0.12f ? 1.8f : 0.55f + 0.2f * Mathf.PerlinNoise(t0 * 20f, 1.7f);
            float pulse = 0.85f + 0.15f * Mathf.Sin(t0 * 2.4f);
            AnimByKind[(int)Kind.Ice] = AnimByKind[(int)Kind.Dark] = AnimByKind[(int)Kind.Magic] = AnimByKind[(int)Kind.Earth]
                = AnimByKind[(int)Kind.Poison] = AnimByKind[(int)Kind.Holy] = pulse;
            float pct = WeaponPct / 100f;
            float dark = Mathf.Clamp01(Mathf.Max(Atmos.Night, 1f - Atmos.Outdoors));

            // sun glint only when the player stands in the sun
            if (Time.unscaledTime > _nextSun) { _nextSun = Time.unscaledTime + 0.25f; _sunVis = SunVisible(main.transform.position); }
            var day = DayTimeManager.instance;
            Vector3 L = Vector3.up; float specK = 0f; Color specC = Color.white;
            if (day != null && day.sunLight != null && day.sunLight.enabled && day.sunLight.intensity > 0.01f)
            {
                L = -day.sunLight.transform.forward;
                specK = _sunVis * Mathf.Clamp01(L.y * 5f) * (1f - 0.85f * Weather.Overcast) * Mathf.Clamp01(day.sunLight.intensity) * 4f;
                specC = day.realSun;
            }
            else if (day != null && day.moonLight != null && day.moonLight.enabled)
            {
                L = -day.moonLight.transform.forward;
                specK = _sunVis * Mathf.Clamp01(L.y * 5f) * Mathf.Clamp01(day.moonLight.intensity) * 1.2f;
                specC = new Color(0.6f, 0.7f, 0.95f);
            }
            Shader.SetGlobalVector("_BS_SpecDir", new Vector4(L.x, L.y, L.z, 0f));
            Shader.SetGlobalColor("_BS_SpecCol", specC);
            Shader.SetGlobalFloat("_BS_Core", 0.9f);

            float halo = 0f;
            Kind lightKind1 = Kind.Metal, lightKind2 = Kind.Metal;
            Vector3 lightPos1 = Vector3.zero, lightPos2 = Vector3.zero;
            foreach (var t in Tools)
                foreach (var p in t.parts)
                {
                    if (!Visible(p)) continue;
                    float anim = AnimByKind[(int)p.kind];
                    Color tint = p.look.tint * (anim * pct);
                    var gp = new Vector4(p.emissive ? 1.6f * anim * pct : 0f, specK * p.look.glint * pct, 70f, p.look.texColor);
                    foreach (var m in p.glow)
                    {
                        if (m == null) continue;
                        m.SetVector(TintId, new Vector4(tint.r, tint.g, tint.b, p.look.threshold));
                        m.SetVector(ParamsId, gp);
                    }
                    halo = Mathf.Max(halo, p.look.halo);
                    if (p.look.light > 0f)
                    {
                        if (lightKind1 == Kind.Metal) { lightKind1 = p.kind; lightPos1 = p.r.bounds.center; }
                        else if (lightKind2 == Kind.Metal && p.kind != lightKind1) { lightKind2 = p.kind; lightPos2 = p.r.bounds.center; }
                    }
                }
            Shader.SetGlobalFloat("_BS_HaloK", halo * (0.8f + 0.8f * dark) * pct);
            // a faint light on the world around a magic blade
            if (lightKind1 != Kind.Metal) HoldLight(lightKind1, lightPos1, pct);
            if (lightKind2 != Kind.Metal) HoldLight(lightKind2, lightPos2, pct);
        }

        private static void HoldLight(Kind k, Vector3 p, float pct)
        {
            var look = LookOf(k);
            DynamicLights.Hold(p, look.tint * (look.light * AnimByKind[(int)k] * pct * 0.6f), look.lightRadius);
        }

        private static int Signature()
        {
            int h = 17;
            foreach (var t in Tools)
            {
                h = h * 31 + RuntimeHelpers.GetHashCode(t.root);
                foreach (var r in t.root.GetComponentsInChildren<Renderer>(false))
                {
                    if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled) continue;
                    h = h * 31 + RuntimeHelpers.GetHashCode(r);
                    foreach (var m in r.sharedMaterials) h = h * 31 + (m != null ? RuntimeHelpers.GetHashCode(m) : 0);
                }
                // the game's effects switch with modes (fire / smoke...)
                foreach (var ps in t.root.GetComponentsInChildren<ParticleSystem>(false)) h = h * 31 + RuntimeHelpers.GetHashCode(ps);
            }
            return h;
        }

        // the item's attachment only holds the controller; the model it shows is instantiated under the hand
        private static GameObject ToolRoot(GameObject att)
        {
            if (att == null) return null;
            foreach (var mb in att.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var f = ToolField(mb.GetType());
                if (f != null && f.GetValue(mb) is GameObject go && go != null) return go;
            }
            return att;
        }

        // "instantiatedTool" per component type, looked up once and silently (AccessTools.Field logged a warning for
        // every component without it - over a thousand lines per session)
        private static readonly Dictionary<Type, System.Reflection.FieldInfo> ToolFields = new Dictionary<Type, System.Reflection.FieldInfo>();
        private static System.Reflection.FieldInfo ToolField(Type type)
        {
            if (ToolFields.TryGetValue(type, out var f)) return f;
            const System.Reflection.BindingFlags B = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                                                   | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            for (var t = type; t != null && f == null; t = t.BaseType) f = t.GetField("instantiatedTool", B);
            if (f != null && f.FieldType != typeof(GameObject)) f = null;
            ToolFields[type] = f;
            return f;
        }

        private static void Classify(Tool t)
        {
            t.parts.Clear();
            if (t.root == null || t.item == null) return;
            Kind itemKind = Classify(t.item);
            var sb = new System.Text.StringBuilder();
            foreach (var r in t.root.GetComponentsInChildren<Renderer>(false))
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled) continue;
                var kind = PartKind(r, t.root.transform, itemKind);
                var p = new Part { r = r, kind = kind, look = LookOf(kind) };
                var mats = r.sharedMaterials;
                p.glow = new Material[mats.Length];
                for (int i = 0; i < mats.Length; i++)
                {
                    p.glow[i] = GlowMat(mats[i], kind);
                    if (mats[i] != null && mats[i].HasProperty("_EmissionColor") && mats[i].GetColor("_EmissionColor").maxColorComponent > 0.01f) p.emissive = true;
                }
                t.parts.Add(p);
                sb.Append(' ').Append(r.name).Append('=').Append(kind);
            }
            string line = $"Weapon glow: '{t.item.name}' (item: {itemKind}) parts:{sb}";
            if (Logged.Add(line)) Plugin.Log.LogInfo(line);
        }

        // the colour of the game's particle effects around a blade tells its element
        private static Kind NameKind(string n)
        {
            n = (n ?? "").ToLowerInvariant();
            if (Has(n, "fire", "flame", "ember", "lava", "burn", "phoenix")) return Kind.Fire;
            if (Has(n, "lightning", "thunder", "electr", "spark", "bolt")) return Kind.Lightning;
            if (Has(n, "ice", "frost", "snow")) return Kind.Ice;
            if (Has(n, "poison", "venom", "toxic")) return Kind.Poison;
            return Kind.Metal;
        }

        // Each blade on its own: names of the blade and its children (World Breaker has a "fire" mesh on the phoenix
        // blade), then only the particle systems closest to this blade (both blades of a pair share one parent).
        private static Kind PartKind(Renderer r, Transform root, Kind itemKind)
        {
            var nk = NameKind(r.name);
            if (nk != Kind.Metal) return nk;
            foreach (Transform c in r.transform)
            {
                nk = NameKind(c.name);
                if (nk != Kind.Metal) return nk;
            }
            var all = root.GetComponentsInChildren<ParticleSystem>(false);
            var bounds = r.bounds;
            float best = float.MaxValue;
            foreach (var ps in all) best = Mathf.Min(best, Mathf.Sqrt(bounds.SqrDistance(ps.transform.position)));
            Color sum = Color.clear;
            float w = 0f;
            foreach (var ps in all)
            {
                float d = Mathf.Sqrt(bounds.SqrDistance(ps.transform.position));
                if (d > best + 0.15f || d > 0.6f) continue;                 // another blade's effect
                Color c = GradColor(ps.main.startColor);
                var pr = ps.GetComponent<ParticleSystemRenderer>();
                var m = pr != null ? pr.sharedMaterial : null;
                if (m != null) foreach (var prop in ColorProps) if (m.HasProperty(prop)) { c *= m.GetColor(prop); break; }
                float wt = Mathf.Max(0.05f, c.a);
                sum += new Color(c.r, c.g, c.b, 0f) * wt;
                w += wt;
            }
            if (w <= 0f) return itemKind;
            Color avg = sum / w;
            Color.RGBToHSV(avg, out float h, out float s, out float v);
            if (v < 0.22f) return Kind.Smoke;                                // dark smoke: no glow
            if (s < 0.22f) return itemKind;                                  // white sparkles: whatever the item is
            if (h < 0.11f || h > 0.93f) return Kind.Fire;
            if (h < 0.19f) return Kind.Holy;
            if (h < 0.45f) return Kind.Poison;
            if (h < 0.56f) return itemKind == Kind.Lightning ? Kind.Lightning : Kind.Ice;
            if (h < 0.74f) return itemKind == Kind.Ice ? Kind.Ice : Kind.Lightning;
            return itemKind == Kind.Dark ? Kind.Dark : Kind.Magic;
        }

        private static Color GradColor(ParticleSystem.MinMaxGradient g)
        {
            switch (g.mode)
            {
                case ParticleSystemGradientMode.Color: return g.color;
                case ParticleSystemGradientMode.TwoColors: return (g.colorMin + g.colorMax) * 0.5f;
                case ParticleSystemGradientMode.Gradient: return g.gradient != null ? g.gradient.Evaluate(0.3f) : Color.white;
                case ParticleSystemGradientMode.TwoGradients: return g.gradientMax != null ? g.gradientMax.Evaluate(0.3f) : Color.white;
                default: return g.gradient != null ? g.gradient.Evaluate(0.5f) : Color.white;
            }
        }

        // the camera that really draws the item: the last enabled camera whose culling mask has its layer
        private static Camera CameraFor(Renderer r)
        {
            int layer = r.gameObject.layer;
            Camera best = null;
            foreach (var c in Camera.allCameras)
            {
                if (c == null || !c.enabled || c.targetTexture != null || ((c.cullingMask >> layer) & 1) == 0) continue;
                if (best == null || c.depth > best.depth) best = c;
            }
            return best;
        }

        private static Material GlowMat(Material src, Kind kind)
        {
            if (src == null) return null;
            if (GlowMats.TryGetValue((src, kind), out var m) && m != null) return m;
            m = new Material(PostFx.ItemGlowShader) { hideFlags = HideFlags.HideAndDontSave, name = "BlockStory ItemGlow " + src.name };
            if (src.HasProperty("_MainTex") && src.mainTexture != null)
            {
                m.SetTexture("_MainTex", src.mainTexture);
                m.SetTextureScale("_MainTex", src.mainTextureScale);
                m.SetTextureOffset("_MainTex", src.mainTextureOffset);
            }
            if (src.HasProperty("_EmissionMap") && src.GetTexture("_EmissionMap") != null) m.SetTexture("_EmissionMap", src.GetTexture("_EmissionMap"));
            else m.SetTexture("_EmissionMap", Texture2D.whiteTexture);
            if (src.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", src.GetColor("_EmissionColor"));
            GlowMats[(src, kind)] = m;
            return m;
        }

        private static void Build(Camera cam)
        {
            Detach();
            if (_blitMat == null) _blitMat = new Material(PostFx.ItemGlowShader) { hideFlags = HideFlags.HideAndDontSave };
            int w = Mathf.Max(64, cam.pixelWidth / 2), h = Mathf.Max(36, cam.pixelHeight / 2);
            int w4 = Mathf.Max(32, w / 2), h4 = Mathf.Max(18, h / 2);
            var cb = new CommandBuffer { name = "BlockStory Weapon Glow" };
            cb.GetTemporaryRT(GlowId, w, h, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf);
            cb.SetRenderTarget(GlowId);
            cb.ClearRenderTarget(false, true, Color.clear);
            foreach (var t in Tools) foreach (var p in t.parts)
                    if (Visible(p)) for (int s = 0; s < p.glow.Length; s++) if (p.glow[s] != null) cb.DrawRenderer(p.r, p.glow[s], s, 0);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            foreach (var t in Tools) foreach (var p in t.parts)
                    if (Visible(p)) for (int s = 0; s < p.glow.Length; s++) if (p.glow[s] != null) cb.DrawRenderer(p.r, p.glow[s], s, 1);
            cb.GetTemporaryRT(B1, w4, h4, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf);
            cb.GetTemporaryRT(B2, w4, h4, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf);
            cb.Blit(GlowId, B1);
            cb.SetGlobalVector("_BS_BlurDir", new Vector4(1.6f / w4, 0f, 0f, 0f));
            cb.Blit(B1, B2, _blitMat, 2);
            cb.SetGlobalVector("_BS_BlurDir", new Vector4(0f, 1.6f / h4, 0f, 0f));
            cb.Blit(B2, B1, _blitMat, 2);
            cb.SetGlobalVector("_BS_BlurDir", new Vector4(3.2f / w4, 0f, 0f, 0f));
            cb.Blit(B1, B2, _blitMat, 2);
            cb.SetGlobalVector("_BS_BlurDir", new Vector4(0f, 3.2f / h4, 0f, 0f));
            cb.Blit(B2, B1, _blitMat, 2);
            cb.Blit(B1, BuiltinRenderTextureType.CameraTarget, _blitMat, 3);
            cb.ReleaseTemporaryRT(GlowId);
            cb.ReleaseTemporaryRT(B1);
            cb.ReleaseTemporaryRT(B2);
            cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, cb);
            _cam = cam; _cb = cb; _cbW = cam.pixelWidth; _cbH = cam.pixelHeight;
        }

        private static void Detach()
        {
            if (_cam != null && _cb != null) _cam.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, _cb);
            _cam = null; _cb = null;
        }

        // is the sun reaching the player (blocks between, through the world data)
        private static float SunVisible(Vector3 from)
        {
            var day = DayTimeManager.instance;
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            if (day == null || world == null) return 0f;
            Light l = day.sunLight != null && day.sunLight.enabled ? day.sunLight : day.moonLight;
            if (l == null) return 0f;
            Vector3 d = -l.transform.forward;
            if (d.y <= 0f) return 0f;
            float T = 1f;
            Vector3 p = from;
            for (int i = 0; i < 96; i++)
            {
                p += d * 0.7f;
                byte o = VoxelVolume.Classify(world[new Vector3i(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), Mathf.FloorToInt(p.z))].id);
                if (o >= 255) return 0f;
                if (o >= 128) T *= 0.6f;
                if (T < 0.05f) return 0f;
            }
            return T;
        }

        // ---------------------------------------------------------------- mob effects
        private static readonly AccessTools.FieldRef<HealthBase, GameObject>[] EffectRefs =
        {
            AccessTools.FieldRefAccess<HealthBase, GameObject>("fireParticlesPrefab"),
            AccessTools.FieldRefAccess<HealthBase, GameObject>("lightingParticlesPrefab"),
            AccessTools.FieldRefAccess<HealthBase, GameObject>("magicParticlesPrefab"),
            AccessTools.FieldRefAccess<HealthBase, GameObject>("iceParticlesPrefab"),
            AccessTools.FieldRefAccess<HealthBase, GameObject>("poisonParticlesPrefab"),
            AccessTools.FieldRefAccess<HealthBase, GameObject>("darknessParticlesPrefab"),
            AccessTools.FieldRefAccess<HealthBase, GameObject>("earthParticlesPrefab"),
        };
        //                                        fire     lightning  magic   ice     poison  dark    earth
        private static readonly float[] Boost = { 2.3f,   2.6f,      1.9f,   1.6f,   1.7f,   1.25f,  1.3f };
        private static readonly Color[] LightCol =
        {
            new Color(1f, 0.5f, 0.18f), new Color(0.6f, 0.75f, 1f), new Color(0.7f, 0.4f, 1f), new Color(0.45f, 0.8f, 1f),
            new Color(0.35f, 1f, 0.3f), new Color(0f, 0f, 0f), new Color(0f, 0f, 0f),
        };
        private static readonly float[] LightK = { 1.5f, 1.3f, 0.7f, 0.4f, 0.4f, 0f, 0f };
        private static readonly float[] LightR = { 7f, 8f, 5f, 4f, 4f, 0f, 0f };
        private static readonly HashSet<Renderer> Boosted = new HashSet<Renderer>();
        private static readonly List<(HealthBase h, int type, Vector3 pos, float seed)> Burning = new List<(HealthBase, int, Vector3, float)>();
        private static HealthBase[] _healths = new HealthBase[0];
        private static float _nextScan;
        private static readonly string[] ColorProps = { "_TintColor", "_Color", "_BaseColor", "_EmissionColor" };

        private static void UpdateEffects(Camera main)
        {
            if (!EffectsOn || !Gfx.Advanced || main == null) return;
            if (Time.unscaledTime > _nextScan)
            {
                _nextScan = Time.unscaledTime + 0.5f;
                _healths = Object.FindObjectsByType<HealthBase>(FindObjectsSortMode.None);
                Burning.Clear();
                Vector3 cp = main.transform.position;
                foreach (var h in _healths)
                {
                    if (h == null || !h.isActiveAndEnabled) continue;
                    if ((h.transform.position - cp).sqrMagnitude > 48f * 48f) continue;
                    for (int k = 0; k < EffectRefs.Length; k++)
                    {
                        var fx = EffectRefs[k](h);
                        if (fx == null || !fx.activeInHierarchy) continue;
                        BoostParticles(fx, Boost[k]);
                        if (LightK[k] > 0f) Burning.Add((h, k, Vector3.zero, (h.GetHashCode() & 1023) * 0.37f));
                    }
                }
                if (Boosted.Count > 512) Boosted.RemoveWhere(r => r == null);
                Burning.Sort((a, b) => (a.h.transform.position - cp).sqrMagnitude.CompareTo((b.h.transform.position - cp).sqrMagnitude));
            }
            float t = Time.time;
            int n = 0;
            foreach (var b in Burning)
            {
                if (n >= 6) break;
                if (b.h == null) continue;
                float f = b.type == 1 ? (Mathf.PerlinNoise(t * 18f, b.seed) > 0.62f ? 1.7f : 0.35f)
                        : b.type == 0 ? 0.75f + 0.2f * Mathf.Sin(t * 12f + b.seed) + 0.15f * (Mathf.PerlinNoise(t * 7f, b.seed) - 0.5f) * 2f
                        : 0.85f + 0.15f * Mathf.Sin(t * 3f + b.seed);
                DynamicLights.Hold(b.h.transform.position + Vector3.up * 1.1f, LightCol[b.type] * (LightK[b.type] * f), LightR[b.type]);
                n++;
            }
        }

        // ---------------------------------------------------------------- projectiles in flight
        // fire arrows, fireballs, magic projectiles of mobs: brighter particles (bloom) and a moving light
        private struct Shot { public Transform t; public Color color; public float radius, seed; public bool flicker; }
        private static readonly List<Shot> Shots = new List<Shot>();
        private static float _nextShots;

        private static void UpdateProjectiles(Camera main)
        {
            if (!EffectsOn || !Gfx.Advanced || main == null) { Shots.Clear(); return; }
            if (Time.unscaledTime > _nextShots)
            {
                _nextShots = Time.unscaledTime + 0.25f;
                Shots.Clear();
                Vector3 cp = main.transform.position;
                void Add(Component c, Color col, float radius, bool flicker)
                {
                    if (c == null || !c.gameObject.activeInHierarchy) return;
                    if ((c.transform.position - cp).sqrMagnitude > 64f * 64f) return;
                    BoostParticles(c.gameObject, 2.2f);
                    Shots.Add(new Shot { t = c.transform, color = col, radius = radius, flicker = flicker, seed = (c.GetHashCode() & 1023) * 0.37f });
                }
                foreach (var a in Object.FindObjectsByType<Arrow>(FindObjectsSortMode.None))
                {
                    string n = ((a.item != null ? a.item.name : a.name) ?? "").ToLowerInvariant();
                    if (a is FireHandTorch || n.Contains("torch")) Add(a, new Color(1f, 0.62f, 0.28f) * 1.6f, 8f, true);
                    else if (a is FireArrow || n.Contains("fire")) Add(a, new Color(1f, 0.5f, 0.16f) * 1.4f, 6f, true);
                    else if (n.Contains("magic")) Add(a, new Color(0.7f, 0.4f, 1f) * 0.9f, 4.5f, false);
                    else if (n.Contains("poison")) Add(a, new Color(0.35f, 1f, 0.3f) * 0.6f, 3.5f, false);
                }
                foreach (var f in Object.FindObjectsByType<FireballMotor>(FindObjectsSortMode.None))
                    Add(f, new Color(1f, 0.48f, 0.15f) * 1.8f, 8f, true);
                foreach (var m in Object.FindObjectsByType<MobMagicProjectile>(FindObjectsSortMode.None))
                    Add(m, ParticleTint(m.gameObject) * 1.2f, 6f, false);
                Shots.Sort((x, y) => (x.t.position - cp).sqrMagnitude.CompareTo((y.t.position - cp).sqrMagnitude));
            }
            float time = Time.time;
            int n2 = 0;
            foreach (var s in Shots)
            {
                if (n2 >= 6) break;
                if (s.t == null) continue;
                float k = s.flicker ? 0.8f + 0.2f * Mathf.Sin(time * 14f + s.seed) + 0.15f * (Mathf.PerlinNoise(time * 8f, s.seed) - 0.5f) : 1f;
                DynamicLights.Hold(s.t.position, s.color * k, s.radius);
                n2++;
            }
        }

        // average colour of an object's particles (magic projectiles come in many colours)
        private static Color ParticleTint(GameObject go)
        {
            Color sum = Color.clear; float w = 0f;
            foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(false))
            {
                Color c = GradColor(ps.main.startColor);
                sum += new Color(c.r, c.g, c.b, 0f) * Mathf.Max(0.05f, c.a);
                w += Mathf.Max(0.05f, c.a);
            }
            if (w <= 0f) return new Color(0.7f, 0.5f, 1f);
            Color avg = sum / w;
            float mx = Mathf.Max(0.05f, avg.maxColorComponent);
            return new Color(avg.r / mx, avg.g / mx, avg.b / mx);
        }

        // brighter (HDR) colours on the effect's particle materials, so bloom picks them up
        private static void BoostParticles(GameObject fx, float k)
        {
            foreach (var r in fx.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                if (r == null || !Boosted.Add(r)) continue;
                foreach (var m in r.materials)                      // instances: only this mob's effect changes
                    foreach (var p in ColorProps)
                        if (m != null && m.HasProperty(p))
                        {
                            Color c = m.GetColor(p);
                            m.SetColor(p, new Color(c.r * k, c.g * k, c.b * k, c.a));
                            break;
                        }
            }
        }
    }
}
