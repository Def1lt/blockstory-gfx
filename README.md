# BlockStory GFX

A BepInEx mod for Block Story with voxel lighting, shadows, water and weather effects, and in-game benchmarks.

**Alpha 0.0.1** appears as **4.29.6** in BepInEx and benchmark logs.

## Installation

With BepInEx installed and the game closed, download `BlockStory-GFX-0.0.1-alpha.zip` from the [release page](https://github.com/Def1lt/blockstory-gfx/releases/tag/v0.0.1-alpha). Extract it into the Block Story game folder, alongside the existing `BepInEx` directory. The three runtime files belong directly in `BepInEx/plugins`.

## Build on Windows

Install Block Story with BepInEx, the .NET SDK, and Unity 6000.5.6f1 with Windows Build Support (Mono). Run these PowerShell commands from the repository root.

```powershell
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.5.6f1\Editor\Unity.exe'
$project = (Resolve-Path PostFXBuiltin).Path
& $unity -batchmode -quit -projectPath $project -buildTarget Win64 -executeMethod BuildPPv2.BuildRuntimeDll -logFile runtime.log | Out-Null
& $unity -batchmode -quit -projectPath $project -buildTarget Win64 -executeMethod BuildPPv2.Build -logFile shaders.log | Out-Null
dotnet build Mods/BlockStoryGraphics/BlockStoryGraphics.csproj -c Release
```

If your Steam library is on another drive, pass its game path to `dotnet build`, for example `"-p:GameDir=D:\SteamLibrary\steamapps\common\BlockStory"`. Check `shaders.log` for shader errors and the `Bundle built` message.

To install your own build, close the game and copy these files into its `BepInEx/plugins` directory:

- `Mods/BlockStoryGraphics/bin/Release/netstandard2.1/BlockStoryGraphics.dll`
- `PostFXBuiltin/Build/blockstory_ppv2`
- `PostFXBuiltin/PlayerBuild/Dummy_Data/Managed/Unity.Postprocessing.Runtime.dll`

## Benchmarks

Enable **Debug → Effect Status**. For a local test, stand still and press **F5** to measure effect costs at 60 FPS or **F6** to run uncapped.

In a world with the seed `flat`, press **Ctrl+F6** to prepare the test area. **Shift+F5** runs the 32-part tour at 60 FPS. **Shift+F6** runs it uncapped. **Ctrl+Shift+F6** adds per-effect measurements to the uncapped tour.

## Bug reports

[Report a bug](https://github.com/Def1lt/blockstory-gfx/issues/new?template=bug-report.yml) or [browse reported bugs](https://github.com/Def1lt/blockstory-gfx/issues?q=is%3Aissue%20label%3Abug).
