using System.Collections.Generic;

namespace BlockStoryGraphics
{
    // Graphics presets for the Advanced tab. Every preset starts from the defaults ("Standard") and changes some
    // options; the performance tuning (build threads, upload budget, mesh memory) is never touched.
    internal static class Presets
    {
        internal static readonly string[] Names =
            { "Custom", "Vanilla", "Vanilla-like", "Standard", "Darky", "Low", "Medium", "High", "Ultra" };

        internal static Dictionary<string, int> Build(int idx)
        {
            var d = new Dictionary<string, int>();
            foreach (var t in Opt.Toggles) if (t.key != Opt.KFreeMesh && t.key != Opt.KHudNumbers && t.key != Opt.KHudPending && t.key != Opt.KHudPreview && t.key != Opt.KHudStill && t.key != Opt.KDbgLog && t.key != Opt.KDbgDetails && t.key != Opt.KDbgOverlay && t.key != Opt.KDbgStatus && t.key != Opt.KDbgFreeCam && t.key != Opt.KDbgFsrView && t.key != Opt.KFsr3 && t.key != Opt.KFluffy && t.key != Opt.KStars && t.key != Opt.KGroundBlend && t.key != Opt.KWetGround && t.key != Opt.KPlanets && t.key != Opt.KLowWater && t.key != Opt.KLiquids) d[t.key] = t.def ? 1 : 0;
            foreach (var s in Opt.Sliders)
                if (s.key != Opt.KPreset && s.key != Opt.KThreads && s.key != Opt.KUpload && s.key != Opt.KFpsLimit && s.key != Opt.KHudStyle && s.key != Opt.KHudScale && s.key != Opt.KHudOffset && s.key != Opt.KHudGap && s.key != Opt.KHudShake && s.key != Opt.KRenderScale && s.key != Opt.KUpscaler && s.key != Opt.KUpSharp && s.key != Opt.KDbgInterval && s.key != Opt.KDbgView && s.key != Opt.KDbgTextSize && s.key != Opt.KDbgJitter && s.key != Opt.KFluffySize && s.key != Opt.KFluffyDensity && s.key != Opt.KStarPct && s.key != Opt.KStarDensity && s.key != Opt.KGroundBlendPct && s.key != Opt.KGroundStyle && s.key != Opt.KWetPct) d[s.key] = s.def;
            void Set(params (string k, int v)[] kv) { foreach (var p in kv) d[p.k] = p.v; }

            switch (idx)
            {
                case 1: // Vanilla: the game's own look, only the clear improvements
                    Set((Opt.KDust, 0), (Opt.KFireflies, 0), (Opt.KRays, 1), (Opt.KGodRays, 1), (Opt.KGodPct, 70),
                        (Opt.KBloom, 0), (Opt.KAces, 0), (Opt.KSsao, 0), (Opt.KScreenAo, 0), (Opt.KVignette, 0),
                        (Opt.KDof, 0), (Opt.KMotion, 0), (Opt.KSunShadows, 1), (Opt.KSunShadowPct, 70),
                        (Opt.KCharShadows, 1), (Opt.KPixelShadows, 1), (Opt.KSeams, 1), (Opt.KRefl, 1), (Opt.KWet, 1),
                        (Opt.KShaderRain, 1), (Opt.KClouds, 1), (Opt.KCloudPct, 50), (Opt.KEye, 0), (Opt.KMoon, 0),
                        (Opt.KMood, 1), (Opt.KMoodPct, 60), (Opt.KBiome, 0), (Opt.KLowHp, 0), (Opt.KWater, 0),
                        (Opt.KHeat, 0), (Opt.KLightning, 1), (Opt.KTorch, 0), (Opt.KGrain, 0), (Opt.KHitFx, 0),
                        (Opt.KHitReact, 0), (Opt.KSat, 100), (Opt.KCon, 100), (Opt.KMsaa, 2), (Opt.KPostAa, 2),
                        (Opt.KGlowPct, 40), (Opt.KLightColor, 100), (Opt.KFalloff, 100), (Opt.KPlayerGlow, 1));
                    break;
                case 2: // Vanilla-like: the game's colours, gently enhanced
                    Set((Opt.KDust, 1), (Opt.KAmount, 60), (Opt.KFireflies, 1), (Opt.KBloom, 1), (Opt.KBloomPct, 60),
                        (Opt.KAces, 1), (Opt.KSsao, 1), (Opt.KAoPct, 60), (Opt.KVignette, 0), (Opt.KDof, 0),
                        (Opt.KMotion, 0), (Opt.KSunShadowPct, 80), (Opt.KPixelShadows, 0), (Opt.KCloudPct, 70),
                        (Opt.KEye, 1), (Opt.KMoon, 1), (Opt.KNight, 70), (Opt.KMoodPct, 80), (Opt.KGrain, 0),
                        (Opt.KSat, 100), (Opt.KCon, 105));
                    break;
                case 3: // Standard: the defaults
                    break;
                case 4: // Darky: dark fantasy
                    Set((Opt.KSat, 82), (Opt.KCon, 125), (Opt.KNight, 135), (Opt.KGrain, 1), (Opt.KGrainPct, 140),
                        (Opt.KVignette, 1), (Opt.KMoodPct, 160), (Opt.KAoPct, 125), (Opt.KSunShadowPct, 120),
                        (Opt.KBloomPct, 110), (Opt.KClouds, 1), (Opt.KCloudPct, 170), (Opt.KGodPct, 120),
                        (Opt.KMoon, 1), (Opt.KFireflies, 1), (Opt.KLowHp, 1), (Opt.KHitReact, 1), (Opt.KLightning, 1),
                        (Opt.KGlowPct, 135), (Opt.KLightColor, 125), (Opt.KFalloff, 155));
                    break;
                case 5: // Low: the lightest options only
                    Set((Opt.KMsaa, 0), (Opt.KPostAa, 1), (Opt.KBloom, 0), (Opt.KSsao, 0), (Opt.KScreenAo, 0),
                        (Opt.KDof, 0), (Opt.KMotion, 0), (Opt.KDepth, 0), (Opt.KSunShadows, 0), (Opt.KCharShadows, 0),
                        (Opt.KRefl, 0), (Opt.KWet, 0), (Opt.KShaderRain, 0), (Opt.KClouds, 0), (Opt.KGodRays, 0),
                        (Opt.KRays, 0), (Opt.KFireflies, 0), (Opt.KAmount, 40), (Opt.KEye, 0), (Opt.KSeams, 0),
                        (Opt.KGrain, 0), (Opt.KShadowDist, 16), (Opt.KCloudShadows, 0), (Opt.KBlockShadowDist, 48), (Opt.KLightBlocks, 0), (Opt.KGlowPct, 0), (Opt.KCaustics, 0), (Opt.KWeaponGlow, 0), (Opt.KValleyFog, 0), (Opt.KShafts, 0), (Opt.KRelief, 0), (Opt.KHandLight, 0), (Opt.KLensDirt, 0), (Opt.KScreenDrops, 0), (Opt.KRenderMethod, 3));
                    break;
                case 6: // Medium
                    Set((Opt.KMsaa, 1), (Opt.KPostAa, 1), (Opt.KCharShadows, 0), (Opt.KWet, 0), (Opt.KReflPct, 80), (Opt.KCloudQ, 1), (Opt.KBlockShadowDist, 56),
                        (Opt.KAmount, 70), (Opt.KShadowDist, 32), (Opt.KDof, 0), (Opt.KMotion, 0), (Opt.KRenderMethod, 2));
                    break;
                case 7: // High
                    Set((Opt.KMsaa, 2), (Opt.KPostAa, 2), (Opt.KShadowDist, 48), (Opt.KRenderMethod, 2));
                    break;
                case 8: // Ultra
                    Set((Opt.KMsaa, 3), (Opt.KPostAa, 2), (Opt.KShadowDist, 96), (Opt.KAmount, 130), (Opt.KCloudQ, 3), (Opt.KBlockShadowDist, 104), (Opt.KRenderMethod, 1));
                    break;
            }
            return d;
        }
    }
}
