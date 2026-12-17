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
    /// GPU-accelerated (DirectML on AMD/NVIDIA/Intel, CPU fallback) full-body AI background matting
    /// using ONNX Runtime.
    /// Supports BOTH:
    /// 1) RobustVideoMatting (rvm_mobilenetv3_fp32.onnx — NEW DEFAULT!) with recurrent temporal memory
    ///    (r1..r4) built specifically for FULL-BODY standing/moving VR players at 2-3m without a green screen!
    /// 2) Standard single-frame portrait ONNX models (MediaPipe Selfie Segmentation, MODNet, SINet)
    ///    with temporal EMA smoothing + Gaussian feathering.
    /// </summary>
    public sealed class AiBackgroundRemover : IDisposable
    {
        // Primary full-body recurrent video matting model (~14.3 MB, PeterL1n/RobustVideoMatting)
        public const string RvmModelFileName = "rvm_mobilenetv3_fp32.onnx";
        public const string DefaultModelFileName = RvmModelFileName;

        private static readonly string[] RvmDownloadUrls =
        {
            "https://github.com/PeterL1n/RobustVideoMatting/releases/download/v1.0.0/rvm_mobilenetv3_fp32.onnx"
        };

        private static readonly string[] FallbackPortraitUrls =
        {
            "https://huggingface.co/onnx-community/mediapipe_selfie_segmentation/resolve/main/onnx/model.onnx"
        };

        private InferenceSession _session;
        private bool _isRvmRecurrent;
        private string _inputName;
        private string _outputName;
        private int _inW = 512;
        private int _inH = 288;
        private bool _isNchw = true;
        private float[] _inputBuffer;
        private float[] _temporalMatte;

        // Recurrent hidden states for RobustVideoMatting (r1i..r4i -> r1o..r4o)
        private DenseTensor<float>[] _rvmRec;
        private readonly DenseTensor<float> _rvmDownsample = new DenseTensor<float>(new[] { 0.5f }, new[] { 1 });

        private readonly object _sessionLock = new object();

        public bool IsModelLoaded { get; private set; }
        public bool IsFullBodyRvmModel => _isRvmRecurrent;
        public bool UsingGpuDirectMl { get; private set; }
        public string StatusText { get; private set; } = "Modèle IA non chargé (clique Télécharger IA Corps Entier RVM)";

        public static string DefaultModelPath => Path.Combine(VortexMrSettings.ModelsDir, DefaultModelFileName);

        public bool TryLoadExistingModel()
        {
            if (Directory.Exists(VortexMrSettings.ModelsDir))
            {
                // Prefer full-body RVM model over tiny selfie model when available!
                string rvmPath = Path.Combine(VortexMrSettings.ModelsDir, RvmModelFileName);
                if (File.Exists(rvmPath) && LoadModel(rvmPath))
                    return true;

                string anyOnnx = Directory.GetFiles(VortexMrSettings.ModelsDir, "*.onnx")
                    .OrderByDescending(f => Path.GetFileName(f).Contains("rvm", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(anyOnnx))
                    return LoadModel(anyOnnx);
            }
            return false;
        }

        public void ResetRecurrentState()
        {
            lock (_sessionLock)
            {
                ResetRvmStatesUnsafe();
                if (_temporalMatte != null)
                    Array.Clear(_temporalMatte, 0, _temporalMatte.Length);
            }
        }

        private void ResetRvmStatesUnsafe()
        {
            _rvmRec = new DenseTensor<float>[4];
            for (int i = 0; i < 4; i++)
                _rvmRec[i] = new DenseTensor<float>(new[] { 0f }, new[] { 1, 1, 1, 1 });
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

                    // Auto-detect RobustVideoMatting recurrent architecture (src + r1i..r4i + downsample_ratio -> pha)
                    var inMetaMap = _session.InputMetadata;
                    var outMetaMap = _session.OutputMetadata;

                    _isRvmRecurrent = inMetaMap.ContainsKey("src")
                                   && inMetaMap.ContainsKey("r1i")
                                   && inMetaMap.ContainsKey("downsample_ratio")
                                   && outMetaMap.ContainsKey("pha");

                    if (_isRvmRecurrent)
                    {
                        _inputName = "src";
                        _outputName = "pha";
                        _isNchw = true;
                        // 512x288 (16:9, div by 32): sharp full-body VR cutout @ 60+ FPS on DirectML GPU!
                        _inW = 512;
                        _inH = 288;
                        ResetRvmStatesUnsafe();
                    }
                    else
                    {
                        var inMeta = inMetaMap.First();
                        _inputName = inMeta.Key;
                        _outputName = outMetaMap.First().Key;

                        int[] dims = inMeta.Value.Dimensions;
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
                        else
                        {
                            _isNchw = true;
                            _inW = 256;
                            _inH = 256;
                        }
                    }

                    _inputBuffer = new float[3 * _inW * _inH];
                    _temporalMatte = new float[_inW * _inH];
                    IsModelLoaded = true;
                    string kindLbl = _isRvmRecurrent ? "IA Corps Entier RVM" : "IA Portrait";
                    StatusText = $"{kindLbl} prête ({Path.GetFileName(onnxPath)} — {(UsingGpuDirectMl ? "GPU DirectML" : "CPU")}, {_inW}x{_inH})";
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

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("VortexMR/1.1");

            Exception lastEx = null;

            // 1. Try RobustVideoMatting full-body model first (~14.3 MB)
            string rvmDest = Path.Combine(VortexMrSettings.ModelsDir, RvmModelFileName);
            string rvmTmp = rvmDest + ".tmp";
            foreach (string url in RvmDownloadUrls)
            {
                try
                {
                    StatusText = "Téléchargement IA Corps Entier (RVM ~14 Mo)...";
                    using var resp = await http.GetAsync(url, ct);
                    resp.EnsureSuccessStatusCode();
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                    if (bytes.Length < 1_000_000) continue;

                    await File.WriteAllBytesAsync(rvmTmp, bytes, ct);
                    File.Move(rvmTmp, rvmDest, true);

                    if (LoadModel(rvmDest))
                        return (true, $"IA Corps Entier RVM téléchargée et activée ({bytes.Length / (1024 * 1024.0):F1} Mo, {(UsingGpuDirectMl ? "GPU DirectML" : "CPU")}) !");
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    try { if (File.Exists(rvmTmp)) File.Delete(rvmTmp); } catch { }
                }
            }

            // 2. Fallback to lightweight MediaPipe Selfie Segmentation if GitHub Releases is unreachable
            string fallbackDest = Path.Combine(VortexMrSettings.ModelsDir, "selfie_segmentation.onnx");
            string fallbackTmp = fallbackDest + ".tmp";
            foreach (string url in FallbackPortraitUrls)
            {
                try
                {
                    StatusText = "Téléchargement du modèle IA léger...";
                    using var resp = await http.GetAsync(url, ct);
                    resp.EnsureSuccessStatusCode();
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                    if (bytes.Length < 50_000) continue;

                    await File.WriteAllBytesAsync(fallbackTmp, bytes, ct);
                    File.Move(fallbackTmp, fallbackDest, true);

                    if (LoadModel(fallbackDest))
                        return (true, $"Modèle IA léger téléchargé ({bytes.Length / 1024} Ko, {(UsingGpuDirectMl ? "GPU DirectML" : "CPU")}) !");
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    try { if (File.Exists(fallbackTmp)) File.Delete(fallbackTmp); } catch { }
                }
            }

            StatusText = "Téléchargement impossible — tu peux aussi importer un .onnx dans %APPDATA%\\VortexMR\\Models\\";
            return (false, $"Échec du téléchargement : {lastEx?.Message ?? "hors ligne"}");
        }

        /// <summary>
        /// Runs AI segmentation / full-body video matting on a webcam BGRA frame and outputs an R8 alpha matte.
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

                    if (outMatteR8 == null || outMatteR8.Length != pxCount)
                        outMatteR8 = new byte[pxCount];

                    if (_isRvmRecurrent)
                    {
                        if (_rvmRec == null) ResetRvmStatesUnsafe();

                        var srcTensor = new DenseTensor<float>(_inputBuffer, new[] { 1, 3, _inH, _inW });
                        var inputs = new List<NamedOnnxValue>(6)
                        {
                            NamedOnnxValue.CreateFromTensor("src", srcTensor),
                            NamedOnnxValue.CreateFromTensor("r1i", _rvmRec[0]),
                            NamedOnnxValue.CreateFromTensor("r2i", _rvmRec[1]),
                            NamedOnnxValue.CreateFromTensor("r3i", _rvmRec[2]),
                            NamedOnnxValue.CreateFromTensor("r4i", _rvmRec[3]),
                            NamedOnnxValue.CreateFromTensor("downsample_ratio", _rvmDownsample)
                        };

                        using var results = _session.Run(inputs);
                        Tensor<float> pha = null;
                        foreach (var r in results)
                        {
                            if (r.Name == "pha") pha = r.AsTensor<float>();
                            else if (r.Name == "r1o") _rvmRec[0] = CloneTensor(r.AsTensor<float>());
                            else if (r.Name == "r2o") _rvmRec[1] = CloneTensor(r.AsTensor<float>());
                            else if (r.Name == "r3o") _rvmRec[2] = CloneTensor(r.AsTensor<float>());
                            else if (r.Name == "r4o") _rvmRec[3] = CloneTensor(r.AsTensor<float>());
                        }

                        if (pha == null || pha.Length != pxCount) return false;

                        int idx = 0;
                        foreach (float val in pha)
                        {
                            outMatteR8[idx++] = (byte)Math.Clamp((int)(val * 255f), 0, 255);
                        }

                        // Subtle 3x3 feather to polish upscaled 512x288 matte edges
                        using var mMat = Mat.FromPixelData(_inH, _inW, MatType.CV_8UC1, outMatteR8);
                        Cv2.GaussianBlur(mMat, mMat, new Size(3, 3), 0);
                        return true;
                    }

                    // Standard single-frame ONNX portrait model (MediaPipe Selfie Segmentation / MODNet / SINet)
                    int[] shape = _isNchw ? new[] { 1, 3, _inH, _inW } : new[] { 1, _inH, _inW, 3 };
                    var tensor = new DenseTensor<float>(_inputBuffer, shape);
                    var singleInputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };

                    using var singleResults = _session.Run(singleInputs);
                    var output = singleResults.First().AsTensor<float>();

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

                    using var sMat = Mat.FromPixelData(_inH, _inW, MatType.CV_8UC1, outMatteR8);
                    Cv2.GaussianBlur(sMat, sMat, new Size(5, 5), 0);
                    return true;
                }
                catch
                {
                    if (_isRvmRecurrent) ResetRvmStatesUnsafe();
                    return false;
                }
            }
        }

        private static DenseTensor<float> CloneTensor(Tensor<float> src)
        {
            int[] dims = src.Dimensions.ToArray();
            float[] data = src.ToArray();
            return new DenseTensor<float>(data, dims);
        }

        private void DisposeSessionUnsafe()
        {
            IsModelLoaded = false;
            _isRvmRecurrent = false;
            _rvmRec = null;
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
