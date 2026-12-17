# The Notorious B.L.O.B. (Desktop LavaLamp)

A Windows live wallpaper with soft, merging wax blobs, glass reflections and adjustable background opacity. The tray app controls color, shape, texture, speed, pooling and cursor response. You can also use local images on the blobs.

## Run

Extract the Windows x64 release ZIP and launch `LavaLamp.exe`. Requires the **.NET 8 Desktop Runtime (x64)** and an OpenGL 3.3-capable graphics driver. If another copy is running, exit it from its tray icon before trying a different build.

Settings and imported images stay on your device. They are not included in this repository or the release ZIP.

## Build from source

Install the .NET 8 SDK and Visual Studio 2022 C++ build tools. In an **x64 Native Tools Command Prompt for VS 2022**, run from the repository root:

```cmd
mkdir bin\NativeComposition
cl /nologo /std:c++17 /O2 /MT /LD /EHsc /Fo:bin\NativeComposition\NativeComposition.obj /Fe:bin\NativeComposition\LavaComposition.dll NativeComposition.cpp /link d3d11.lib dxgi.lib dcomp.lib
dotnet build LavaLamp.csproj -c Release
```

Building the native DLL enables smooth transparent blending on supported Windows desktops.
