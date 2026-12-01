using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using Object = UnityEngine.Object;

namespace BlockStoryGraphics
{
    // Post-processing for Block Story, which runs Unity's built-in render pipeline.
    // Uses Post Processing Stack v2 (Unity.Postprocessing.Runtime.dll shipped next to this mod);
    // its shaders/compute shaders/textures come from our AssetBundle built with the same Unity
    // version for Direct3D 11. PostProcessResources is rebuilt here from the bundle's field map.
    internal static class PostFx
    {
        internal static bool Enabled = true, BloomOn = true, AcesOn = true, SsaoOn = true, DofOn = false, MotionOn = false, VignetteOn = true;
        internal static int Aa = 2, BloomPct = 100, Saturation = 110, Contrast = 110, GodRaysPct = 100;
        internal static bool GodRaysOn = true;
        internal static int DofStrength = 100, DofMinDistance = 3;
        internal static Shader ShaftsShader, WavesShader, DepthShader, ShadowsShader, VoxelShader, WeatherShader, CloudShader, RainDropShader, ItemGlowShader, FinishShader, UIOutlineShader, UpscaleShader, MotionVectorsShader;
        internal static Dictionary<string, ComputeShader> Computes;
        internal static bool ScreenAoOn = false; internal static int AoPct = 100;
        private static VoxelLighting _voxel;
        private static FinishPass _finish;
        internal static bool SunShadowsOn = true; internal static int SunShadowPct = 100;
        internal static string BrokenShaders = "";      // shaders of the bundle that failed to load (status readout)
        internal static bool PixelShadows = false, FixSeams = true;
        private static SunShadows _sunShadows;
        private static AutoExposure _exposure; private static Grain _grain; private static ChromaticAberration _chroma; private static ScreenWaves _waves;
        private static SunShafts _shafts;

        private static bool _tried, _ok;
        private static PostProcessResources _res;
        private static PostProcessLayer _layer;
        private static GameObject _volumeGo;
        private static PostProcessVolume _volume;
        private static Bloom _bloom; private static ColorGrading _grading; private static Vignette _vignette;
        private static AmbientOcclusion _ao; private static DepthOfField _dof; private static MotionBlur _motion;
        private const int VolumeLayer = 0;   // "Default"

