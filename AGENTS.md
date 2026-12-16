---
description: Operating manual for AI coding agents working on VortexMR (Universal PCVR Mixed Reality app + BSIPA/BepInEx/MelonLoader GPU Bridges).
---

# AGENTS.md — VortexMR

## 0. Project Mission (Read First)

**Goal**: Build **VortexMR**, a simpler, lightweight, open-source alternative to **LIV** for real-world Mixed Reality capture across **all major PCVR games**, including **Beat Saber from its very first version to the latest (`1.0` → `1.47.0+` Unity 6)** as well as *Pistol Whip, Synth Riders, Gorilla Tag, Blade & Sorcery, BONELAB, BONEWORKS, Superhot VR, Half-Life: Alyx, Ragnarock, Job Simulator, Pavlov VR, VTOL VR, H3VR, VRChat*, and more.

- **What matters most**:
  1. **Universal PCVR Compatibility — 100% Usable WITHOUT SteamVR**:
     - **Selectable VR Runtimes (`VrRuntimeManager.cs`)**: **Meta Quest Link / Air Link**, **Virtual Desktop (VDXR)**, and **SteamVR** — launches games directly via `XR_RUNTIME_JSON` (zero UAC prompt, zero SteamVR overhead, plus `-vrmode oculus` fallback for legacy pre-OpenXR games) and optional system OpenXR switch.
     - **Bridges GPU Zéro-Copie DirectX 11**: `VortexMR.Bridge.dll` (BSIPA — Beat Saber `1.0`→`1.47+`), `VortexMR.Bridge.BepInEx.dll` (BepInEx 5), and `VortexMR.Bridge.MelonLoader.dll` (MelonLoader). All three share the exact same pure `UnityEngine.CoreModule` runtime with **ZERO game-specific DLL references** (`Main.dll`, `SiraUtil`, `BSML`, etc.) and OpenXR/Oculus/VDXR controller tracking via `InputDevices.GetDevicesWithCharacteristics` fallback.
     - **SteamVR 4-Quadrant Native Mode (Zero Mod)**: auto-generates `externalcamera.cfg` and splits Top-Left FG + Top-Right Alpha + Bottom-Left BG directly in HLSL on the GPU.
     - **Universal 2D Window Capture Mode**: captures any PCVR game window (Unreal Engine, Source 2 / Half-Life: Alyx, etc.) behind the keyed player.
  2. **Zero VR FPS Loss**:
     - Bridges transfer Background + Foreground purely in VRAM (`D3D11_RESOURCE_MISC_SHARED` + `CopyResource` ~0.05 ms, never `Texture2D.ReadPixels`).
     - When `VortexMR.exe` is closed (heartbeat timeout `> 4s`), bridges idle with **0% extra GPU work**.
  3. **Simple, Complete Standalone Windows UX**:
     - Guided **3-Point PnP Calibration** (4-Point for FOV) with zero extra hardware trackers + live manual fine-tuning sliders + camera profiles.
     - **Green Screen (YCbCr Chroma Key + Despill + 1-click Eyedropper)** AND **No Green Screen (ONNX DirectML GPU AI + offline Empty-Room Diff)**.
     - **Built-in Test Simulators** (`[TEST] Fond Vert`, `[TEST] Salon IA`, and `Vidéo / Image...` playback) so every feature can be tested without a physical webcam or green screen.
     - **3 OBS Outputs**: Native **Spout2 v2.007** (`"VortexMR"`), borderless **Dedicated OBS Window**, and **Virtual Camera** (`UnityCapture` shared memory).

## 1. Executable Commands (Run First)

All commands run in Windows PowerShell 5.1 from `C:\Users\megab\VortexMR\`:

```powershell
# Full verification: builds BSIPA Bridge (on BS 1.40.8 Unity 2022 + BS 1.47.0 Unity 6),
# BepInEx Bridge, MelonLoader Bridge, VortexMR.App, verifies DLL bundling, and runs all hardware GPU tests!
powershell -ExecutionPolicy Bypass -File .\scripts\verify-all.ps1

# Run only the automated test suite (IPC, 3/4-pt PnP, VR game discovery, HLSL, live D3D11 COM vtable, Spout2)
dotnet run --project .\tests\VortexMR.Tests\VortexMR.Tests.csproj -c Release

