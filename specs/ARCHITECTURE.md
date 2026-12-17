# VortexMR Architecture

## End-to-End Pipeline

```text
[PCVR Game: Beat Saber 1.0..1.47+ / Unity / SteamVR / Unreal]
   │
   ├─► Mode A (Recommended): VortexMR.Bridge(.BepInEx/.MelonLoader).dll
   │     ├─ Depth-split Background & Foreground D3D11 RenderTextures (VRAM shared handles)
   │     ├─ UniversalXrTracker (Reflection): HMD + Left/Right Controller poses + VR Trigger state
   │     └─ Zero-GC MemoryMappedFile ("Local\VortexMR_IPC_v1", 4096 bytes)
   │
   ├─► Mode B (Zero Mod): SteamVR 4-Quadrant externalcamera.cfg (HLSL GPU split)
   └─► Mode C (Universal): 2D VR Game Window Capture (PrintWindow/GDI -> D3D11)
           │
           ▼
[VortexMR.App (WPF .NET 9 x64 + Direct3D 11 HLSL Compositor)]
   ├─ Webcam / Phone / Test Simulator / Video File (STA DirectShow 30fps MJPEG / OpenCV + Latency Ring Buffer)
   ├─ Cutout Engine:
   │    ├─ Chroma Key GPU (YCbCr similarity/smoothness + Despill + 1-click Eyedropper)
   │    ├─ Full-Body AI Video Matting (ONNX DirectML GPU: RVM MobileNetV3 recurrent r1..r4 + single-frame fallback)
   │    └─ Empty-Room Subtraction (3s countdown snapshot + 5x5 morph Open/Close + 7x7 Gaussian)
   ├─ Calibration Engine:
   │    ├─ LIV-Style 3-Point Target Cross + VR Trigger (1 person, zero mouse walking)
   │    ├─ Frozen-Photo Click Fallback (VR Trigger or 4s countdown -> click on frozen photo)
   │    ├─ Multi-Start Levenberg-Marquardt PnP Solver (3-pt pose / 4-pt pose+FOV)
   │    └─ Live Dual-Controller Virtual Verification Crosshairs (Left + Right)
   └─ OBS Outputs:
        ├─ Native Spout2 v2.007 Zero-Copy GPU ("VortexMR")
        ├─ Dedicated Borderless 16:9 OBS Window (F11)
        └─ UnityCapture Shared-Memory Virtual Camera
```

## IPC Layout (`Local\VortexMR_IPC_v1`)
- Fixed `4096`-byte MemoryMappedFile backed by `VortexMrIpcState` (`StructLayout(Sequential, Pack = 8)`).
- **Header (`0..7`)**: `Magic = 0x564D5231 ("VMR1")`, `Version = 1`.
- **Game -> App**: Heartbeat, FrameIndex, PID, Dimensions, ActiveFlag, `BgSharedHandle`, `FgSharedHandle`, `CurrentPlayerDepth`, Left/Right valid flags, HMD + Controller poses, fixed 32-byte ASCII `GameVersion`, plus appended tail fields `LeftTriggerValue`, `RightTriggerValue`, `ControllerButtonsMask`.
- **App -> Game**: Heartbeat, DesiredWidth/Height, EnableCapture, CameraAttachedToRig, CameraPosition/Rotation, VerticalFov, DepthOffset, NearClip/FarClip, UseChromaForeground.
