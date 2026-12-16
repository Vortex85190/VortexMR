using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using VortexMR.App.Engine;
using VortexMR.Bridge;
using VortexMR.Shared;

namespace VortexMR.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static void Assert(string name, bool cond, string detail = "")
        {
            if (cond)
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"  PASS: {name}");
                Console.ResetColor();
                _passed++;
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"  FAIL: {name} ({detail})");
                Console.ResetColor();
                _failed++;
            }
        }

        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0 && args[0] == "--probe-cam")
            {
                ProbeRealWebcam();
                return 0;
            }

            Console.WriteLine("============================================");
            Console.WriteLine(" VortexMR — Automated Verification Tests");
            Console.WriteLine("============================================");

            TestIpcRoundTrip();
            TestCameraCalibrationSolver();
            TestBeatSaberAutoDiscovery();
            TestUniversalVrGameDiscoveryAndExternalCam();
            TestVrRuntimeDetection();
            TestHlslShaderAndD3D11Compositor();
            TestSyntheticTestCameras();
            TestOnnxDirectMlAiSegmentation();
            TestD3D11ZeroCopySharedTextureInterop();
            TestSpout2SharedMemoryProtocol();

            Console.WriteLine($"\nSummary: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void TestIpcRoundTrip()
        {
            using var gameSide = new VortexMrIpcChannel(initializeDefaults: true);
            using var appSide = new VortexMrIpcChannel(initializeDefaults: false);

            long ticks = DateTime.UtcNow.Ticks;
            appSide.WriteAppSection(
                ticks, 1920, 1080, true,
                new Vec3(1.2f, 1.6f, -2.5f),
                CameraCalibrationSolver.EulerToQuaternion(8f, -25f, 0f),
                54f, 0.15f);

            gameSide.WriteGameSection(
                ticks, 42, 1234, 1920, 1080, 1,
                0x11223344, 0x55667788, 2.45f,
                true, true,
                new Vec3(0, 1.65f, 0), Quat.Identity,
                new Vec3(-0.3f, 1.1f, 0.4f), Quat.Identity,
                new Vec3(0.3f, 1.2f, 0.5f), Quat.Identity,
                "1.47.0_38915");

            appSide.Read(out var state);
            Assert("IPC Magic & Version valid", state.Magic == VortexMrIpcState.MagicValue && state.Version == VortexMrIpcState.ProtocolVersion);
            Assert("IPC App -> Game section preserved without clobbering",
                state.DesiredWidth == 1920 && state.DesiredHeight == 1080 &&
                Math.Abs(state.CameraPosition.X - 1.2f) < 0.001f && Math.Abs(state.CameraVerticalFov - 54f) < 0.001f);
            Assert("IPC Game -> App section round-trips handles & controllers",
                state.FrameIndex == 42 && state.BgSharedHandle == 0x11223344 && state.FgSharedHandle == 0x55667788 &&
                state.LeftControllerValid == 1 && state.RightControllerValid == 1);
            Assert("IPC Fixed32 game version decodes cleanly", VortexMrIpcChannel.DecodeGameVersion(in state) == "1.47.0_38915");
        }

        private static void TestCameraCalibrationSolver()
        {
            // Ground-truth tripod camera placed front-left looking diagonally at the Beat Saber player
            double gtX = -1.65, gtY = 1.75, gtZ = 2.10;
            double gtPitch = 10.0, gtYaw = 142.0, gtRoll = 0.0;
            double gtFov = 54.0, aspect = 16.0 / 9.0;

            Vec3[] worldPts =
            {
                new Vec3(-0.45f, 1.15f, 0.25f),
                new Vec3( 0.50f, 1.55f, -0.15f),
                new Vec3( 0.05f, 0.85f, 0.65f),
                new Vec3(-0.20f, 1.70f, -0.45f)
            };

            var samples3 = new List<CalibrationSample>();
            var samples4 = new List<CalibrationSample>();
            for (int i = 0; i < worldPts.Length; i++)
            {
                bool ok = CameraCalibrationSolver.ProjectWorldToScreen(
                    worldPts[i], gtX, gtY, gtZ, gtPitch, gtYaw, gtRoll, gtFov, aspect, out double u, out double v);
                Assert($"Synthetic point {i + 1} projects inside camera view", ok && u > 0.05 && u < 0.95 && v > 0.05 && v < 0.95, $"u={u:F2} v={v:F2}");
                var s = new CalibrationSample { WorldPoint = worldPts[i], ScreenU = (float)u, ScreenV = (float)v };
                if (i < 3) samples3.Add(s);
                samples4.Add(s);
            }

            var res3 = CameraCalibrationSolver.Solve(samples3, aspect, gtFov, optimizeFov: false, imageHeightPx: 1080);
            Assert("3-Point PnP Solver succeeds with < 2 px reprojection error", res3.Success && res3.MeanReprojectionErrorPx < 2.0,
                $"ok={res3.Success} err={res3.MeanReprojectionErrorPx:F2}px");

            var res4 = CameraCalibrationSolver.Solve(samples4, aspect, 60.0, optimizeFov: true, imageHeightPx: 1080);
            double posErr = Math.Sqrt(
                Math.Pow(res4.Position.X - gtX, 2) +
                Math.Pow(res4.Position.Y - gtY, 2) +
                Math.Pow(res4.Position.Z - gtZ, 2));
            Assert("4-Point PnP + FOV Solver recovers exact camera position (< 5 cm) & FOV (< 2°)",
                res4.Success && posErr < 0.05 && Math.Abs(res4.VerticalFovDeg - gtFov) < 2.0,
                $"posErr={posErr:F4}m fov={res4.VerticalFovDeg:F2} err={res4.MeanReprojectionErrorPx:F2}px");
        }

        private static void TestBeatSaberAutoDiscovery()
        {
            var installs = BeatSaberLocator.DiscoverInstallations();
            Assert("BeatSaberLocator finds local Beat Saber installations (Steam + BSManager)",
                installs.Count >= 1, $"found={installs.Count}");
            foreach (var inst in installs)
            {
                Console.WriteLine($"    Found: {inst.DisplayLabel} @ {inst.FolderPath}");
            }
        }

        private static void TestUniversalVrGameDiscoveryAndExternalCam()
        {
            var vrGames = VrGameLocator.DiscoverAllVrGames();
            Assert("VrGameLocator discovers installed PCVR games across Steam/BSManager/Oculus",
                vrGames.Count >= 1, $"found={vrGames.Count}");
            foreach (var g in vrGames)
            {
                Console.WriteLine($"    VR Game: {g.DisplayLabel}");
            }

            string cfgText = VrGameLocator.BuildExternalCameraConfigText(new Vec3(1.25f, 1.60f, -2.40f), 8.5f, -15f, 0f, 54f);
            Assert("externalcamera.cfg generator emits valid SteamVR 4-Quadrant fields",
                cfgText.Contains("x=1.2500") && cfgText.Contains("y=1.6000") && cfgText.Contains("fov=54.00") && cfgText.Contains("m=0"));
        }

        private static void TestVrRuntimeDetection()
        {
            var runtimes = VrRuntimeManager.DetectRuntimes();
            Assert("VrRuntimeManager returns all 3 runtime slots (Meta Link, Virtual Desktop VDXR, SteamVR)",
                runtimes.Count == 3);
            int installed = 0;
            foreach (var r in runtimes)
            {
                if (r.IsInstalled) installed++;
                Console.WriteLine($"    Runtime: {r.DisplayName} | Installed={r.IsInstalled} | Active={r.IsSystemActive} | Running={r.IsServiceRunning}");
            }
            Assert("VrRuntimeManager detects at least 1 installed non-SteamVR or SteamVR OpenXR runtime", installed >= 1);
            Assert("Meta Link and Virtual Desktop runtimes require ZERO SteamVR",
                !runtimes[0].RequiresSteamVr && !runtimes[1].RequiresSteamVr && runtimes[2].RequiresSteamVr);
        }

        private static void TestHlslShaderAndD3D11Compositor()
        {
            bool hlslOk = Direct3DCompositor.VerifyHlslCompiles(out string err);
            Assert("HLSL Compositor Shader compiles cleanly (vs_5_0 + ps_5_0)", hlslOk, err ?? "");

            using var comp = new Direct3DCompositor();
            bool initOk = comp.Initialize(640, 360);
            Assert("Direct3D11 Hardware Compositor initializes on GPU with shared output handle",
                initOk && comp.OutputSharedHandle != IntPtr.Zero);

            var cfg = new VortexMrSettings { OutputWidth = 640, OutputHeight = 360 };
            byte[] buf = null;
            bool rendered = comp.RenderComposite(cfg, PreviewViewMode.Composite, false, false, false, ref buf);
            Assert("Direct3D11 Compositor renders valid BGRA frame buffer",
                rendered && buf != null && buf.Length == 640 * 360 * 4);

            // Also test SteamVR 4-Quadrant GPU split mode
            byte[] fakeQuad = new byte[320 * 180 * 4];
            comp.UploadGameWindowBgra(fakeQuad, 320, 180);
            cfg.GameCaptureMode = GameCaptureSourceMode.WindowQuadrant4;
            bool quadRendered = comp.RenderComposite(cfg, PreviewViewMode.Composite, false, false, false, ref buf, hasGameWindow: true);
            Assert("Direct3D11 4-Quadrant SteamVR HLSL splitter renders cleanly", quadRendered);
        }

        private static void TestSyntheticTestCameras()
        {
            byte[] greenFrame = WebcamCaptureService.RenderSyntheticFrame(isGreenScreen: true, drawPlayer: true, 320, 180, 0.5);
            byte[] roomFrame = WebcamCaptureService.RenderSyntheticFrame(isGreenScreen: false, drawPlayer: true, 320, 180, 0.5);
            Assert("Built-in Green Screen test simulator generates valid 320x180 BGRA frame",
                greenFrame != null && greenFrame.Length == 320 * 180 * 4 && greenFrame[1] > 180);
            Assert("Built-in Living Room (no green screen) test simulator generates valid BGRA frame",
                roomFrame != null && roomFrame.Length == 320 * 180 * 4);

            var cams = WebcamCaptureService.EnumerateDevices();
            Assert("WebcamCaptureService.EnumerateDevices returns clear labeled sources", cams.Count >= 2);
            foreach (var c in cams) Console.WriteLine($"    Video Source: {c}");
        }

        private static void TestOnnxDirectMlAiSegmentation()
        {
            if (!System.IO.File.Exists(AiBackgroundRemover.DefaultModelPath))
            {
                Console.WriteLine("  SKIP: selfie_segmentation.onnx not downloaded yet");
                return;
            }
            using (var s = new Microsoft.ML.OnnxRuntime.InferenceSession(AiBackgroundRemover.DefaultModelPath))
            {
                foreach (var kv in s.InputMetadata)
                    Console.WriteLine($"    ONNX Input '{kv.Key}': type={kv.Value.ElementType} dims=[{string.Join(",", kv.Value.Dimensions)}]");
                foreach (var kv in s.OutputMetadata)
                    Console.WriteLine($"    ONNX Output '{kv.Key}': type={kv.Value.ElementType} dims=[{string.Join(",", kv.Value.Dimensions)}]");
            }
            using var ai = new AiBackgroundRemover();
            bool loaded = ai.TryLoadExistingModel();
            Console.WriteLine($"    AI Status: {ai.StatusText}");
            Assert("AiBackgroundRemover loads selfie_segmentation.onnx cleanly", loaded && ai.IsModelLoaded);
            byte[] room = WebcamCaptureService.RenderSyntheticFrame(false, true, 640, 360, 0.2);
            byte[] matte = null;
            bool ran = ai.TryRunSegmentation(room, 640, 360, ref matte, out int mw, out int mh);
            if (ran && matte != null)
            {
                int minV = 255, maxV = 0;
                long sum = 0;
                for (int i = 0; i < matte.Length; i++) { if (matte[i] < minV) minV = matte[i]; if (matte[i] > maxV) maxV = matte[i]; sum += matte[i]; }
                int center = matte[(mh / 2) * mw + (mw / 2)];
                int corner = matte[4 * mw + 4];
                Console.WriteLine($"    Matte stats: min={minV} max={maxV} mean={sum / matte.Length} center(player)={center} corner(bg)={corner}");
            }
            Assert("AiBackgroundRemover runs real-time inference and outputs valid R8 matte",
                ran && matte != null && matte.Length == mw * mh && mw >= 128 && mh >= 128,
                $"ran={ran} {mw}x{mh}");
        }

        private static void TestD3D11ZeroCopySharedTextureInterop()
        {
            // Live-verify VortexMR.Bridge's pure-C# COM vtable slots (GetDesc, GetDevice, GetImmediateContext, CreateTexture2D, IDXGIResource::GetSharedHandle, CopyResource, Flush)
            // directly on a real hardware ID3D11Texture2D on this machine's GPU!
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                new[] { FeatureLevel.Level_11_0 }, out ID3D11Device dev, out ID3D11DeviceContext ctx).CheckError();
            try
            {
                using var srcTex = dev.CreateTexture2D(new Texture2DDescription
                {
                    Width = 320,
                    Height = 180,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });

                using var exporter = new D3D11SharedTextureExporter();
                bool copied = exporter.CopyFromNativeTexture(srcTex.NativePointer);
                Assert("Bridge D3D11SharedTextureExporter COM vtable interop creates valid shared handle on real GPU",
                    copied && exporter.IsReady && exporter.SharedHandle != IntPtr.Zero && exporter.Width == 320 && exporter.Height == 180);

                // Verify a second independent D3D11 device (simulating VortexMR.App) can open that exact shared handle!
                D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0 }, out ID3D11Device appDev, out ID3D11DeviceContext appCtx).CheckError();
                try
                {
                    using var opened = appDev.OpenSharedResource<ID3D11Texture2D>(exporter.SharedHandle);
                    Assert("Cross-device OpenSharedResource opens Bridge's shared texture with matching 320x180 dimensions",
                        opened != null && opened.Description.Width == 320 && opened.Description.Height == 180);
                }
                finally
                {
                    appCtx.Dispose();
                    appDev.Dispose();
                }
            }
            finally
            {
                ctx.Dispose();
                dev.Dispose();
            }
        }

        private static void TestSpout2SharedMemoryProtocol()
        {
            using var sender = new Spout2Sender();
            bool ok = sender.UpdateSender("VortexMR_Test", new IntPtr(0x12345678), 1280, 720, 87);
            Assert("Spout2Sender registers sender & writes 280-byte SharedTextureInfo", ok && sender.IsActive);

            using (var mmf = MemoryMappedFile.OpenExisting("VortexMR_Test"))
            using (var acc = mmf.CreateViewAccessor(0, 280, MemoryMappedFileAccess.Read))
            {
                uint h = acc.ReadUInt32(0);
                uint w = acc.ReadUInt32(4);
                uint ht = acc.ReadUInt32(8);
                uint fmt = acc.ReadUInt32(12);
                Assert("Spout2 SharedTextureInfo header matches spec (handle/width/height/BGRA87)",
                    h == 0x12345678 && w == 1280 && ht == 720 && fmt == 87, $"h={h:X} {w}x{ht} fmt={fmt}");
            }

            sender.Unregister();
            Assert("Spout2Sender unregisters cleanly", !sender.IsActive);
        }

        private static void ProbeRealWebcam()
        {
            Console.WriteLine("=== Probing PC Camera (index 0) via WebcamCaptureService ===");
            using var svc = new WebcamCaptureService();
            svc.Start(0, 1920, 1080, 60);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && svc.FrameCounter < 3)
            {
                System.Threading.Thread.Sleep(50);
            }
            bool got = svc.TryGetFrame(out byte[] bgra, out int w, out int h);
            long nonZero = 0;
            if (got && bgra != null)
            {
                for (int i = 0; i < bgra.Length; i += 4)
                    if (bgra[i] > 5 || bgra[i + 1] > 5 || bgra[i + 2] > 5) nonZero++;
            }
            Console.WriteLine($"Result: Got={got}, Frames={svc.FrameCounter}, Size={w}x{h}, NonBlackPx={nonZero}, Status='{svc.StatusMessage}'");
            svc.Stop();
        }
    }
}
