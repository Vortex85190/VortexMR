using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;

namespace VortexMR.App.Engine
{
    public sealed class WebcamDeviceInfo
    {
        public const int TestGreenScreenIndex = -1;
        public const int TestRoomNoGreenIndex = -2;
        public const int VideoFileIndex = -3;

        public int Index { get; set; }
        public string Name { get; set; }
        public string FilePath { get; set; }
        public override string ToString() => Index >= 0 ? $"[Caméra] {Name}" : Name;
    }

    /// <summary>
    /// Low-latency background-thread webcam capture service (OpenCV DirectShow / MediaFoundation)
    /// with a configurable millisecond ring buffer for syncing webcam latency against Beat Saber,
    /// plus empty-room background snapshot capture for instant offline no-green-screen fallback.
    /// </summary>
    public sealed class WebcamCaptureService : IDisposable
    {
        private sealed class TimedFrame
        {
            public long TimestampMs;
            public int Width;
            public int Height;
            public byte[] Bgra;
        }

        private readonly object _lock = new object();
        private readonly Queue<TimedFrame> _ring = new Queue<TimedFrame>();
        private Thread _captureThread;
        private volatile bool _running;
        private volatile int _desiredDelayMs;

        private byte[] _latestBgra;
        private int _frameWidth;
        private int _frameHeight;
        private long _frameCounter;
        private byte[] _bgSnapshotBgra;
        private int _bgSnapW, _bgSnapH;
        private int _activeSourceIndex;

        public bool IsRunning => _running;
        public int ActiveSourceIndex => _activeSourceIndex;
        public int FrameWidth => _frameWidth;
        public int FrameHeight => _frameHeight;
        public long FrameCounter => Interlocked.Read(ref _frameCounter);
        public string StatusMessage { get; private set; } = "Webcam arrêtée";
        public bool HasBackgroundSnapshot => _bgSnapshotBgra != null;

        public int DelayMs
        {
            get => _desiredDelayMs;
            set => _desiredDelayMs = Math.Clamp(value, 0, 400);
        }

        public static List<WebcamDeviceInfo> EnumerateDevices()
        {
            var list = new List<WebcamDeviceInfo>();

            // Fast, exact DirectShow FriendlyName enumeration (matches OpenCV DSHOW indices 0..N!)
            var dshowDevices = DirectShowDeviceEnumerator.GetVideoInputDevices();
            foreach (var (idx, friendlyName) in dshowDevices)
            {
                list.Add(new WebcamDeviceInfo
                {
                    Index = idx,
                    Name = friendlyName
                });
            }

            // Fallback probe only if COM DirectShow returned nothing
            if (list.Count == 0)
            {
                for (int i = 0; i < 4; i++)
                {
                    try
                    {
                        using var cap = new VideoCapture(i, VideoCaptureAPIs.DSHOW);
                        if (cap.IsOpened())
                        {
                            int w = (int)cap.Get(VideoCaptureProperties.FrameWidth);
                            int h = (int)cap.Get(VideoCaptureProperties.FrameHeight);
                            list.Add(new WebcamDeviceInfo
                            {
                                Index = i,
                                Name = $"Webcam #{i + 1} ({(w > 0 ? $"{w}x{h}" : "USB")})"
                            });
                        }
                    }
                    catch { }
                }
            }

            // Built-in test sources clearly labeled separately from real cameras
            list.Add(new WebcamDeviceInfo
            {
                Index = WebcamDeviceInfo.TestGreenScreenIndex,
                Name = "[Test intégré] Joueur animé sur Fond Vert"
            });
            list.Add(new WebcamDeviceInfo
            {
                Index = WebcamDeviceInfo.TestRoomNoGreenIndex,
                Name = "[Test intégré] Joueur animé en Salon (sans fond vert)"
            });
            return list;
        }

