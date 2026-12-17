# Capability Spec: LIV-Style VR Trigger Calibration & Standalone UI

**Scope:** `src/VortexMR.Shared/CameraCalibrationSolver.cs`, `src/VortexMR.App/MainWindow.xaml*`

## Requirements (EARS)
- **THE SYSTEM SHALL** display a live green/red prerequisite box in Tab 3 (`3. Calibration`) verifying Game Connected + Selected Controller Tracked + Camera Active + Live Trigger Indicator (`Gâchette : Prête / APPUYÉE !`).
- **WHEN** the user starts **Calibration LIV (Gâchette VR — Croix cible)**, **THE SYSTEM SHALL** display a large high-contrast target crosshair (`+`) directly on the live webcam preview across 3 (or 4 for FOV) well-spaced screen positions:
  - Point 1: Center close to camera (`(0.50, 0.50)` — hold controller trigger/ring aligned on the cross ~30–60 cm from webcam lens),
  - Point 2: Far left in playspace (`(0.22, 0.62)`),
  - Point 3: Far right in playspace (`(0.78, 0.38)`),
  - Optional Point 4 (FOV): Top center (`(0.50, 0.24)`).
- **WHEN** the user pulls the selected VR controller Trigger (`>= 0.72` rising edge with `0.85s` debounce) during LIV calibration, **THE SYSTEM SHALL** validate spacing against previous 3D points (`>= 0.28m`, warning if too close instead of corrupting the solve), record the `(WorldPoint, TargetU, TargetV)` correspondence, play an audible confirmation beep, and advance automatically to the next target cross — solving camera pose automatically upon the final trigger pull with ZERO trips back to the mouse!
- **THE SYSTEM SHALL** also provide a **Photo Gelée (Clic souris)** fallback (trigger-captured or 4-second countdown frozen photo) AND allow importing/exporting standard LIV/SteamVR `externalcamera.cfg` camera poses.
- **WHEN** calibration is complete (or live verification is checked), **THE SYSTEM SHALL** render **both** Left (magenta) and Right (cyan) projected virtual controller crosshairs live on the preview so the user immediately sees 1:1 alignment with their physical hands.
- **WHEN** the user changes keying mode, **THE SYSTEM SHALL** automatically switch preview from `Vue : Webcam brute` back to `Vue : Final MR`, and continuously keep `BtnToggleWebcam` synced with `_webcam.IsRunning`.