# Launch VortexMR desktop app
.\Launch_VortexMR.bat
```

## 2. Pinned Tech Stack & Machine Paths

| Component | Target / Stack | Path |
| :--- | :--- | :--- |
| **Shared IPC & Math** | `.NET Standard 2.0`, blittable `VortexMrIpcState`, Levenberg-Marquardt PnP solver, `VrGameLocator` | `src\VortexMR.Shared\` |
| **BSIPA Bridge (Beat Saber)** | `.NET Framework 4.7.2`, C# 9, `UnityEngine.CoreModule` + `IPA.Loader` ONLY | `src\VortexMR.Bridge\` |
| **BepInEx 5 Bridge** | `.NET Framework 4.7.2`, compiles against ref-only `BepInEx.Stub` (`Private=false`) | `src\VortexMR.Bridge.BepInEx\` |
| **MelonLoader Bridge** | `.NET Framework 4.7.2`, compiles against ref-only `MelonLoader.Stub` (`Private=false`) | `src\VortexMR.Bridge.MelonLoader\` |
| **Desktop Compositor App** | `.NET 9.0-windows` (WPF x64), `Vortice.Direct3D11/DXGI/D3DCompiler`, `OpenCvSharp4`, `Microsoft.ML.OnnxRuntime.DirectML` | `src\VortexMR.App\` |
| **Hardware Test Suite** | `.NET 9.0-windows` x64 (tests live on AMD Radeon RX 7800 XT D3D11) | `tests\VortexMR.Tests\` |
| **Local Beat Saber Test Targets** | Steam `1.40.8` (Unity `2022.3.33f1`) & BSManager `1.47.0` (Unity `6000.3.19f1`) | `D:\steam\steamapps\common\Beat Saber` & `D:\BSManager\BSInstances\1.47.0` |
| **User Config & AI Models** | JSON settings, camera profiles, downloaded `.onnx` segmentation models | `%APPDATA%\VortexMR\` |

## 3. Repository Map

```text
VortexMR/
├── AGENTS.md                                    # This file (always-on agent guide)
├── README.md                                    # User guide (4-step setup + OBS guide)
├── VortexMR.slnx                                # .NET solution
├── Launch_VortexMR.bat                          # 1-click launcher
├── scripts/
│   └── verify-all.ps1                           # Full 5-stage build + hardware GPU test runner
├── src/
│   ├── VortexMR.Shared/                         # IPC shared memory, 3-pt PnP solver, Steam/BSManager/Oculus game locator
│   ├── VortexMR.Bridge/                         # BSIPA Bridge + D3D11 COM shared texture exporter + UniversalXrTracker
│   ├── VortexMR.Bridge.BepInEx/                 # Universal BepInEx 5 Unity VR Bridge
│   ├── VortexMR.Bridge.MelonLoader/             # Universal MelonLoader Unity VR Bridge
│   ├── Stubs/                                   # Compile-time-only BepInEx & MelonLoader ref stubs (never shipped)
│   └── VortexMR.App/                            # WPF UI + Engine/ (D3D11 Compositor, Webcam/Simulators, DirectML AI, Spout2, UnityCapture, WindowCapture)
└── tests/
    └── VortexMR.Tests/                          # Live GPU D3D11 COM vtable, HLSL, PnP, Spout2, IPC & Locator tests
```

## 4. Behavioral Boundaries (Always / Ask First / Never)

### ALWAYS
- Run `.\scripts\verify-all.ps1` after every code change to verify **0 errors / 0 warnings** across BS `1.40.8` (Unity 2022), BS `1.47.0` (Unity 6), BepInEx Bridge, MelonLoader Bridge, `VortexMR.App`, and all hardware GPU tests.
- Keep `VortexMrIpcState` strictly blittable (`StructLayout(LayoutKind.Sequential, Pack = 8)`) and keep Game-written vs App-written field writes isolated (`WriteGameSection` vs `WriteAppSection`) so concurrent processes never clobber each other.
- Keep all 3 compiled Bridge DLLs (`VortexMR.Bridge.dll`, `VortexMR.Bridge.BepInEx.dll`, `VortexMR.Bridge.MelonLoader.dll`) self-contained (zero `Libs/` dependency) and copied next to `VortexMR.exe` on build.
- Keep the built-in test simulators (`[TEST]` Green Screen / Living Room + Video/Image file playback) working so features remain testable without physical cameras.

### ASK FIRST
- Before breaking `VortexMrIpcState.ProtocolVersion` compatibility between older deployed Bridge DLLs and `VortexMR.exe`.
- Before introducing any external native C++ DLL dependency or required Windows driver installation.
- Before modifying files inside a user's live VR game installation folders automatically without explicit user action.

### NEVER
- Never reference Beat Saber internal assemblies (`Main.dll`, `HMLib.dll`, `SiraUtil.dll`, `BSML.dll`, `UnityEngine.XRModule.dll`) inside any `VortexMR.Bridge*` project — XR tracking MUST stay reflection-based for Unity 2018 → Unity 6 compatibility.
- Never use `Texture2D.ReadPixels` inside the VR game Bridge (always use zero-copy `D3D11SharedTextureExporter`).
- Never ship `BepInEx.dll` or `MelonLoader.dll` stub assemblies into `VortexMR.App` output or any game folder.
- Never commit `bin/`, `obj/`, `dist/`, or user `.onnx` model downloads.

## 5. Git Workflow & Commit Standards

- Use atomic conventional commits: `feat(bridge): ...`, `feat(compositor): ...`, `feat(ui): ...`, `fix(calibration): ...`, `docs: ...`.
- Always run `.\scripts\verify-all.ps1` before committing.
