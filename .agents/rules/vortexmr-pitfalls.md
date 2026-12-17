---
description: Domain-specific Windows WPF, Direct3D11, DirectShow, ONNX DirectML, and Unity Bridge pitfalls for VortexMR.
---

# VortexMR Pitfalls (Do Not Regress)

1. **Running `VortexMR.exe` Locks Build Output (`MSB3027`)**: Always stop `VortexMR` (`Get-Process VortexMR -ErrorAction SilentlyContinue | Stop-Process -Force`) before running `dotnet build` or `.\scripts\verify-all.ps1`.
2. **DirectShow Webcams Require `ApartmentState.STA` & 30fps Fallback**: Cheap USB 2.0 webcams (e.g. Alcor Micro `PC Camera`) only stream `30 fps MJPEG` and fail silently if opened from an MTA thread or forced to 60 fps. Keep STA thread + explicit 30fps negotiation.
3. **OBS Studio Exclusive Webcam Lock**: If OBS has a `dshow_input` source bound to the same physical webcam without `deactivate_when_not_showing`, DirectShow/MSMF returns `0xC00D3704` (`busy`). Always report clear actionable guidance.
4. **RVM ONNX Recurrent State Reset**: When switching camera resolution, changing sources, or loading `rvm_mobilenetv3_fp32.onnx`, reset recurrent hidden tensors `r1..r4` to zero `[1, 1, 1, 1]` float tensors so stale dimensions never crash `InferenceSession.Run`.
5. **Mirrored Webcam Calibration Coordinate Mapping**: When `MirrorWebcam` is enabled, screen visual U `(0..1)` is flipped relative to raw camera U (`camU = 1 - dispU`). Always convert target crosshairs and mouse clicks consistently into raw camera U before feeding `CameraCalibrationSolver.Solve`, and convert back to display U when projecting verification crosshairs.
6. **Zero Hard Unity XR References in Bridges**: Never reference `UnityEngine.XRModule.dll` in `VortexMR.Bridge*` — always use reflection in `UniversalXrTracker.cs` so Beat Saber `1.0` through `1.47+` (Unity 6) runs from one DLL.
