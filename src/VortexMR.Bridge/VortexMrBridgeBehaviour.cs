using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using VortexMR.Shared;

namespace VortexMR.Bridge
{
    /// <summary>
    /// Persistent Unity MonoBehaviour running inside Beat Saber (any version 1.0 -> 1.47.0+ Unity 6).
    /// When VortexMR.App is connected, spawns lightweight depth-split Background + Foreground cameras
    /// anchored to the VR playspace and exports both RenderTextures via zero-copy D3D11 Shared Handles.
    /// When VortexMR.App is closed, idles completely with 0% extra GPU usage!
    /// </summary>
    public sealed class VortexMrBridgeBehaviour : MonoBehaviour
    {
        private const long AppTimeoutTicks = TimeSpan.TicksPerSecond * 4;

        private VortexMrIpcChannel _ipc;
        private D3D11SharedTextureExporter _bgExporter;
        private D3D11SharedTextureExporter _fgExporter;
        private UniversalXrTracker _xrTracker;

        private Camera _bgCam;
        private Camera _fgCam;
        private RenderTexture _bgRt;
        private RenderTexture _fgRt;
        private int _currentWidth;
        private int _currentHeight;

        private Camera _cachedMainCam;
        private float _mainCamSearchTimer;
        private long _frameIndex;
        private int _pid;
        public static Action<string> OnLogError;
        private string _gameVersion = "Unknown";

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            _pid = Process.GetCurrentProcess().Id;
            _gameVersion = DetectGameNameAndVersion();
            _xrTracker = new UniversalXrTracker();
            _bgExporter = new D3D11SharedTextureExporter();
            _fgExporter = new D3D11SharedTextureExporter();

            try
            {
                _ipc = new VortexMrIpcChannel(initializeDefaults: true);
            }
            catch (Exception ex)
            {
                OnLogError?.Invoke($"VortexMR IPC init error: {ex.Message}");
            }

            CreateMrCameras();
        }

        private void CreateMrCameras()
        {
            var bgGo = new GameObject("[VortexMR] BackgroundCamera");
            bgGo.transform.SetParent(transform, false);
            _bgCam = bgGo.AddComponent<Camera>();
            _bgCam.enabled = false;
            _bgCam.stereoTargetEye = StereoTargetEyeMask.None;
            _bgCam.allowMSAA = false;

            var fgGo = new GameObject("[VortexMR] ForegroundCamera");
            fgGo.transform.SetParent(transform, false);
            _fgCam = fgGo.AddComponent<Camera>();
            _fgCam.enabled = false;
            _fgCam.stereoTargetEye = StereoTargetEyeMask.None;
            _fgCam.allowMSAA = false;
            _fgCam.clearFlags = CameraClearFlags.SolidColor;
            _fgCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
        }

        private void EnsureRenderTargets(int width, int height)
        {
            width = Mathf.Clamp(width, 320, 3840);
            height = Mathf.Clamp(height, 180, 2160);
            if (_bgRt != null && _fgRt != null && _currentWidth == width && _currentHeight == height)
                return;

            ReleaseRenderTargets();

            _bgRt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            _bgRt.antiAliasing = 1;
            _bgRt.Create();

            _fgRt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            _fgRt.antiAliasing = 1;
            _fgRt.Create();

            _bgCam.targetTexture = _bgRt;
            _fgCam.targetTexture = _fgRt;
            _currentWidth = width;
            _currentHeight = height;
        }

        private void ReleaseRenderTargets()
        {
            if (_bgCam != null) _bgCam.targetTexture = null;
            if (_fgCam != null) _fgCam.targetTexture = null;
            if (_bgRt != null) { _bgRt.Release(); Destroy(_bgRt); _bgRt = null; }
            if (_fgRt != null) { _fgRt.Release(); Destroy(_fgRt); _fgRt = null; }
            _currentWidth = 0;
            _currentHeight = 0;
        }