        public void Start(int deviceIndex, int preferredWidth = 1280, int preferredHeight = 720, int preferredFps = 60, string mediaFilePath = null)
        {
            Stop();
            _running = true;
            _activeSourceIndex = deviceIndex;

            if (deviceIndex == WebcamDeviceInfo.TestGreenScreenIndex || deviceIndex == WebcamDeviceInfo.TestRoomNoGreenIndex)
            {
                bool isGreen = deviceIndex == WebcamDeviceInfo.TestGreenScreenIndex;
                StatusMessage = isGreen ? "Simulateur Fond Vert actif" : "Simulateur Salon actif";
                _captureThread = new Thread(() => SyntheticLoop(isGreen, preferredWidth, preferredHeight, preferredFps))
                {
                    IsBackground = true,
                    Name = "VortexMR.TestCamera"
                };
                _captureThread.Start();
                return;
            }

            if (deviceIndex == WebcamDeviceInfo.VideoFileIndex && !string.IsNullOrEmpty(mediaFilePath))
            {
                StatusMessage = $"Lecture média : {System.IO.Path.GetFileName(mediaFilePath)}";
                _captureThread = new Thread(() => MediaFileLoop(mediaFilePath, preferredFps))
                {
                    IsBackground = true,
                    Name = "VortexMR.MediaCamera"
                };
                _captureThread.Start();
                return;
            }

            StatusMessage = $"Ouverture caméra #{deviceIndex + 1}...";

            _captureThread = new Thread(() => CaptureLoop(deviceIndex, preferredWidth, preferredHeight, preferredFps))
            {
                IsBackground = true,
                Name = "VortexMR.WebcamCapture",
                Priority = ThreadPriority.AboveNormal
            };
            // DirectShow COM requires an STA thread; without STA, OpenCV DSHOW fails with "can't be used to capture by index"!
            _captureThread.SetApartmentState(ApartmentState.STA);
            _captureThread.Start();
        }

        public void Stop()
        {
            _running = false;
            if (_captureThread != null && _captureThread.IsAlive)
            {
                _captureThread.Join(1200);
            }
            _captureThread = null;
            lock (_lock)
            {
                _ring.Clear();
            }
            StatusMessage = "Webcam arrêtée";
        }

        public void CaptureEmptyBackgroundSnapshot()
        {
            // In synthetic room test mode, generate the exact empty room (without player) instantly!
            if (_activeSourceIndex == WebcamDeviceInfo.TestRoomNoGreenIndex && _frameWidth > 0 && _frameHeight > 0)
            {
                byte[] emptyRoom = RenderSyntheticFrame(isGreenScreen: false, drawPlayer: false, _frameWidth, _frameHeight, 0.0);
                lock (_lock)
                {
                    _bgSnapshotBgra = emptyRoom;
                    _bgSnapW = _frameWidth;
                    _bgSnapH = _frameHeight;
                }
                return;
            }

            lock (_lock)
            {
                if (_latestBgra != null && _frameWidth > 0 && _frameHeight > 0)
                {
                    _bgSnapshotBgra = (byte[])_latestBgra.Clone();
                    _bgSnapW = _frameWidth;
                    _bgSnapH = _frameHeight;
                }
            }
        }

        public void ClearBackgroundSnapshot()
        {
            lock (_lock)
            {
                _bgSnapshotBgra = null;
                _bgSnapW = 0;
                _bgSnapH = 0;
            }
        }

        /// <summary>
        /// Retrieves the latency-synced webcam BGRA frame (and optional empty-room snapshot).
        /// Returns false if no frame has arrived yet.
        /// </summary>
        public bool TryGetFrame(out byte[] bgra, out int width, out int height)
        {
            lock (_lock)
            {
                if (_ring.Count > 0)
                {
                    long now = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
                    int delay = _desiredDelayMs;

                    TimedFrame chosen = null;
                    while (_ring.Count > 1)
                    {
                        var peek = _ring.Peek();
                        if (now - peek.TimestampMs >= delay)
                            chosen = _ring.Dequeue();
                        else
                            break;
                    }
                    chosen ??= _ring.Peek();
                    bgra = chosen.Bgra;
                    width = chosen.Width;
                    height = chosen.Height;
                    return bgra != null && width > 0 && height > 0;
                }

                bgra = _latestBgra;
                width = _frameWidth;
                height = _frameHeight;
                return bgra != null && width > 0 && height > 0;
            }
        }

