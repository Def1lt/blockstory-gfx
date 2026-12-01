using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

// Builds an AssetBundle with Post Processing Stack v2 resources (shaders, compute shaders, textures)
// for Block Story (Unity 6000.5.6f1, built-in render pipeline, Direct3D 11).
// Also writes a field->asset-name map, so the mod can rebuild PostProcessResources at runtime
// without deserializing a ScriptableObject whose script lives in a mod-loaded assembly.
public static class BuildPPv2
{
    // The DLL in Library/ScriptAssemblies is the *editor* build (references UnityEditor.*), which crashes in the game.
    // Build a tiny Windows player (Mono) and take the player build of Unity.Postprocessing.Runtime.dll from it.
    public static void BuildRuntimeDll()
    {
        Directory.CreateDirectory("Assets/Scenes");
        const string scenePath = "Assets/Scenes/Empty.unity";
        if (!File.Exists(scenePath))
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene, scenePath);
        }
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });

        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scenePath },
            locationPathName = "PlayerBuild/Dummy.exe",
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None,
        });
        Debug.Log("[PPv2] Player build result: " + report.summary.result);
        string dll = "PlayerBuild/Dummy_Data/Managed/Unity.Postprocessing.Runtime.dll";
        Debug.Log("[PPv2] Runtime DLL: " + (File.Exists(dll) ? Path.GetFullPath(dll) + " (" + new FileInfo(dll).Length + " bytes)" : "NOT FOUND"));
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorApplication.Exit(1);
    }

    const string ResPath = "Packages/com.unity.postprocessing/PostProcessing/PostProcessResources.asset";

    public static void Build()
    {
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        // D3D11 + D3D12: the game can be started with -force-d3d12 (compute shaders need their D3D12 variants)
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11, UnityEngine.Rendering.GraphicsDeviceType.Direct3D12 });

        var res = AssetDatabase.LoadAssetAtPath<PostProcessResources>(ResPath);
        if (res == null) { Debug.LogError("[PPv2] PostProcessResources not found"); EditorApplication.Exit(1); return; }

        var assets = new List<string> { ResPath };
        var map = new StringBuilder();
        void Add(string key, Object o)
        {
            if (o == null) { map.AppendLine(key + "|"); return; }
            string p = AssetDatabase.GetAssetPath(o);
            if (!string.IsNullOrEmpty(p) && !assets.Contains(p)) assets.Add(p);
            string name = o is Shader s ? s.name : o.name;
            map.AppendLine(key + "|" + o.GetType().Name + "|" + name);
        }
        foreach (var f in typeof(PostProcessResources.Shaders).GetFields(BindingFlags.Public | BindingFlags.Instance))
            Add("shaders." + f.Name, f.GetValue(res.shaders) as Object);
        foreach (var f in typeof(PostProcessResources.ComputeShaders).GetFields(BindingFlags.Public | BindingFlags.Instance))
            Add("computeShaders." + f.Name, f.GetValue(res.computeShaders) as Object);
        Add("smaaLuts.area", res.smaaLuts.area);
        Add("smaaLuts.search", res.smaaLuts.search);
        for (int i = 0; i < res.blueNoise64.Length; i++) Add("blueNoise64." + i, res.blueNoise64[i]);
        for (int i = 0; i < res.blueNoise256.Length; i++) Add("blueNoise256." + i, res.blueNoise256[i]);

        // our own effects
        assets.Add("Assets/Shaders/SunShafts.shader");
        assets.Add("Assets/Shaders/ScreenWaves.shader");
        foreach (var extra in new[] { "Assets/Shaders/SceneDepth.shader", "Assets/Shaders/SunShadows.shader", "Assets/Shaders/VoxelLighting.shader", "Assets/Shaders/Weather.shader", "Assets/Shaders/CloudsVolume.shader", "Assets/Shaders/RainDrop.shader", "Assets/Shaders/ItemGlow.shader", "Assets/Shaders/Finish.shader", "Assets/Shaders/UIOutline.shader", "Assets/Shaders/Upscale.shader", "Assets/Shaders/MotionVectors.shader" })
        {
            assets.Add(extra);
            var sh = AssetDatabase.LoadAssetAtPath<Shader>(extra);
            Debug.Log("[PPv2] " + extra + ": " + (sh == null ? "MISSING" : sh.name + " errors=" + ShaderUtil.ShaderHasError(sh)));
        }
        // AMD FSR 3.1 upscaler compute shaders (FidelityFX, MIT; Unity port by Nico de Poel)
        foreach (var cs in Directory.GetFiles("Assets/FSR3", "*.compute"))
        {
            string p = cs.Replace('\\', '/');
            assets.Add(p);
            var c = AssetDatabase.LoadAssetAtPath<ComputeShader>(p);
            Debug.Log("[PPv2] " + p + ": " + (c == null ? "MISSING" : c.name + " messages=" + ShaderUtil.GetComputeShaderMessageCount(c)));
        }
        var waves = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/ScreenWaves.shader");
        Debug.Log("[PPv2] ScreenWaves shader: " + (waves == null ? "MISSING" : waves.name + " errors=" + ShaderUtil.ShaderHasError(waves)));
        var shafts = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/SunShafts.shader");
        Debug.Log("[PPv2] SunShafts shader: " + (shafts == null ? "MISSING" : shafts.name + " errors=" + ShaderUtil.ShaderHasError(shafts)));

        Directory.CreateDirectory("Assets/Bundle");
        File.WriteAllText("Assets/Bundle/ppv2_map.txt", map.ToString());
        AssetDatabase.ImportAsset("Assets/Bundle/ppv2_map.txt");
        assets.Add("Assets/Bundle/ppv2_map.txt");

        var build = new AssetBundleBuild { assetBundleName = "blockstory_ppv2", assetNames = assets.ToArray() };
        Directory.CreateDirectory("Build");
        var manifest = BuildPipeline.BuildAssetBundles("Build", new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
        if (manifest == null) { Debug.LogError("[PPv2] Bundle build FAILED"); EditorApplication.Exit(1); return; }
        Debug.Log("[PPv2] Bundle built: " + Path.GetFullPath("Build/blockstory_ppv2") + " (" +
                  new FileInfo("Build/blockstory_ppv2").Length / 1024 + " KB), assets: " + assets.Count);
    }
}
