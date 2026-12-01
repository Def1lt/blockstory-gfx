using System;
using System.Collections.Generic;
using Blocksters.MathLib;
using HarmonyLib;
using UnityEngine;

namespace BlockStoryGraphics
{
    // Short-lived point lights added by the mod's lighting pass (VoxelLighting.shader, FragComposite): the game's
    // block shader has no dynamic lights, so a muzzle flash or a bullet impact lights walls, ground and mobs in post,
    // with voxel shadows for the two strongest ones.
    internal static class DynamicLights
    {
        internal const int Max = 8;
        internal static bool Enabled = true;

        private struct Light { public Vector3 pos; public float radius; public Color color; public float start, life; }
        private static readonly List<Light> Lights = new List<Light>();
        private static readonly Vector4[] Pos = new Vector4[Max], Col = new Vector4[Max];

        internal static void Flash(Vector3 pos, Color color, float radius, float life)
        {
            if (!Enabled || !Gfx.Advanced) return;
            if (Lights.Count >= 32) Lights.RemoveAt(0);
            Lights.Add(new Light { pos = pos, radius = radius, color = color, start = Time.time, life = Mathf.Max(0.02f, life) });
        }

        // a light for this frame only (burning mobs, a glowing blade): call every frame while it should shine
        private static readonly List<(Vector3 pos, float radius, Color color)> Held = new List<(Vector3, float, Color)>();
        private static readonly List<(Vector3 pos, float radius, Color color)> All = new List<(Vector3, float, Color)>();

        internal static void Hold(Vector3 pos, Color color, float radius)
        {
            if (!Enabled || !Gfx.Advanced || Held.Count >= 16) return;
            Held.Add((pos, radius, color));
        }

        internal static void Update()
        {
            float now = Time.time;
            Lights.RemoveAll(l => now - l.start > l.life * 2.5f);
            All.Clear();
            foreach (var l in Lights)
            {
                float age = now - l.start;
                float k = Mathf.Exp(-age / l.life * 2.2f) * Mathf.Clamp01(age / 0.008f + 0.3f);
                if (k >= 0.01f) All.Add((l.pos, l.radius, l.color * k));
            }
            All.AddRange(Held);
            Held.Clear();
            // strongest first (shadows are traced for the first two)
            All.Sort((a, b) => b.color.maxColorComponent.CompareTo(a.color.maxColorComponent));
            int n = 0;
            foreach (var l in All)
            {
                if (n >= Max) break;
                Pos[n] = new Vector4(l.pos.x, l.pos.y, l.pos.z, l.radius);
                Col[n] = new Vector4(l.color.r, l.color.g, l.color.b, 0f);
                n++;
            }
            for (int i = n; i < Max; i++) { Pos[i] = Vector4.zero; Col[i] = Vector4.zero; }
            Shader.SetGlobalVectorArray("_BS_DynLights", Pos);
            Shader.SetGlobalVectorArray("_BS_DynColors", Col);
            Shader.SetGlobalFloat("_BS_DynCount", n);
        }
    }

    // Every shot of a firearm: a warm flash that lights the surroundings for a moment, and a few sparks.
    [HarmonyPatch(typeof(vp_MuzzleFlash), "Shoot")]
    internal static class MuzzleFlashLightPatch
    {
        private static float _last;

        private static void Postfix(vp_MuzzleFlash __instance)
        {
            try
            {
                if (!Gfx.Advanced) return;
                var cam = Camera.main;
                if (cam == null) return;
                var t = cam.transform;
                Vector3 muzzle = t.position + t.forward * 0.9f + t.right * 0.25f - t.up * 0.15f;
                bool rapid = Time.time - _last < 0.12f;
                _last = Time.time;
                DynamicLights.Flash(muzzle, new Color(1f, 0.68f, 0.32f) * (rapid ? 2.2f : 3.2f), rapid ? 9f : 11f, rapid ? 0.035f : 0.055f);
                HitFx.MuzzleSparks(muzzle + t.forward * 0.2f, t.forward, rapid);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Muzzle flash light: " + e.Message); }
        }
    }

    // Where a bullet hits: sparks and a small flash.
    [HarmonyPatch(typeof(Bullet), "Start")]
    internal static class BulletImpactPatch
    {
        private static void Prefix(Bullet __instance, out Vector3 __state) => __state = __instance.transform.forward;

        private static void Postfix(Bullet __instance, Vector3 __state)
        {
            try
            {
                if (!Gfx.Advanced || __instance == null || __instance.transform.parent == null) return;   // a miss destroys the bullet
                Vector3 p = __instance.transform.position;
                HitFx.ImpactSparks(p, -__state);
                DynamicLights.Flash(p - __state * 0.15f, new Color(1f, 0.75f, 0.45f) * 1.6f, 3.5f, 0.04f);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Bullet impact: " + e.Message); }
        }
    }
}