        /// <summary>
        /// Computes a clean full-body background-subtraction matte (R8) against a captured empty-room snapshot
        /// with morphological noise cleanup + Gaussian edge feathering — ideal for full-body VR players
        /// wearing a headset at 2-3m distance on basic webcams without a green screen!
        /// </summary>
        public bool TryComputeBackgroundDiffMatte(byte[] curBgra, int w, int h, float sensitivity, ref byte[] outMatteR8)
        {
            byte[] snap;
            lock (_lock)
            {
                snap = _bgSnapshotBgra;
                if (snap == null || _bgSnapW != w || _bgSnapH != h) return false;
            }

            int pixels = w * h;
            if (outMatteR8 == null || outMatteR8.Length != pixels)
                outMatteR8 = new byte[pixels];

            float thr = Math.Clamp(1.0f - sensitivity, 0.05f, 0.90f) * 0.18f;
            for (int i = 0; i < pixels; i++)
            {
                int o = i * 4;
                int db = Math.Abs(curBgra[o] - snap[o]);
                int dg = Math.Abs(curBgra[o + 1] - snap[o + 1]);
                int dr = Math.Abs(curBgra[o + 2] - snap[o + 2]);
                // Combine max-channel chroma difference + luma difference (robust against shadows!)
                float maxDiff = Math.Max(dr, Math.Max(dg, db)) / 255f;
                float avgDiff = (dr + dg + db) / (3f * 255f);
                float dist = maxDiff * 0.65f + avgDiff * 0.35f;
                float a = Math.Clamp((dist - thr) / 0.10f, 0f, 1f);
                outMatteR8[i] = (byte)(a * 255f);
            }

            // Remove webcam grain speckles (open) and fill small holes inside dark clothes (close) + smooth edges
            try
            {
                using var m = Mat.FromPixelData(h, w, MatType.CV_8UC1, outMatteR8);
                using var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5));
                Cv2.MorphologyEx(m, m, MorphTypes.Open, k);
                Cv2.MorphologyEx(m, m, MorphTypes.Close, k);
                Cv2.GaussianBlur(m, m, new Size(7, 7), 0);
            }
            catch { }

