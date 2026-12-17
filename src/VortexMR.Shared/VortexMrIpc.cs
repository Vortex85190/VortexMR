using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace VortexMR.Shared
{
    /// <summary>
    /// Blittable 3D vector shared across Beat Saber Bridge (net472) and VortexMR Desktop App (net9.0).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Vec3
    {
        public float X;
        public float Y;
        public float Z;

        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
    }

    /// <summary>
    /// Blittable Quaternion (X, Y, Z, W) matching Unity's left-handed coordinate system.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct Quat
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public Quat(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public static Quat Identity => new Quat(0f, 0f, 0f, 1f);
    }

    /// <summary>
    /// Fixed-size zero-GC shared memory block exchanged between VortexMR.Bridge (inside Beat Saber)
    /// and VortexMR.App (standalone Windows compositor).
    /// Bridge writes the "Game -> App" section; App writes the "App -> Game" section.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    public struct VortexMrIpcState
    {
        public const uint MagicValue = 0x564D5231; // "VMR1"
        public const uint ProtocolVersion = 1;
        public const string SharedMemoryName = "Local\\VortexMR_IPC_v1";

        // --- Header ---
        public uint Magic;
        public uint Version;

        // --- Game -> App (written every frame by VortexMR.Bridge) ---
        public long GameHeartbeatTicks;
        public long FrameIndex;
        public int GameProcessId;
        public int TextureWidth;
        public int TextureHeight;
        public int ActiveFlag;            // 1 = MR rendering active, 0 = idle
        public long BgSharedHandle;       // ID3D11Texture2D IDXGIResource shared HANDLE (Background RGB)
        public long FgSharedHandle;       // ID3D11Texture2D IDXGIResource shared HANDLE (Foreground RGBA)
        public float CurrentPlayerDepth;  // Computed split plane distance (meters)
        public int LeftControllerValid;
        public int RightControllerValid;
        public Vec3 HmdPosition;
        public Quat HmdRotation;
        public Vec3 LeftControllerPosition;
        public Quat LeftControllerRotation;
        public Vec3 RightControllerPosition;
        public Quat RightControllerRotation;

        // Fixed UTF-8 ASCII game version string (32 bytes, e.g. "1.40.8_7379" or "1.47.0_38915")
        public long GameVersionPart0;
        public long GameVersionPart1;
        public long GameVersionPart2;
        public long GameVersionPart3;

        // --- App -> Game (written by VortexMR.App whenever settings/calibration change) ---
        public long AppHeartbeatTicks;
        public int DesiredWidth;          // Default 1280 (or 1920)
        public int DesiredHeight;         // Default 720 (or 1080)
        public int EnableCapture;         // 1 = Bridge should render & copy BG/FG; 0 = pause MR cameras
        public int CameraAttachedToRig;   // 1 = anchored in VR playspace (standard tripod MR)
        public Vec3 CameraPosition;       // Calibrated camera position in VR playspace (meters)
        public Quat CameraRotation;       // Calibrated camera rotation in VR playspace
        public float CameraVerticalFov;   // Vertical FOV in degrees (e.g. 48..70)
        public float DepthOffset;         // Fine tweak to player split plane (meters, default 0.0)
        public float NearClip;            // Foreground near clip (default 0.05)
        public float FarClip;             // Background far clip (default 1000)
        public int UseChromaForeground;   // 0 = Alpha/Luma transparent black clear, 1 = Pure black clear
        public int Reserved0;

        // --- Game -> App Extended VR Controller Inputs (appended at end for binary compatibility!) ---
        public float LeftTriggerValue;    // 0.0 .. 1.0 analog trigger pull
        public float RightTriggerValue;   // 0.0 .. 1.0 analog trigger pull
        public int ControllerButtonsMask; // bit0=LeftTrigger, bit1=RightTrigger, bit2=LeftGrip, bit3=RightGrip
    }

    /// <summary>
    /// Thread-safe, zero-allocation wrapper around the VortexMR Windows Memory-Mapped File.
    /// </summary>
    public sealed class VortexMrIpcChannel : IDisposable
    {
        private readonly MemoryMappedFile _mmf;
        private readonly MemoryMappedViewAccessor _accessor;
        private readonly int _structSize;
        private bool _disposed;

        public VortexMrIpcChannel(bool initializeDefaults)
        {
            _structSize = Marshal.SizeOf<VortexMrIpcState>();
            _mmf = MemoryMappedFile.CreateOrOpen(VortexMrIpcState.SharedMemoryName, Math.Max(4096, _structSize));
            _accessor = _mmf.CreateViewAccessor(0, _structSize, MemoryMappedFileAccess.ReadWrite);

            if (initializeDefaults)
            {
                Read(out var state);
                if (state.Magic != VortexMrIpcState.MagicValue || state.Version != VortexMrIpcState.ProtocolVersion)
                {
                    state = CreateDefaultState();
                    WriteAll(ref state);
                }
            }
        }

        public static VortexMrIpcState CreateDefaultState()
        {
            return new VortexMrIpcState
            {
                Magic = VortexMrIpcState.MagicValue,
                Version = VortexMrIpcState.ProtocolVersion,
                DesiredWidth = 1280,
                DesiredHeight = 720,
                EnableCapture = 1,
                CameraAttachedToRig = 1,
                CameraPosition = new Vec3(0f, 1.55f, -2.2f),
                CameraRotation = Quat.Identity,
                CameraVerticalFov = 55f,
                DepthOffset = 0f,
                NearClip = 0.05f,
                FarClip = 1000f,
                UseChromaForeground = 0
            };
        }

        public void Read(out VortexMrIpcState state)
        {
            if (_disposed) { state = default; return; }
            _accessor.Read(0, out state);
        }

        public void WriteAll(ref VortexMrIpcState state)
        {
            if (_disposed) return;
            state.Magic = VortexMrIpcState.MagicValue;
            state.Version = VortexMrIpcState.ProtocolVersion;
            _accessor.Write(0, ref state);
        }

        /// <summary>
        /// Writes ONLY the Game -> App fields so concurrent App writes are never clobbered.
        /// </summary>
        public void WriteGameSection(
            long heartbeatTicks,
            long frameIndex,
            int pid,
            int texW,
            int texH,
            int activeFlag,
            long bgHandle,
            long fgHandle,
            float playerDepth,
            bool leftValid,
            bool rightValid,
            Vec3 hmdPos, Quat hmdRot,
            Vec3 leftPos, Quat leftRot,
            Vec3 rightPos, Quat rightRot,
            string gameVersion,
            float leftTrigger = 0f,
            float rightTrigger = 0f,
            int buttonsMask = 0)
        {
            if (_disposed) return;
            _accessor.Write(0, VortexMrIpcState.MagicValue);
            _accessor.Write(4, VortexMrIpcState.ProtocolVersion);

            int o = (int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.GameHeartbeatTicks));
            _accessor.Write(o, heartbeatTicks);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.FrameIndex)), frameIndex);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.GameProcessId)), pid);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.TextureWidth)), texW);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.TextureHeight)), texH);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.ActiveFlag)), activeFlag);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.BgSharedHandle)), bgHandle);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.FgSharedHandle)), fgHandle);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.CurrentPlayerDepth)), playerDepth);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.LeftControllerValid)), leftValid ? 1 : 0);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.RightControllerValid)), rightValid ? 1 : 0);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.HmdPosition)), ref hmdPos);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.HmdRotation)), ref hmdRot);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.LeftControllerPosition)), ref leftPos);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.LeftControllerRotation)), ref leftRot);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.RightControllerPosition)), ref rightPos);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.RightControllerRotation)), ref rightRot);

            EncodeFixedString32(gameVersion ?? "", out long p0, out long p1, out long p2, out long p3);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.GameVersionPart0)), p0);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.GameVersionPart1)), p1);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.GameVersionPart2)), p2);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.GameVersionPart3)), p3);

            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.LeftTriggerValue)), leftTrigger);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.RightTriggerValue)), rightTrigger);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.ControllerButtonsMask)), buttonsMask);
        }

        /// <summary>
        /// Writes ONLY the App -> Game configuration fields so concurrent Bridge writes are never clobbered.
        /// </summary>
        public void WriteAppSection(
            long heartbeatTicks,
            int desiredWidth,
            int desiredHeight,
            bool enableCapture,
            Vec3 camPos,
            Quat camRot,
            float verticalFov,
            float depthOffset,
            float nearClip = 0.05f,
            float farClip = 1000f)
        {
            if (_disposed) return;
            _accessor.Write(0, VortexMrIpcState.MagicValue);
            _accessor.Write(4, VortexMrIpcState.ProtocolVersion);

            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.AppHeartbeatTicks)), heartbeatTicks);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.DesiredWidth)), desiredWidth);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.DesiredHeight)), desiredHeight);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.EnableCapture)), enableCapture ? 1 : 0);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.CameraAttachedToRig)), 1);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.CameraPosition)), ref camPos);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.CameraRotation)), ref camRot);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.CameraVerticalFov)), verticalFov);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.DepthOffset)), depthOffset);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.NearClip)), nearClip);
            _accessor.Write((int)Marshal.OffsetOf<VortexMrIpcState>(nameof(VortexMrIpcState.FarClip)), farClip);
        }

        public static string DecodeGameVersion(in VortexMrIpcState state)
        {
            byte[] buf = new byte[32];
            Buffer.BlockCopy(BitConverter.GetBytes(state.GameVersionPart0), 0, buf, 0, 8);
            Buffer.BlockCopy(BitConverter.GetBytes(state.GameVersionPart1), 0, buf, 8, 8);
            Buffer.BlockCopy(BitConverter.GetBytes(state.GameVersionPart2), 0, buf, 16, 8);
            Buffer.BlockCopy(BitConverter.GetBytes(state.GameVersionPart3), 0, buf, 24, 8);
            int len = 0;
            while (len < 32 && buf[len] != 0) len++;
            return System.Text.Encoding.ASCII.GetString(buf, 0, len);
        }

        private static void EncodeFixedString32(string s, out long p0, out long p1, out long p2, out long p3)
        {
            byte[] buf = new byte[32];
            if (!string.IsNullOrEmpty(s))
            {
                byte[] src = System.Text.Encoding.ASCII.GetBytes(s);
                Buffer.BlockCopy(src, 0, buf, 0, Math.Min(31, src.Length));
            }
            p0 = BitConverter.ToInt64(buf, 0);
            p1 = BitConverter.ToInt64(buf, 8);
            p2 = BitConverter.ToInt64(buf, 16);
            p3 = BitConverter.ToInt64(buf, 24);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _accessor?.Dispose(); } catch { }
            try { _mmf?.Dispose(); } catch { }
        }
    }
}
