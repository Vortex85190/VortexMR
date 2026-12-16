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
        public int Index { get; set; }
        public string Name { get; set; }
        public override string ToString() => $"{Index}: {Name}";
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

        public bool IsRunning => _running;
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

            // Fast probe of indices 0..5 via DirectShow (avoiding long hangs)
            for (int i = 0; i < 6; i++)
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
                            Name = $"Caméra #{i + 1} ({(w > 0 ? $"{w}x{h}" : "DirectShow")})"
                        });
                    }
                }
                catch { }
            }

            if (list.Count == 0)
            {
                list.Add(new WebcamDeviceInfo { Index = 0, Name = "Aucune webcam détectée (index 0)" });
            }
            return list;
        }

        public void Start(int deviceIndex, int preferredWidth = 1280, int preferredHeight = 720, int preferredFps = 60)
        {
            Stop();
            _running = true;
            StatusMessage = $"Ouverture caméra #{deviceIndex + 1}...";

            _captureThread = new Thread(() => CaptureLoop(deviceIndex, preferredWidth, preferredHeight, preferredFps))
            {
                IsBackground = true,
                Name = "VortexMR.WebcamCapture",
                Priority = ThreadPriority.AboveNormal
            };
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
        /// Computes a fast CPU fallback difference matte (R8) against the captured empty-room snapshot
        /// when the user enables No-Green-Screen mode before downloading an ONNX AI model.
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

            float gain = Math.Clamp(sensitivity, 0.1f, 1.0f) * 3.5f;
            for (int i = 0; i < pixels; i++)
            {
                int o = i * 4;
                int db = Math.Abs(curBgra[o] - snap[o]);
                int dg = Math.Abs(curBgra[o + 1] - snap[o + 1]);
                int dr = Math.Abs(curBgra[o + 2] - snap[o + 2]);
                float dist = (dr * 0.35f + dg * 0.45f + db * 0.20f) / 255f;
                float a = Math.Clamp((dist - 0.06f) * 8.0f * gain, 0f, 1f);
                outMatteR8[i] = (byte)(a * 255f);
            }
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

        private void CaptureLoop(int deviceIndex, int prefW, int prefH, int prefFps)
        {
            VideoCapture cap = null;
            try
            {
                cap = new VideoCapture(deviceIndex, VideoCaptureAPIs.DSHOW);
                if (!cap.IsOpened())
                {
                    cap.Dispose();
                    cap = new VideoCapture(deviceIndex, VideoCaptureAPIs.MSMF);
                }

                if (!cap.IsOpened())
                {
                    StatusMessage = $"Impossible d'ouvrir la caméra #{deviceIndex + 1}";
                    _running = false;
                    return;
                }

                cap.Set(VideoCaptureProperties.FourCC, FourCC.MJPG);
                cap.Set(VideoCaptureProperties.FrameWidth, prefW);
                cap.Set(VideoCaptureProperties.FrameHeight, prefH);
                cap.Set(VideoCaptureProperties.Fps, prefFps);
                cap.Set(VideoCaptureProperties.BufferSize, 1);

                using var bgrMat = new Mat();
                using var bgraMat = new Mat();

                while (_running)
                {
                    if (!cap.Read(bgrMat) || bgrMat.Empty())
                    {
                        Thread.Sleep(5);
                        continue;
                    }

                    Cv2.CvtColor(bgrMat, bgraMat, ColorConversionCodes.BGR2BGRA);
                    int w = bgraMat.Cols;
                    int h = bgraMat.Rows;
                    int byteCount = w * h * 4;
                    byte[] copy = new byte[byteCount];
                    Marshal.Copy(bgraMat.Data, copy, 0, byteCount);

                    long tsMs = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
                    lock (_lock)
                    {
                        _frameWidth = w;
                        _frameHeight = h;
                        _latestBgra = copy;
                        _ring.Enqueue(new TimedFrame
                        {
                            TimestampMs = tsMs,
                            Width = w,
                            Height = h,
                            Bgra = copy
                        });

                        // Cap ring buffer to ~500 ms max
                        while (_ring.Count > 36) _ring.Dequeue();
                    }

                    Interlocked.Increment(ref _frameCounter);
                    StatusMessage = $"Actif : {w}x{h}";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Erreur webcam : {ex.Message}";
            }
            finally
            {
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
