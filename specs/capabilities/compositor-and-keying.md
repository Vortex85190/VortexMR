# Capability Spec: D3D11 Compositor, Webcam & Cutout Engine

**Scope:** `src/VortexMR.App/Engine/`

## Requirements (EARS)
- **THE SYSTEM SHALL** capture real USB/phone webcams on an `ApartmentState.STA` DirectShow thread (negotiating native 30fps MJPEG when 60fps is unsupported, falling back to MediaFoundation), plus built-in `[Test intégré]` Green Screen / Living Room simulators and Video/Image file playback with configurable millisecond latency ring buffer (`0..300 ms`).
- **THE SYSTEM SHALL** support 4 clear keying modes in HLSL on the GPU:
  1. `ChromaKey`: YCbCr similarity/smoothness + green despill + 1-click preview eyedropper + 4-side crop.
  2. `AiBackgroundRemoval`: GPU DirectML ONNX matting supporting BOTH **RobustVideoMatting (`rvm_mobilenetv3_fp32.onnx`)** full-body recurrent video matting (`src` + `r1i..r4i` + `downsample_ratio` → `pha` + `r1o..r4o`) as the default full-body VR model AND standard single-frame ONNX portrait models (`selfie_segmentation.onnx`, MODNet) with temporal EMA smoothing and Gaussian feathering.
  3. `EmptyRoomSubtraction`: 3-second audible countdown empty-room snapshot + combined chroma/luma diff + `5x5` morphological Open/Close + `7x7` Gaussian feathering.
  4. `NonePassthrough`: raw webcam passthrough.
- **THE SYSTEM SHALL** composite Foreground over Keyed Player over Background on D3D11 and output simultaneously to Native Spout2 (`VortexMR`), Dedicated Borderless OBS Window, and UnityCapture Virtual Camera.
