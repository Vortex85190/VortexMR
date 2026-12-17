# Change Proposal: LIV-Style VR Trigger Calibration + RVM Full-Body GPU Matting

**Date:** 2026-12-17  
**Status:** In Progress  
**Inspired by:** LIV 3-Point VR Trigger calibration UX, `PeterL1n/RobustVideoMatting` (`rvm_mobilenetv3_fp32.onnx`), and `royshil/obs-backgroundremoval`.

## Goals
1. Stream Left/Right VR Controller Trigger analog values (`0..1`) & button bitmask via reflection in `UniversalXrTracker.cs` + binary-compatible appended fields in `VortexMrIpcState`.
2. Upgrade Tab 3 (`3. Calibration`) with **LIV-Style Target Cross + VR Trigger 3-Point Calibration** (big bright on-screen `+` target at Point 1 close center -> Point 2 far left -> Point 3 far right -> optional Point 4 top center; pull VR Trigger to lock each point with spacing guard & audio feedback; zero trips back to the mouse!), plus Frozen-Photo Mouse Click fallback, LIV `externalcamera.cfg` 1-click import, and live dual-controller (Left + Right) virtual crosshairs!
3. Upgrade `AiBackgroundRemover.cs` to use **RobustVideoMatting (`rvm_mobilenetv3_fp32.onnx`)** full-body recurrent video matting (`src` + `r1i..r4i` + `downsample_ratio` -> `pha` + `r1o..r4o`) on GPU DirectML as the default no-green-screen AI model (while keeping backwards compatibility with single-frame portrait `.onnx` models).
4. Add proprietary All-Rights-Reserved `LICENSE` forbidding source-code retransmission and push to a private GitHub repository (`VortexMR`).