        private void LateUpdate()
        {
            if (_ipc == null) return;

            long nowTicks = DateTime.UtcNow.Ticks;
            _ipc.Read(out var state);

            // Find active VR main camera periodically (handles menu <-> song scene transitions across all BS versions)
            _mainCamSearchTimer -= Time.unscaledDeltaTime;
            if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled || _mainCamSearchTimer <= 0f)
            {
                _cachedMainCam = FindActiveVrCamera();
                _mainCamSearchTimer = 0.75f;
            }

            // Read HMD & Controller poses in VR Playspace coordinates
            Vector3 hmdPos = Vector3.zero;
            Quaternion hmdRot = Quaternion.identity;
            bool hmdOk = _xrTracker.TryGetNodePose(0, out hmdPos, out hmdRot);
            if (!hmdOk && _cachedMainCam != null)
            {
                hmdPos = _cachedMainCam.transform.localPosition;
                hmdRot = _cachedMainCam.transform.localRotation;
            }

            bool leftOk = _xrTracker.TryGetNodePoseAndTrigger(1, out Vector3 leftPos, out Quaternion leftRot, out float leftTrig, out bool leftTrigBtn, out bool leftGripBtn);
            bool rightOk = _xrTracker.TryGetNodePoseAndTrigger(2, out Vector3 rightPos, out Quaternion rightRot, out float rightTrig, out bool rightTrigBtn, out bool rightGripBtn);
            int btnMask = (leftTrigBtn ? 1 : 0) | (rightTrigBtn ? 2 : 0) | (leftGripBtn ? 4 : 0) | (rightGripBtn ? 8 : 0);

            bool appAlive = (nowTicks - state.AppHeartbeatTicks) < AppTimeoutTicks && state.AppHeartbeatTicks > 0;
            bool shouldRender = appAlive && state.EnableCapture != 0 && _cachedMainCam != null;

            float playerDepth = 2.0f;

            if (shouldRender)
            {
                int targetW = state.DesiredWidth >= 320 ? state.DesiredWidth : 1280;
                int targetH = state.DesiredHeight >= 180 ? state.DesiredHeight : 720;
                EnsureRenderTargets(targetW, targetH);

                // Compute world pose of the calibrated tripod MR camera relative to Beat Saber's VR playspace origin
                Transform rigOrigin = _cachedMainCam.transform.parent;
                Vector3 localCamPos = new Vector3(state.CameraPosition.X, state.CameraPosition.Y, state.CameraPosition.Z);
                Quaternion localCamRot = new Quaternion(state.CameraRotation.X, state.CameraRotation.Y, state.CameraRotation.Z, state.CameraRotation.W);
                if (localCamRot.x == 0f && localCamRot.y == 0f && localCamRot.z == 0f && localCamRot.w == 0f)
                    localCamRot = Quaternion.identity;

                Vector3 worldCamPos = rigOrigin != null ? rigOrigin.TransformPoint(localCamPos) : localCamPos;
                Quaternion worldCamRot = rigOrigin != null ? (rigOrigin.rotation * localCamRot) : localCamRot;
                Vector3 worldHmdPos = _cachedMainCam.transform.position;

                float vFov = Mathf.Clamp(state.CameraVerticalFov > 5f ? state.CameraVerticalFov : 55f, 20f, 110f);
                float nearClip = Mathf.Clamp(state.NearClip > 0.005f ? state.NearClip : 0.05f, 0.01f, 0.5f);
                float farClip = Mathf.Clamp(state.FarClip > 5f ? state.FarClip : 1000f, 10f, 5000f);

                // Depth split plane right at the player's HMD depth along the MR camera forward vector (+ user DepthOffset)
                Vector3 camFwd = worldCamRot * Vector3.forward;
                float rawDepth = Vector3.Dot(worldHmdPos - worldCamPos, camFwd) + state.DepthOffset;
                playerDepth = Mathf.Clamp(rawDepth, nearClip + 0.10f, farClip - 1.0f);

                // 1. Render Background (everything behind the player)
                _bgCam.transform.SetPositionAndRotation(worldCamPos, worldCamRot);
                _bgCam.fieldOfView = vFov;
                _bgCam.cullingMask = _cachedMainCam.cullingMask;
                _bgCam.clearFlags = _cachedMainCam.clearFlags;
                _bgCam.backgroundColor = _cachedMainCam.backgroundColor;
                _bgCam.allowHDR = _cachedMainCam.allowHDR;
                _bgCam.nearClipPlane = playerDepth;
                _bgCam.farClipPlane = farClip;
                _bgCam.Render();

                // 2. Render Foreground (sabers, notes, walls in front of the player on transparent black)
                _fgCam.transform.SetPositionAndRotation(worldCamPos, worldCamRot);
                _fgCam.fieldOfView = vFov;
                _fgCam.cullingMask = _cachedMainCam.cullingMask;
                _fgCam.clearFlags = CameraClearFlags.SolidColor;
                _fgCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                _fgCam.allowHDR = _cachedMainCam.allowHDR;
                _fgCam.nearClipPlane = nearClip;
                _fgCam.farClipPlane = playerDepth;
                _fgCam.Render();

                // 3. Zero-copy GPU transfer to shared D3D11 textures
                _bgExporter.CopyFromNativeTexture(_bgRt.GetNativeTexturePtr());
                _fgExporter.CopyFromNativeTexture(_fgRt.GetNativeTexturePtr());
                _frameIndex++;
            }

