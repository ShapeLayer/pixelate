# Pixelate

![](./.static/logo.png)  

Pixel-dot rendering for Unity 3D scenes.

## Features
- Dynamic low-resolution rendering using `RenderTexture`.
- Pixelated upscale (`FilterMode.Point`).
- Aspect ratio preservation with optional letterboxing/pillarboxing.
- Optional 1px outline post effect (`StrongBlack`, `SoftDark`).
- No external package dependency for core behavior.

## Install (Development)
Clone this repository into your Unity project.

```sh
cd <your-unity-project>/Packages
git clone https://github.com/shapelayer/pixelate.git me.jonghyeon.pixelate
```

## Install (UPM Git)
Use package repository URL in Package Manager:
- `https://github.com/shapelayer/pixelate.git`

## Quick Setup
1. Attach `PixelCamera` to the main camera.
2. Set `Scale Mode` and target resolution.
3. Enable `Point Filtering`.
4. Select outline mode if needed.

## Recommended Start Values
- `Scale Mode`: `FixedVerticalResolution`
- `Target Vertical Resolution`: `180`
- `Keep Aspect Ratio`: `true`
- `Use Screen Aspect`: `true`
- `Point Filtering`: `true`
- `Outline Mode`: `SoftDark`
- `Outline Threshold`: `0.12`
- `Soft Outline Strength`: `0.55`

## Runtime Script
- `Runtime/PixelCamera.cs`

## Shader
- `Runtime/Shaders/PixelOutline.shader`

## Notes
- For stronger pixel look: disable MSAA and HDR on camera.
- Color-difference outline may detect strong texture detail as edges in addition to object silhouettes.
