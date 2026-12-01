using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // "INTERFACE" category. Style "Bars": health, mana, food, experience (and breath while under water) as framed bars
    // in rows, each starting with the game's own icon; a bar gets longer as the maximum grows, like the rows of hearts
    // did (one segment per heart / drop / food unit, up to the game's limit). Style "Classic": the game's own HUD.
    // The game's widgets are only switched off (never destroyed), so going back to Classic restores them exactly.
    internal static class HudBars
    {
        internal static int Style = 1;              // 0 Classic, 1 Bars
        internal static int ScalePct = 100;
        internal static bool Numbers = true;
        internal static bool Pending = true;              // poison / fire / magic still to come, on the health bar
        internal static bool Preview = true;              // what the food / potion in hand would add, on its bar
        internal static int ShakePct = 100;               // the game shakes the whole HUD when hit
        internal static bool KeepStill = true;            // ... but not the bars / hearts
        internal static int OffsetX = 4, IconGap = 3;      // manual spacing (units of the game's HUD)
        internal static readonly string[] Names = { "Classic", "Bars" };

        private enum Kind { Health, Mana, Food, Exp, Breath }

        private sealed class Bar
        {
            public Kind kind;
            public CharacterAttributeScaled stat;
            public Experience exp;
            public float adjust = 30f;
            public int maxCount = 10;
            public float h;                         // inner height (units)
            public GameObject go;
            public UITexture back, trail, fill, frame, capL, capR, endFillL, endFillR;
            public UISprite icon;
            public UITexture outline;                      // gold + dark ring around the icon (silhouette shader)
            public float outlineSize;
            public UILabel label;
            public float shown = -1f, trailV = -1f, trailHold, flash;
            public UITexture pending, preview;
            public float width = -1f, shownW = -1f, trailW = -1f;
            public string text;
            public Vector3 iconScale;
        }

        private const float Seg = 24f;              // one heart in the game's HUD = 24 units = one segment
        private const float X0 = 24f;               // bars start right of the icon
        private static Transform _container;         // the game's "Button" that holds its bars
        private static GameObject _root;
        private static readonly List<Bar> Bars = new List<Bar>();
        private static readonly List<UIWidget> Hidden = new List<UIWidget>();
        private static readonly Dictionary<string, Texture2D> Tex = new Dictionary<string, Texture2D>();
        private static Shader _shader;
        private static bool _pma;
        private static float _nextFind;
        private static int _builtScale = -1;
        private static bool _failed;
        private static PlayerHealth _player;
        private static GUIShaking _shaker;
        private sealed class Still { public Transform t; public Vector3 restLocal, restParent; public bool moved; }
        private static readonly List<Still> StillList = new List<Still>();
        private static readonly float[] Gain = new float[5];          // preview per Kind
        private static float _nextPlayer;

        internal static void LateUpdate()
        {
            if (_failed) return;
            try { Tick(); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("HUD bars: " + e + " - back to the classic HUD");
                _failed = true;
                Teardown();
            }
        }

        private static void Tick()
        {
            if (Style == 0)
            {
                if (_root != null || Hidden.Count > 0) Teardown();
                // classic hearts: only keep them still while the HUD shakes
                if (StillList.Count == 0 || StillList[0].t == null)
                {
                    if (Time.unscaledTime >= _nextFind)
                    {
                        _nextFind = Time.unscaledTime + 1f;
                        foreach (var s in Resources.FindObjectsOfTypeAll<StatValueDisplay>())
                            if (s != null && s.gameObject.scene.IsValid() && s.transform.parent != null && s.transform.parent.name == "HealthBar" && s.transform.parent.parent != null)
                            { SetupStill(s.transform.parent.parent); break; }
                    }
                }
                else HoldStill();
                return;
            }
            if (StillList.Count > 0 && _root == null)
            {
                foreach (var s in StillList) if (s.t != null && s.moved) s.t.localPosition = s.restLocal;
                StillList.Clear();
            }
            if (_container == null || _root == null)
            {
                if (_root != null || Hidden.Count > 0) Teardown();   // the world was left: the HUD is gone
                if (Time.unscaledTime < _nextFind) return;
                _nextFind = Time.unscaledTime + 1f;
                if (!Build()) return;
            }
            if (_builtScale != ScalePct)
            {
                float k = Mathf.Clamp(ScalePct, 50, 200) / 100f;
                _root.transform.localScale = new Vector3(k, k, 1f);
                _builtScale = ScalePct;
            }
            var rp = new Vector3(OffsetX, 0f, -2f);
            if (_root.transform.localPosition != rp) _root.transform.localPosition = rp;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            if (_player == null && Time.unscaledTime > _nextPlayer)
            {
                _nextPlayer = Time.unscaledTime + 1f;
                _player = Object.FindObjectOfType<PlayerHealth>();
            }
            HoldStill();
            ComputePreview();
            float y = 0f;
            foreach (var b in Bars) UpdateBar(b, dt, ref y);
        }

        // ------------------------------------------------------------------ build / teardown
        private static bool Build()
        {
            Transform health = null, mana = null, food = null, breath = null, expBar = null;
            StatValueDisplay sHealth = null, sMana = null, sFood = null, sBreath = null;
            foreach (var s in Resources.FindObjectsOfTypeAll<StatValueDisplay>())
            {
                if (s == null || !s.gameObject.scene.IsValid() || s.transform.parent == null || s.stat == null) continue;
                var p = s.transform.parent;
                if (p.name == "HealthBar") { health = p; sHealth = s; }
                else if (p.name == "ManaBar") { mana = p; sMana = s; }
                else if (p.name == "HungerBar") { food = p; sFood = s; }
                else if (p.name == "BreathBar") { breath = p; sBreath = s; }
            }
            if (health == null || health.parent == null) return false;
            var container = health.parent;
            ExpValueDisplay sExp = null;
            foreach (var e in Resources.FindObjectsOfTypeAll<ExpValueDisplay>())
                if (e != null && e.gameObject.scene.IsValid() && e.stat != null && e.transform.parent != null && e.transform.parent.parent == container) { sExp = e; expBar = e.transform.parent; }

            var heartSprite = sHealth.GetComponent<UISprite>();
            if (heartSprite == null || heartSprite.atlas == null) return false;
            var mat = heartSprite.atlas.spriteMaterial;
            _shader = mat != null ? mat.shader : Shader.Find("Unlit/Transparent Colored");
            if (_shader == null) return false;
            _pma = _shader.name.Contains("Premultiplied");
            UIFont font = null;
            var stats = container.parent != null && container.parent.parent != null ? container.parent.parent.parent : null;   // Stats
            if (stats != null)
                foreach (var l in stats.GetComponentsInChildren<UILabel>(true)) if (l.font != null) { font = l.font; break; }

            _container = container;
            _root = new GameObject("MegaGfx_HudBars");
            _root.layer = container.gameObject.layer;
            _root.transform.SetParent(container, false);
            _root.transform.localPosition = new Vector3(0f, 0f, -2f);
            _root.AddComponent<UIPanel>();           // own panel: our layers sort by depth (z) among themselves only
            _builtScale = -1;

            Bars.Clear();
            Add(Kind.Health, sHealth, null, heartSprite, font, 14f);
            if (sMana != null) Add(Kind.Mana, sMana, null, sMana.GetComponent<UISprite>(), font, 14f);
            if (sFood != null) Add(Kind.Food, sFood, null, sFood.GetComponent<UISprite>(), font, 14f);
            if (sExp != null)
            {
                UISprite xpIcon = null;
                if (heartSprite.atlas.GetSprite("RadarAnimalPoint") != null) xpIcon = heartSprite;   // the green orb
                Add(Kind.Exp, null, sExp, xpIcon, font, 7f, "RadarAnimalPoint");
            }
            if (sBreath != null) Add(Kind.Breath, sBreath, null, sBreath.GetComponent<UISprite>(), font, 10f);

            // switch the game's own bars off (remembered, so Classic brings them back)
            Hidden.Clear();
            foreach (var t in new[] { health, mana, food, expBar, breath, container.Find("Separator"), container.parent != null ? container.parent.Find("ButtonBack") : null })
            {
                if (t == null) continue;
                foreach (var w in t.GetComponentsInChildren<UIWidget>(true))
                    if (w.enabled) { w.enabled = false; Hidden.Add(w); }
            }
            try { NGUITools.AddWidgetCollider(container.gameObject); } catch { }     // clicks on the bars open the stats
            SetupStill(container);
            Plugin.Log.LogInfo($"HUD bars on ({Bars.Count} bars, shader {_shader.name})");
            return true;
        }

        private static void Teardown()
        {
            foreach (var w in Hidden) if (w != null) w.enabled = true;
            Hidden.Clear();
            foreach (var s in StillList) if (s.t != null && s.moved) s.t.localPosition = s.restLocal;
            StillList.Clear();
            if (_root != null) Object.Destroy(_root);
            _root = null;
            _container = null;
            Bars.Clear();
        }

        private static void Add(Kind kind, StatValueDisplay sv, ExpValueDisplay ev, UISprite iconSrc, UIFont font, float h, string spriteOverride = null)
        {
            var b = new Bar { kind = kind, h = h };
            if (sv != null) { b.stat = sv.stat; b.adjust = sv.adjust; b.maxCount = sv.maxCount; }
            if (ev != null) { b.exp = ev.stat; b.adjust = ev.adjust; b.maxCount = ev.maxCount; }
            b.go = Child(_root.transform, kind.ToString(), Vector3.zero);
            float fh = h + 6f;
            b.back = Quad(b.go, "Back", TexBack(), new Vector3(X0, 0f, 0f), new Vector2(Seg, h), UIWidget.Pivot.Left);
            Quad(b.go, "EndBackL", TexEnd(kind, false, true, (int)fh), new Vector3(X0, 0f, 0f), new Vector2(6f, fh), UIWidget.Pivot.Right);
            Quad(b.go, "EndBackR", TexEnd(kind, true, true, (int)fh), new Vector3(X0 + Seg, 0f, 0f), new Vector2(6f, fh), UIWidget.Pivot.Left).name = "EndBackR";
            b.endFillL = Quad(b.go, "EndFillL", TexEnd(kind, false, false, (int)fh), new Vector3(X0, 0f, -2f), new Vector2(6f, fh), UIWidget.Pivot.Right);
            b.endFillR = Quad(b.go, "EndFillR", TexEnd(kind, true, false, (int)fh), new Vector3(X0 + Seg, 0f, -2f), new Vector2(6f, fh), UIWidget.Pivot.Left);
            b.trail = Quad(b.go, "Trail", TexFill(Kind.Breath, true), new Vector3(X0, 0f, -1f), new Vector2(0f, h), UIWidget.Pivot.Left);
            b.trail.color = new Color(1f, 0.92f, 0.8f, 0.85f);
            b.fill = Quad(b.go, "Fill", TexFill(kind, false), new Vector3(X0, 0f, -2f), new Vector2(0f, h), UIWidget.Pivot.Left);
            if (kind != Kind.Exp)
            {
                b.preview = Quad(b.go, "Preview", TexFill(kind, false), new Vector3(X0, 0f, -2.2f), new Vector2(0f, h), UIWidget.Pivot.Left);
                b.preview.enabled = false;
            }
            if (kind == Kind.Health)
            {
                b.pending = Quad(b.go, "Pending", TexStripes(), new Vector3(X0, 0f, -2.5f), new Vector2(0f, h), UIWidget.Pivot.Left);
                b.pending.enabled = false;
            }
            b.frame = Quad(b.go, "Frame", TexFrame((int)fh), new Vector3(X0, 0f, -3f), new Vector2(Seg, fh), UIWidget.Pivot.Left);
            b.capL = Quad(b.go, "CapL", TexCap((int)fh, false), new Vector3(X0, 0f, -3f), new Vector2(6f, fh), UIWidget.Pivot.Right);
            b.capR = Quad(b.go, "CapR", TexCap((int)fh, true), new Vector3(X0 + Seg, 0f, -3f), new Vector2(6f, fh), UIWidget.Pivot.Left);
            if (iconSrc != null && iconSrc.atlas != null)
            {
                var ig = Child(b.go.transform, "Icon", new Vector3(X0 - 12f, 0f, -4f));
                var s = ig.AddComponent<UISprite>();
                s.atlas = iconSrc.atlas;
                s.spriteName = spriteOverride ?? iconSrc.spriteName;
                s.pivot = UIWidget.Pivot.Center;
                ig.transform.localPosition = new Vector3(X0 - 12f, 0f, -4f);
                float size = kind == Kind.Breath ? 18f : kind == Kind.Exp ? 15f : 24f;
                b.iconScale = new Vector3(size, size, 1f);
                ig.transform.localScale = b.iconScale;
                b.icon = s;
                MakeOutline(b, s, size);
            }
            if (font != null)
            {
                var lg = Child(b.go.transform, "Value", new Vector3(X0, 0f, -5f));
                var l = lg.AddComponent<UILabel>();
                l.font = font;
                l.pivot = UIWidget.Pivot.Center;
                lg.transform.localPosition = new Vector3(X0, 0f, -5f);
                l.effectStyle = UILabel.Effect.Outline;
                l.effectColor = new Color(0f, 0f, 0f, 0.9f);
                l.color = kind == Kind.Exp ? new Color(1f, 0.86f, 0.45f) : Color.white;
                float fs = kind == Kind.Exp ? 11f : 13f;
                lg.transform.localScale = new Vector3(fs, fs, 1f);
                l.text = "";
                b.label = l;
            }
            Bars.Add(b);
        }

        // the icon's silhouette from the atlas, grown into a gold ring with a dark edge (like the bar frames), behind it
        private static void MakeOutline(Bar b, UISprite icon, float size)
        {
            try
            {
                var sh = PostFx.UIOutlineShader;
                var mat = icon.atlas != null ? icon.atlas.spriteMaterial : null;
                var tex = mat != null ? mat.mainTexture : null;
                if (sh == null || !sh.isSupported || tex == null) return;
                Rect uv = icon.outerUV;
                if (uv.width <= 0f || uv.height <= 0f) return;
                float gold = 1.7f, outer = 2.7f;                  // ring widths in HUD units
                float m = (outer + 0.6f) / size;                  // room around the sprite for the ring
                var g = Child(b.go.transform, "IconOutline", new Vector3(X0 - 12f - IconGap, 0f, -3.5f));
                var t = g.AddComponent<UITexture>();
                t.shader = sh;
                t.mainTexture = tex;
                t.pivot = UIWidget.Pivot.Center;
                g.transform.localPosition = new Vector3(X0 - 12f - IconGap, 0f, -3.5f);
                t.uvRect = new Rect(uv.x - uv.width * m, uv.y - uv.height * m, uv.width * (1f + 2f * m), uv.height * (1f + 2f * m));
                b.outlineSize = size * (1f + 2f * m);
                g.transform.localScale = new Vector3(b.outlineSize, b.outlineSize, 1f);
                var mm = t.material;
                if (mm != null)
                {
                    mm.SetVector("_SpriteRect", new Vector4(uv.xMin, uv.yMin, uv.xMax, uv.yMax));
                    mm.SetVector("_Outline", new Vector4(gold / size * uv.width, gold / size * uv.height, outer / size * uv.width, outer / size * uv.height));
                }
                b.outline = t;
            }
            catch (Exception e) { Plugin.Log.LogWarning("HUD icon outline: " + e.Message); }
        }

        private static GameObject Child(Transform parent, string name, Vector3 pos)
        {
            var g = new GameObject(name) { layer = parent.gameObject.layer };
            g.transform.SetParent(parent, false);
            g.transform.localPosition = pos;
            return g;
        }

        private static UITexture Quad(GameObject parent, string name, Texture2D tex, Vector3 pos, Vector2 size, UIWidget.Pivot pivot)
        {
            var g = Child(parent.transform, name, pos);
            g.transform.localScale = new Vector3(Mathf.Max(size.x, 0.001f), size.y, 1f);
            var t = g.AddComponent<UITexture>();
            t.shader = _shader;
            t.mainTexture = tex;
            t.pivot = pivot;                   // (this moves the transform to keep the old corners)
            g.transform.localPosition = pos;
            return t;
        }

        // ------------------------------------------------------------------ per frame
        private static void SetupStill(Transform container)
        {
            _shaker = container.GetComponentInParent<GUIShaking>();
            StillList.Clear();
            StillList.Add(new Still { t = container, restLocal = container.localPosition, restParent = container.parent.position });
            var stats = container.parent != null && container.parent.parent != null ? container.parent.parent.parent : null;
            var lvl = stats != null ? stats.Find("CurLvl") : null;
            if (lvl != null && lvl.parent != null) StillList.Add(new Still { t = lvl, restLocal = lvl.localPosition, restParent = lvl.parent.position });
        }

        // while the game shakes the HUD, move the bars (and the level number) back by the same amount
        private static void HoldStill()
        {
            if (_shaker == null && _container != null) _shaker = _container.GetComponentInParent<GUIShaking>();
            bool shaking = KeepStill && _shaker != null && _shaker.enabled && _shaker.shake;
            foreach (var s in StillList)
            {
                if (s.t == null || s.t.parent == null) continue;
                if (!shaking)
                {
                    if (s.moved) { s.t.localPosition = s.restLocal; s.moved = false; }
                    s.restParent = s.t.parent.position;
                    continue;
                }
                Vector3 dw = s.t.parent.position - s.restParent;
                s.t.localPosition = s.restLocal - s.t.parent.InverseTransformVector(dw);
                s.moved = true;
            }
        }

        // the food / potion in hand: what it would add to (or take from) each bar
        private static void ComputePreview()
        {
            for (int i = 0; i < Gain.Length; i++) Gain[i] = 0f;
            if (!Preview || _player == null || _player.equipment == null) return;
            var gi = _player.equipment.GetItem(InvBaseItem.Slot.Weapon);
            var it = gi != null ? gi.baseItem : null;
            if (it == null || !it.consumable || it.effects == null) return;
            float maxHp = 0f;
            try { maxHp = _player.GetMaxHealth(); } catch { }
            foreach (var e in it.effects)
            {
                if (e == null) continue;
                bool pct = e.modifier == InvEffect.Modifier.Percent && e.duration <= 0f;
                switch (e.id)
                {
                    case InvEffect.Identifier.HealthMagic: Gain[(int)Kind.Health] += pct ? e.amount * maxHp : e.amount; break;
                    case InvEffect.Identifier.PoisonDamage:
                    case InvEffect.Identifier.AcidDamage:
                    case InvEffect.Identifier.AllergyDamage: Gain[(int)Kind.Health] -= pct ? e.amount * maxHp : e.amount; break;
                    case InvEffect.Identifier.HungerMagic: Gain[(int)Kind.Food] += pct ? e.amount * maxHp : e.amount; break;
                    case InvEffect.Identifier.ManaMagic: Gain[(int)Kind.Mana] += ScaledGain(e, InvStat.Identifier.Mana); break;
                    case InvEffect.Identifier.BreathMagic: Gain[(int)Kind.Breath] += ScaledGain(e, InvStat.Identifier.Breath); break;
                }
            }
        }

        private static float ScaledGain(InvEffect e, InvStat.Identifier id)
        {
            if (e.modifier == InvEffect.Modifier.Added || e.duration > 0f) return e.amount;
            try { return e.amount * _player.attributes.GetScaled(id).maxValue; } catch { return 0f; }
        }

        private static void UpdateBar(Bar b, float dt, ref float y)
        {
            float cur, max;
            if (b.exp != null) { cur = b.exp.curExp; max = Mathf.Max(1, b.exp.maxExp); }
            else if (b.stat != null) { cur = b.stat.value; max = Mathf.Max(0.001f, b.stat.maxValue); }
            else return;
            bool visible = b.kind != Kind.Breath || cur < max - 0.01f;
            if (b.go.activeSelf != visible) b.go.SetActive(visible);
            if (!visible) return;

            // rows from the top: y is the top edge of the next row (frame = bar + 3 units of rim on each side)
            float half = b.h * 0.5f + 3f;
            Vector3 p = new Vector3(0f, y - half, 0f);
            if (b.go.transform.localPosition != p) b.go.transform.localPosition = p;
            y -= half * 2f + 3f;

            // length: one segment per unit of the maximum, like the game's rows of hearts
            int count = Mathf.Clamp(Mathf.FloorToInt(max / Mathf.Max(b.adjust, 0.001f)), 1, Mathf.Max(1, b.maxCount));
            if (b.kind == Kind.Exp) count = Mathf.Max(count, 5);
            float w = count * Seg;
            if (!Mathf.Approximately(w, b.width))
            {
                b.width = w;
                SetW(b.back, w);
                b.back.uvRect = new Rect(0f, 0f, w / Seg, 1f);
                SetW(b.frame, w);
                b.capR.transform.localPosition = new Vector3(X0 + w, 0f, -3f);
                b.endFillR.transform.localPosition = new Vector3(X0 + w, 0f, -2f);
                var eb = b.go.transform.Find("EndBackR");
                if (eb != null) eb.localPosition = new Vector3(X0 + w, 0f, 0f);
                if (b.label != null) b.label.transform.localPosition = new Vector3(X0 + w * 0.5f, b.kind == Kind.Exp ? -0.5f : 0.5f, -5f);
            }

            float target = Mathf.Clamp01(cur / max);
            if (b.shown < 0f) { b.shown = target; b.trailV = target; }
            if (target < b.shown - 0.0005f)
            {
                // a loss: the bar drops at once, the lost part lights up and starts shrinking in the same moment
                b.trailV = Mathf.Max(b.trailV, b.shown);
                b.shown = target;
                b.flash = 1f;
            }
            else
            {
                b.shown = Mathf.Lerp(b.shown, target, 1f - Mathf.Exp(-dt * 10f));      // a gain fills up smoothly
                if (Mathf.Abs(b.shown - target) < 0.001f) b.shown = target;
            }
            if (b.trailV <= b.shown) b.trailV = b.shown;
            else
            {
                b.trailV = Mathf.Lerp(b.trailV, b.shown, 1f - Mathf.Exp(-dt * 5.5f));
                if (b.trailV - b.shown < 0.002f) b.trailV = b.shown;
            }
            if (b.flash > 0f)
            {
                b.flash = Mathf.Max(0f, b.flash - dt * 4f);
                b.trail.color = Color.Lerp(new Color(1f, 0.92f, 0.8f, 0.85f), new Color(1f, 1f, 1f, 1f), b.flash);
            }
            float fw = b.shown * w, tw = b.trailV * w;
            if (Mathf.Abs(fw - b.shownW) > 0.05f)
            {
                b.shownW = fw;
                SetW(b.fill, fw);
                b.fill.uvRect = new Rect(0f, 0f, fw / Seg, 1f);
                b.fill.enabled = fw > 0.05f;
            }
            if (Mathf.Abs(tw - b.trailW) > 0.05f)
            {
                b.trailW = tw;
                SetW(b.trail, tw);
                b.trail.uvRect = new Rect(0f, 0f, tw / Seg, 1f);
                b.trail.enabled = tw > fw + 0.3f;
            }
            else if (b.trail.enabled && tw <= fw + 0.3f) b.trail.enabled = false;
            float gain = b.preview != null ? Gain[(int)b.kind] : 0f;
            if (b.preview != null)
            {
                float gw = gain > 0f ? Mathf.Min(gain / max * w, w - fw) : Mathf.Min(-gain / max * w, fw);
                bool on = Mathf.Abs(gain) > 0.01f && gw > 0.4f;
                if (b.preview.enabled != on) b.preview.enabled = on;
                if (on)
                {
                    float x = gain > 0f ? X0 + fw : X0 + fw - gw;
                    b.preview.transform.localPosition = new Vector3(x, 0f, gain > 0f ? -2.2f : -2.6f);
                    SetW(b.preview, gw);
                    b.preview.uvRect = new Rect((x - X0) / Seg, 0f, gw / Seg, 1f);       // segments stay in place
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4.5f);
                    b.preview.color = gain > 0f ? new Color(1f, 1f, 1f, 0.32f + 0.3f * pulse) : new Color(0.05f, 0f, 0f, 0.45f + 0.3f * pulse);
                }
            }
            // damage still to come from poison, fire, acid or magic (as the game shows on mobs): striped, in its colour
            float pend = 0f;
            if (b.pending != null)
            {
                InvEffect.Identifier type = InvEffect.Identifier.PoisonDamage;
                if (Pending && _player != null) { pend = Mathf.Max(0f, _player.totalTimedDamage); type = _player.LastDamageType; }
                float pw = Mathf.Min(pend / max * w, fw);
                bool on = pw > 0.4f;
                if (b.pending.enabled != on) b.pending.enabled = on;
                if (on)
                {
                    b.pending.transform.localPosition = new Vector3(X0 + fw - pw, 0f, -2.5f);
                    SetW(b.pending, pw);
                    b.pending.uvRect = new Rect(-Mathf.Repeat(Time.unscaledTime * 0.9f, 1f), 0f, pw / 12f, 1f);
                    var pc = PendingColor(type);
                    pc.a = 0.78f + 0.18f * Mathf.Sin(Time.unscaledTime * 6f);
                    b.pending.color = pc;
                }
            }
            bool startOn = fw > 0.05f, endOn = b.shown > 0.995f;
            if (b.endFillL.enabled != startOn) b.endFillL.enabled = startOn;
            if (b.endFillR.enabled != endOn) b.endFillR.enabled = endOn;

            // low health: the heart beats
            if (b.icon != null)
            {
                float k = 1f;
                if (b.kind == Kind.Health && target < 0.25f) k = 1f + 0.14f * Mathf.Pow(Mathf.Abs(Mathf.Sin(Time.unscaledTime * 5.5f)), 6f);
                var s = b.iconScale * k; s.z = 1f;
                if (b.icon.transform.localScale != s) b.icon.transform.localScale = s;
                var ip = new Vector3(X0 - 12f - IconGap, 0f, -4f);
                if (b.icon.transform.localPosition != ip) b.icon.transform.localPosition = ip;
                if (b.outline != null)
                {
                    var os = new Vector3(b.outlineSize * k, b.outlineSize * k, 1f);
                    if (b.outline.transform.localScale != os) b.outline.transform.localScale = os;
                    ip.z = -3.5f;
                    if (b.outline.transform.localPosition != ip) b.outline.transform.localPosition = ip;
                }
            }

            if (b.label != null)
            {
                bool show = Numbers;
                string t = !show ? "" : b.kind == Kind.Exp ? Mathf.RoundToInt(target * 100f) + "%"
                         : Mathf.CeilToInt(cur - 0.001f) + "/" + Mathf.RoundToInt(max)
                           + (pend >= 1f ? " [" + Hex(PendingColor(_player != null ? _player.LastDamageType : InvEffect.Identifier.PoisonDamage)) + "]-" + Mathf.CeilToInt(pend) + "[-]" : "")
                           + (gain >= 1f ? " [9CFF7A]+" + Mathf.RoundToInt(gain) + "[-]" : gain <= -1f ? " [FF6A5A]" + Mathf.RoundToInt(gain) + "[-]" : "");
                if (t != b.text) { b.text = t; b.label.text = t; }
            }
        }

        private static void SetW(UITexture t, float w)
        {
            var s = t.transform.localScale;
            if (Mathf.Approximately(s.x, Mathf.Max(w, 0.001f))) return;
            s.x = Mathf.Max(w, 0.001f);
            t.transform.localScale = s;
        }

        // ------------------------------------------------------------------ textures (2 texels per unit)
        private static Color32 C(Color c)
        {
            if (_pma) { c.r *= c.a; c.g *= c.a; c.b *= c.a; }
            return c;
        }

        private static Texture2D Make(string key, int w, int h, Func<int, int, Color> f, bool repeat)
        {
            if (Tex.TryGetValue(key + _pma, out var cached) && cached != null) return cached;
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false)
            { name = "MegaGfx HUD " + key, wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) px[y * w + x] = C(f(x, y));
            t.SetPixels32(px);
            t.Apply(false, true);
            Tex[key + _pma] = t;
            return t;
        }

        private static void Palette(Kind k, out Color light, out Color mid, out Color dark)
        {
            switch (k)
            {
                case Kind.Health: light = new Color(1f, 0.5f, 0.46f); mid = new Color(0.86f, 0.12f, 0.12f); dark = new Color(0.45f, 0.03f, 0.05f); break;
                case Kind.Mana: light = new Color(0.55f, 0.75f, 1f); mid = new Color(0.17f, 0.34f, 0.95f); dark = new Color(0.06f, 0.11f, 0.45f); break;
                case Kind.Food: light = new Color(1f, 0.84f, 0.45f); mid = new Color(0.88f, 0.55f, 0.13f); dark = new Color(0.45f, 0.24f, 0.04f); break;
                case Kind.Exp: light = new Color(0.75f, 1f, 0.5f); mid = new Color(0.36f, 0.8f, 0.2f); dark = new Color(0.1f, 0.36f, 0.05f); break;
                default: light = new Color(0.75f, 0.97f, 1f); mid = new Color(0.32f, 0.76f, 0.95f); dark = new Color(0.08f, 0.32f, 0.5f); break;
            }
        }

        // one segment: rounded light top, saturated middle, dark bottom; a dark notch and a bright bevel between segments
        private static Texture2D TexFill(Kind k, bool pale)
        {
            Palette(k, out var light, out var mid, out var dark);
            if (pale) { light = new Color(1f, 1f, 1f); mid = new Color(0.92f, 0.92f, 0.92f); dark = new Color(0.7f, 0.7f, 0.7f); }
            const int W = 48, H = 16;
            return Make((pale ? "pale" : "fill") + k, W, H, (x, y) =>
            {
                float v = (y + 0.5f) / H;                               // 0 bottom, 1 top
                Color c = v > 0.62f ? Color.Lerp(mid, light, (v - 0.62f) / 0.38f * 0.85f) : Color.Lerp(dark, mid, Mathf.SmoothStep(0f, 1f, v / 0.62f));
                if (v > 0.8f && v < 0.92f) c = Color.Lerp(c, Color.white, 0.25f);   // glossy line
                if (x >= W - 2) c *= 0.45f;                              // notch between segments
                else if (x == 0) c = Color.Lerp(c, light, 0.35f);
                c.a = 1f;
                return c;
            }, true);
        }

        private static Texture2D TexBack()
        {
            const int W = 48, H = 16;
            return Make("back", W, H, (x, y) =>
            {
                float v = (y + 0.5f) / H;
                Color c = Color.Lerp(new Color(0.05f, 0.035f, 0.04f), new Color(0.13f, 0.1f, 0.11f), v);
                if (x >= W - 2) c *= 0.6f;
                c.a = 0.88f;
                return c;
            }, true);
        }

        // rim colour by depth into the frame (texels from its outer edge) and height (0 bottom .. 1 top)
        private static Color Rim(float d, float v)
        {
            if (d < 1f) return new Color(0.07f, 0.045f, 0.025f, 1f);                      // outline
            if (d < 5f)
            {
                Color top = new Color(1f, 0.87f, 0.48f), bot = new Color(0.62f, 0.4f, 0.14f);
                Color c = Color.Lerp(bot, top, v);
                if (d < 2f) c = Color.Lerp(c, Color.white, 0.22f * v);                 // light catches the outer edge
                c.a = 1f;
                return c;
            }
            if (d < 6f) return new Color(0.16f, 0.09f, 0.04f, 1f);                        // inner shadow
            return new Color(0f, 0f, 0f, 0f);
        }

        private static Texture2D TexFrame(int hUnits)
        {
            int H = hUnits * 2;
            return Make("frame" + H, 2, H, (x, y) =>
            {
                float d = Mathf.Min(y, H - 1 - y);
                return Rim(d, (y + 0.5f) / H);
            }, false);
        }

        // rounded end of the frame (right) or the left end under the icon; the inside is closed with the dark back
        private static Texture2D TexCap(int hUnits, bool right)
        {
            int H = hUnits * 2, W = 12;
            return Make((right ? "capR" : "capL") + H, W, H, (x, y) =>
            {
                float lx = right ? x + 0.5f : W - x - 0.5f;            // 0 at the bar end, W at the tip
                float dy = Mathf.Abs(y + 0.5f - H * 0.5f);
                float a = W, b = H * 0.5f;
                float e = Mathf.Sqrt((lx / a) * (lx / a) + (dy / b) * (dy / b));
                if (e > 1f) return new Color(0f, 0f, 0f, 0f);
                float d = Mathf.Min((1f - e) * Mathf.Min(a, b) * 1.6f, b - dy);
                Color c = Rim(d, (y + 0.5f) / H);
                // a small gold stud on the right end
                return c;
            }, false);
        }

        private static Color PendingColor(InvEffect.Identifier t)
        {
            switch (t)
            {
                case InvEffect.Identifier.FireMagic: return new Color(1f, 0.55f, 0.12f);
                case InvEffect.Identifier.AcidDamage: return new Color(0.78f, 1f, 0.15f);
                case InvEffect.Identifier.DarkMagic: return new Color(0.62f, 0.32f, 0.95f);
                case InvEffect.Identifier.IceMagic: return new Color(0.55f, 0.88f, 1f);
                case InvEffect.Identifier.LightningMagic: return new Color(1f, 0.95f, 0.35f);
                case InvEffect.Identifier.Magic: return new Color(0.92f, 0.42f, 1f);
                case InvEffect.Identifier.EarthMagic: return new Color(0.78f, 0.58f, 0.3f);
                default: return new Color(0.45f, 1f, 0.3f);           // poison, allergy
            }
        }

        private static string Hex(Color c) =>
            ((int)(c.r * 255)).ToString("X2") + ((int)(c.g * 255)).ToString("X2") + ((int)(c.b * 255)).ToString("X2");

        // diagonal stripes (tinted by the effect colour), 12 units per repeat
        private static Texture2D TexStripes()
        {
            const int W = 24, H = 16;
            return Make("stripes", W, H, (x, y) =>
            {
                bool band = ((x + y) % W) < W / 2;
                float v = (y + 0.5f) / H;
                float l = band ? 1f : 0.62f;
                l *= Mathf.Lerp(0.8f, 1.05f, v);
                return new Color(l, l, l, band ? 0.95f : 0.7f);
            }, true);
        }

        // inside of a rounded end: the bar's colour (same gradient as the segments) or the dark back
        private static Texture2D TexEnd(Kind k, bool right, bool backOnly, int hUnits)
        {
            int H = hUnits * 2, W = 12;
            Palette(k, out var light, out var mid, out var dark);
            return Make((backOnly ? "endback" : "endfill" + k) + (right ? "R" : "L") + H, W, H, (x, y) =>
            {
                float lx = right ? x + 0.5f : W - x - 0.5f;
                float dy = Mathf.Abs(y + 0.5f - H * 0.5f);
                float a = W, b = H * 0.5f;
                float e = Mathf.Sqrt((lx / a) * (lx / a) + (dy / b) * (dy / b));
                if (e > 1f) return new Color(0f, 0f, 0f, 0f);
                float d = Mathf.Min((1f - e) * Mathf.Min(a, b) * 1.6f, b - dy);
                if (d < 4.5f) return new Color(0f, 0f, 0f, 0f);         // under the rim
                float v = Mathf.Clamp01((y - 6 + 0.5f) / Mathf.Max(1, H - 12));
                Color c;
                if (backOnly) { c = Color.Lerp(new Color(0.05f, 0.035f, 0.04f), new Color(0.13f, 0.1f, 0.11f), v); c.a = 0.88f; return c; }
                c = v > 0.62f ? Color.Lerp(mid, light, (v - 0.62f) / 0.38f * 0.85f) : Color.Lerp(dark, mid, Mathf.SmoothStep(0f, 1f, v / 0.62f));
                if (v > 0.8f && v < 0.92f) c = Color.Lerp(c, Color.white, 0.25f);
                c.a = 1f;
                return c;
            }, false);
        }
    }

    // strength of the game's HUD shake when the player is hit (100% = as the game does it, 0% = none)
    [HarmonyLib.HarmonyPatch(typeof(GUIShaking), "Update")]
    internal static class GuiShakePatch
    {
        private static void Postfix(GUIShaking __instance)
        {
            if (HudBars.ShakePct == 100 || !__instance.guiShake) return;
            float k = Mathf.Clamp(HudBars.ShakePct, 0, 300) / 100f;
            var t = __instance.transform;
            var p = t.localPosition;
            var i = __instance.initialLocalPos;
            t.localPosition = new Vector3(i.x + (p.x - i.x) * k, i.y + (p.y - i.y) * k, p.z);
        }
    }
}
