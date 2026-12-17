# Capability Spec: VR Game Bridges & Shared-Memory IPC

**Scope:** `src/VortexMR.Shared/`, `src/VortexMR.Bridge/`, `src/VortexMR.Bridge.BepInEx/`, `src/VortexMR.Bridge.MelonLoader/`

## Requirements (EARS)
- **THE SYSTEM SHALL** compile a single BSIPA bridge DLL (`VortexMR.Bridge.dll`) cleanly against both Beat Saber `1.40.8` (Unity 2022) and Beat Saber `1.47.0` (Unity 6), plus universal `VortexMR.Bridge.BepInEx.dll` and `VortexMR.Bridge.MelonLoader.dll` using compile-time-only stubs never shipped in output.
- **THE SYSTEM SHALL** read HMD pose, Left/Right controller poses, and **Left/Right VR Trigger analog values (`0..1`) & button bitmask** strictly via reflection (`UnityEngine.XR.InputDevices` + `GetDevicesWithCharacteristics` fallback for Meta Link & Virtual Desktop VDXR + legacy `InputTracking` fallback).
- **WHEN** `VortexMR.App` heartbeat is active (`< 4s`), **THE SYSTEM SHALL** render depth-split Background and Foreground cameras anchored to the VR playspace origin and export both textures via zero-copy D3D11 COM shared handles (`D3D11SharedTextureExporter`).
- **WHEN** `VortexMR.App` is closed (`> 4s` timeout), **THE SYSTEM SHALL** skip all MR rendering and texture copies (`0%` extra GPU load).
- **THE SYSTEM SHALL** support launching detected VR games directly on **Meta Quest Link**, **Virtual Desktop (VDXR)**, or **SteamVR** via `XR_RUNTIME_JSON` without requiring SteamVR.
