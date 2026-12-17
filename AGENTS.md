---
description: Operating manual for AI coding agents working on VortexMR (Universal PCVR Mixed Reality app + BSIPA/BepInEx/MelonLoader GPU Bridges).
---

# AGENTS.md — VortexMR

> **The chat is temporary; `specs/` is permanent.** Treat `specs/` as the single source of truth for requirements, contracts, and acceptance criteria.

## 0. Project Mission (Read First)

**Goal**: Build **VortexMR**, a simpler, lightweight, SteamVR-free alternative to **LIV** for real-world Mixed Reality capture across **all major PCVR games**, including **Beat Saber from its very first version to the latest (`1.0` → `1.47.0+` Unity 6)** as well as *Pistol Whip, Synth Riders, Gorilla Tag, Blade & Sorcery, BONELAB, BONEWORKS, Superhot VR, Half-Life: Alyx, Ragnarock, Job Simulator, Pavlov VR, VTOL VR, H3VR, VRChat*, and more.

- **What matters most**:
  1. **Universal PCVR Compatibility — 100% Usable WITHOUT SteamVR**:
     - **Selectable VR Runtimes (`VrRuntimeManager.cs`)**: **Meta Quest Link / Air Link**, **Virtual Desktop (VDXR)**, and **SteamVR** — launches games directly via `XR_RUNTIME_JSON` (zero UAC prompt, zero SteamVR overhead, plus `-vrmode oculus` fallback for legacy pre-OpenXR games) and optional system OpenXR switch.
     - **Bridges GPU Zéro-Copie DirectX 11**: `VortexMR.Bridge.dll` (BSIPA — Beat Saber `1.0`→`1.47+`), `VortexMR.Bridge.BepInEx.dll` (BepInEx 5), and `VortexMR.Bridge.MelonLoader.dll` (MelonLoader). All three share the exact same pure `UnityEngine.CoreModule` runtime with **ZERO game-specific DLL references** (`Main.dll`, `SiraUtil`, `BSML`, `UnityEngine.XRModule`, etc.) and reflection-based HMD, Controller, and **VR Trigger** reading.
     - **SteamVR 4-Quadrant Native Mode (Zero Mod)** & **Universal 2D Window Capture Mode**.
  2. **Zero VR FPS Loss**:
     - Bridges transfer Background + Foreground purely in VRAM (`D3D11_RESOURCE_MISC_SHARED` + `CopyResource` ~0.05 ms, never `Texture2D.ReadPixels`).
     - When `VortexMR.exe` is closed (heartbeat timeout `> 4s`), bridges idle with **0% extra GPU work**.
  3. **Solo-Friendly LIV-Style Calibration & True Full-Body Cutout**:
     - **LIV-Style VR Trigger 3-Point Calibration** (big on-screen target cross + pull VR controller Trigger to lock each point, zero walking back to the mouse, plus frozen-photo click fallback, `externalcamera.cfg` import, and live dual-controller virtual verification crosshairs).
     - **Green Screen (YCbCr Chroma Key + Despill + 1-click Eyedropper)** AND **No Green Screen**:
       - **Full-Body AI Video Matting (`RobustVideoMatting` `rvm_mobilenetv3_fp32.onnx` recurrent `r1..r4` on GPU DirectML)** — works full-body with VR headset at 2–3m!
       - **Empty-Room Subtraction (3s countdown + morphological Open/Close + Gaussian feathering)**.
     - **3 OBS Outputs**: Native **Spout2 v2.007** (`"VortexMR"`), borderless **Dedicated OBS Window**, and **Virtual Camera** (`UnityCapture`).

## 1. Executable Commands (Run First)

All commands run in Windows PowerShell 5.1 from `C:\Users\megab\VortexMR\`:

```powershell
# Always stop running VortexMR.exe first to avoid MSB3027 file lock, then run full 5-stage suite:
Get-Process VortexMR -ErrorAction SilentlyContinue | Stop-Process -Force
powershell -ExecutionPolicy Bypass -File .\scripts\verify-all.ps1

