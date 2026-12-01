using HarmonyLib;
using UnityEngine;

namespace BlockStoryGraphics
{
    // Without any light item the game still gives the player a minimum light (PlayerLight: minRed/Green/Blue).
    // With the advanced graphics on, that glow is switched off (dark is dark); torches, helmets... keep their light.
    [HarmonyPatch(typeof(PlayerLight), nameof(PlayerLight.UpdateLight))]
    internal static class PlayerGlowPatch
    {
        internal static bool KeepGlow = false;

        private static void Postfix(PlayerLight __instance)
        {
            if (!Gfx.Advanced || __instance == null || __instance.dayTimeManager == null) return;
            var mats = __instance.dayTimeManager.groundMaterials;
            if (mats == null) return;
            float r = __instance.red, g = __instance.green, b = __instance.blue;

            // arrows sit in the left-hand slot as ammunition: they only light the world while a bow is in hand
            bool changed = false;
            try
            {
                var eq = __instance.equipment;
                var ammo = eq != null ? eq.GetItem(InvBaseItem.Slot.LeftHand) : null;
                var weapon = eq != null ? eq.GetItem(InvBaseItem.Slot.Weapon) : null;
                bool isArrow = ammo != null && ammo.baseItem != null && (ammo.baseItem.name ?? "").Contains("Arrow");
                bool bow = weapon != null && weapon.baseItem != null && (weapon.baseItem.name ?? "").ToLowerInvariant().Contains("bow");
                if (isArrow && !bow)
                {
                    r -= Stat(ammo, InvStat.Identifier.RedLight);
                    g -= Stat(ammo, InvStat.Identifier.GreenLight);
                    b -= Stat(ammo, InvStat.Identifier.BlueLight);
                    r = Mathf.Max(0f, r); g = Mathf.Max(0f, g); b = Mathf.Max(0f, b);
                    changed = true;
                }
            }
            catch { }

            // the game's own minimum glow around the player without any light
            float minSum = __instance.minRed + __instance.minGreen + __instance.minBlue;
            bool noLight = r + g + b < minSum + 0.001f;
            if (noLight && !KeepGlow)
            {
                foreach (var m in mats) if (m != null) m.SetFloat("_TorchIntensity", 0f);
                return;
            }
            if (!changed) return;
            if (noLight) { r = __instance.minRed; g = __instance.minGreen; b = __instance.minBlue; }
            // the same formula as PlayerLight.UpdateLight
            float sum = r + g + b, mx = Mathf.Max(r, Mathf.Max(g, b));
            float intensity = sum * __instance.intensity;
            float extra = (intensity * 15f + 33f - 15f) / 11f;
            var col = new Color(r / mx, g / mx, b / mx, 1f);
            foreach (var m in mats)
            {
                if (m == null) continue;
                m.SetFloat("_TorchIntensity", intensity);
                m.SetFloat("_TorchExtraDistance", extra);
                m.SetColor("_TorchColor", col);
            }
        }

        private static float Stat(InvGameItem item, InvStat.Identifier id)
        {
            ushort key = InvStat.GetKey(id, InvStat.Modifier.Added);
            return item.stats != null && item.stats.TryGetValue(key, out float v) ? v : 0f;
        }

        internal static void Refresh()
        {
            var pl = Object.FindAnyObjectByType<PlayerLight>();
            if (pl != null) pl.UpdateLight();
        }
    }
}
