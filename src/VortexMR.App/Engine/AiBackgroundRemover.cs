using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace VortexMR.App.Engine
{
    /// <summary>
    /// GPU-accelerated (DirectML on AMD/NVIDIA/Intel, CPU fallback) AI portrait background segmentation
    /// using ONNX Runtime. Supports standard MediaPipe Selfie Segmentation (256x256) and MODNet/RVM
    /// ONNX models, plus built-in 1-click model download into %APPDATA%\VortexMR\Models\.
    /// </summary>
    public sealed class AiBackgroundRemover : IDisposable
    {
        // Compact ~250 KB MediaPipe Selfie Segmentation ONNX model (MIT/Apache open weights)
        public const string DefaultModelFileName = "selfie_segmentation.onnx";
        private static readonly string[] ModelDownloadUrls =
        {
            "https://huggingface.co/onnx-community/mediapipe_selfie_segmentation/resolve/main/onnx/model.onnx",
            "https://github.com/PINTO0309/PINTO_model_zoo/raw/main/109_Selfie_Segmentation/01_float32/selfie_segmentation_256x256.onnx"
        };

        private InferenceSession _session;
        private string _inputName;
        private string _outputName;
        private int _inW = 256;
        private int _inH = 256;
        private bool _isNchw = true;
        private float[] _inputBuffer;
        private float[] _temporalMatte;
        private readonly object _sessionLock = new object();

        public bool IsModelLoaded { get; private set; }
        public bool UsingGpuDirectMl { get; private set; }
        public string StatusText { get; private set; } = "Modèle IA non chargé (clique Télécharger ou utilise Capture Fond Vide)";

        public static string DefaultModelPath => Path.Combine(VortexMrSettings.ModelsDir, DefaultModelFileName);

        public bool TryLoadExistingModel()
        {
            if (Directory.Exists(VortexMrSettings.ModelsDir))
            {
                if (File.Exists(DefaultModelPath))
                    return LoadModel(DefaultModelPath);

                string anyOnnx = Directory.GetFiles(VortexMrSettings.ModelsDir, "*.onnx").FirstOrDefault();
                if (!string.IsNullOrEmpty(anyOnnx))
                    return LoadModel(anyOnnx);
            }
            return false;
        }

        public bool LoadModel(string onnxPath)
        {
            lock (_sessionLock)
            {
                DisposeSessionUnsafe();
                if (!File.Exists(onnxPath))
                {
                    StatusText = "Fichier .onnx introuvable";
                    return false;
                }

                try
                {
                    var opts = new SessionOptions
                    {
                        ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                        EnableMemoryPattern = false
                    };

                    try
                    {
                        opts.AppendExecutionProvider_DML(0);
                        UsingGpuDirectMl = true;
                    }
                    catch
                    {
                        UsingGpuDirectMl = false;
                    }

                    _session = new InferenceSession(onnxPath, opts);
                    var inMeta = _session.InputMetadata.First();
                    _inputName = inMeta.Key;
                    _outputName = _session.OutputMetadata.First().Key;

                    int[] dims = inMeta.Value.Dimensions;
                    // Detect NCHW [1,3,H,W] vs NHWC [1,H,W,3]
                    if (dims.Length == 4)
                    {
                        if (dims[1] == 3)
                        {
                            _isNchw = true;
                            _inH = dims[2] > 0 ? dims[2] : 256;
                            _inW = dims[3] > 0 ? dims[3] : 256;
                        }
                        else
                        {
                            _isNchw = false;
                            _inH = dims[1] > 0 ? dims[1] : 256;
                            _inW = dims[2] > 0 ? dims[2] : 256;
                        }
                    }

                    _inputBuffer = new float[3 * _inW * _inH];
                    _temporalMatte = new float[_inW * _inH];
                    IsModelLoaded = true;
                    StatusText = $"IA prête ({Path.GetFileName(onnxPath)} — {(UsingGpuDirectMl ? "GPU DirectML" : "CPU")}, {_inW}x{_inH})";
                    return true;
                }
                catch (Exception ex)
                {
                    DisposeSessionUnsafe();
                    StatusText = $"Erreur chargement ONNX : {ex.Message}";
                    return false;
                }
            }
        }

        public async Task<(bool ok, string message)> DownloadDefaultModelAsync(CancellationToken ct = default)
        {
            Directory.CreateDirectory(VortexMrSettings.ModelsDir);
            string dest = DefaultModelPath;
            string tmp = dest + ".tmp";

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("VortexMR/1.0");

            Exception lastEx = null;
            foreach (string url in ModelDownloadUrls)
            {
                try
                {
                    StatusText = "Téléchargement du modèle IA...";
                    using var resp = await http.GetAsync(url, ct);
                    resp.EnsureSuccessStatusCode();
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                    if (bytes.Length < 50_000) continue;

                    await File.WriteAllBytesAsync(tmp, bytes, ct);
                    File.Move(tmp, dest, true);

                    if (LoadModel(dest))
                        return (true, $"Modèle IA téléchargé et activé ({bytes.Length / 1024} Ko, {(UsingGpuDirectMl ? "GPU DirectML" : "CPU")}) !");
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }

            StatusText = "Téléchargement impossible — tu peux aussi placer un .onnx dans %APPDATA%\\VortexMR\\Models\\";
            return (false, $"Échec du téléchargement : {lastEx?.Message ?? "hors ligne"}");
        }

        /// <summary>
        /// Runs portrait segmentation on a webcam BGRA frame and outputs a full-resolution R8 alpha matte.
        /// </summary>
        public bool TryRunSegmentation(byte[] bgra, int srcW, int srcH, ref byte[] outMatteR8, out int outW, out int outH)
        {
            outW = _inW;
            outH = _inH;
            if (!IsModelLoaded || bgra == null || srcW <= 0 || srcH <= 0) return false;

            lock (_sessionLock)
            {
                if (_session == null) return false;
                try
                {
                    using var srcMat = Mat.FromPixelData(srcH, srcW, MatType.CV_8UC4, bgra);
                    using var smallBgra = new Mat();
                    Cv2.Resize(srcMat, smallBgra, new Size(_inW, _inH), 0, 0, InterpolationFlags.Linear);

                    int pxCount = _inW * _inH;
                    unsafe
                    {
                        byte* ptr = (byte*)smallBgra.DataPointer;
                        if (_isNchw)
                        {
                            for (int i = 0; i < pxCount; i++)
                            {
                                int o = i * 4;
                                _inputBuffer[i] = ptr[o + 2] / 255f;               // R
                                _inputBuffer[pxCount + i] = ptr[o + 1] / 255f;     // G
                                _inputBuffer[pxCount * 2 + i] = ptr[o] / 255f;     // B
                            }
                        }
                        else
                        {
                            for (int i = 0; i < pxCount; i++)
                            {
                                int o = i * 4;
                                int d = i * 3;
                                _inputBuffer[d] = ptr[o + 2] / 255f;
                                _inputBuffer[d + 1] = ptr[o + 1] / 255f;
                                _inputBuffer[d + 2] = ptr[o] / 255f;
                            }
                        }
                    }

                    int[] shape = _isNchw ? new[] { 1, 3, _inH, _inW } : new[] { 1, _inH, _inW, 3 };
                    var tensor = new DenseTensor<float>(_inputBuffer, shape);
                    var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };

                    using var results = _session.Run(inputs);
                    var output = results.First().AsTensor<float>();

                    if (outMatteR8 == null || outMatteR8.Length != pxCount)
                        outMatteR8 = new byte[pxCount];

                    // Apply temporal smoothing + slight morphological blur to eliminate cheap-webcam edge flicker!
                    if (_temporalMatte == null || _temporalMatte.Length != pxCount)
                        _temporalMatte = new float[pxCount];

                    if (output.Length == pxCount)
                    {
                        int idx = 0;
                        foreach (float val in output)
                        {
                            float p = val;
                            if (p < 0f || p > 1f) p = 1f / (1f + MathF.Exp(-p));
                            p = Math.Clamp(p, 0f, 1f);
                            float prev = _temporalMatte[idx];
                            // Fast attack on motion, gentle decay to remove noisy webcam flicker
                            float blend = p > prev ? 0.65f : 0.45f;
                            float sm = prev + (p - prev) * blend;
                            _temporalMatte[idx] = sm;
                            outMatteR8[idx] = (byte)Math.Clamp((int)(sm * 255f), 0, 255);
                            idx++;
                        }
                    }
                    else if (output.Length == pxCount * 2)
                    {
                        var outDims = output.Dimensions;
                        bool chFirst = outDims.Length == 4 && outDims[1] == 2;
                        float[] flat = output.ToArray();
                        for (int i = 0; i < pxCount; i++)
                        {
                            float bg = chFirst ? flat[i] : flat[i * 2];
                            float fg = chFirst ? flat[pxCount + i] : flat[i * 2 + 1];
                            float p = 1f / (1f + MathF.Exp(bg - fg));
                            float prev = _temporalMatte[i];
                            float blend = p > prev ? 0.65f : 0.45f;
                            float sm = prev + (p - prev) * blend;
                            _temporalMatte[i] = sm;
                            outMatteR8[i] = (byte)Math.Clamp((int)(sm * 255f), 0, 255);
                        }
                    }

                    // Gentle 5x5 Gaussian feather so 256x256 mask upscales smoothly on 1080p!
                    using var mMat = Mat.FromPixelData(_inH, _inW, MatType.CV_8UC1, outMatteR8);
                    Cv2.GaussianBlur(mMat, mMat, new Size(5, 5), 0);

                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private void DisposeSessionUnsafe()
        {
            IsModelLoaded = false;
            try { _session?.Dispose(); } catch { }
            _session = null;
        }

        public void Dispose()
        {
            lock (_sessionLock)
            {
                DisposeSessionUnsafe();
            }
        }
    }
}