# Run only the automated hardware GPU test suite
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
| **Hardware Test Suite** | `.NET 9.0-windows` x64 (tests live on AMD Radeon RX 7800 XT D3D11 + DirectML) | `tests\VortexMR.Tests\` |
| **Local Beat Saber Test Targets** | Steam `1.40.8` (Unity `2022.3.33f1`) & BSManager `1.47.0` (Unity `6000.3.19f1`) | `D:\steam\steamapps\common\Beat Saber` & `D:\BSManager\BSInstances\1.47.0` |
| **User Config & AI Models** | JSON settings, camera profiles, downloaded `.onnx` models (`rvm_mobilenetv3_fp32.onnx`) | `%APPDATA%\VortexMR\` |

## 3. Repository Map

```text
VortexMR/
├── AGENTS.md                                    # Always-on agent guide
├── LICENSE                                      # Proprietary All-Rights-Reserved (no source redistribution)
├── README.md                                    # User guide (4-step setup, LIV trigger calibration, OBS guide)
├── specs/
│   ├── CONSTITUTION.md                          # Non-negotiable architectural invariants
│   ├── ARCHITECTURE.md                          # Pipeline & IPC binary contract
│   ├── capabilities/                            # Living EARS specs (bridges-and-ipc, compositor-and-keying, calibration-and-ui)
│   └── changes/                                 # Active & archived SDD change proposals
├── .agents/rules/                               # Domain pitfalls (DirectShow STA, RVM recurrent states, mirrored UV)
├── scripts/
│   └── verify-all.ps1                           # Full 5-stage build + hardware GPU test runner
├── src/
│   ├── VortexMR.Shared/                         # IPC shared memory, 3/4-pt PnP solver, Steam/BSManager/Oculus game locator
│   ├── VortexMR.Bridge/                         # BSIPA Bridge + D3D11 COM exporter + UniversalXrTracker (pose + VR trigger)
│   ├── VortexMR.Bridge.BepInEx/                 # Universal BepInEx 5 Unity VR Bridge
│   ├── VortexMR.Bridge.MelonLoader/             # Universal MelonLoader Unity VR Bridge
│   ├── Stubs/                                   # Compile-time-only BepInEx & MelonLoader ref stubs (never shipped)
│   └── VortexMR.App/                            # WPF UI + Engine/ (D3D11 Compositor, Webcam, DirectML RVM AI, Spout2, UnityCapture)
└── tests/
    └── VortexMR.Tests/                          # Live GPU D3D11 COM, HLSL, RVM DirectML, PnP, Spout2, IPC & Locator tests
```

## 4. Behavioral Boundaries (Always / Ask First / Never)

### ALWAYS
- Read the matching capability spec in `specs/capabilities/` before changing behavior, and update specs alongside code changes so specs never drift.
- Stop any running `VortexMR.exe` before building, then run `.\scripts\verify-all.ps1` after every code change to verify **0 errors / 0 warnings** across all 5 stages and all hardware GPU tests.
- Keep `VortexMrIpcState` strictly blittable (`StructLayout(LayoutKind.Sequential, Pack = 8)`), keep Game-written vs App-written field writes isolated, and append new fields strictly at the end for binary backwards compatibility.
- Keep all 3 compiled Bridge DLLs self-contained and copied next to `VortexMR.exe` on build.
- Keep the built-in test simulators (`[Test intégré]` Green Screen / Living Room + Video/Image playback) working.

### ASK FIRST
- Before breaking `VortexMrIpcState.ProtocolVersion` compatibility between older deployed Bridge DLLs and `VortexMR.exe`.
- Before changing repository visibility away from private or changing the proprietary `LICENSE`.
- Before introducing any required external native C++ DLL or Windows driver installation.

### NEVER
- Never reference Beat Saber internal assemblies (`Main.dll`, `HMLib.dll`, `SiraUtil.dll`, `BSML.dll`, `UnityEngine.XRModule.dll`) inside any `VortexMR.Bridge*` project — XR tracking and trigger inputs MUST stay reflection-based.
- Never use `Texture2D.ReadPixels` inside any VR game Bridge.
- Never ship `BepInEx.dll` or `MelonLoader.dll` stub assemblies.
- Never commit `bin/`, `obj/`, `dist/`, or downloaded `.onnx` model files.

## 5. Spec-Driven Development (SDD) Loop

For non-trivial features:
1. **Specify**: Create `specs/changes/<slug>/` (`proposal.md`, `delta-spec.md`, `tasks.md`) with EARS acceptance criteria.
2. **Implement**: Follow `.agents/rules/vortexmr-pitfalls.md` and `specs/CONSTITUTION.md`.
3. **Verify**: Run `.\scripts\verify-all.ps1` and validate live on GPU hardware.
4. **Reconcile**: Merge deltas into `specs/capabilities/*.md` and move change folder into `specs/changes/archive/`.

## 6. Git Workflow & Commit Standards

- Use atomic conventional commits: `feat(bridge): ...`, `feat(ai): ...`, `feat(calibration): ...`, `fix(ui): ...`, `docs(spec): ...`.
- Always run `.\scripts\verify-all.ps1` before committing.
- Repository stays **PRIVATE** on GitHub under the proprietary All-Rights-Reserved `LICENSE`.
