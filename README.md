<div align="center">

![The Notorious B.L.O.B. (Desktop LavaLamp) — animated lava lamp wallpaper for Windows](docs/banner.svg)

# The Notorious B.L.O.B. (Desktop LavaLamp)

**A lava lamp for your Windows desktop.** Watch warm wax rise, pool at the top, and drift back down. Give it a nudge with your cursor or put your own images on the blobs.

[**Download Windows x64 ZIP**](https://github.com/emmjayh/the-notorious-blob/releases/latest/download/LavaLamp-Windows-x64-Smooth-Transparency.zip) · [Release notes](https://github.com/emmjayh/the-notorious-blob/releases/latest)

</div>

## Quick start

1. Install the **.NET 8 Desktop Runtime (x64)** if it's not already installed. Your graphics driver needs to support OpenGL 3.3.
2. Download and **extract the entire ZIP**, then run `LavaLamp.exe`.
3. Open **Settings** from the tray icon. If you're switching builds, exit the previous one from its tray first.

## Make it yours

| Control | What it changes |
| --- | --- |
| **Wax** | Color, blob count and shape, textures, gooeyness, and images projected onto the blobs |
| **Motion** | Speed, mouse response, top pooling, and whether blobs merge; mouse movement can push or slice the wax |
| **Glass** | Independent shine and smooth background opacity. Set opacity to 0% to keep your existing wallpaper behind the wax |
| **Performance** | Frame-rate and render-scale controls so you can trade detail for GPU headroom |

The wallpaper responds to display rotation. Settings and imported images stay on your computer; no upload is required to texture your blobs. Your original image files aren't modified.

## Build from source

Install the **.NET 8 SDK** and **Visual Studio 2022 C++ build tools**. Open the **x64 Native Tools Command Prompt for VS 2022** and run this from the repository root:

```cmd
mkdir bin\NativeComposition
cl /nologo /std:c++17 /O2 /MT /LD /EHsc /Fo:bin\NativeComposition\NativeComposition.obj /Fe:bin\NativeComposition\LavaComposition.dll NativeComposition.cpp /link d3d11.lib dxgi.lib dcomp.lib
dotnet build LavaLamp.csproj -c Release
```

The native DLL provides smooth desktop alpha blending on supported Windows setups. The Windows x64 release ZIP already includes it.