        private static bool EnsureLoaded()
        {
            if (_tried) return _ok;
            _tried = true;
            try
            {
                string dir = Path.GetDirectoryName(typeof(PostFx).Assembly.Location);
                string path = Path.Combine(dir, "blockstory_ppv2");
                if (!File.Exists(path)) { Plugin.Log.LogWarning("Post-processing bundle not found: " + path); return false; }
                var bundle = AssetBundle.LoadFromFile(path);
                if (bundle == null) { Plugin.Log.LogError("Could not load post-processing bundle"); return false; }

                var map = bundle.LoadAllAssets<TextAsset>().FirstOrDefault(t => t.name == "ppv2_map");
                if (map == null) { Plugin.Log.LogError("Bundle has no ppv2_map"); return false; }
                var shaders = bundle.LoadAllAssets<Shader>().GroupBy(s => s.name).ToDictionary(g => g.Key, g => g.First());
                var computes = bundle.LoadAllAssets<ComputeShader>().GroupBy(s => s.name).ToDictionary(g => g.Key, g => g.First());
                Computes = computes;
                var textures = bundle.LoadAllAssets<Texture2D>();

                _res = ScriptableObject.CreateInstance<PostProcessResources>();
                _res.shaders = new PostProcessResources.Shaders();
                _res.computeShaders = new PostProcessResources.ComputeShaders();
                _res.smaaLuts = new PostProcessResources.SMAALuts();
                var noise64 = new List<Texture2D>(); var noise256 = new List<Texture2D>();
                int missing = 0;

                foreach (var raw in map.text.Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.Length == 0) continue;
                    var parts = line.Split('|');
                    if (parts.Length < 3 || parts[2].Length == 0) continue;
                    string key = parts[0], name = parts[2];
                    if (key.StartsWith("shaders."))
                    {
                        if (shaders.TryGetValue(name, out var s)) SetField(_res.shaders, key.Substring(8), s); else missing++;
                    }
                    else if (key.StartsWith("computeShaders."))
                    {
                        if (computes.TryGetValue(name, out var c)) SetField(_res.computeShaders, key.Substring(15), c); else missing++;
                    }
                    else if (key.StartsWith("smaaLuts."))
                    {
                        var t = textures.FirstOrDefault(x => x.name == name);
                        if (t != null) SetField(_res.smaaLuts, key.Substring(9), t); else missing++;
                    }
                    else if (key.StartsWith("blueNoise64."))
                    {
                        // 64 and 256 noise share file names; tell them apart by size
                        var t = textures.FirstOrDefault(x => x.name == name && x.width == 64);
                        if (t != null) noise64.Add(t); else missing++;
                    }
                    else if (key.StartsWith("blueNoise256."))
                    {
                        var t = textures.FirstOrDefault(x => x.name == name && x.width == 256);
                        if (t != null) noise256.Add(t); else missing++;
                    }
                }
                _res.blueNoise64 = noise64.ToArray();
                _res.blueNoise256 = noise256.ToArray();
                shaders.TryGetValue("Hidden/BlockStory/SunShafts", out ShaftsShader);
                shaders.TryGetValue("Hidden/BlockStory/ScreenWaves", out WavesShader);
                shaders.TryGetValue("Hidden/BlockStory/SceneDepth", out DepthShader);
                shaders.TryGetValue("Hidden/BlockStory/SunShadows", out ShadowsShader);
                shaders.TryGetValue("Hidden/BlockStory/VoxelLighting", out VoxelShader);
                shaders.TryGetValue("Hidden/BlockStory/Weather", out WeatherShader);
                shaders.TryGetValue("Hidden/BlockStory/Clouds", out CloudShader);
                shaders.TryGetValue("Hidden/BlockStory/RainDrop", out RainDropShader);
                shaders.TryGetValue("Hidden/BlockStory/ItemGlow", out ItemGlowShader);
                shaders.TryGetValue("Hidden/BlockStory/Finish", out FinishShader);
                shaders.TryGetValue("Hidden/BlockStory/UIOutline", out UIOutlineShader);
                shaders.TryGetValue("Hidden/BlockStory/Upscale", out UpscaleShader);
                shaders.TryGetValue("Hidden/BlockStory/MotionVectors", out MotionVectorsShader);

                var check = new (string n, Shader s)[]
                {
                    ("uber", _res.shaders.uber), ("bloom", _res.shaders.bloom), ("smaa", _res.shaders.subpixelMorphologicalAntialiasing),
                    ("scalableAO", _res.shaders.scalableAO), ("multiScaleAO", _res.shaders.multiScaleAO),
                    ("dof", _res.shaders.depthOfField), ("motionBlur", _res.shaders.motionBlur), ("finalPass", _res.shaders.finalPass), ("sunShafts", ShaftsShader), ("screenWaves", WavesShader), ("sceneDepth", DepthShader), ("sunShadows", ShadowsShader), ("voxelLighting", VoxelShader), ("weather", WeatherShader), ("clouds", CloudShader), ("rainDrop", RainDropShader), ("itemGlow", ItemGlowShader), ("finish", FinishShader), ("uiOutline", UIOutlineShader), ("upscale", UpscaleShader), ("motionVectors", MotionVectorsShader),
                };
                Plugin.Log.LogInfo($"PPv2 resources: {shaders.Count} shaders, {computes.Count} compute, noise {noise64.Count}/{noise256.Count}, missing {missing}; " +
                                   string.Join(", ", check.Select(x => $"{x.n}={(x.s == null ? "MISSING" : x.s.isSupported ? "ok" : "UNSUPPORTED")}")) +
                                   $"; compute supported={SystemInfo.supportsComputeShaders}");
                BrokenShaders = string.Join(", ", check.Where(x => x.s == null || !x.s.isSupported).Select(x => x.n + (x.s == null ? " (missing)" : " (unsupported)")));
                if (BrokenShaders.Length > 0) Plugin.Log.LogError("Shaders that did not load: " + BrokenShaders + " - their effects stay off");
                _ok = _res.shaders.uber != null && _res.shaders.uber.isSupported;
                if (!_ok) Plugin.Log.LogError("Uber post shader missing/unsupported - post-processing stays off");
                return _ok;
            }
            catch (Exception e) { Plugin.Log.LogError("Post-processing load failed: " + e); return false; }
        }

