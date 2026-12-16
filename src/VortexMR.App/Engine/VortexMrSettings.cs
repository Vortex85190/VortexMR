using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using VortexMR.Shared;

namespace VortexMR.App.Engine
{
    public enum GameCaptureSourceMode
    {
        AutoBridge = 0,       // Zero-copy D3D11 Shared Texture (BSIPA / BepInEx / MelonLoader)
        WindowQuadrant4 = 1,  // Native SteamVR 4-Quadrant externalcamera.cfg (zero mod!)
        WindowOverlay2D = 2   // Universal 2D VR game window capture (Unreal, Source 2 / HL:Alyx, etc.)
    }

    public enum KeyingMode
    {
        ChromaKey = 0,
        AiBackgroundRemoval = 1,
        NonePassthrough = 2,
        EmptyRoomSubtraction = 3
    }

    public enum PreviewViewMode
    {
        Composite = 0,
        WebcamOnly = 1,
        AlphaMask = 2,
        ForegroundOnly = 3,
        BackgroundOnly = 4
    }

    public sealed class CameraProfile
    {
        public string Name { get; set; } = "Défaut";
        public float PosX { get; set; } = 0.0f;
        public float PosY { get; set; } = 1.55f;
        public float PosZ { get; set; } = -2.35f;
        public float PitchDeg { get; set; } = 6.0f;
        public float YawDeg { get; set; } = 0.0f;
        public float RollDeg { get; set; } = 0.0f;
        public float VerticalFovDeg { get; set; } = 55.0f;
        public float DepthOffset { get; set; } = 0.0f;
    }

    public sealed class VortexMrSettings
    {
        // Output resolution
        public int OutputWidth { get; set; } = 1280;
        public int OutputHeight { get; set; } = 720;
        public int TargetFps { get; set; } = 60;

        // Webcam
        public int WebcamIndex { get; set; } = 0;
        public bool MirrorWebcam { get; set; } = false;
        public int WebcamDelayMs { get; set; } = 0; // Sync webcam delay vs game (0..300ms)
        public float CropLeft { get; set; } = 0.0f;
        public float CropRight { get; set; } = 0.0f;
        public float CropTop { get; set; } = 0.0f;
        public float CropBottom { get; set; } = 0.0f;

        // Keying / Background Removal
        public KeyingMode KeyingMode { get; set; } = KeyingMode.ChromaKey;
        public float KeyColorR { get; set; } = 0.05f;
        public float KeyColorG { get; set; } = 0.85f;
        public float KeyColorB { get; set; } = 0.10f;
        public float ChromaSimilarity { get; set; } = 0.34f;
        public float ChromaSmoothness { get; set; } = 0.12f;
        public float ChromaDespill { get; set; } = 0.70f;
        public float AiThreshold { get; set; } = 0.45f;
        public float AiSoftness { get; set; } = 0.18f;
        public float FgLumaCutoff { get; set; } = 0.03f;

        // Calibration / Active Camera Pose
        public string ActiveProfileName { get; set; } = "Défaut";
        public CameraProfile ActiveCamera { get; set; } = new CameraProfile();
        public List<CameraProfile> SavedProfiles { get; set; } = new List<CameraProfile>();
        public int CalibrationControllerHand { get; set; } = 1; // 0 = Left, 1 = Right

        // Outputs
        public bool EnableSpout2 { get; set; } = true;
        public string SpoutSenderName { get; set; } = "VortexMR";
        public bool EnableVirtualCamera { get; set; } = false;
        public bool EnableBridgeCapture { get; set; } = true;
        public GameCaptureSourceMode GameCaptureMode { get; set; } = GameCaptureSourceMode.AutoBridge;
        public VrRuntimeKind PreferredVrRuntime { get; set; } = VrRuntimeKind.MetaLink;

        // Custom Beat Saber paths added by user
        public List<string> ExtraBeatSaberPaths { get; set; } = new List<string>();

        public static string SettingsDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VortexMR");

        public static string SettingsPath => Path.Combine(SettingsDir, "settings.json");
        public static string ModelsDir => Path.Combine(SettingsDir, "Models");

        public static VortexMrSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string json = File.ReadAllText(SettingsPath);
                    var loaded = JsonSerializer.Deserialize<VortexMrSettings>(json);
                    if (loaded != null)
                    {
                        loaded.ActiveCamera ??= new CameraProfile();
                        loaded.SavedProfiles ??= new List<CameraProfile>();
                        loaded.ExtraBeatSaberPaths ??= new List<string>();
                        return loaded;
                    }
                }
            }
            catch { }
            return new VortexMrSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(SettingsDir);
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(SettingsPath, json);
            }
            catch { }
        }

        public Vec3 GetCameraPos() => new Vec3(ActiveCamera.PosX, ActiveCamera.PosY, ActiveCamera.PosZ);

        public Quat GetCameraRot() => CameraCalibrationSolver.EulerToQuaternion(
            ActiveCamera.PitchDeg, ActiveCamera.YawDeg, ActiveCamera.RollDeg);
    }
}
