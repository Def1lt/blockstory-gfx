using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using Blocksters.MathLib;
using Blocksters.Terrain.chunk;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace BlockStoryGraphics
{
    [BepInPlugin("local.blockstory.graphics", "Block Story Graphics", "4.29.6")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin Instance;
        internal static ManualLogSource Log;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            var h = new Harmony("local.blockstory.graphics");
            foreach (var t in typeof(Plugin).Assembly.GetTypes())
            {
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try { h.CreateClassProcessor(t).Patch(); }
                catch (Exception e) { Log.LogError($"Patch {t.Name} failed: {e.GetBaseException().Message}"); }
            }
            Log.LogInfo("Block Story Graphics loaded (components start once the game is running)");
        }

        // Adding our own MonoBehaviours during BepInEx start-up (inside Awake) crashed Unity 6 natively,
        // so they are created a few frames later on a separate object.
        private GameObject _host;
        private bool _failed;
        private void Update()
        {
            if (_host != null || _failed || Time.frameCount < 30) return;
            try
            {
                _host = new GameObject("BlockStoryGraphics");
                DontDestroyOnLoad(_host);
                _host.AddComponent<Gfx>();
                Log.LogInfo("Graphics components started");
            }
            catch (Exception e) { _failed = true; Log.LogError("Could not start graphics components: " + e); }
        }
    }

    // ---------------------------------------------------------------- settings definitions
    internal static class Opt
    {
        // PlayerPrefs keys (the game stores its own options in PlayerPrefs too)
        public const string KDust = "MegaGfx Dust", KFireflies = "MegaGfx Fireflies", KRays = "MegaGfx Sun Rays",
                            KAniso = "MegaGfx Aniso16", KScale = "MegaGfx Render Scale", KMsaa = "MegaGfx MSAA",
                            KAmount = "MegaGfx Particle Amount",
                            KPost = "MegaGfx PostFX", KBloom = "MegaGfx Bloom", KAces = "MegaGfx ACES", KSsao = "MegaGfx SSAO",
                            KDof = "MegaGfx DoF", KMotion = "MegaGfx Motion Blur", KVignette = "MegaGfx Vignette",
                            KPostAa = "MegaGfx Post AA", KBloomPct = "MegaGfx Bloom Strength", KSat = "MegaGfx Saturation",
                            KCon = "MegaGfx Contrast",
                            KGodRays = "MegaGfx God Rays", KGodPct = "MegaGfx God Rays Strength", KFreeMesh = "MegaGfx Free Mesh",
                            KThreads = "MegaGfx Threads", KUpload = "MegaGfx Upload Budget", KShadowDist = "MegaGfx Shadow Distance",
                            KDofStr = "MegaGfx DoF Strength", KDofMin = "MegaGfx DoF Min Distance",
                            KEye = "MegaGfx Eye Adaptation", KMoon = "MegaGfx Moonlit Nights", KMood = "MegaGfx Dynamic Mood",
                            KBiome = "MegaGfx Biome Colors", KLowHp = "MegaGfx Low Health Vignette", KWater = "MegaGfx Underwater",
                            KHeat = "MegaGfx Heat Haze", KLightning = "MegaGfx Lightning", KTorch = "MegaGfx Torch Flicker",
                            KGrain = "MegaGfx Film Grain", KNight = "MegaGfx Night Darkness", KGrainPct = "MegaGfx Film Grain Strength",
                            KDepth = "MegaGfx Scene Depth", KSunShadows = "MegaGfx Sun Shadows", KSunShadowPct = "MegaGfx Sun Shadow Strength",
                            KScreenAo = "MegaGfx Screen AO", KAoPct = "MegaGfx AO Strength", KCharShadows = "MegaGfx Character Shadows",
                            KPixelShadows = "MegaGfx Pixel Shadows",
                            KAdvanced = "MegaGfx Advanced",
                            KHitFx = "MegaGfx Hit Effects", KHitReact = "MegaGfx Heavy Hit Reactions",
                            KSeams = "MegaGfx Fix Seams",
                            KRefl = "MegaGfx Reflections", KWet = "MegaGfx Wet Surfaces", KReflPct = "MegaGfx Reflection Strength",
                            KShaderRain = "MegaGfx Shader Rain", KRainPct = "MegaGfx Rain Density", KMoodPct = "MegaGfx Weather Mood",
                            KClouds = "MegaGfx Shader Clouds", KCloudPct = "MegaGfx Cloud Drama", KPreset = "MegaGfx Preset",
                            KCloudQ = "MegaGfx Cloud Quality", KCloudShadows = "MegaGfx Cloud Shadows",
                            KBlockShadowDist = "MegaGfx Block Shadow Distance",
                            KLightBlocks = "MegaGfx Light Blocks", KGlowPct = "MegaGfx Light Glow", KLightColor = "MegaGfx Light Color",
                            KFalloff = "MegaGfx Light Falloff",
                            KCaustics = "MegaGfx Caustics", KCausticPct = "MegaGfx Caustics Strength", KMoonShader = "MegaGfx Shader Moon",
                            KSkyPath = "MegaGfx Sky Paths", KTilt = "MegaGfx Sky Tilt", KSeasonDays = "MegaGfx Season Days", KMoonDays = "MegaGfx Moon Days",
                            KWeaponGlow = "MegaGfx Weapon Glow", KEffectGlow = "MegaGfx Effect Glow", KWeaponPct = "MegaGfx Weapon Glow Strength", KPlayerGlow = "MegaGfx Player Glow", KSnowCover = "MegaGfx Snow Cover",
                            KValleyFog = "MegaGfx Valley Fog", KFogPct = "MegaGfx Valley Fog Density",
                            KShafts = "MegaGfx Light Shafts", KShaftPct = "MegaGfx Light Shafts Strength",
                            KTargetFps = "MegaGfx Target FPS", KHandLight = "MegaGfx Hand Light", KEyes = "MegaGfx Mob Eyes",
                            KUnderFx = "MegaGfx Underwater Fx", KHellFx = "MegaGfx Hell Fx", KAurora = "MegaGfx Aurora",
                            KMeteors = "MegaGfx Meteors", KAutumn = "MegaGfx Autumn", KLensDirt = "MegaGfx Lens Dirt",
                            KScreenDrops = "MegaGfx Screen Drops", KWetMobs = "MegaGfx Wet Mobs", KRelief = "MegaGfx Block Relief", KHalfRes = "MegaGfx Half Res Lighting",
                            KExposure = "MegaGfx Exposure", KHighlights = "MegaGfx Highlights", KShadowsT = "MegaGfx Shadows Tone",
                            KMidtones = "MegaGfx Midtones", KTemperature = "MegaGfx Temperature", KTint = "MegaGfx Tint",
                            KVibrance = "MegaGfx Vibrance", KSharpness = "MegaGfx Sharpness", KFpsLimit = "MegaGfx FPS Limit",
                            KRenderMethod = "MegaGfx Render Method", KTemporalPct = "MegaGfx Temporal Smoothing",
                            KTLight = "MegaGfx Reuse Lighting", KTClouds = "MegaGfx Reuse Clouds", KTShafts = "MegaGfx Reuse Shafts",
                            KHudStyle = "MegaGfx HUD Style", KHudScale = "MegaGfx HUD Scale", KHudNumbers = "MegaGfx HUD Numbers",
                            KHudOffset = "MegaGfx HUD Offset", KHudGap = "MegaGfx HUD Icon Gap", KHudPending = "MegaGfx HUD Pending Damage",
                            KHudPreview = "MegaGfx HUD Item Preview", KHudShake = "MegaGfx HUD Shake", KHudStill = "MegaGfx HUD Keep Still",
                            KRenderScale = "MegaGfx Render Scale", KUpscaler = "MegaGfx Upscaler", KUpSharp = "MegaGfx Upscale Sharpness",
                            KDbgLog = "MegaGfx Debug Perf Log", KDbgInterval = "MegaGfx Debug Interval", KDbgDetails = "MegaGfx Debug Details",
                            KDbgOverlay = "MegaGfx Debug Overlay", KDbgJitter = "MegaGfx Debug Jitter", KDbgFsrView = "MegaGfx Debug FSR View", KFsr3 = "MegaGfx Experimental FSR3",
                            KFluffy = "MegaGfx Fluffy Leaves", KFluffySize = "MegaGfx Fluffy Leaves Size", KFluffyDensity = "MegaGfx Fluffy Leaves Density",
                            KStars = "MegaGfx Night Sky", KStarPct = "MegaGfx Night Sky Brightness", KStarDensity = "MegaGfx Night Sky Density",
                            KGroundBlend = "MegaGfx Ground Blend", KGroundBlendPct = "MegaGfx Ground Blend Width",
                            KWetGround = "MegaGfx Wet Ground", KWetPct = "MegaGfx Wet Ground Strength",
                            KGroundStyle = "MegaGfx Ground Blend Style", KPlanets = "MegaGfx Planets", KLowWater = "MegaGfx Lower Water", KLiquids = "MegaGfx Living Liquids",
                            KDbgStatus = "MegaGfx Debug Status", KDbgView = "MegaGfx Debug View",
                            KDbgTextSize = "MegaGfx Debug Text Size", KDbgFreeCam = "MegaGfx Debug Free Camera";

        // the "Debug" tab (next to Theme in the settings menu)
        internal static readonly (string title, string[] keys)[] DebugCategories =
        {
            ("PERFORMANCE", new[] { KDbgOverlay, KDbgLog, KDbgInterval, KDbgDetails }),
            ("EFFECTS", new[] { KDbgStatus, KDbgTextSize, KDbgView, KDbgFreeCam }),
        };
        internal static bool IsDebug(string key)
        {
            foreach (var c in DebugCategories) foreach (var k in c.keys) if (k == key) return true;
            return false;
        }

        // the "Experimental" tab: features still being worked on, off by default, may not work on every system
        internal static readonly (string title, string[] keys)[] ExperimentalCategories =
        {
            ("GROUND & WATER", new[] { KGroundBlend, KGroundStyle, KGroundBlendPct, KWetGround, KWetPct, KLowWater, KLiquids }),
            ("NIGHT SKY", new[] { KStars, KPlanets, KStarPct, KStarDensity }),
            ("LEAVES", new[] { KFluffy, KFluffySize, KFluffyDensity }),
            ("UPSCALING (FSR 3)", new[] { KFsr3, KDbgFsrView, KDbgJitter }),
        };
        internal static bool IsExperimental(string key)
        {
            foreach (var c in ExperimentalCategories) foreach (var k in c.keys) if (k == key) return true;
            return false;
        }

        // order of the Advanced tab: categories with a header each
        internal static readonly (string title, string[] keys)[] Categories =
        {
            ("PRESET & PERFORMANCE", new[] { KPreset, KFpsLimit, KTargetFps, KHalfRes, KThreads, KUpload, KFreeMesh }),
            ("RENDER METHOD", new[] { KRenderScale, KUpscaler, KUpSharp, KRenderMethod, KTemporalPct, KTLight, KTClouds, KTShafts }),
            ("IMAGE QUALITY", new[] { KMsaa, KPostAa, KAniso, KSeams, KPost, KDepth }),
            ("LIGHTING", new[] { KSsao, KAoPct, KScreenAo, KLightBlocks, KGlowPct, KLightColor, KFalloff, KHandLight, KTorch, KRelief, KPlayerGlow }),
            ("SHADOWS", new[] { KSunShadows, KSunShadowPct, KBlockShadowDist, KPixelShadows, KCharShadows, KShadowDist }),
            ("SKY", new[] { KClouds, KCloudQ, KCloudPct, KCloudShadows, KMoonShader, KSkyPath, KTilt, KSeasonDays, KMoonDays, KAurora, KMeteors, KAutumn }),
            ("WEATHER & AIR", new[] { KShaderRain, KRainPct, KMoodPct, KLightning, KValleyFog, KFogPct, KShafts, KShaftPct, KGodRays, KGodPct, KRays, KDust, KFireflies, KAmount }),
            ("WATER", new[] { KRefl, KReflPct, KWet, KCaustics, KCausticPct, KWater, KUnderFx }),
            ("COLOUR & MOOD", new[] { KAces, KBloom, KBloomPct, KVignette, KEye, KMood, KMoon, KNight, KBiome, KHeat, KHellFx, KGrain, KGrainPct }),
            ("FINE TUNING", new[] { KExposure, KHighlights, KShadowsT, KMidtones, KCon, KSat, KVibrance, KTemperature, KTint, KSharpness }),
            ("CAMERA", new[] { KDof, KDofStr, KDofMin, KMotion, KLensDirt, KScreenDrops }),
            ("INTERFACE", new[] { KHudStyle, KHudScale, KHudOffset, KHudGap, KHudNumbers, KHudPending, KHudPreview, KHudShake, KHudStill }),
            ("COMBAT & CREATURES", new[] { KHitFx, KHitReact, KLowHp, KWeaponGlow, KWeaponPct, KEffectGlow, KEyes, KWetMobs }),
        };

        internal static readonly (string key, string label, string fn, bool def)[] Toggles =
        {
            (KDust, "Dust in Air", "MegaGfx_Dust", true),
            (KFireflies, "Fireflies", "MegaGfx_Fireflies", true),
            (KRays, "Soft Sun Rays (particles)", "MegaGfx_Rays", true),
            (KGodRays, "God Rays (towards the sun)", "MegaGfx_GodRays", true),
            (KAniso, "Anisotropic x16", "MegaGfx_Aniso", true),
            (KPost, "Post Processing", "MegaGfx_Post", true),
            (KBloom, "Bloom", "MegaGfx_Bloom", true),
            (KAces, "Cinematic Colors (ACES)", "MegaGfx_Aces", true),
            (KSsao, "Ambient Occlusion (voxel)", "MegaGfx_Ssao", true),
            (KScreenAo, "Extra Screen-Space AO", "MegaGfx_ScreenAo", false),
            (KVignette, "Vignette", "MegaGfx_Vignette", true),
            (KDof, "Distance Blur (DoF)", "MegaGfx_Dof", false),
            (KMotion, "Motion Blur", "MegaGfx_Motion", false),
            (KDepth, "Scene Depth (needed by lighting)", "MegaGfx_Depth", true),
            (KSunShadows, "Sun Shadows", "MegaGfx_SunShadows", true),
            (KCharShadows, "Character Shadows", "MegaGfx_CharShadows", true),
            (KLightBlocks, "Light Blocks Cast Light & Shadows", "MegaGfx_LightBlocks", true),
            (KCaustics, "Water Caustics", "MegaGfx_Caustics", true),
            (KMoonShader, "Shader Moon (phases)", "MegaGfx_MoonShader", true),
            (KSkyPath, "Sun & Moon Paths (seasons)", "MegaGfx_SkyPath", true),
            (KPixelShadows, "Pixel Shadows (blocky)", "MegaGfx_PixelShadows", false),
            (KSeams, "Fix Block Seams", "MegaGfx_Seams", true),
            (KRefl, "Reflections (water)", "MegaGfx_Refl", true),
            (KWet, "Wet Surfaces & Puddles (rain)", "MegaGfx_Wet", true),
            (KShaderRain, "Shader Rain (replaces particles)", "MegaGfx_ShaderRain", true),
            (KValleyFog, "Valley & Morning Fog", "MegaGfx_ValleyFog", true),
            (KShafts, "Volumetric Light Shafts", "MegaGfx_Shafts", true),
            (KRelief, "Block Relief (depth in textures)", "MegaGfx_Relief", true),
            (KHandLight, "Hand Light Casts Shadows", "MegaGfx_HandLight", true),
            (KEyes, "Glowing Eyes in the Dark", "MegaGfx_Eyes", false),
            (KUnderFx, "Underwater Colour, Particles & Rays", "MegaGfx_UnderFx", true),
            (KHellFx, "Hell Ash & Embers", "MegaGfx_HellFx", true),
            (KAurora, "Aurora (cold lands)", "MegaGfx_Aurora", true),
            (KMeteors, "Shooting Stars", "MegaGfx_Meteors", true),
            (KAutumn, "Seasonal Colours (autumn)", "MegaGfx_Autumn", true),
            (KLensDirt, "Lens Dirt (bloom)", "MegaGfx_LensDirt", true),
            (KScreenDrops, "Raindrops on the Lens", "MegaGfx_ScreenDrops", true),
            (KWetMobs, "Wet Mobs in the Rain", "MegaGfx_WetMobs", true),
            (KClouds, "Volumetric Clouds", "MegaGfx_Clouds", true),
            (KCloudShadows, "Cloud Shadows", "MegaGfx_CloudShadows", true),
            (KHitFx, "Hit Effects (sparks, blood)", "MegaGfx_HitFx", true),
            (KWeaponGlow, "Glowing Weapons & Sun Glints", "MegaGfx_WeaponGlow", true),
            (KPlayerGlow, "Player Glow without a Torch (game)", "MegaGfx_PlayerGlow", false),
            (KEffectGlow, "Glowing Magic Effects (fire, lightning)", "MegaGfx_EffectGlow", true),
            (KHitReact, "Heavy Hit Reactions", "MegaGfx_HitReact", true),
            (KEye, "Eye Adaptation", "MegaGfx_Eye", true),
            (KMoon, "Moonlit Nights", "MegaGfx_Moon", true),
            (KMood, "Dynamic Mood", "MegaGfx_Mood", true),
            (KBiome, "Biome Colors", "MegaGfx_Biome", true),
            (KLowHp, "Low Health Vignette", "MegaGfx_LowHp", true),
            (KWater, "Underwater Blur & Tint", "MegaGfx_Water", true),
            (KHeat, "Hell Heat Haze", "MegaGfx_Heat", true),
            (KLightning, "Lightning Flashes", "MegaGfx_Lightning", true),
            (KTorch, "Torch Flicker", "MegaGfx_Torch", true),
            (KGrain, "Film Grain", "MegaGfx_Grain", true),
            (KFreeMesh, "Free Chunk Mesh Memory", "MegaGfx_FreeMesh", true),
            (KHalfRes, "Half-Resolution Lighting (faster)", "MegaGfx_HalfRes", false),
            (KTLight, "Reuse Previous Frame: Light & Shadows", "MegaGfx_TLight", true),
            (KTClouds, "Reuse Previous Frame: Clouds", "MegaGfx_TClouds", true),
            (KTShafts, "Reuse Previous Frame: Light Shafts", "MegaGfx_TShafts", true),
            (KHudNumbers, "Numbers on the Bars", "MegaGfx_HudNumbers", true),
            (KDbgOverlay, "On-screen FPS / Frame Time", "MegaGfx_DbgOverlay", false),
            (KDbgLog, "Performance Log (CSV file)", "MegaGfx_DbgLog", false),
            (KDbgDetails, "Technical Details in the Log", "MegaGfx_DbgDetails", false),
            (KDbgStatus, "Effect Status (on screen)", "MegaGfx_DbgStatus", false),
            (KDbgFreeCam, "Free Camera (F8 / Insert)", "MegaGfx_DbgFreeCam", false),
            (KDbgFsrView, "FSR 3 Debug View (AMD)", "MegaGfx_DbgFsrView", false),
            (KFsr3, "FSR 3.1 Upscaler (instead of FSR 1)", "MegaGfx_Fsr3", false),
            (KFluffy, "Fluffy Leaves (new chunks)", "MegaGfx_Fluffy", false),
            (KStars, "Dynamic Night Sky (stars, Milky Way)", "MegaGfx_Stars", false),
            (KPlanets, "Planets (Venus, Jupiter, Saturn, Mars)", "MegaGfx_Planets", true),
            (KLowWater, "Lower Water Surface (new chunks)", "MegaGfx_LowWater", false),
            (KLiquids, "Living Liquids (lava, foam, deep water)", "MegaGfx_Liquids", false),
            (KGroundBlend, "Soft Ground Borders", "MegaGfx_GroundBlend", false),
            (KWetGround, "Wet Ground near Water", "MegaGfx_WetGround", false),
            (KHudPending, "Poison / Burn Damage on the Health Bar", "MegaGfx_HudPending", true),
            (KHudPreview, "Preview of Food / Potion in Hand", "MegaGfx_HudPreview", true),
            (KHudStill, "Bars / Hearts Stay Still When Hit", "MegaGfx_HudStill", true),
        };

        internal static readonly (string key, string label, string fn, int min, int max, int step, int def)[] Sliders =
        {
            (KPreset, "Graphics Preset: {0}", "MegaGfx_Preset", 0, 8, 1, 0),
            (KMsaa, "MSAA: {0}", "MegaGfx_Msaa", 0, 3, 1, 2),
            (KPostAa, "Post Anti-Aliasing: {0}", "MegaGfx_PostAa", 0, 3, 1, 2),
            (KTargetFps, "Target FPS (auto quality): {0}", "MegaGfx_TargetFps", 0, 144, 1, 0),
            (KFpsLimit, "FPS Limit: {0}", "MegaGfx_FpsLimit", 0, 240, 1, 0),
            (KRenderMethod, "Render Method: {0}", "MegaGfx_RenderMethod", 0, 3, 1, 0),
            (KRenderScale, "Render Scale: {0}", "MegaGfx_RenderScale", 50, 200, 1, 100),
            (KUpscaler, "Upscaler: {0}", "MegaGfx_Upscaler", 0, 1, 1, 1),
            (KUpSharp, "Upscale Sharpness: [FF0000]{0}%[-]", "MegaGfx_UpSharp", 0, 100, 1, 60),
            (KDbgInterval, "Log Interval: [FF0000]{0} s[-]", "MegaGfx_DbgInterval", 1, 60, 1, 5),
            (KDbgView, "Debug View: [FF0000]{0}[-]", "MegaGfx_DbgView", 0, 8, 1, 0),
            (KDbgTextSize, "Debug Text Size: [FF0000]{0}%[-]", "MegaGfx_DbgTextSize", 50, 250, 10, 100),
            (KDbgJitter, "FSR 3 Jitter: {0}", "MegaGfx_DbgJitter", 0, 4, 1, 0),
            (KFluffySize, "Fluffy Leaves Size: [FF0000]{0}%[-]", "MegaGfx_FluffySize", 100, 200, 1, 140),
            (KFluffyDensity, "Fluffy Leaves Density: [FF0000]{0}%[-]", "MegaGfx_FluffyDensity", 0, 100, 1, 100),
            (KStarPct, "Night Sky Brightness: [FF0000]{0}%[-]", "MegaGfx_StarPct", 0, 200, 1, 100),
            (KStarDensity, "Star Density: [FF0000]{0}%[-]", "MegaGfx_StarDensity", 25, 200, 1, 100),
            (KGroundBlendPct, "Ground Border Width: [FF0000]{0}%[-]", "MegaGfx_GroundBlendPct", 10, 100, 1, 60),
            (KGroundStyle, "Ground Border Style: [FF0000]{0}[-]", "MegaGfx_GroundStyle", 0, 1, 1, 0),
            (KWetPct, "Wet Ground Strength: [FF0000]{0}%[-]", "MegaGfx_WetPct", 0, 200, 1, 100),
            (KTemporalPct, "Temporal Smoothing: [FF0000]{0}%[-]", "MegaGfx_TemporalPct", 0, 100, 1, 70),
            (KHudStyle, "HUD Style: {0}", "MegaGfx_HudStyle", 0, 1, 1, 1),
            (KHudScale, "HUD Bars Size: [FF0000]{0}%[-]", "MegaGfx_HudScale", 60, 160, 1, 100),
            (KHudOffset, "HUD Bars Offset (right): [FF0000]{0}[-]", "MegaGfx_HudOffset", -20, 80, 1, 4),
            (KHudGap, "HUD Icon Gap: [FF0000]{0}[-]", "MegaGfx_HudGap", -10, 30, 1, 3),
            (KHudShake, "HUD Shake When Hit: [FF0000]{0}%[-]", "MegaGfx_HudShake", 0, 200, 1, 100),
            (KExposure, "Exposure: [FF0000]{0}[-]", "MegaGfx_Exposure", -100, 100, 1, 0),
            (KHighlights, "Highlights: [FF0000]{0}[-]", "MegaGfx_Highlights", -100, 100, 1, 0),
            (KShadowsT, "Shadows (tone): [FF0000]{0}[-]", "MegaGfx_ShadowsT", -100, 100, 1, 0),
            (KMidtones, "Midtones: [FF0000]{0}[-]", "MegaGfx_Midtones", -100, 100, 1, 0),
            (KTemperature, "Temperature: [FF0000]{0}[-]", "MegaGfx_Temperature", -100, 100, 1, 0),
            (KTint, "Tint (green - magenta): [FF0000]{0}[-]", "MegaGfx_Tint", -100, 100, 1, 0),
            (KVibrance, "Vibrance: [FF0000]{0}[-]", "MegaGfx_Vibrance", -100, 100, 1, 0),
            (KSharpness, "Sharpness: [FF0000]{0}%[-]", "MegaGfx_Sharpness", 0, 100, 1, 35),
            (KBloomPct, "Bloom Strength: [FF0000]{0}%[-]", "MegaGfx_BloomPct", 0, 200, 1, 100),
            (KSat, "Saturation: [FF0000]{0}%[-]", "MegaGfx_Sat", 50, 150, 1, 95),
            (KCon, "Contrast: [FF0000]{0}%[-]", "MegaGfx_Con", 50, 150, 1, 115),
            (KAmount, "Ambient Particles: [FF0000]{0}%[-]", "MegaGfx_Amount", 0, 200, 1, 100),
            (KGodPct, "God Rays Strength: [FF0000]{0}%[-]", "MegaGfx_GodPct", 0, 200, 1, 100),
            (KThreads, "Chunk Build Threads: [FF0000]{0}[-]", "MegaGfx_Threads", 1, Perf.MaxThreads, 1, Perf.DefaultThreads),
            (KUpload, "Chunk Upload Budget: [FF0000]{0} ms[-]", "MegaGfx_Upload", 1, 12, 1, 4),
            (KShadowDist, "Character Shadow Distance: [FF0000]{0}[-]", "MegaGfx_ShadowDist", 0, 96, 8, 40),
            (KDofStr, "DoF Strength: [FF0000]{0}%[-]", "MegaGfx_DofStr", 0, 200, 1, 100),
            (KDofMin, "DoF Min Distance: [FF0000]{0}[-]", "MegaGfx_DofMin", 1, 20, 1, 3),
            (KNight, "Night Darkness: [FF0000]{0}%[-]", "MegaGfx_Night", 0, 150, 1, 100),
            (KGrainPct, "Film Grain Strength: [FF0000]{0}%[-]", "MegaGfx_GrainPct", 0, 300, 1, 100),
            (KSunShadowPct, "Sun Shadow Strength: [FF0000]{0}%[-]", "MegaGfx_SunShadowPct", 0, 200, 1, 100),
            (KBlockShadowDist, "Block Shadow Distance: [FF0000]{0}[-]", "MegaGfx_BlockShadowDist", 40, 256, 8, 80),
            (KGlowPct, "Light Glow: [FF0000]{0}%[-]", "MegaGfx_GlowPct", 0, 200, 1, 100),
            (KLightColor, "Light Colour: [FF0000]{0}%[-]", "MegaGfx_LightColor", 50, 200, 1, 130),
            (KFalloff, "Light Falloff: [FF0000]{0}%[-]", "MegaGfx_Falloff", 100, 200, 1, 135),
            (KCausticPct, "Caustics Strength: [FF0000]{0}%[-]", "MegaGfx_CausticPct", 0, 200, 1, 100),
            (KTilt, "Sky Tilt: [FF0000]{0} deg[-]", "MegaGfx_Tilt", 0, 45, 1, 25),
            (KSeasonDays, "Season Length: [FF0000]{0} days[-]", "MegaGfx_SeasonDays", 8, 96, 4, 24),
            (KMoonDays, "Moon Cycle: [FF0000]{0} days[-]", "MegaGfx_MoonDays", 4, 32, 1, 8),
            (KWeaponPct, "Weapon Glow: [FF0000]{0}%[-]", "MegaGfx_WeaponPct", 0, 200, 1, 100),
            (KAoPct, "AO Strength: [FF0000]{0}%[-]", "MegaGfx_AoPct", 0, 200, 1, 100),
            (KReflPct, "Reflection Strength: [FF0000]{0}%[-]", "MegaGfx_ReflPct", 0, 200, 1, 100),
            (KRainPct, "Rain Density: [FF0000]{0}%[-]", "MegaGfx_RainPct", 0, 200, 1, 100),
            (KMoodPct, "Weather Mood: [FF0000]{0}%[-]", "MegaGfx_MoodPct", 0, 200, 1, 100),
            (KCloudPct, "Cloud Drama: [FF0000]{0}%[-]", "MegaGfx_CloudPct", 0, 200, 1, 100),
            (KCloudQ, "Cloud Quality: {0}", "MegaGfx_CloudQ", 1, 3, 1, 2),
            (KFogPct, "Valley Fog Density: [FF0000]{0}%[-]", "MegaGfx_FogPct", 0, 200, 1, 100),
            (KShaftPct, "Light Shafts: [FF0000]{0}%[-]", "MegaGfx_ShaftPct", 0, 200, 1, 100),
        };

        internal static string MsaaText(int v) => v <= 0 ? "Off" : v == 1 ? "2x" : v == 2 ? "4x" : "8x";
        internal static string PostAaText(int v) => v <= 0 ? "Off" : v == 1 ? "FXAA" : v == 2 ? "SMAA" : "TAA (experimental)";
        internal static string SliderText(string key, string format, int v) =>
            key == KMsaa ? "MSAA: [FF0000]" + MsaaText(v) + "[-]"
            : key == KPostAa ? "Post Anti-Aliasing: [FF0000]" + PostAaText(v) + "[-]"
            : key == KShadowDist && v <= 0 ? "Character Shadow Distance: [FF0000]Off[-]"
            : key == KHudStyle ? "HUD Style: [FF0000]" + HudBars.Names[UnityEngine.Mathf.Clamp(v, 0, 1)] + "[-]"
            : key == KRenderScale ? "Render Scale: [FF0000]" + v + "%" + (v > 100 ? " SS" : "") + "[-]"
            : key == KUpscaler ? "Upscaler: [FF0000]" + RenderScale.UpscalerNames[UnityEngine.Mathf.Clamp(v, 0, RenderScale.UpscalerNames.Length - 1)]
                                 + RenderScale.UpscalerNote(v) + "[-]"
            : key == KDbgJitter ? "FSR 3 Jitter: [FF0000]" + RenderScale.JitterNames[UnityEngine.Mathf.Clamp(v, 0, 4)] + "[-]"
            : key == KDbgView ? "Debug View: [FF0000]" + DebugLog.ViewNames[UnityEngine.Mathf.Clamp(v, 0, DebugLog.ViewNames.Length - 1)] + "[-]"
            : key == KGroundStyle ? "Ground Border Style: [FF0000]" + (v <= 0 ? "Pixel" : "Soft") + "[-]"
            : key == KRenderMethod ? "Render Method: [FF0000]" + Temporal.Names[UnityEngine.Mathf.Clamp(v, 0, Temporal.Names.Length - 1)] + "[-]"
            : key == KFpsLimit ? "FPS Limit: [FF0000]" + (v <= 0 ? "Off" : v.ToString()) + "[-]"
            : key == KTargetFps ? "Target FPS (auto quality): [FF0000]" + (v <= 0 ? "Off" : v.ToString()) + "[-]"
            : key == KCloudQ ? "Cloud Quality: [FF0000]" + (v <= 1 ? "Low" : v == 2 ? "Medium" : "High") + "[-]"
            : key == KPreset ? "Graphics Preset: [FF0000]" + Presets.Names[UnityEngine.Mathf.Clamp(v, 0, Presets.Names.Length - 1)] + "[-]"
            : string.Format(format, v);
    }

    // Labels of our sliders: show "MSAA: 4x" / "Post Anti-Aliasing: SMAA" instead of raw numbers.
    [HarmonyPatch(typeof(IntPreference), "SetLabel")]
    internal static class SliderLabelPatch
    {
        private static void Postfix(IntPreference __instance, int value)
        {
            if (__instance.label == null) return;
            if (__instance.Key == Opt.KMsaa) __instance.label.text = Opt.SliderText(Opt.KMsaa, null, value);
            else if (__instance.Key == Opt.KPostAa) __instance.label.text = Opt.SliderText(Opt.KPostAa, null, value);
            else if (__instance.Key == Opt.KShadowDist && value <= 0) __instance.label.text = Opt.SliderText(Opt.KShadowDist, null, value);
            else if (__instance.Key == Opt.KPreset) __instance.label.text = Opt.SliderText(Opt.KPreset, null, value);
            else if (__instance.Key == Opt.KCloudQ) __instance.label.text = Opt.SliderText(Opt.KCloudQ, null, value);
            else if (__instance.Key == Opt.KTargetFps) __instance.label.text = Opt.SliderText(Opt.KTargetFps, null, value);
            else if (__instance.Key == Opt.KFpsLimit) __instance.label.text = Opt.SliderText(Opt.KFpsLimit, null, value);
            else if (__instance.Key == Opt.KRenderMethod) __instance.label.text = Opt.SliderText(Opt.KRenderMethod, null, value);
            else if (__instance.Key == Opt.KRenderScale) __instance.label.text = Opt.SliderText(Opt.KRenderScale, null, value);
            else if (__instance.Key == Opt.KUpscaler) __instance.label.text = Opt.SliderText(Opt.KUpscaler, null, value);
            else if (__instance.Key == Opt.KDbgJitter) __instance.label.text = Opt.SliderText(Opt.KDbgJitter, null, value);
            else if (__instance.Key == Opt.KHudStyle) __instance.label.text = Opt.SliderText(Opt.KHudStyle, null, value);
            else if (__instance.Key == Opt.KGroundStyle) __instance.label.text = Opt.SliderText(Opt.KGroundStyle, null, value);
            else if (__instance.Key == Opt.KDbgView) __instance.label.text = Opt.SliderText(Opt.KDbgView, null, value);
        }
    }

    // ---------------------------------------------------------------- main controller
    public class Gfx : MonoBehaviour
    {
        // current values (also loaded from PlayerPrefs at start, so effects work even if the menu injection fails)
        private bool _dust = true, _fireflies = true, _rays = true, _aniso = true;
        private int _scale = 100, _msaa = 2, _amount = 100;
        private float _nextTag;

        private float _nextInject, _nextApply, _nextEnv, _nextShadow;
        private bool _perfReported;
        private readonly HashSet<Transform> _injectedParents = new HashSet<Transform>();
        private bool _loggedLayout;

        private Ambient _ambient;
        // the object with the menu receivers (MegaGfx_*): GpuBench switches effects through it
        internal static Gfx Instance;

        private void Awake() => Instance = this;

        private void Start()
        {
            foreach (var t in Opt.Toggles)
            {
                bool v = PlayerPrefs.GetInt(t.key, t.def ? 1 : 0) != 0;
                SendMessage(t.fn, v, SendMessageOptions.DontRequireReceiver);
            }
            foreach (var s in Opt.Sliders)
            {
                int v = Mathf.Clamp(PlayerPrefs.GetInt(s.key, s.def), s.min, s.max);
                SendMessage(s.fn, v, SendMessageOptions.DontRequireReceiver);
            }
            if (PlayerPrefs.GetInt("MegaGfx PrefsVersion", 0) < 2)
            {
                foreach (var sl in Opt.Sliders) PlayerPrefs.DeleteKey(sl.key);
                PlayerPrefs.SetInt("MegaGfx PrefsVersion", 2);
                PlayerPrefs.Save();
                foreach (var sl in Opt.Sliders) SendMessage(sl.fn, sl.def, SendMessageOptions.DontRequireReceiver);
                Plugin.Log.LogInfo("Slider settings reset to defaults (were saved wrong by v2.0-2.2)");
            }
            _ambient = gameObject.AddComponent<Ambient>();
            _ambient.gfx = this;
        }

        // "Advanced Graphics" on the game's Graphics tab: off = the game's own look (performance options stay)
        internal static bool Advanced = true;
        internal bool Dust => _dust && Advanced;
        internal bool Fireflies => _fireflies && Advanced;
        internal bool Rays => _rays && Advanced;
        internal float Amount => _amount / 100f;

        // receivers (BoolPreference / IntPreference call these via SendMessage)
        public void MegaGfx_Dust(bool v) => _dust = v;
        public void MegaGfx_Fireflies(bool v) => _fireflies = v;
        public void MegaGfx_Rays(bool v) => _rays = v;
        public void MegaGfx_Aniso(bool v) { _aniso = v; ApplyAniso(); }
        public void MegaGfx_Scale(int v) { _scale = v; ApplyUrp(); }
        public void MegaGfx_Msaa(int v) { _msaa = v; ApplyUrp(); }
        public void MegaGfx_Post(bool v) { PostFx.Enabled = v; PostFx.Apply(); }
        public void MegaGfx_Bloom(bool v) { PostFx.BloomOn = v; PostFx.Apply(); }
        public void MegaGfx_Aces(bool v) { PostFx.AcesOn = v; PostFx.Apply(); }
        public void MegaGfx_Ssao(bool v) { PostFx.SsaoOn = v; PostFx.Apply(); }
        public void MegaGfx_Vignette(bool v) { PostFx.VignetteOn = v; PostFx.Apply(); }
        public void MegaGfx_Dof(bool v) { PostFx.DofOn = v; PostFx.Apply(); }
        public void MegaGfx_Motion(bool v) { PostFx.MotionOn = v; PostFx.Apply(); }
        public void MegaGfx_PostAa(int v) { PostFx.Aa = v; PostFx.Apply(); }
        public void MegaGfx_BloomPct(int v) { PostFx.BloomPct = v; PostFx.Apply(); }
        public void MegaGfx_Sat(int v) { PostFx.Saturation = v; PostFx.Apply(); }
        public void MegaGfx_Con(int v) { PostFx.Contrast = v; PostFx.Apply(); }
        public void MegaGfx_Amount(int v) => _amount = v;
        public void MegaGfx_GodRays(bool v) { PostFx.GodRaysOn = v; PostFx.Apply(); }
        public void MegaGfx_GodPct(int v) { PostFx.GodRaysPct = v; PostFx.Apply(); }
        public void MegaGfx_FreeMesh(bool v) { Perf.FreeMeshMemory = v; }
        public void MegaGfx_Threads(int v) { Perf.Threads = v; Perf.ApplyThreads(); }
        public void MegaGfx_Upload(int v) { Perf.UploadMs = v; Perf.ApplyUploadBudget(); }
        public void MegaGfx_ShadowDist(int v) { Perf.ShadowDistance = v; Perf.UpdateShadows(); }
        public void MegaGfx_DofStr(int v) { PostFx.DofStrength = v; }
        public void MegaGfx_DofMin(int v) { PostFx.DofMinDistance = v; }
        public void MegaGfx_Eye(bool v) => Atmos.EyeAdaptation = v;
        public void MegaGfx_Moon(bool v) => Atmos.MoonlitNights = v;
        public void MegaGfx_Mood(bool v) => Atmos.DynamicMood = v;
        public void MegaGfx_Biome(bool v) => Atmos.BiomeColors = v;
        public void MegaGfx_LowHp(bool v) => Atmos.LowHealthVignette = v;
        public void MegaGfx_Water(bool v) => Atmos.UnderwaterFx = v;
        public void MegaGfx_Heat(bool v) => Atmos.HeatHaze = v;
        public void MegaGfx_Lightning(bool v) => Atmos.Lightning = v;
        public void MegaGfx_Torch(bool v) => Atmos.TorchFlicker = v;
        public void MegaGfx_Grain(bool v) => Atmos.FilmGrain = v;
        public void MegaGfx_Night(int v) => Atmos.NightDarkness = v;
        public void MegaGfx_GrainPct(int v) => Atmos.GrainStrength = v;
        public void MegaGfx_Depth(bool v) { SceneDepth.Enabled = v; if (!v) SceneDepth.Detach(); PostFx.Apply(); }
        public void MegaGfx_SunShadows(bool v) => PostFx.SunShadowsOn = v;
        public void MegaGfx_SunShadowPct(int v) => PostFx.SunShadowPct = v;
        public void MegaGfx_ScreenAo(bool v) { PostFx.ScreenAoOn = v; PostFx.Apply(); }
        public void MegaGfx_AoPct(int v) => PostFx.AoPct = v;
        public void MegaGfx_CharShadows(bool v) { CharShadows.Enabled = v; Perf.UpdateShadows(); }
        public void MegaGfx_PixelShadows(bool v) => PostFx.PixelShadows = v;
        public void MegaGfx_Advanced(bool v) { Advanced = v; PostFx.Apply(); Perf.UpdateShadows(); PlayerGlowPatch.Refresh(); }
        public void MegaGfx_PlayerGlow(bool v) { PlayerGlowPatch.KeepGlow = v; PlayerGlowPatch.Refresh(); }
        public void MegaGfx_HitFx(bool v) => HitFx.Enabled = v;
        public void MegaGfx_Seams(bool v) { PostFx.FixSeams = v; NoLeafMergePatch.Enabled = v; }
        public void MegaGfx_Refl(bool v) => Reflections.Enabled = v;
        public void MegaGfx_Wet(bool v) => Reflections.WetOn = v;
        public void MegaGfx_ReflPct(int v) => Reflections.StrengthPct = v;
        public void MegaGfx_ShaderRain(bool v) => Weather.ShaderRain = v;
        public void MegaGfx_SnowCover(bool v) => Precip.SnowCoverOn = v;
        public void MegaGfx_ValleyFog(bool v) => ValleyFog.Enabled = v;
        public void MegaGfx_FogPct(int v) => ValleyFog.DensityPct = v;
        public void MegaGfx_Shafts(bool v) => Weather.ShaftsOn = v;
        public void MegaGfx_ShaftPct(int v) => Weather.ShaftPct = v;
        public void MegaGfx_TargetFps(int v) => AutoQuality.TargetFps = v;
        public void MegaGfx_HandLight(bool v) => HandLight.Enabled = v;
        public void MegaGfx_Eyes(bool v) => MobEyes.Enabled = v;
        public void MegaGfx_UnderFx(bool v) => AmbientExtra.UnderwaterOn = v;
        public void MegaGfx_HellFx(bool v) => AmbientExtra.HellOn = v;
        public void MegaGfx_Aurora(bool v) => NightSky.AuroraOn = v;
        public void MegaGfx_Meteors(bool v) => NightSky.MeteorsOn = v;
        public void MegaGfx_Autumn(bool v) => Looks.AutumnOn = v;
        public void MegaGfx_LensDirt(bool v) => Looks.LensDirtOn = v;
        public void MegaGfx_ScreenDrops(bool v) => Looks.ScreenDropsOn = v;
        public void MegaGfx_WetMobs(bool v) => Looks.WetMobsOn = v;
        public void MegaGfx_Relief(bool v) => Looks.ReliefOn = v;
        public void MegaGfx_HalfRes(bool v) => AutoQuality.HalfResLighting = v;
        public void MegaGfx_Exposure(int v) => Tuning.Exposure = v;
        public void MegaGfx_Highlights(int v) => Tuning.Highlights = v;
        public void MegaGfx_ShadowsT(int v) => Tuning.Shadows = v;
        public void MegaGfx_Midtones(int v) => Tuning.Midtones = v;
        public void MegaGfx_Temperature(int v) => Tuning.Temperature = v;
        public void MegaGfx_Tint(int v) => Tuning.Tint = v;
        public void MegaGfx_Vibrance(int v) => Tuning.Vibrance = v;
        public void MegaGfx_Sharpness(int v) => Tuning.Sharpness = v;
        public void MegaGfx_FpsLimit(int v) { Tuning.FpsLimit = v; Tuning.ApplyFpsLimit(); }
        public void MegaGfx_RenderMethod(int v) => Temporal.Method = Mathf.Clamp(v, 0, 3);
        public void MegaGfx_TemporalPct(int v) => Temporal.SmoothPct = v;
        public void MegaGfx_TLight(bool v) => Temporal.Lighting = v;
        public void MegaGfx_TClouds(bool v) => Temporal.Clouds = v;
        public void MegaGfx_TShafts(bool v) => Temporal.Shafts = v;
        public void MegaGfx_HudStyle(int v) => HudBars.Style = Mathf.Clamp(v, 0, 1);
        public void MegaGfx_HudScale(int v) => HudBars.ScalePct = v;
        public void MegaGfx_HudNumbers(bool v) => HudBars.Numbers = v;
        public void MegaGfx_HudOffset(int v) => HudBars.OffsetX = v;
        public void MegaGfx_HudGap(int v) => HudBars.IconGap = v;
        public void MegaGfx_HudPending(bool v) => HudBars.Pending = v;
        public void MegaGfx_HudPreview(bool v) => HudBars.Preview = v;
        public void MegaGfx_HudStill(bool v) => HudBars.KeepStill = v;
        public void MegaGfx_HudShake(int v) => HudBars.ShakePct = v;
        public void MegaGfx_RenderScale(int v)
        {
            RenderScale.Pct = Mathf.Clamp(v, 50, 200);
            // the upscaler line says "(idle)" at 100% and more
            if (_intRows.TryGetValue(Opt.KUpscaler, out var u) && u.lb != null && u.sl != null)
                u.lb.text = Opt.SliderText(Opt.KUpscaler, null, Mathf.RoundToInt(u.sl.sliderValue * (RenderScale.UpscalerNames.Length - 1)));
        }
        public void MegaGfx_Upscaler(int v) => RenderScale.Upscaler = Mathf.Clamp(v, 0, RenderScale.UpscalerNames.Length - 1);
        public void MegaGfx_UpSharp(int v) => RenderScale.SharpPct = v;
        public void MegaGfx_DbgOverlay(bool v) => DebugLog.Overlay = v;
        public void MegaGfx_DbgLog(bool v) => DebugLog.LogOn = v;
        public void MegaGfx_DbgDetails(bool v) => DebugLog.Details = v;
        public void MegaGfx_DbgStatus(bool v) => DebugLog.Status = v;
        public void MegaGfx_DbgView(int v) => DebugLog.View = v;
        public void MegaGfx_DbgTextSize(int v) => DebugLog.TextPct = v;
        public void MegaGfx_DbgFreeCam(bool v) => DebugCam.Allowed = v;
        public void MegaGfx_DbgInterval(int v) => DebugLog.IntervalSec = v;
        public void MegaGfx_DbgJitter(int v) => RenderScale.JitterMode = Mathf.Clamp(v, 0, 4);
        public void MegaGfx_DbgFsrView(bool v) => RenderScale.FsrDebugView = v;
        public void MegaGfx_Fsr3(bool v) => RenderScale.Fsr3Experimental = v;
        public void MegaGfx_Fluffy(bool v) => FluffyLeaves.Enabled = v;
        public void MegaGfx_Planets(bool v) => NightSky.PlanetsOn = v;
        public void MegaGfx_LowWater(bool v) => LowWater.Enabled = v;
        public void MegaGfx_Liquids(bool v) => Liquids.On = v;
        public void MegaGfx_Stars(bool v) => NightSky.StarsOn = v;
        public void MegaGfx_StarPct(int v) => NightSky.StarPct = v;
        public void MegaGfx_StarDensity(int v) => NightSky.DensityPct = v;
        public void MegaGfx_GroundBlend(bool v) => Ground.BlendOn = v;
        public void MegaGfx_GroundBlendPct(int v) => Ground.BlendPct = v;
        public void MegaGfx_GroundStyle(int v) => Ground.Style = v;
        public void MegaGfx_WetGround(bool v) => Ground.WetOn = v;
        public void MegaGfx_WetPct(int v) => Ground.WetPct = v;
        public void MegaGfx_FluffySize(int v) => FluffyLeaves.SizePct = v;
        public void MegaGfx_FluffyDensity(int v) => FluffyLeaves.DensityPct = v;
        public void MegaGfx_RainPct(int v) => Weather.DensityPct = v;
        public void MegaGfx_MoodPct(int v) => Weather.MoodPct = v;
        public void MegaGfx_Clouds(bool v) => Weather.CloudsOn = v;
        public void MegaGfx_CloudPct(int v) => Weather.DramaPct = v;
        public void MegaGfx_CloudQ(int v) => CloudRenderer.Quality = Mathf.Clamp(v, 1, 3);
        public void MegaGfx_CloudShadows(bool v) => Weather.CloudShadows = v;
        public void MegaGfx_BlockShadowDist(int v) => VoxelVolume.ShadowDistance = v;
        public void MegaGfx_LightBlocks(bool v) => LightSources.Enabled = v;
        public void MegaGfx_GlowPct(int v) => LightSources.GlowPct = v;
        public void MegaGfx_LightColor(int v) => LightSources.ColorPct = v;
        public void MegaGfx_Falloff(int v) => LightSources.FalloffPct = v;
        public void MegaGfx_Caustics(bool v) => Sky.CausticsOn = v;
        public void MegaGfx_CausticPct(int v) => Sky.CausticPct = v;
        public void MegaGfx_MoonShader(bool v) => Sky.MoonOn = v;
        public void MegaGfx_SkyPath(bool v) => Sky.PathOn = v;
        public void MegaGfx_Tilt(int v) => Sky.TiltDeg = v;
        public void MegaGfx_SeasonDays(int v) => Sky.SeasonDays = v;
        public void MegaGfx_MoonDays(int v) => Sky.MoonDays = v;
        public void MegaGfx_WeaponGlow(bool v) => MagicGlow.WeaponsOn = v;
        public void MegaGfx_EffectGlow(bool v) => MagicGlow.EffectsOn = v;
        public void MegaGfx_WeaponPct(int v) => MagicGlow.WeaponPct = v;

        // ------------------------------------------------------------ presets
        private const string KPresetApplied = "MegaGfx Preset Applied";
        private readonly Dictionary<string, UICheckbox> _boolRows = new Dictionary<string, UICheckbox>();
        private readonly Dictionary<string, (UISlider sl, UILabel lb)> _intRows = new Dictionary<string, (UISlider, UILabel)>();
        private bool _applyingPreset;

        // The preset slider applies a preset when it is moved to it (not again on every start: the last applied one
        // is remembered), so changing single options afterwards is kept.
        public void MegaGfx_Preset(int v)
        {
            if (_applyingPreset) return;
            int applied = PlayerPrefs.GetInt(KPresetApplied, 0);
            if (v == applied) return;
            PlayerPrefs.SetInt(KPresetApplied, v);
            if (v <= 0 || v >= Presets.Names.Length) return;
            var values = Presets.Build(v);
            _applyingPreset = true;
            try
            {
                foreach (var t in Opt.Toggles)
                {
                    if (!values.TryGetValue(t.key, out int iv)) continue;
                    bool b = iv != 0;
                    PlayerPrefs.SetInt(t.key, b ? 1 : 0);
                    if (_boolRows.TryGetValue(t.key, out var cb) && cb != null && cb.isChecked != b) cb.isChecked = b;
                    SendMessage(t.fn, b, SendMessageOptions.DontRequireReceiver);
                }
                foreach (var s in Opt.Sliders)
                {
                    if (s.key == Opt.KPreset || !values.TryGetValue(s.key, out int iv)) continue;
                    iv = Mathf.Clamp(iv, s.min, s.max);
                    PlayerPrefs.SetInt(s.key, iv);
                    if (_intRows.TryGetValue(s.key, out var r) && r.sl != null)
                    {
                        r.sl.sliderValue = s.max > s.min ? (iv - s.min) / (float)(s.max - s.min) : 0f;
                        if (r.lb != null) r.lb.text = Opt.SliderText(s.key, s.label, iv);
                    }
                    SendMessage(s.fn, iv, SendMessageOptions.DontRequireReceiver);
                }
                PlayerPrefs.Save();
                PostFx.Apply();
                Plugin.Log.LogInfo("Graphics preset applied: " + Presets.Names[v]);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Preset: " + e.Message); }
            finally { _applyingPreset = false; }
        }
        public void MegaGfx_HitReact(bool v) => Atmos.HitReactions = v;

        private void LateUpdate()
        {
            DebugLog.BeginMod();
            Atmos.Update();
            VoxelVolume.Update();
            FarShadows.Update(Camera.main);
            Reflections.Update(Camera.main);
            Weather.UpdateSky(Camera.main);
            MagicGlow.Update(Camera.main);
            DynamicLights.Update();
            LightSources.Update(Camera.main);
            LightVis.Update();
            Sky.Update(Camera.main);
            ValleyFog.Update(Camera.main);
            var camX = Camera.main;
            AutoQuality.Update();
            HandLight.Update(camX);
            MobEyes.Update(camX);
            AmbientExtra.Update(camX);
            NightSky.Update();
            Looks.Update(camX);
            Ground.Update();
            Liquids.Update(camX);
            PhotoMode.LateUpdate();
            Tuning.Enforce();
            HudBars.LateUpdate();
            PostFx.UpdateFocus();
            PostFx.ApplyDynamic();
            RenderScale.Update(camX);
            DebugLog.EndMod();
        }

        private void OnGUI() => DebugLog.OnGUI();

        private void Update()
        {
            if (!Hardware.Checked && Time.frameCount > 2) Hardware.Check();
            DebugLog.Update();
            PhotoMode.Update();
            DebugCam.Update();
            if (Time.unscaledTime > _nextInject) { _nextInject = Time.unscaledTime + 2f; TryInject(); }
            // re-apply now and then: the game can recreate its camera (world load) or touch quality settings
            if (Time.unscaledTime > _nextApply) { _nextApply = Time.unscaledTime + 3f; ApplyUrp(); PostFx.Apply(); Perf.ApplyThreads(); Perf.ApplyUploadBudget(); }
            if (Time.unscaledTime > _nextShadow) { _nextShadow = Time.unscaledTime + 0.5f; Perf.UpdateShadows(); }
            if (!_perfReported && Time.unscaledTime > 20f) { _perfReported = true; Perf.Report(); }
            if (Time.unscaledTime > _nextEnv) { _nextEnv = Time.unscaledTime + 15f; ApplyAniso(); SceneDepth.ScanMaterials(); }
            if (Time.unscaledTime > _nextTag) { _nextTag = Time.unscaledTime + 12f; SceneDepth.TagMaterials(); }
        }

        // ------------------------------------------------------------ MSAA (the game runs the built-in pipeline)
        private void ApplyUrp()
        {
            try
            {
                int samples = _msaa <= 0 ? 0 : _msaa == 1 ? 2 : _msaa == 2 ? 4 : 8;
                if (QualitySettings.antiAliasing != samples) QualitySettings.antiAliasing = samples;
                var cam = Camera.main;
                if (cam != null && samples > 0 && !cam.allowMSAA) cam.allowMSAA = true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("MSAA apply: " + e.Message); }
        }

        // ------------------------------------------------------------ anisotropic filtering on block textures
        private readonly HashSet<int> _texDone = new HashSet<int>();
        private void ApplyAniso()
        {
            try
            {
                QualitySettings.anisotropicFiltering = _aniso ? AnisotropicFiltering.ForceEnable : AnisotropicFiltering.Enable;
                if (!_aniso) return;
                foreach (var cl in Object.FindObjectsByType<ChunkLoader>(FindObjectsSortMode.None))
                {
                    foreach (var r in cl.GetComponentsInChildren<Renderer>(true))
                        foreach (var m in r.sharedMaterials)
                        {
                            if (m == null) continue;
                            foreach (var prop in m.GetTexturePropertyNames())
                            {
                                var tex = m.GetTexture(prop);
                                if (tex == null || !_texDone.Add(tex.GetInstanceIDSafe())) continue;
                                tex.anisoLevel = 16;
                                if (tex.filterMode != FilterMode.Trilinear) tex.filterMode = FilterMode.Trilinear;
                            }
                        }
                    break; // all chunks share the same materials
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Aniso: " + e.Message); }
        }

        // ------------------------------------------------------------ settings menu injection
        private void TryInject()
        {
            try
            {
                var bools = Resources.FindObjectsOfTypeAll<BoolPreference>().Where(b => b.gameObject.scene.IsValid()).ToList();
                var ints = Resources.FindObjectsOfTypeAll<IntPreference>().Where(b => b.gameObject.scene.IsValid()).ToList();
                if (bools.Count == 0) return;

                // The Bool/IntPreference objects are invisible handlers (all in MasterDatabase/Settings);
                // the visible rows are their checkbox/slider widgets inside the graphics panel.
                // The panel's list = common ancestor of two checkboxes that are shown on the Graphics tab.
                var aniso = bools.FirstOrDefault(b => b.Key == "Anisotropic Filtering" && b.checkbox != null);
                var fog = bools.FirstOrDefault(b => b.Key == "Fog Enable" && b.checkbox != null)
                       ?? bools.FirstOrDefault(b => b.Key == "Shadows" && b.checkbox != null);
                if (aniso == null || fog == null) return;
                var list = CommonAncestor(aniso.checkbox.transform, fog.checkbox.transform);
                if (list == null || _injectedParents.Contains(list)) return;
                foreach (Transform c in list) if (c.name.StartsWith("MegaGfx_")) { _injectedParents.Add(list); return; }

                var boolRow = ChildUnder(list, aniso.checkbox.transform);
                var weather = ints.FirstOrDefault(i => i.Key == "Weather Quality" && i.slider != null && i.slider.transform.IsChildOf(list))
                           ?? ints.FirstOrDefault(i => i.slider != null && i.slider.transform.IsChildOf(list));
                var intRow = weather != null ? ChildUnder(list, weather.slider.transform) : null;
                if (boolRow == null) return;

                if (!_loggedLayout) { LogLayout(list, boolRow, intRow); _loggedLayout = true; }

                string cbPath = RelPath(boolRow, aniso.checkbox.transform);
                string slPath = weather != null ? RelPath(intRow, weather.slider.transform) : null;
                string lbPath = weather != null && weather.label != null && weather.label.transform.IsChildOf(intRow) ? RelPath(intRow, weather.label.transform) : null;

                // one master switch on the game's Graphics tab
                var master = AddBoolRow(boolRow, list, cbPath, (Opt.KAdvanced, "Advanced Graphics", "MegaGfx_Advanced", true));
                if (master != null) Layout(list, boolRow, intRow, new List<Transform> { master });

                // everything else on our own "Advanced" tab (falls back to the Graphics list)
                var target = BuildTab(list, "MegaGfxAdvanced", "Advanced", false) ?? list;
                CreatedTabs.Clear();
                var dbgTarget = target != list ? BuildTab(list, "MegaGfxDebug", "Debug", false) : null;
                var expTarget = target != list ? BuildTab(list, "MegaGfxExperimental", "Experimental", false) : null;
                Transform ParentFor(string key) => dbgTarget != null && Opt.IsDebug(key) ? dbgTarget
                                                 : expTarget != null && Opt.IsExperimental(key) ? expTarget : target;
                var added = new List<Transform>();
                var addedDbg = new List<Transform>();
                var addedExp = new List<Transform>();
                foreach (var t in Opt.Toggles)
                {
                    var row = Object.Instantiate(boolRow.gameObject, ParentFor(t.key), false);
                    row.name = "MegaGfx_" + t.fn;
                    row.AddComponent<RowXLock>().x = boolRow.localPosition.x;
                    StripHandlers(row);
                    var cbT = cbPath == "" ? row.transform : row.transform.Find(cbPath);
                    var cb = cbT != null ? cbT.GetComponent<UICheckbox>() : row.GetComponentInChildren<UICheckbox>(true);
                    if (cb == null) { Object.Destroy(row); continue; }
                    cb.eventReceiver = row;                       // never the original handler
                    cb.functionName = "OnCheckboxChange";
                    SetRowLabel(row, t.label, cb.gameObject);
                    var bp = row.AddComponent<BoolPreference>();
                    bp.checkbox = cb;
                    bp.Key = t.key;
                    bp.DefaultValue = t.def;
                    bp.defaults = new BoolPreference.PlatformDefault[0];
                    bp.eventReceiver = gameObject;
                    bp.functionName = t.fn;
                    // show the saved state now: the game pauses while the menu is open, and the
                    // preference only syncs itself after one second of game time
                    cb.isChecked = PlayerPrefs.GetInt(t.key, t.def ? 1 : 0) != 0;
                    _boolRows[t.key] = cb;
                    (row.transform.parent == target ? added : row.transform.parent == expTarget ? addedExp : addedDbg).Add(row.transform);
                }
                if (intRow != null)
                {
                    foreach (var s in Opt.Sliders)
                    {
                        var row = Object.Instantiate(intRow.gameObject, ParentFor(s.key), false);
                        row.name = "MegaGfx_" + s.fn;
                        row.AddComponent<RowXLock>().x = intRow.localPosition.x;
                        StripHandlers(row);
                        var slT = slPath == "" ? row.transform : row.transform.Find(slPath);
                        var sl = slT != null ? slT.GetComponent<UISlider>() : row.GetComponentInChildren<UISlider>(true);
                        if (sl == null) { Object.Destroy(row); continue; }
                        sl.eventReceiver = row;
                        sl.functionName = "OnSliderChange";
                        UILabel lb = lbPath != null ? (lbPath == "" ? row.GetComponent<UILabel>() : row.transform.Find(lbPath)?.GetComponent<UILabel>()) : null;
                        if (lb == null) lb = row.GetComponentsInChildren<UILabel>(true).OrderByDescending(l => (l.text ?? "").Length).FirstOrDefault();
                        StripLocalizers(row);
                        var ip = row.AddComponent<IntPreference>();
                        ip.slider = sl;
                        ip.label = lb;
                        ip.Key = s.key;
                        ip.min = s.min; ip.max = s.max; ip.step = s.step;
                        ip.DefaultValue = s.def;
                        ip.defaults = new IntPreference.PlatformDefault[0];
                        ip.translate = false;
                        ip.sliderlabel = s.label;
                        ip.eventReceiver = gameObject;
                        ip.functionName = s.fn;
                        var ipTr = Traverse.Create(ip);
                        ipTr.Field("platformMax").SetValue(s.max);
                        ipTr.Field("translatedLabel").SetValue(s.label);
                        int cur = Mathf.Clamp(PlayerPrefs.GetInt(s.key, s.def), s.min, s.max);
                        if (lb != null) lb.text = Opt.SliderText(s.key, s.label, cur);
                        sl.numberOfSteps = Mathf.Max(2, (s.max - s.min) / Mathf.Max(1, s.step) + 1);
                        sl.sliderValue = s.max > s.min ? (cur - s.min) / (float)(s.max - s.min) : 0f;
                        _intRows[s.key] = (sl, lb);
                        (row.transform.parent == target ? added : row.transform.parent == expTarget ? addedExp : addedDbg).Add(row.transform);
                    }
                }
                Layout(target, boolRow, intRow, added);
                ArrangeCategories(target, boolRow, expTarget != null ? Opt.Categories : Opt.Categories.Concat(Opt.ExperimentalCategories).ToArray());
                if (expTarget != null)
                {
                    Layout(expTarget, boolRow, intRow, addedExp);
                    ArrangeCategories(expTarget, boolRow, Opt.ExperimentalCategories);
                    _injectedParents.Add(expTarget);
                }
                if (dbgTarget != null)
                {
                    Layout(dbgTarget, boolRow, intRow, addedDbg);
                    ArrangeCategories(dbgTarget, boolRow, Opt.DebugCategories);
                    _injectedParents.Add(dbgTarget);
                }
                _injectedParents.Add(list);
                _injectedParents.Add(target);
                TabColumn.Attach(CreatedTabs, _tabStep);
                Plugin.Log.LogInfo($"Added {added.Count} graphics options to '{Path(target)}' (+ Advanced Graphics switch on '{Path(list)}')");
            }
            catch (Exception e) { Plugin.Log.LogError("Settings injection: " + e); }
        }

        private Transform AddBoolRow(Transform boolRow, Transform parent, string cbPath, (string key, string label, string fn, bool def) t)
        {
            var row = Object.Instantiate(boolRow.gameObject, parent, false);
            row.name = "MegaGfx_" + t.fn;
            StripHandlers(row);
            var cbT = cbPath == "" ? row.transform : row.transform.Find(cbPath);
            var cb = cbT != null ? cbT.GetComponent<UICheckbox>() : row.GetComponentInChildren<UICheckbox>(true);
            if (cb == null) { Object.Destroy(row); return null; }
            cb.eventReceiver = row;
            cb.functionName = "OnCheckboxChange";
            SetRowLabel(row, t.label, cb.gameObject);
            var bp = row.AddComponent<BoolPreference>();
            bp.checkbox = cb;
            bp.Key = t.key;
            bp.DefaultValue = t.def;
            bp.defaults = new BoolPreference.PlatformDefault[0];
            bp.eventReceiver = gameObject;
            bp.functionName = t.fn;
            cb.isChecked = PlayerPrefs.GetInt(t.key, t.def ? 1 : 0) != 0;
            return row.transform;
        }

        // A copy of the Graphics tab: the tab buttons are radio checkboxes whose UICheckboxControlledObject
        // switches their panel on, so a copied button pointed at a copied (emptied) panel behaves like a native tab.
        // intoGap: the tab goes into the free slot of the tab column (under Theme), else under the last tab
        private static readonly List<Transform> CreatedTabs = new List<Transform>();
        private static float _tabStep = 50f;

        private static Transform BuildTab(Transform list, string id, string caption, bool intoGap)
        {
            GameObject holder = null;
            try
            {
                var drag = list.GetComponentInParent<UIDraggablePanel>(true);
                if (drag == null) return null;
                var panel = drag.gameObject;
                var ctl = Resources.FindObjectsOfTypeAll<UICheckboxControlledObject>()
                    .FirstOrDefault(c => c.target == panel && c.gameObject.scene.IsValid());
                if (ctl == null) { Plugin.Log.LogInfo(caption + " tab: no tab button found, using the Graphics list"); return null; }
                var tab = ctl.gameObject;

                holder = new GameObject("MegaGfx_Holder");
                holder.SetActive(false);                          // copies wake up only when shown

                var advPanel = Object.Instantiate(panel, holder.transform, false);
                advPanel.name = id + "Settings";
                var advList = advPanel.transform.Find(RelPath(panel.transform, list));
                if (advList == null) { Object.Destroy(holder); return null; }
                var old = new List<GameObject>();
                foreach (Transform c in advList) old.Add(c.gameObject);
                foreach (var g in old) Object.DestroyImmediate(g);

                // own scrollbar (the original one lives outside the panel)
                var advDrag = advPanel.GetComponent<UIDraggablePanel>();
                var enabler = advPanel.GetComponent<Enabler>();
                GameObject sb = enabler != null ? enabler.enableWith : (drag.verticalScrollBar != null ? drag.verticalScrollBar.gameObject : null);
                if (sb != null && !sb.transform.IsChildOf(panel.transform))
                {
                    var sbCopy = Object.Instantiate(sb, holder.transform, false);
                    sbCopy.name = id + "ScrollBar";
                    if (enabler != null) enabler.enableWith = sbCopy;
                    if (advDrag != null && drag.verticalScrollBar != null && drag.verticalScrollBar.gameObject == sb)
                        advDrag.verticalScrollBar = sbCopy.GetComponent<UIScrollBar>();
                    sbCopy.transform.SetParent(sb.transform.parent, false);
                    sbCopy.SetActive(false);
                }
                advPanel.AddComponent<AdvancedPanelFix>();
                advPanel.transform.SetParent(panel.transform.parent, false);
                advPanel.SetActive(false);

                // tab button under the last one
                var advTab = Object.Instantiate(tab, holder.transform, false);
                advTab.name = id + "Button";
                foreach (var k in advTab.GetComponentsInChildren<UIAutoButtonKey>(true)) Object.DestroyImmediate(k);
                advTab.GetComponent<UICheckboxControlledObject>().target = advPanel;
                var cb = advTab.GetComponent<UICheckbox>();
                if (cb != null) { cb.startsChecked = false; cb.eventReceiver = null; }
                StripLocalizers(advTab);
                foreach (var l in advTab.GetComponentsInChildren<UILabel>(true))
                {
                    l.text = caption;
                    if (caption.Length > 9)                       // a long caption: smaller letters, so it fits the button
                    {
                        float k = 9f / caption.Length;
                        var sc = l.transform.localScale;
                        l.transform.localScale = new Vector3(sc.x * k, sc.y * k, sc.z);
                    }
                }
                var tabs = new List<Transform>();
                foreach (Transform c in tab.transform.parent)
                    if (c.GetComponent<UICheckboxControlledObject>() != null && c.GetComponent<UICheckbox>() != null) tabs.Add(c);
                var ys = tabs.Select(t => t.localPosition.y).OrderByDescending(y => y).ToList();
                float step = 0f;
                for (int i = 1; i < ys.Count; i++) { float g = ys[i - 1] - ys[i]; if (g > 1f && (step == 0f || g < step)) step = g; }
                if (step <= 0f) step = 56f;
                var last = tabs.OrderBy(t => t.localPosition.y).First();
                Transform above = last;
                if (intoGap)
                {
                    // the first free slot going down the column (e.g. between Theme and Exit)
                    var sorted = tabs.OrderByDescending(t => t.localPosition.y).ToList();
                    for (int i = 1; i < sorted.Count; i++)
                        if (sorted[i - 1].localPosition.y - sorted[i].localPosition.y > step * 1.6f) { above = sorted[i - 1]; break; }
                }
                advTab.transform.SetParent(tab.transform.parent, false);
                advTab.transform.localPosition = above.localPosition - new Vector3(0f, step, 0f);
                if (intoGap)
                {
                    var slot = advTab.AddComponent<TabSlot>();
                    slot.preferred = advTab.transform.localPosition;
                    slot.step = step;
                }
                advTab.SetActive(true);
                CreatedTabs.Add(advTab.transform);
                _tabStep = step;
                Object.Destroy(holder);
                Plugin.Log.LogInfo($"{caption} tab added under '{above.name}' (step {step})");
                return advList;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning(caption + " tab: " + e.Message + " - using the Graphics list");
                if (holder != null) Object.Destroy(holder);
                return null;
            }
        }

        private static void ArrangeCategories(Transform target, Transform boolRow, (string title, string[] keys)[] cats)
        {
            try
            {
                var fnOf = new Dictionary<string, string>();
                foreach (var t in Opt.Toggles) fnOf[t.key] = t.fn;
                foreach (var s in Opt.Sliders) fnOf[s.key] = s.fn;
                int idx = 0;
                var placed = new HashSet<Transform>();
                foreach (var cat in cats)
                {
                    var h = MakeHeader(boolRow, target, cat.title);
                    if (h != null) h.gameObject.AddComponent<RowXLock>().x = boolRow.localPosition.x;
                    if (h != null) { h.SetSiblingIndex(idx++); placed.Add(h); }
                    foreach (var key in cat.keys)
                    {
                        if (!fnOf.TryGetValue(key, out var fn)) continue;
                        var row = target.Find("MegaGfx_" + fn);
                        if (row == null || placed.Contains(row)) continue;
                        row.SetSiblingIndex(idx++);
                        placed.Add(row);
                    }
                }
                // anything not listed: a last group
                var rest = new List<Transform>();
                foreach (Transform c in target) if (!placed.Contains(c) && c.name.StartsWith("MegaGfx_")) rest.Add(c);
                if (rest.Count > 0)
                {
                    var h = MakeHeader(boolRow, target, "OTHER");
                    if (h != null) h.SetSiblingIndex(idx++);
                    foreach (var r in rest) r.SetSiblingIndex(idx++);
                }
                var tb = target.GetComponent<UITable>();
                if (tb != null) tb.Reposition();
                var gr = target.GetComponent<UIGrid>();
                if (gr != null) gr.Reposition();
            }
            catch (Exception e) { Plugin.Log.LogWarning("Menu categories: " + e.Message); }
        }

        // a row with only a coloured title: a copy of a checkbox row without the checkbox and its handlers
        private static Transform MakeHeader(Transform boolRow, Transform parent, string title)
        {
            var go = Object.Instantiate(boolRow.gameObject, parent, false);
            go.name = "MegaGfx_Header_" + title;
            StripHandlers(go);
            StripLocalizers(go);
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null && !(mb is UIWidget) && !(mb is UIPanel)) Object.DestroyImmediate(mb);
            UILabel best = null;
            foreach (var l in go.GetComponentsInChildren<UILabel>(true))
                if (best == null || (l.text ?? "").Length > (best.text ?? "").Length) best = l;
            if (best == null) { Object.Destroy(go); return null; }
            best.text = "[FFC864]" + title + "[-]";
            foreach (var w in go.GetComponentsInChildren<UIWidget>(true)) if (w != best) w.enabled = false;
            return go.transform;
        }

        private static Transform CommonAncestor(Transform a, Transform b)
        {
            for (var p = a.parent; p != null; p = p.parent)
                if (b.IsChildOf(p)) return p;
            return null;
        }

        // the direct child of `list` that contains `t`
        private static Transform ChildUnder(Transform list, Transform t)
        {
            for (var p = t; p != null; p = p.parent)
                if (p.parent == list) return p;
            return null;
        }

        private static string RelPath(Transform root, Transform t)
        {
            if (t == root) return "";
            var parts = new List<string>();
            for (var p = t; p != null && p != root; p = p.parent) parts.Insert(0, p.name);
            return string.Join("/", parts);
        }

        // a copied row must not carry any of the game's own preference handlers
        private static void StripHandlers(GameObject row)
        {
            foreach (var b in row.GetComponentsInChildren<BoolPreference>(true)) Object.DestroyImmediate(b);
            foreach (var i in row.GetComponentsInChildren<IntPreference>(true)) Object.DestroyImmediate(i);
        }

        private static void StripLocalizers(GameObject row)
        {
            foreach (var mb in row.GetComponentsInChildren<MonoBehaviour>(true))
            {
                string n = mb.GetType().Name;
                if (n == "UILocalize" || n == "MpLocalizedLabel" || n.Contains("Translat")) Object.DestroyImmediate(mb);
            }
        }

        private static void SetRowLabel(GameObject row, string text, GameObject checkbox)
        {
            StripLocalizers(row);
            UILabel best = null;
            foreach (var l in row.GetComponentsInChildren<UILabel>(true))
                if (best == null || (l.text ?? "").Length > (best.text ?? "").Length) best = l;
            if (best != null) best.text = text;
        }

        // Place new rows under the existing ones, using the menu's own spacing.
        private static void Layout(Transform parent, Transform boolTpl, Transform intTpl, List<Transform> added)
        {
            var grid = parent.GetComponent<UIGrid>();
            var table = parent.GetComponent<UITable>();
            if (grid != null || table != null)
            {
                foreach (var t in added) t.SetAsLastSibling();
                if (grid != null) grid.Reposition(); else table.Reposition();
                return;
            }

            var existing = new List<Transform>();
            foreach (Transform c in parent) if (!added.Contains(c) && c.gameObject.activeSelf) existing.Add(c);
            if (existing.Count == 0) return;

            // typical vertical spacing between rows that share the template's column
            float colX = boolTpl.localPosition.x;
            var column = existing.Where(c => Mathf.Abs(c.localPosition.x - colX) < 5f).Select(c => c.localPosition.y).OrderByDescending(y => y).ToList();
            float spacing = 0f;
            if (column.Count >= 2)
            {
                var gaps = new List<float>();
                for (int i = 1; i < column.Count; i++) { float g = column[i - 1] - column[i]; if (g > 1f) gaps.Add(g); }
                if (gaps.Count > 0) { gaps.Sort(); spacing = gaps[gaps.Count / 2]; }
            }
            if (spacing <= 0f)
            {
                var b = NGUIMath.CalculateRelativeWidgetBounds(boolTpl);
                spacing = Mathf.Max(30f, b.size.y * boolTpl.localScale.y + 8f);
            }
            float sliderSpacing = spacing;
            if (intTpl != null)
            {
                var b = NGUIMath.CalculateRelativeWidgetBounds(intTpl);
                sliderSpacing = Mathf.Max(spacing, b.size.y * intTpl.localScale.y + 10f);
            }

            float lowest = existing.Where(c => Mathf.Abs(c.localPosition.x - colX) < 200f).Min(c => c.localPosition.y);
            float y = lowest;
            foreach (var t in added)
            {
                bool isSlider = t.GetComponentInChildren<UISlider>(true) != null;
                y -= isSlider ? sliderSpacing : spacing;
                var p = t.localPosition;
                t.localPosition = new Vector3(isSlider && intTpl != null ? intTpl.localPosition.x : colX, y, p.z);
            }

            // if the menu scrolls, let it know the content grew
            var drag = parent.GetComponentInParent<UIDraggablePanel>();
            if (drag != null) { try { drag.ResetPosition(); } catch { } }
        }

        private static string Path(Transform t)
        {
            var sb = new StringBuilder(t.name);
            for (var p = t.parent; p != null; p = p.parent) sb.Insert(0, p.name + "/");
            return sb.ToString();
        }

        private static void LogLayout(Transform list, Transform boolRow, Transform intRow)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Graphics list: {Path(list)}  grid={list.GetComponent<UIGrid>() != null} table={list.GetComponent<UITable>() != null} drag={list.GetComponentInParent<UIDraggablePanel>() != null}");
            sb.AppendLine($"  bool row template: {boolRow?.name}   slider row template: {intRow?.name}");
            foreach (Transform c in list)
            {
                var lbl = c.GetComponentsInChildren<UILabel>(true).Select(l => l.text).FirstOrDefault(s => !string.IsNullOrEmpty(s));
                sb.AppendLine($"  {c.name,-30} pos={c.localPosition} active={c.gameObject.activeSelf} slider={c.GetComponentInChildren<UISlider>(true) != null} label='{lbl}'");
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
    }

    internal static class Ext
    {
        internal static int GetInstanceIDSafe(this Object o) => o.GetHashCode();
    }

    // ---------------------------------------------------------------- ambient particles
    public class Ambient : MonoBehaviour
    {
        internal Gfx gfx;
        private ParticleSystem _dust, _flies, _rays;
        private Material _soft, _glow;
        private float _skyOpen = 1f, _nextSky;
        private DayTimeManager _day;

        private void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            if (_dust == null) Build();
            Vector3 cp = cam.transform.position;

            if (Time.time > _nextSky) { _nextSky = Time.time + 0.5f; _skyOpen = Mathf.Lerp(_skyOpen, SkyOpen(cp), 0.5f); }
            if (_day == null) _day = DayTimeManager.instance;

            // sun height: 1 = noon, 0 = horizon, <0 night
            float sunUp = 0.5f; Vector3 sunDir = new Vector3(0.3f, -0.6f, 0.4f).normalized; Color sunCol = new Color(1f, 0.95f, 0.85f);
            if (_day != null && _day.sunLight != null)
            {
                sunDir = _day.sunLight.transform.forward;
                sunUp = Mathf.Clamp(-sunDir.y, -1f, 1f);
                sunCol = _day.sunLight.color;
            }
            float day = Mathf.Clamp01(sunUp * 4f + 0.2f);
            float night = 1f - Mathf.Clamp01(sunUp * 6f + 0.6f);
            float amt = gfx.Amount;

            // --- dust motes: everywhere, glittering in daylight, fewer and dimmer underground
            Follow(_dust, cp);
            float dustRate = gfx.Dust ? 60f * amt * Mathf.Lerp(0.35f, 1f, day * _skyOpen + (1f - _skyOpen) * 0.4f) : 0f;
            SetRate(_dust, dustRate);
            var dm = _dust.main;
            float bright = Mathf.Lerp(0.35f, 1f, day * _skyOpen);
            dm.startColor = new ParticleSystem.MinMaxGradient(new Color(sunCol.r * bright, sunCol.g * bright, sunCol.b * bright * 0.92f, 0.55f));

            // --- fireflies: at night, outdoors, near the ground
            Follow(_flies, cp + Vector3.down * 1.5f);
            SetRate(_flies, gfx.Fireflies ? 9f * amt * night * _skyOpen : 0f);

            // --- sun rays: long faint shafts falling along the sun direction, strongest in the morning/evening
            float golden = Mathf.Clamp01(1f - Mathf.Abs(sunUp - 0.3f) / 0.45f);
            float rayStrength = gfx.Rays && sunUp > 0.02f ? Mathf.Lerp(0.25f, 1f, golden) * _skyOpen * (1f - Atmos.Night) * (1f - Weather.Overcast) : 0f;
            Vector3 toSun = -sunDir; toSun.y = 0f;
            Vector3 aim = toSun.sqrMagnitude > 0.001f ? toSun.normalized : cam.transform.forward;
            _rays.transform.position = cp + aim * 14f + Vector3.up * 10f;
            _rays.transform.rotation = Quaternion.LookRotation(sunDir);
            SetRate(_rays, 3.2f * rayStrength * Mathf.Max(0.3f, amt));
            var rm = _rays.main;
            rm.startColor = new ParticleSystem.MinMaxGradient(new Color(sunCol.r, sunCol.g * 0.95f, sunCol.b * 0.8f, 0.07f));
        }

        // 1 = open sky above, 0 = solid roof (cave, house)
        internal static float SkyOpen(Vector3 p)
        {
            try
            {
                var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
                if (world == null) return 1f;
                int open = 0, samples = 0;
                for (int dx = -4; dx <= 4; dx += 4)
                    for (int dz = -4; dz <= 4; dz += 4)
                    {
                        samples++;
                        bool blocked = false;
                        for (int dy = 2; dy < 48; dy += 2)
                        {
                            var b = world[new Vector3i(Mathf.FloorToInt(p.x) + dx, Mathf.FloorToInt(p.y) + dy, Mathf.FloorToInt(p.z) + dz)];
                            if (b.type != null && b.IsSolid) { blocked = true; break; }
                        }
                        if (!blocked) open++;
                    }
                return open / (float)samples;
            }
            catch { return 1f; }
        }

        private static void Follow(ParticleSystem ps, Vector3 p) => ps.transform.position = p;

        private static void SetRate(ParticleSystem ps, float rate)
        {
            var em = ps.emission;
            em.rateOverTime = rate;
        }

        private void Build()
        {
            _soft = MakeMat(new[] { "Legacy Shaders/Particles/Alpha Blended", "Particles/Alpha Blended", "Sprites/Default" }, Dot(64, 2.2f));
            _glow = MakeMat(new[] { "Legacy Shaders/Particles/Additive", "Particles/Additive", "Sprites/Default" }, Dot(64, 1.4f));
            var shaft = MakeMat(new[] { "Legacy Shaders/Particles/Additive", "Particles/Additive", "Sprites/Default" }, Dot(64, 1.3f));

            _dust = Make("MegaGfx_Dust", _glow, 900);
            {
                var m = _dust.main;
                m.startLifetime = new ParticleSystem.MinMaxCurve(6f, 12f);
                m.startSpeed = 0f;
                m.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.09f);
                var sh = _dust.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(28f, 14f, 28f);
                var n = _dust.noise; n.enabled = true; n.strength = 0.25f; n.frequency = 0.35f; n.scrollSpeed = 0.15f;
                var c = _dust.colorOverLifetime; c.enabled = true; c.color = Fade(0.15f, 0.85f, true);
            }

            _flies = Make("MegaGfx_Fireflies", _glow, 120);
            {
                var m = _flies.main;
                m.startLifetime = new ParticleSystem.MinMaxCurve(5f, 10f);
                m.startSpeed = 0f;
                m.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.18f);
                m.startColor = new ParticleSystem.MinMaxGradient(new Color(0.75f, 1f, 0.35f, 1f), new Color(1f, 0.95f, 0.45f, 1f));
                var sh = _flies.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(30f, 4f, 30f);
                var n = _flies.noise; n.enabled = true; n.strength = 0.9f; n.frequency = 0.5f; n.scrollSpeed = 0.3f;
                // blink: several on/off pulses over the lifetime
                var c = _flies.colorOverLifetime; c.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                          new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.1f), new GradientAlphaKey(0.1f, 0.25f),
                                  new GradientAlphaKey(1f, 0.4f), new GradientAlphaKey(0.15f, 0.6f), new GradientAlphaKey(1f, 0.78f), new GradientAlphaKey(0f, 1f) });
                c.color = new ParticleSystem.MinMaxGradient(g);
            }

            // Shafts: stretched billboards. The emitter is rotated to face along the sun direction, so every
            // particle moves (slowly) along the sunlight and is stretched along that motion into a long beam.
            _rays = Make("MegaGfx_SunRays", shaft, 40);
            {
                var m = _rays.main;
                m.startLifetime = new ParticleSystem.MinMaxCurve(6f, 10f);
                m.startSpeed = new ParticleSystem.MinMaxCurve(0.35f, 0.6f);
                m.startSize = new ParticleSystem.MinMaxCurve(1.2f, 3.2f);
                var sh = _rays.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(26f, 26f, 6f);
                var c = _rays.colorOverLifetime; c.enabled = true; c.color = Fade(0.3f, 0.7f, false);
                var r = _rays.GetComponent<ParticleSystemRenderer>();
                r.renderMode = ParticleSystemRenderMode.Stretch;
                r.velocityScale = 0f;
                r.lengthScale = 11f;
            }
            Plugin.Log.LogInfo("Ambient particles ready");
        }

        private ParticleSystem Make(string name, Material mat, int max)
        {
            var go = new GameObject(name);
            DontDestroyOnLoad(go);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var m = ps.main;
            m.loop = true;
            m.duration = 5f;
            m.simulationSpace = ParticleSystemSimulationSpace.World;
            m.maxParticles = max;
            m.playOnAwake = false;
            var em = ps.emission; em.rateOverTime = 0f;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.material = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.sortMode = ParticleSystemSortMode.Distance;
            ps.Play();
            return ps;
        }

        private static ParticleSystem.MinMaxGradient Fade(float inAt, float outAt, bool twinkle)
        {
            var g = new Gradient();
            var a = twinkle
                ? new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, inAt), new GradientAlphaKey(0.4f, 0.5f), new GradientAlphaKey(1f, outAt), new GradientAlphaKey(0f, 1f) }
                : new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, inAt), new GradientAlphaKey(1f, outAt), new GradientAlphaKey(0f, 1f) };
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) }, a);
            return new ParticleSystem.MinMaxGradient(g);
        }

        internal static Material MakeMat(string[] shaders, Texture2D tex)
        {
            Shader sh = null;
            foreach (var s in shaders) { sh = Shader.Find(s); if (sh != null) break; }
            var m = new Material(sh) { mainTexture = tex };
            if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
            return m;
        }

        // round soft dot; power controls how sharp the centre is
        internal static Texture2D Dot(int s, float power)
        {
            var t = new Texture2D(s, s, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float dx = (x + 0.5f) / s * 2f - 1f, dy = (y + 0.5f) / s * 2f - 1f;
                    float a = Mathf.Pow(Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy)), power);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            t.Apply();
            return t;
        }

        // vertical light shaft: soft edges across, fading at both ends
        private static Texture2D Shaft()
        {
            const int w = 32, h = 128;
            var t = new Texture2D(w, h, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w * 2f - 1f, v = (y + 0.5f) / h;
                    float across = Mathf.Pow(Mathf.Clamp01(1f - Mathf.Abs(u)), 1.8f);
                    float along = Mathf.Sin(Mathf.PI * v) * Mathf.Lerp(1f, 0.5f, v);
                    float a = across * along;
                    t.SetPixel(x, y, new Color(a, a, a, a));
                }
            t.Apply();
            return t;
        }
    }

    // The Advanced panel is built while hidden; lay its rows out and scroll to the top when it is first shown.
    // A tab placed in a free slot of the tab column: when another tab shows up there (the game's Creative tab in
    // creative mode), it moves under the lowest tab, and back when the slot is free again.
    internal sealed class TabSlot : MonoBehaviour
    {
        public Vector3 preferred;
        public float step = 56f;
        private float _next;
        private bool _logged;

        private void LateUpdate()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            var parent = transform.parent;
            if (parent == null) return;
            // the slot in world space; other tabs may live under another parent (the Creative tab does)
            Vector3 slot = parent.TransformPoint(preferred);
            float half = Mathf.Abs(parent.TransformVector(new Vector3(0f, step * 0.5f, 0f)).y);
            float halfX = Mathf.Abs(parent.TransformVector(new Vector3(step * 2f, 0f, 0f)).x);
            bool taken = false;
            foreach (var cb in transform.root.GetComponentsInChildren<UICheckbox>(false))
            {
                var c = cb.transform;
                if (c == transform || c.IsChildOf(transform) || cb.GetComponent<UICheckboxControlledObject>() == null) continue;
                Vector3 p = c.position;
                if (Mathf.Abs(p.y - slot.y) < half && Mathf.Abs(p.x - slot.x) < halfX) { taken = true; if (!_logged) { _logged = true; Plugin.Log.LogInfo("Debug tab: slot taken by '" + c.name + "', moved under the last tab"); } break; }
            }
            float lowest = float.MaxValue;
            if (taken)
                foreach (Transform c in parent)
                    if (c != transform && c.gameObject.activeInHierarchy && c.GetComponent<UICheckbox>() != null && c.localPosition.y < lowest) lowest = c.localPosition.y;
            var want = taken && lowest < float.MaxValue ? new Vector3(preferred.x, lowest - step, preferred.z) : preferred;
            if ((transform.localPosition - want).sqrMagnitude > 0.01f) transform.localPosition = want;
        }
    }

    // The settings tab column: with Advanced, Experimental and Debug it no longer fit the board (the last two hung
    // below it). All visible tabs - the game's (also the Creative tab, which lives elsewhere) and ours (Advanced,
    // Experimental, Debug) - are spaced evenly from the topmost tab down to a little under the game's last one, never
    // wider than the game's own step.
    internal sealed class TabColumn : MonoBehaviour
    {
        public List<Transform> ours = new List<Transform>();
        public float step = 50f;
        private readonly Dictionary<Transform, float> _orig = new Dictionary<Transform, float>();
        private readonly List<Transform> _game = new List<Transform>();
        private float _next;
        private bool _logged;

        internal static void Attach(List<Transform> tabs, float step)
        {
            tabs.RemoveAll(t => t == null);
            if (tabs.Count == 0 || tabs[0].parent == null) return;
            int Rank(Transform t) => t.name.Contains("Advanced") ? 0 : t.name.Contains("Experimental") ? 1 : 2;
            tabs.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
            var go = tabs[0].parent.gameObject;
            var col = go.GetComponent<TabColumn>() ?? go.AddComponent<TabColumn>();
            col.ours = new List<Transform>(tabs);
            col.step = step;
        }

        private void LateUpdate()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            ours.RemoveAll(t => t == null);
            if (ours.Count == 0) return;
            float colX = ours[0].position.x;
            float halfX = Mathf.Abs(transform.TransformVector(new Vector3(step * 2f, 0f, 0f)).x);
            float stepW = Mathf.Abs(transform.TransformVector(new Vector3(0f, step, 0f)).y);
            if (stepW < 1e-6f) return;
            _game.Clear();
            foreach (var cb in transform.root.GetComponentsInChildren<UICheckbox>(false))
            {
                var t = cb.transform;
                if (ours.Contains(t) || cb.GetComponent<UICheckboxControlledObject>() == null) continue;
                if (Mathf.Abs(t.position.x - colX) > halfX) continue;
                if (!_orig.ContainsKey(t)) _orig[t] = t.position.y;
                _game.Add(t);
            }
            if (_game.Count == 0) return;
            _game.Sort((a, b) => _orig[b].CompareTo(_orig[a]));
            float top = float.MinValue, bottom = float.MaxValue;
            foreach (var kv in _orig) { if (kv.Key == null) continue; top = Mathf.Max(top, kv.Value); bottom = Mathf.Min(bottom, kv.Value); }
            float limit = bottom - stepW * 1.15f;
            int n = _game.Count;
            foreach (var t in ours) if (t.gameObject.activeSelf) n++;
            float sw = n > 1 ? Mathf.Min(stepW, (top - limit) / (n - 1)) : stepW;
            int i = 0;
            foreach (var t in _game) Place(t, top - sw * i++);
            foreach (var t in ours) if (t.gameObject.activeSelf) Place(t, top - sw * i++);
            if (!_logged) { _logged = true; Plugin.Log.LogInfo($"Settings tabs: {n} in the column, step {sw / stepW * 100f:0}% of the game's"); }
        }

        private static void Place(Transform t, float y)
        {
            var p = t.position;
            if (Mathf.Abs(p.y - y) > 1e-5f) t.position = new Vector3(p.x, y, p.z);
        }
    }

    // keeps an option row at its column: the game's UITable places rows by their widget bounds, which move with
    // the label length and the slider thumb
    internal sealed class RowXLock : MonoBehaviour
    {
        public float x;
        private void LateUpdate()
        {
            var p = transform.localPosition;
            if (Mathf.Abs(p.x - x) > 0.01f) { p.x = x; transform.localPosition = p; }
        }
    }

    internal sealed class AdvancedPanelFix : MonoBehaviour
    {
        private bool _done;
        private void OnEnable() { if (!_done) StartCoroutine(Fix()); }
        private System.Collections.IEnumerator Fix()
        {
            yield return null;
            foreach (var t in GetComponentsInChildren<UITable>(true)) t.Reposition();
            foreach (var g in GetComponentsInChildren<UIGrid>(true)) g.Reposition();
            yield return null;
            var d = GetComponent<UIDraggablePanel>();
            if (d != null) { d.ResetPosition(); d.UpdateScrollbars(true); }
            _done = true;
        }
    }
}