        private static void SetField(object target, string field, object value)
        {
            var f = target.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance);
            if (f != null) f.SetValue(target, value);
        }

        private static string _lastState;

        internal static void Apply()
        {
            try
            {
                var cam = Camera.main;
                if (cam == null) return;
                bool want = Enabled && Gfx.Advanced && EnsureLoaded();

                if (!want)
                {
                    if (_layer != null) _layer.enabled = false;
                    SceneDepth.Detach();
                    if (_volume != null) _volume.enabled = false;
                    Report(cam, false);
                    return;
                }

                if (_layer == null || _layer.gameObject != cam.gameObject)
                {
                    _layer = cam.GetComponent<PostProcessLayer>() ?? cam.gameObject.AddComponent<PostProcessLayer>();
                    _layer.Init(_res);
                    _layer.volumeTrigger = cam.transform;
                    _layer.volumeLayer = 1 << VolumeLayer;
                    _layer.stopNaNPropagation = true;
                    Plugin.Log.LogInfo("Post-processing layer attached to camera '" + cam.name + "'");
                }
                _layer.enabled = true;
                SceneDepth.Ensure(cam, _layer);
                ApplyAa();
                if (_layer.subpixelMorphologicalAntialiasing != null)
                    _layer.subpixelMorphologicalAntialiasing.quality = SubpixelMorphologicalAntialiasing.Quality.High;
                if (_layer.fastApproximateAntialiasing != null)
                    _layer.fastApproximateAntialiasing.fastMode = false;

                // HDR lets bloom and the ACES tonemapper work properly
                if (!cam.allowHDR) cam.allowHDR = true;

                UpdateVolume();
                Report(cam, true);
            }
            catch (Exception e) { Plugin.Log.LogError("Post-processing apply: " + e); }
        }

        private static float _focus = 20f;

        // Autofocus: smoothly focus on whatever is under the crosshair (or far away when looking at the sky).
        // FSR 3 is the anti-aliasing while it runs (and TAA would jitter the camera a second time)
        internal static void ApplyAa()
        {
            if (_layer == null) return;
            int aa = RenderScale.Temporal ? 0 : Aa;
            _layer.antialiasingMode = aa == 1 ? PostProcessLayer.Antialiasing.FastApproximateAntialiasing
                                    : aa == 2 ? PostProcessLayer.Antialiasing.SubpixelMorphologicalAntialiasing
                                    : aa == 3 ? PostProcessLayer.Antialiasing.TemporalAntialiasing
                                    : PostProcessLayer.Antialiasing.None;
        }

        private static int _msvoOk = -1;
        private static bool MsvoKernelsOk()
        {
            if (_msvoOk >= 0) return _msvoOk == 1;
            bool ok = false;
            try
            {
                var c = _res.computeShaders;
                ok = c.multiScaleAODownsample1 != null && c.multiScaleAODownsample1.HasKernel("MultiScaleVODownsample1")
                     && c.multiScaleAODownsample1.HasKernel("MultiScaleVODownsample1_MSAA")
                     && c.multiScaleAODownsample2 != null && c.multiScaleAODownsample2.HasKernel("MultiScaleVODownsample2")
                     && c.multiScaleAORender != null && c.multiScaleAORender.HasKernel("MultiScaleVORender")
                     && c.multiScaleAOUpsample != null && c.multiScaleAOUpsample.HasKernel("MultiScaleVOUpSample");
            }
            catch { ok = false; }
            _msvoOk = ok ? 1 : 0;
            Plugin.Log.LogInfo("Extra screen-space AO (multi-scale): " + (ok ? "available" : "kernels missing on " + SystemInfo.graphicsDeviceType + " - off"));
            return ok;
        }

        internal static void UpdateFocus()
        {
            if (_dof == null || !Enabled || _layer == null || !_layer.enabled) return;
            if (PhotoMode.Active)
            {
                _dof.enabled.Override(true);
                _dof.focusDistance.Override(PhotoMode.Focus);
                _dof.aperture.Override(2.8f);
                return;
            }
            if (Atmos.Current.underwater)
            {
                // murky water: everything beyond a few blocks blurs, whatever the DoF toggle says
                _dof.enabled.Override(true);
                _dof.focusDistance.Override(2.5f);
                _dof.aperture.Override(2.2f);
                return;
            }
            if (!DofOn) { _dof.enabled.Override(false); return; }
            var cam = Camera.main;
            if (cam == null) return;
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            // blocks (voxel walk) and creatures/models (physics colliders), whichever is nearer
            float target = VoxelDistance(ray.origin, ray.direction, 160f);
            foreach (var h in Physics.RaycastAll(ray, target, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.distance < 0.6f || h.distance >= target) continue;
                var root = h.collider.transform.root;
                if (root.CompareTag("Player") || root == cam.transform.root) continue;
                target = h.distance;
            }
            target = Mathf.Max(target, DofMinDistance);
            _focus = Mathf.Lerp(_focus, target, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 4f));
            _dof.focusDistance.Override(_focus);
            // strength slider -> f-stop (higher = less blur); up close the lens is stopped down further,
            // otherwise looking at your feet blurs the whole world
            float strength = Mathf.Max(0.05f, DofStrength / 100f);
            float fstop = 5.6f / strength * Mathf.Max(1f, 6f / Mathf.Max(0.5f, _focus));
            _dof.aperture.Override(Mathf.Clamp(fstop, 1.4f, 32f));
            _dof.enabled.Override(DofOn && DofStrength > 0);
        }

        // Distance to the first visible block along a ray (Amanatides-Woo voxel traversal through the game world).
        private static float VoxelDistance(Vector3 origin, Vector3 dir, float maxDist)
        {
            var world = TerrainLoader.instance != null ? TerrainLoader.instance.world : null;
            if (world == null) return maxDist;
            int x = Mathf.FloorToInt(origin.x), y = Mathf.FloorToInt(origin.y), z = Mathf.FloorToInt(origin.z);
            int sx = dir.x > 0 ? 1 : -1, sy = dir.y > 0 ? 1 : -1, sz = dir.z > 0 ? 1 : -1;
            float tdx = dir.x != 0 ? Mathf.Abs(1f / dir.x) : float.MaxValue;
            float tdy = dir.y != 0 ? Mathf.Abs(1f / dir.y) : float.MaxValue;
            float tdz = dir.z != 0 ? Mathf.Abs(1f / dir.z) : float.MaxValue;
            float tx = dir.x != 0 ? ((sx > 0 ? (x + 1 - origin.x) : (origin.x - x)) * tdx) : float.MaxValue;
            float ty = dir.y != 0 ? ((sy > 0 ? (y + 1 - origin.y) : (origin.y - y)) * tdy) : float.MaxValue;
            float tz = dir.z != 0 ? ((sz > 0 ? (z + 1 - origin.z) : (origin.z - z)) * tdz) : float.MaxValue;
            float t = 0f;
            for (int i = 0; i < 400 && t < maxDist; i++)
            {
                if (tx < ty && tx < tz) { x += sx; t = tx; tx += tdx; }
                else if (ty < tz) { y += sy; t = ty; ty += tdy; }
                else { z += sz; t = tz; tz += tdz; }
                var b = world[new Blocksters.MathLib.Vector3i(x, y, z)];
                var type = b.type;
                if (type != null && !type.air && !type.liquid && type.visible) return Mathf.Max(0.5f, t);
            }
            return maxDist;
        }

        // Per-frame look: dark-fantasy base grade + whatever the atmosphere asks for right now
        // (night, rain, health, biome, water, hell, lightning). Cheap: only parameter overrides.
        internal static void ApplyDynamic()
        {
            if (_volume == null || !_volume.enabled) return;
            var m = Atmos.Current;

            _bloom.enabled.Override(BloomOn);
            _bloom.intensity.Override(1.3f * BloomPct / 100f * (1f + 1.5f * m.flash));
            _bloom.threshold.Override(1.2f);
            _bloom.softKnee.Override(0.2f);     // was 0.6: everything above ~0.45 (sky, sand, clouds) glowed as haze
            _bloom.diffusion.Override(6.5f);
            _bloom.color.Override(new Color(1f, 0.93f, 0.82f));
            bool dirt = Looks.LensDirtOn && Gfx.Advanced;
            if (dirt) _bloom.dirtTexture.Override(Looks.LensDirt());
            _bloom.dirtIntensity.Override(dirt ? 3f : 0f);

            _grading.enabled.Override(true);
            _grading.gradingMode.Override(GradingMode.HighDefinitionRange);
            _grading.tonemapper.Override(AcesOn ? Tonemapper.ACES : Tonemapper.Neutral);
            _grading.postExposure.Override((AcesOn ? 0.4f : 0f) + m.exposure + 1.6f * m.flash + Tuning.Exposure / 50f);
            _grading.saturation.Override(Mathf.Clamp(Saturation - 100 + m.saturation, -100f, 100f));
            _grading.contrast.Override(Contrast - 100 + m.contrast);
            _grading.temperature.Override(4f + m.temperature + Tuning.Temperature * 0.5f);
            _grading.tint.Override(m.tint + Tuning.Tint * 0.5f);
            _grading.colorFilter.Override(m.filter);
            // cool, slightly crushed shadows on the surface; in Hell warm, lifted shadows
            _grading.lift.Override(Vector4.Lerp(new Vector4(0.97f, 0.99f, 1.05f, -0.015f), new Vector4(1.08f, 0.96f, 0.88f, 0.06f), m.hell) + new Vector4(0f, 0f, 0f, Tuning.Shadows / 400f));
            _grading.gamma.Override(new Vector4(1f, 1f, 1f, 0.14f * m.hell + Tuning.Midtones / 200f));
            _grading.gain.Override(new Vector4(1.04f, 1.0f, 0.94f, Tuning.Highlights / 200f));          // warm highlights
            if (_finish != null)
            {
                _finish.enabled.Override(Gfx.Advanced);
                _finish.sharpness.Override(Tuning.Sharpness / 100f);
                _finish.vibrance.Override(Tuning.Vibrance / 100f);
            }

            // low health: a faint red pulse at the edges
            float pulse = m.lowHealth * (0.75f + 0.25f * Mathf.Sin(Time.time * 3.2f));
            _vignette.enabled.Override(VignetteOn || m.lowHealth > 0.01f || m.water > 0.01f || m.tunnel > 0.01f);
            _vignette.intensity.Override((VignetteOn ? 0.32f : 0f) + m.vignette + 0.2f * pulse + 0.08f * m.critical + 0.42f * m.tunnel);
            _vignette.smoothness.Override(Mathf.Lerp(0.42f, 0.6f, m.tunnel));
            _vignette.roundness.Override(0.9f);
            _vignette.color.Override(Color.Lerp(Color.Lerp(new Color(0.05f, 0.03f, 0.02f), new Color(0.42f, 0.02f, 0.02f), m.lowHealth), Color.black, m.tunnel));

            // share of sunlight that becomes directional: fades with a low sun and under heavy rain clouds
            float sunUp = 0f;
            var dayMgr = DayTimeManager.instance;
            if (dayMgr != null && dayMgr.sunLight != null) sunUp = -dayMgr.sunLight.transform.forward.y;
            float elev = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.02f, 0.22f, sunUp));
            float shadowK = SunShadowsOn ? 0.5f * SunShadowPct / 100f * elev * (1f - 0.7f * Weather.Overcast) * (Atmos.OnSurface ? 1f : 0f) : 0f;
            shadowK = Mathf.Min(shadowK, 0.95f);
            _sunShadows.enabled.Override(false);
            float aoK = SsaoOn ? Mathf.Min(0.85f * AoPct / 100f, 1f) * (1f - 0.55f * Atmos.Current.hell) : 0f;
            float charK = CharShadows.Enabled ? 0.7f : 0f;
            float reflK = Reflections.Enabled || Reflections.WetOn ? Reflections.StrengthPct / 100f : 0f;
            _voxel.reflections.Override(reflK);
            _voxel.waterRefl.Override(Reflections.Enabled ? 1f : 0f);
            _voxel.wetness.Override(Reflections.WetOn ? Reflections.Wetness : 0f);
            float rainK = Weather.ShaderRain && Gfx.Advanced && (Weather.Kind == 0 || Precip.Enabled) ? Weather.RainIntensity * Mathf.Clamp(Weather.DensityPct / 100f, 0f, 1.5f) : 0f;
            _voxel.rain.Override(rainK);
            bool shaftsK = Weather.ShaftsOn && Gfx.Advanced && Atmos.OnSurface && Weather.ShaftPct > 0 && AutoQuality.Level < 1;
            _voxel.shafts.Override(shaftsK ? 1f : 0f);
            _voxel.halfRes.Override(AutoQuality.HalfResLighting || AutoQuality.Level >= 2 ? 1f : 0f);
            bool cloudsK = false;                          // clouds are drawn by CloudRenderer now
            _voxel.clouds.Override(0f);
            _voxel.enabled.Override(shadowK > 0.005f || aoK > 0.005f || charK > 0.005f || FixSeams || reflK > 0.005f || rainK > 0.003f || cloudsK || shaftsK);
            _voxel.fixSeams.Override(FixSeams ? 1f : 0f);
            _voxel.shadowStrength.Override(shadowK);
            _voxel.aoStrength.Override(aoK);
            _voxel.charShadow.Override(charK);
            _voxel.pixelShadows.Override(PixelShadows ? 1f : 0f);
            CharShadowMap.SunK = shadowK;
            CharShadowMap.Hook();

            _shafts.enabled.Override(GodRaysOn && m.godRays > 0.01f);
            _shafts.intensity.Override(0.9f * GodRaysPct / 100f * m.godRays);

            // eye adaptation: bright outdoors after a cave briefly over-exposes, darkness is lifted only a little
            bool ae = Atmos.EyeAdaptation && SystemInfo.supportsComputeShaders;
            _exposure.enabled.Override(ae);
            _exposure.filtering.Override(new Vector2(50f, 95f));
            _exposure.minLuminance.Override(-0.6f);
            _exposure.maxLuminance.Override(1.6f);
            _exposure.keyValue.Override(1f);
            _exposure.eyeAdaptation.Override(EyeAdaptation.Progressive);
            _exposure.speedUp.Override(2.2f);
            _exposure.speedDown.Override(0.8f);

            _grain.enabled.Override(m.grain > 0.001f);
            _grain.intensity.Override(m.grain);
            _grain.size.Override(1.35f);
            _grain.lumContrib.Override(0.55f);
            _grain.colored.Override(false);

            _chroma.enabled.Override(m.chroma > 0.005f);
            _chroma.intensity.Override(m.chroma);

            // heat haze in Hell, slow sway under water
            float heatAmp = 0.0025f * m.heat, waterAmp = 0.004f * m.water;
            bool water = waterAmp > heatAmp;
            _waves.enabled.Override(heatAmp + waterAmp > 0.00005f);
            _waves.amplitude.Override(Mathf.Max(heatAmp, waterAmp));
            _waves.mode.Override(water ? 1f : 0f);
            _waves.frequency.Override(water ? 9f : 38f);
            _waves.speed.Override(water ? 1.2f : 2.4f);
        }

        private static void Report(Camera cam, bool on)
        {
            string s = $"postFX={on} cam={cam.name} hdr={cam.allowHDR} aa={Aa} bloom={BloomOn} aces={AcesOn} ao={SsaoOn} dof={DofOn} motion={MotionOn}";
            if (s != _lastState) { _lastState = s; Plugin.Log.LogInfo(s); }
        }

        private static void UpdateVolume()
        {
            if (_volumeGo == null)
            {
                _volumeGo = new GameObject("BlockStory PostFX Volume") { layer = VolumeLayer };
                Object.DontDestroyOnLoad(_volumeGo);
                var profile = ScriptableObject.CreateInstance<PostProcessProfile>();
                _bloom = profile.AddSettings<Bloom>();
                _grading = profile.AddSettings<ColorGrading>();
                _vignette = profile.AddSettings<Vignette>();
                _ao = profile.AddSettings<AmbientOcclusion>();
                _dof = profile.AddSettings<DepthOfField>();
                _motion = profile.AddSettings<MotionBlur>();
                _shafts = profile.AddSettings<SunShafts>();
                _exposure = profile.AddSettings<AutoExposure>();
                _grain = profile.AddSettings<Grain>();
                _chroma = profile.AddSettings<ChromaticAberration>();
                _waves = profile.AddSettings<ScreenWaves>();
                _sunShadows = profile.AddSettings<SunShadows>();
                _voxel = profile.AddSettings<VoxelLighting>();
                _finish = profile.AddSettings<FinishPass>();
                _volume = _volumeGo.AddComponent<PostProcessVolume>();
                _volume.isGlobal = true;
                _volume.priority = 100f;
                _volume.sharedProfile = profile;
            }
            _volume.enabled = true;

            ApplyDynamic();

            // multi-scale AO needs its compute kernels; on D3D12 they are missing in this build (an exception there
            // stops the whole post stack every frame), so it uses the scalable (pixel shader) AO instead
            bool compute = SystemInfo.supportsComputeShaders && _res.shaders.multiScaleAO != null && _res.shaders.multiScaleAO.isSupported
                           && MsvoKernelsOk();
            // without the multi-scale kernels: no extra AO at all (the scalable AO reads Unity's own depth-normals,
            // which miss the blocks here: light outlines and dark screen edges); the voxel AO still shades the blocks
            _ao.enabled.Override(ScreenAoOn && compute);
            _ao.mode.Override(compute ? AmbientOcclusionMode.MultiScaleVolumetricObscurance : AmbientOcclusionMode.ScalableAmbientObscurance);
            _ao.intensity.Override(compute ? 0.9f : 0.6f);
            _ao.thicknessModifier.Override(1.6f);
            _ao.radius.Override(0.6f);
            _ao.ambientOnly.Override(false);                           // forward rendering: apply to the whole image

            // depth of field with autofocus on what the crosshair points at (focus distance updated every frame)
            _dof.enabled.Override(DofOn);
            _dof.aperture.Override(5.6f);
            _dof.focalLength.Override(40f);
            _dof.kernelSize.Override(KernelSize.Medium);


            _motion.enabled.Override(MotionOn);
            _motion.shutterAngle.Override(160f);
            _motion.sampleCount.Override(8);
        }
    }

    // On Unity 6000.5 PPv2 looks for its effect types only in assemblies Unity itself registered,
    // which does not include Unity.Postprocessing.Runtime.dll loaded by BepInEx. Scan every loaded
    // assembly instead, or no effect (bloom, grading, ...) would ever be found.
    [HarmonyPatch(typeof(RuntimeUtilities), nameof(RuntimeUtilities.GetAllAssemblyTypes))]
    internal static class PPv2AssemblyScanPatch
    {
        private static List<Type> _types;
        private static bool Prefix(ref IEnumerable<Type> __result)
        {
            if (_types == null)
            {
                _types = new List<Type>();
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try { _types.AddRange(a.GetTypes()); }
                    catch (ReflectionTypeLoadException e) { _types.AddRange(e.Types.Where(t => t != null)); }
                    catch { }
                }
            }
            __result = _types;
            return false;
        }
    }
}