            return true;
        }

        /// <summary>
        /// Samples normalized RGB (0..1) from the latest webcam frame at normalized UV (0..1) for the 1-click Chroma Eyedropper.
        /// </summary>
        public bool TrySampleColorRgb(float u, float v, bool mirrored, out float r, out float g, out float b)
        {
            r = 0.05f; g = 0.85f; b = 0.10f;
            if (!TryGetFrame(out byte[] bgra, out int w, out int h)) return false;

            float su = mirrored ? (1f - u) : u;
            int cx = Math.Clamp((int)(su * (w - 1)), 2, Math.Max(2, w - 3));
            int cy = Math.Clamp((int)(v * (h - 1)), 2, Math.Max(2, h - 3));

            // 5x5 average around click point for noise-free green-screen color picking
            double sr = 0, sg = 0, sb = 0;
            int count = 0;
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    int idx = ((cy + dy) * w + (cx + dx)) * 4;
                    sb += bgra[idx];
                    sg += bgra[idx + 1];
                    sr += bgra[idx + 2];
                    count++;
                }
            }
            r = (float)(sr / (count * 255.0));
            g = (float)(sg / (count * 255.0));
            b = (float)(sb / (count * 255.0));
            return true;
        }

        /// <summary>
        /// Renders a crisp synthetic test frame (either Green Screen Studio or Living Room)
        /// with an animated VR player silhouette holding Beat Saber controllers so users can test
        /// Chroma Key, Despill, AI Matte, Background Diff, Crop, Latency, and OBS outputs with zero hardware!
        /// </summary>
        public static byte[] RenderSyntheticFrame(bool isGreenScreen, bool drawPlayer, int w, int h, double timeSec)
        {
            using var mat = new Mat(h, w, MatType.CV_8UC4);

            if (isGreenScreen)
            {
                // Slightly non-uniform realistic green screen (B=46, G=205, R=24)
                mat.SetTo(new Scalar(46, 205, 24, 255));
                // Subtle studio lighting hotspot in center
                Cv2.Ellipse(mat, new Point(w / 2, h / 2), new Size((int)(w * 0.42), (int)(h * 0.44)),
                    0, 0, 360, new Scalar(52, 222, 30, 255), -1);
                Cv2.GaussianBlur(mat, mat, new Size(51, 51), 0);
            }
            else
            {
                // Stylized living room background (wall, baseboard, floor, window, shelf)
                mat.SetTo(new Scalar(68, 56, 52, 255)); // warm dark slate wall
                int floorY = (int)(h * 0.78);
                Cv2.Rectangle(mat, new Rect(0, floorY, w, h - floorY), new Scalar(42, 48, 62, 255), -1);
                Cv2.Line(mat, new Point(0, floorY), new Point(w, floorY), new Scalar(95, 95, 105, 255), 3);

                // Window on left
                Cv2.Rectangle(mat, new Rect((int)(w * 0.08), (int)(h * 0.14), (int)(w * 0.22), (int)(h * 0.40)), new Scalar(180, 155, 130, 255), -1);
                Cv2.Rectangle(mat, new Rect((int)(w * 0.08), (int)(h * 0.14), (int)(w * 0.22), (int)(h * 0.40)), new Scalar(45, 45, 50, 255), 5);
                Cv2.Line(mat, new Point((int)(w * 0.19), (int)(h * 0.14)), new Point((int)(w * 0.19), (int)(h * 0.54)), new Scalar(45, 45, 50, 255), 4);

                // Bookshelf / frame on right
                Cv2.Rectangle(mat, new Rect((int)(w * 0.74), (int)(h * 0.22), (int)(w * 0.18), (int)(h * 0.30)), new Scalar(90, 72, 110, 255), -1);
                Cv2.Rectangle(mat, new Rect((int)(w * 0.74), (int)(h * 0.22), (int)(w * 0.18), (int)(h * 0.30)), new Scalar(35, 35, 40, 255), 4);
            }

            if (drawPlayer)
            {
                double swayX = Math.Sin(timeSec * 1.4) * (w * 0.035);
                double bobY = Math.Abs(Math.Sin(timeSec * 2.8)) * (h * 0.012);
                int cx = (int)(w * 0.50 + swayX);
                int headY = (int)(h * 0.26 + bobY);
                int shoulderY = (int)(h * 0.40 + bobY);
                int hipY = (int)(h * 0.67 + bobY);
                int footY = (int)(h * 0.94);

                // Legs (dark jeans)
                Cv2.Line(mat, new Point(cx - (int)(w * 0.04), hipY), new Point(cx - (int)(w * 0.055), footY), new Scalar(58, 42, 34, 255), (int)(w * 0.042));
                Cv2.Line(mat, new Point(cx + (int)(w * 0.04), hipY), new Point(cx + (int)(w * 0.055), footY), new Scalar(58, 42, 34, 255), (int)(w * 0.042));

                // Torso (stylish hoodie)
                var torsoPts = new[]
                {
                    new Point(cx - (int)(w * 0.085), shoulderY),
                    new Point(cx + (int)(w * 0.085), shoulderY),
                    new Point(cx + (int)(w * 0.068), hipY),
                    new Point(cx - (int)(w * 0.068), hipY)
                };
                Cv2.FillConvexPoly(mat, torsoPts, new Scalar(72, 52, 42, 255));

                // Subtle cyan chest stripe
                Cv2.Line(mat, new Point(cx - (int)(w * 0.06), shoulderY + (int)(h * 0.09)),
                    new Point(cx + (int)(w * 0.06), shoulderY + (int)(h * 0.09)), new Scalar(235, 175, 50, 255), 5);

                // Animated left & right arms holding VR controllers!
                double lSwing = Math.Sin(timeSec * 2.2) * (h * 0.09);
                double rSwing = Math.Cos(timeSec * 2.2) * (h * 0.09);
                var lSh = new Point(cx - (int)(w * 0.085), shoulderY + (int)(h * 0.02));
                var rSh = new Point(cx + (int)(w * 0.085), shoulderY + (int)(h * 0.02));
                var lHand = new Point(cx - (int)(w * 0.19), (int)(h * 0.48 + lSwing));
                var rHand = new Point(cx + (int)(w * 0.19), (int)(h * 0.48 + rSwing));

                Cv2.Line(mat, lSh, lHand, new Scalar(80, 58, 48, 255), (int)(w * 0.032));
                Cv2.Line(mat, rSh, rHand, new Scalar(80, 58, 48, 255), (int)(w * 0.032));

                // Hands + glowing controller markers (Red left, Blue right)
                Cv2.Circle(mat, lHand, (int)(w * 0.018), new Scalar(155, 185, 225, 255), -1);
                Cv2.Circle(mat, rHand, (int)(w * 0.018), new Scalar(155, 185, 225, 255), -1);
                Cv2.Circle(mat, lHand, (int)(w * 0.010), new Scalar(60, 50, 240, 255), -1);
                Cv2.Circle(mat, rHand, (int)(w * 0.010), new Scalar(245, 165, 45, 255), -1);

                // Head & VR Headset
                int headR = (int)(h * 0.082);
                Cv2.Circle(mat, new Point(cx, headY), headR, new Scalar(165, 192, 228, 255), -1);
                // Hair cap
                Cv2.Ellipse(mat, new Point(cx, headY - (int)(headR * 0.25)), new Size(headR + 3, (int)(headR * 0.85)),
                    0, 180, 360, new Scalar(48, 42, 38, 255), -1);
                // VR Visor
                Cv2.Rectangle(mat, new Rect(cx - (int)(headR * 0.92), headY - (int)(headR * 0.30),
                    (int)(headR * 1.84), (int)(headR * 0.62)), new Scalar(235, 235, 240, 255), -1);
                Cv2.Rectangle(mat, new Rect(cx - (int)(headR * 0.80), headY - (int)(headR * 0.18),
                    (int)(headR * 1.60), (int)(headR * 0.38)), new Scalar(30, 32, 38, 255), -1);

                // Subtle green edge spill on shoulders in green-screen mode so user can test Despill slider!
                if (isGreenScreen)
                {
                    Cv2.Line(mat, lSh, new Point(cx - (int)(w * 0.088), hipY), new Scalar(45, 185, 40, 255), 3);
                    Cv2.Line(mat, rSh, new Point(cx + (int)(w * 0.088), hipY), new Scalar(45, 185, 40, 255), 3);
                }
            }

            int byteCount = w * h * 4;
            byte[] copy = new byte[byteCount];
            Marshal.Copy(mat.Data, copy, 0, byteCount);
            return copy;
        }

        private void PushFrameToRing(byte[] bgra, int w, int h)
        {
            long tsMs = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
            lock (_lock)
            {
                _frameWidth = w;
                _frameHeight = h;
                _latestBgra = bgra;
                _ring.Enqueue(new TimedFrame
                {
                    TimestampMs = tsMs,
                    Width = w,
                    Height = h,
                    Bgra = bgra
                });
                while (_ring.Count > 36) _ring.Dequeue();
            }
            Interlocked.Increment(ref _frameCounter);
        }

        private void SyntheticLoop(bool isGreenScreen, int prefW, int prefH, int prefFps)
        {
            int w = Math.Clamp(prefW, 320, 1920);
            int h = Math.Clamp(prefH, 180, 1080);
            int sleepMs = Math.Max(10, 1000 / Math.Clamp(prefFps, 15, 60));
            var sw = Stopwatch.StartNew();

            while (_running)
            {
                byte[] frame = RenderSyntheticFrame(isGreenScreen, drawPlayer: true, w, h, sw.Elapsed.TotalSeconds);
                PushFrameToRing(frame, w, h);
                StatusMessage = isGreenScreen ? $"TEST Fond Vert ({w}x{h})" : $"TEST Salon IA ({w}x{h})";
                Thread.Sleep(sleepMs);
            }
        }

        private void MediaFileLoop(string path, int prefFps)
        {
            try
            {
                string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                bool isImage = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".webp";

                if (isImage)
                {
                    using var img = Cv2.ImRead(path, ImreadModes.Color);
                    if (img.Empty())
                    {
                        StatusMessage = "Image illisible";
                        _running = false;
                        return;
                    }
                    using var bgra = new Mat();
                    Cv2.CvtColor(img, bgra, ColorConversionCodes.BGR2BGRA);
                    int w = bgra.Cols, h = bgra.Rows;
                    byte[] copy = new byte[w * h * 4];
                    Marshal.Copy(bgra.Data, copy, 0, copy.Length);

                    while (_running)
                    {
                        PushFrameToRing(copy, w, h);
                        StatusMessage = $"Image : {w}x{h}";
                        Thread.Sleep(33);
                    }
                    return;
                }

                using var cap = new VideoCapture(path);
                if (!cap.IsOpened())
                {
                    StatusMessage = "Impossible d'ouvrir la vidéo";
                    _running = false;
                    return;
                }

                double fps = cap.Fps;
                int sleepMs = Math.Clamp((int)(1000.0 / (fps > 1 && fps < 121 ? fps : prefFps)), 8, 66);
                using var bgrMat = new Mat();
                using var bgraMat = new Mat();

                while (_running)
                {
                    if (!cap.Read(bgrMat) || bgrMat.Empty())
                    {
                        cap.Set(VideoCaptureProperties.PosFrames, 0);
                        if (!cap.Read(bgrMat) || bgrMat.Empty())
                        {
                            Thread.Sleep(30);
                            continue;
                        }
                    }

                    Cv2.CvtColor(bgrMat, bgraMat, ColorConversionCodes.BGR2BGRA);
                    int w = bgraMat.Cols, h = bgraMat.Rows;
                    byte[] copy = new byte[w * h * 4];
                    Marshal.Copy(bgraMat.Data, copy, 0, copy.Length);
                    PushFrameToRing(copy, w, h);
                    StatusMessage = $"Vidéo : {w}x{h}";
                    Thread.Sleep(sleepMs);
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Erreur média : {ex.Message}";
            }
            finally
            {
                _running = false;
            }
        }

        private static VideoCapture TryOpenAndVerifyCamera(int deviceIndex, int prefW, int prefH, int prefFps, out string backendLabel, out Mat firstFrame)
        {
            firstFrame = new Mat();
            backendLabel = "";

            // Disable broken MSMF hardware MFT transforms (prevents 0xC00D3704 on USB 2.0 MJPEG webcams!)
            Environment.SetEnvironmentVariable("OPENCV_VIDEOIO_MSMF_ENABLE_HW_TRANSFORMS", "0");

            // Progressive negotiation:
            // 1) DSHOW native (most reliable on STA threads — respects camera's own supported FPS like 30fps!)
            // 2) DSHOW with MJPG + requested resolution at 30fps (many USB webcams cap at 30fps even for 1080p!)
            // 3) MSMF native (SW transforms)
            var attempts = new (VideoCaptureAPIs api, bool setProps, int w, int h, int fps, bool useMjpg, string label)[]
            {
                (VideoCaptureAPIs.DSHOW, true,  Math.Min(prefW, 1280), Math.Min(prefH, 720), 30, true,  "DSHOW-720p30"),
                (VideoCaptureAPIs.DSHOW, false, 0, 0, 0, false, "DSHOW-Natif"),
                (VideoCaptureAPIs.MSMF,  false, 0, 0, 0, false, "MSMF-Natif")
            };

            foreach (var (api, setProps, w, h, fps, useMjpg, label) in attempts)
            {
                VideoCapture cap = null;
                try
                {
                    cap = new VideoCapture(deviceIndex, api);
                    if (!cap.IsOpened())
                    {
                        cap.Dispose();
                        continue;
                    }

                    if (setProps)
                    {
                        if (useMjpg) cap.Set(VideoCaptureProperties.FourCC, FourCC.MJPG);
                        cap.Set(VideoCaptureProperties.FrameWidth, w);
                        cap.Set(VideoCaptureProperties.FrameHeight, h);
                        cap.Set(VideoCaptureProperties.Fps, fps);
                        cap.Set(VideoCaptureProperties.BufferSize, 1);
                    }

                    // Verify the camera actually delivers a valid non-empty frame within ~1.2s
                    var sw = Stopwatch.StartNew();
                    bool gotFrame = false;
                    while (sw.ElapsedMilliseconds < 1200)
                    {
                        if (cap.Read(firstFrame) && !firstFrame.Empty() && firstFrame.Cols > 0 && firstFrame.Rows > 0)
                        {
                            gotFrame = true;
                            break;
                        }
                        Thread.Sleep(25);
                    }

                    if (gotFrame)
                    {
                        backendLabel = label;
                        return cap;
                    }

                    cap.Dispose();
                }
                catch
                {
                    try { cap?.Dispose(); } catch { }
                }
            }

            firstFrame.Dispose();
            firstFrame = null;
            return null;
        }

        private void CaptureLoop(int deviceIndex, int prefW, int prefH, int prefFps)
        {
            VideoCapture cap = null;
            Mat firstFrame = null;
            try
            {
                StatusMessage = $"Négociation caméra #{deviceIndex + 1}...";
                cap = TryOpenAndVerifyCamera(deviceIndex, prefW, prefH, prefFps, out string backend, out firstFrame);

                if (cap == null)
                {
                    StatusMessage = $"Caméra #{deviceIndex + 1} muette ou occupée (aucune image reçue)";
                    _running = false;
                    return;
                }

                using var bgrMat = new Mat();
                using var bgraMat = new Mat();

                // Push the already-verified first frame immediately!
                if (firstFrame != null && !firstFrame.Empty())
                {
                    Cv2.CvtColor(firstFrame, bgraMat, ColorConversionCodes.BGR2BGRA);
                    int fw = bgraMat.Cols, fh = bgraMat.Rows;
                    byte[] copy0 = new byte[fw * fh * 4];
                    Marshal.Copy(bgraMat.Data, copy0, 0, copy0.Length);
                    PushFrameToRing(copy0, fw, fh);
                    StatusMessage = $"Actif : {fw}x{fh} ({backend})";
                    firstFrame.Dispose();
                    firstFrame = null;
                }

                int emptyStreak = 0;
                while (_running)
                {
                    if (!cap.Read(bgrMat) || bgrMat.Empty())
                    {
                        emptyStreak++;
                        if (emptyStreak > 100)
                        {
                            StatusMessage = $"Flux caméra interrompu ({backend})";
                        }
                        Thread.Sleep(5);
                        continue;
                    }

                    emptyStreak = 0;
                    Cv2.CvtColor(bgrMat, bgraMat, ColorConversionCodes.BGR2BGRA);
                    int w = bgraMat.Cols;
                    int h = bgraMat.Rows;
                    byte[] copy = new byte[w * h * 4];
                    Marshal.Copy(bgraMat.Data, copy, 0, copy.Length);
                    PushFrameToRing(copy, w, h);
                    StatusMessage = $"Actif : {w}x{h} ({backend})";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Erreur webcam : {ex.Message}";
            }
            finally
            {
                try { firstFrame?.Dispose(); } catch { }
                try { cap?.Dispose(); } catch { }
                _running = false;
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