            _ipc.WriteGameSection(
                heartbeatTicks: nowTicks,
                frameIndex: _frameIndex,
                pid: _pid,
                texW: _currentWidth,
                texH: _currentHeight,
                activeFlag: shouldRender ? 1 : 0,
                bgHandle: _bgExporter.SharedHandle.ToInt64(),
                fgHandle: _fgExporter.SharedHandle.ToInt64(),
                playerDepth: playerDepth,
                leftValid: leftOk,
                rightValid: rightOk,
                hmdPos: new Vec3(hmdPos.x, hmdPos.y, hmdPos.z),
                hmdRot: new Quat(hmdRot.x, hmdRot.y, hmdRot.z, hmdRot.w),
                leftPos: new Vec3(leftPos.x, leftPos.y, leftPos.z),
                leftRot: new Quat(leftRot.x, leftRot.y, leftRot.z, leftRot.w),
                rightPos: new Vec3(rightPos.x, rightPos.y, rightPos.z),
                rightRot: new Quat(rightRot.x, rightRot.y, rightRot.z, rightRot.w),
                gameVersion: _gameVersion,
                leftTrigger: leftTrig,
                rightTrigger: rightTrig,
                buttonsMask: btnMask);
        }

        private Camera FindActiveVrCamera()
        {
            Camera main = Camera.main;
            if (main != null && main.isActiveAndEnabled && main != _bgCam && main != _fgCam)
                return main;

            var all = Camera.allCameras;
            Camera fallback = null;
            for (int i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (c == null || !c.isActiveAndEnabled || c == _bgCam || c == _fgCam) continue;
                if (c.targetTexture != null) continue;
                if (c.stereoEnabled) return c;
                if (fallback == null) fallback = c;
            }
            return fallback;
        }

        private static string DetectGameNameAndVersion()
        {
            try
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string verPath = Path.Combine(root, "BeatSaberVersion.txt");
                if (File.Exists(verPath))
                {
                    string txt = File.ReadAllText(verPath).Trim();
                    if (!string.IsNullOrEmpty(txt)) return "Beat Saber " + txt;
                }
            }
            catch { }

            string prod = Application.productName;
            string ver = Application.version;
            if (!string.IsNullOrEmpty(prod) && !string.IsNullOrEmpty(ver))
                return $"{prod} {ver}";
            return !string.IsNullOrEmpty(prod) ? prod : (ver ?? "Unity VR");
        }

        private void OnDestroy()
        {
            ReleaseRenderTargets();
            _bgExporter?.Dispose();
            _fgExporter?.Dispose();
            _ipc?.Dispose();
        }
    }
}
