using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace VortexMR.App.Engine
{
    /// <summary>
    /// Real-time Direct3D 11 GPU Mixed Reality Compositor for VortexMR:
    /// - Opens Beat Saber Bridge's shared D3D11 Background & Foreground textures via OpenSharedResource (0-copy!)
    /// - Uploads webcam BGRA + optional AI/Difference matte
    /// - Runs a custom HLSL Pixel Shader (YCbCr Chroma Key + Despill OR AI Alpha Matte + Smart Beat Saber Foreground Alpha/Luma Recovery)
    /// - Renders to a D3D11_RESOURCE_MISC_SHARED output texture for zero-copy Spout2 output to OBS
    /// - Provides fast staging readback for the WPF live preview, Pop-Out OBS Window, and Virtual Camera
    /// </summary>
    public sealed class Direct3DCompositor : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        private struct CompositorParams
        {
            public Vector4 KeyColorAndMode;      // rgb = keyColor, w = keyingMode (0=Chroma, 1=AI, 2=None)
            public Vector4 ChromaParams;         // x = similarity, y = smoothness, z = despill, w = mirrorWebcam (0/1)
            public Vector4 CropParams;           // x = left, y = right, z = top, w = bottom
            public Vector4 AiAndFgParams;        // x = aiThreshold, y = aiSoftness, z = fgLumaCutoff, w = viewMode (0..4)
            public Vector4 Flags;                // x = hasGameBg, y = hasGameFg, z = hasWebcam, w = hasAiMatte
            public Vector4 GameModeParams;       // x = gameSourceMode (0=Bridge, 1=Quad4, 2=Window2D), y = hasWinTex
        }

        public const string CompositorHlsl = @"
Texture2D<float4> texBg     : register(t0);
Texture2D<float4> texFg     : register(t1);
Texture2D<float4> texCam    : register(t2);
Texture2D<float>  texMatte  : register(t3);
Texture2D<float4> texWin    : register(t4);
SamplerState      sampLin   : register(s0);

cbuffer Params : register(b0)
{
    float4 KeyColorAndMode;
    float4 ChromaParams;
    float4 CropParams;
    float4 AiAndFgParams;
    float4 Flags;
    float4 GameModeParams;
};

struct VSOut
{
    float4 pos : SV_POSITION;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv;
    o.pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float2 RgbToCbCr(float3 c)
{
    float cb = -0.168736 * c.r - 0.331264 * c.g + 0.500000 * c.b;
    float cr =  0.500000 * c.r - 0.418688 * c.g - 0.081312 * c.b;
    return float2(cb, cr);
}

float4 PSMain(VSOut inp) : SV_Target
{
    float2 uv = inp.uv;
    // Unity D3D11 RenderTextures are vertically flipped relative to D3D11 top-left UV
    float2 unityUv = float2(uv.x, 1.0 - uv.y);

    // 1. Game Background (Bridge GPU, OR SteamVR 4-Quadrant Bottom-Left, OR Full 2D Window!)
    float3 bgCol = float3(0.05, 0.06, 0.10);
    int gameMode = (int)(GameModeParams.x + 0.5);
    bool hasWin = GameModeParams.y > 0.5;

    if (gameMode == 1 && hasWin)
    {
        // SteamVR 4-Quadrant externalcamera.cfg: Bottom-Left quadrant = Background
        float2 bgQuadUv = float2(uv.x * 0.5, 0.5 + uv.y * 0.5);
        bgCol = texWin.Sample(sampLin, bgQuadUv).rgb;
    }
    else if (gameMode == 2 && hasWin)
    {
        // Universal 2D VR Game Window Overlay (Half-Life: Alyx, Ragnarock, Pavlov, Kayak VR, etc.)
        bgCol = texWin.Sample(sampLin, uv).rgb;
    }
    else if (Flags.x > 0.5)
    {
        bgCol = texBg.Sample(sampLin, unityUv).rgb;
    }
    else
    {
        float gx = step(0.97, frac(uv.x * 16.0));
        float gy = step(0.97, frac(uv.y * 9.0));
        float grid = max(gx, gy) * 0.07;
        bgCol += float3(grid * 0.4, grid * 0.7, grid * 1.4);
    }

    // 2. Webcam + Mirror + Crop
    float2 camUv = uv;
    if (ChromaParams.w > 0.5) camUv.x = 1.0 - camUv.x;

    bool insideCrop = (camUv.x >= CropParams.x) && (camUv.x <= 1.0 - CropParams.y) &&
                      (camUv.y >= CropParams.z) && (camUv.y <= 1.0 - CropParams.w);

    float3 camRgb = float3(0.0, 0.0, 0.0);
    float playerAlpha = 0.0;

    if (Flags.z > 0.5 && insideCrop)
    {
        camRgb = texCam.Sample(sampLin, camUv).rgb;
        float mode = KeyColorAndMode.w;

        if (mode < 0.5)
        {
            // YCbCr Chroma Key + Spill Suppression (Despill)
            float2 keyCC = RgbToCbCr(KeyColorAndMode.rgb);
            float2 pxCC  = RgbToCbCr(camRgb);
            float dist = distance(pxCC, keyCC);

            float sim = max(0.001, ChromaParams.x);
            float sm  = max(0.001, ChromaParams.y);
            playerAlpha = smoothstep(sim, sim + sm, dist);

            // Despill green/blue cast on hair & shoulders
            float despill = ChromaParams.z;
            if (despill > 0.001)
            {
                float maxRB = max(camRgb.r, camRgb.b);
                if (KeyColorAndMode.g >= KeyColorAndMode.b && camRgb.g > maxRB)
                {
                    float spill = (camRgb.g - maxRB) * despill;
                    camRgb.g -= spill;
                    camRgb.r += spill * 0.18;
                    camRgb.b += spill * 0.18;
                }
                else if (KeyColorAndMode.b > KeyColorAndMode.g && camRgb.b > max(camRgb.r, camRgb.g))
                {
                    float spill = (camRgb.b - max(camRgb.r, camRgb.g)) * despill;
                    camRgb.b -= spill;
                }
            }
        }
        else if (mode < 1.5)
        {
            // AI / Background-Diff Matte
            if (Flags.w > 0.5)
            {
                float m = texMatte.Sample(sampLin, camUv);
                float thr = AiAndFgParams.x;
                float soft = max(0.01, AiAndFgParams.y);
                playerAlpha = smoothstep(thr - soft * 0.5, thr + soft * 0.5, m);
            }
            else
            {
                playerAlpha = 1.0;
            }
        }
        else
        {
            // Passthrough (no keying)
            playerAlpha = 1.0;
        }
    }

    // 3. Game Foreground (Bridge GPU OR SteamVR 4-Quadrant Top-Left RGB + Top-Right Alpha Mask!)
    float4 fgSample = float4(0.0, 0.0, 0.0, 0.0);
    float fgAlpha = 0.0;
    if (gameMode == 1 && hasWin)
    {
        float2 fgQuadUv = float2(uv.x * 0.5, uv.y * 0.5);
        float2 fgMaskUv = float2(0.5 + uv.x * 0.5, uv.y * 0.5);
        fgSample = texWin.Sample(sampLin, fgQuadUv);
        float3 maskRgb = texWin.Sample(sampLin, fgMaskUv).rgb;
        fgAlpha = saturate(max(maskRgb.r, max(maskRgb.g, maskRgb.b)));
    }
    else if (gameMode == 0 && Flags.y > 0.5)
    {
        fgSample = texFg.Sample(sampLin, unityUv);
        float maxRgb = max(fgSample.r, max(fgSample.g, fgSample.b));
        float lumaCut = max(0.005, AiAndFgParams.z);
        // Combine true shader alpha with luma recovery so Beat Saber bloom-alpha sabers/notes NEVER vanish!
        float lumaAlpha = smoothstep(lumaCut, lumaCut + 0.06, maxRgb);
        fgAlpha = saturate(max(fgSample.a, lumaAlpha));
    }

    int viewMode = (int)(AiAndFgParams.w + 0.5);
    if (viewMode == 1) return float4(camRgb, 1.0);                             // Webcam Only (ideal for 3-point calibration!)
    if (viewMode == 2) return float4(playerAlpha, playerAlpha, playerAlpha, 1.0); // Alpha Mask Debug
    if (viewMode == 3) return float4(fgSample.rgb * fgAlpha, 1.0);             // Foreground Only
    if (viewMode == 4) return float4(bgCol, 1.0);                              // Background Only

    // Final 3-Layer Mixed Reality Composite: Background -> Keyed Player -> Foreground
    float3 comp = lerp(bgCol, camRgb, playerAlpha);
    comp = lerp(comp, fgSample.rgb, fgAlpha);
    return float4(saturate(comp), 1.0);
}
";

        private ID3D11Device _device;
        private ID3D11DeviceContext _context;
        private ID3D11VertexShader _vs;
        private ID3D11PixelShader _ps;
        private ID3D11SamplerState _sampler;
        private ID3D11Buffer _cbParams;

        // Shared output texture (for zero-copy Spout2) + CPU staging texture (for WPF UI & VirtualCam)
        private ID3D11Texture2D _outputTex;
        private ID3D11RenderTargetView _outputRtv;
        private ID3D11Texture2D _stagingTex;
        private IntPtr _outputSharedHandle;
        private int _outWidth;
        private int _outHeight;

        // Opened shared textures from Beat Saber Bridge
        private long _openedBgHandle;
        private long _openedFgHandle;
        private ID3D11Texture2D _bgTex;
        private ID3D11ShaderResourceView _bgSrv;
        private ID3D11Texture2D _fgTex;
        private ID3D11ShaderResourceView _fgSrv;

        // Dynamic Webcam & AI Matte textures
        private ID3D11Texture2D _camTex;
        private ID3D11ShaderResourceView _camSrv;
        private int _camW, _camH;

        private ID3D11Texture2D _matteTex;
        private ID3D11ShaderResourceView _matteSrv;
        private int _matteW, _matteH;

        private ID3D11Texture2D _winTex;
        private ID3D11ShaderResourceView _winSrv;
        private int _winW, _winH;

        public IntPtr OutputSharedHandle => _outputSharedHandle;
        public int OutputWidth => _outWidth;
        public int OutputHeight => _outHeight;
        public bool IsInitialized => _device != null && _ps != null;

        public bool Initialize(int width = 1280, int height = 720)
        {
            try
            {
                D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 },
                    out _device,
                    out _context).CheckError();

                ReadOnlyMemory<byte> vsBytecode = Compiler.Compile(CompositorHlsl, "VSMain", "Compositor.hlsl", "vs_5_0");
                ReadOnlyMemory<byte> psBytecode = Compiler.Compile(CompositorHlsl, "PSMain", "Compositor.hlsl", "ps_5_0");

                _vs = _device.CreateVertexShader(vsBytecode.Span);
                _ps = _device.CreatePixelShader(psBytecode.Span);

                _sampler = _device.CreateSamplerState(new SamplerDescription(
                    Filter.MinMagMipLinear,
                    TextureAddressMode.Clamp,
                    TextureAddressMode.Clamp,
                    TextureAddressMode.Clamp));

                _cbParams = _device.CreateBuffer(
                    (uint)Marshal.SizeOf<CompositorParams>(),
                    BindFlags.ConstantBuffer,
                    ResourceUsage.Dynamic,
                    CpuAccessFlags.Write);

                EnsureOutputTarget(width, height);
                return true;
            }
            catch
            {
                Dispose();
                return false;
            }
        }

        public static bool VerifyHlslCompiles(out string error)
        {
            error = null;
            try
            {
                Compiler.Compile(CompositorHlsl, "VSMain", "Compositor.hlsl", "vs_5_0");
                Compiler.Compile(CompositorHlsl, "PSMain", "Compositor.hlsl", "ps_5_0");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public void EnsureOutputTarget(int width, int height)
        {
            width = Math.Clamp(width, 320, 3840);
            height = Math.Clamp(height, 180, 2160);
            if (_outputTex != null && _outWidth == width && _outHeight == height)
                return;

            _outputRtv?.Dispose(); _outputRtv = null;
            _outputTex?.Dispose(); _outputTex = null;
            _stagingTex?.Dispose(); _stagingTex = null;
            _outputSharedHandle = IntPtr.Zero;

            var outDesc = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.Shared
            };

            _outputTex = _device.CreateTexture2D(outDesc);
            _outputRtv = _device.CreateRenderTargetView(_outputTex);

            using (var dxgiRes = _outputTex.QueryInterface<IDXGIResource>())
            {
                _outputSharedHandle = dxgiRes.SharedHandle;
            }

            var stgDesc = outDesc;
            stgDesc.Usage = ResourceUsage.Staging;
            stgDesc.BindFlags = BindFlags.None;
            stgDesc.CPUAccessFlags = CpuAccessFlags.Read;
            stgDesc.MiscFlags = ResourceOptionFlags.None;
            _stagingTex = _device.CreateTexture2D(stgDesc);

            _outWidth = width;
            _outHeight = height;
        }

        public void UpdateGameSharedHandles(long bgHandle, long fgHandle)
        {
            if (bgHandle != _openedBgHandle)
            {
                _bgSrv?.Dispose(); _bgSrv = null;
                _bgTex?.Dispose(); _bgTex = null;
                _openedBgHandle = bgHandle;

                if (bgHandle != 0)
                {
                    try
                    {
                        _bgTex = _device.OpenSharedResource<ID3D11Texture2D>(new IntPtr(bgHandle));
                        _bgSrv = _device.CreateShaderResourceView(_bgTex);
                    }
                    catch
                    {
                        _bgTex?.Dispose(); _bgTex = null;
                        _openedBgHandle = 0;
                    }
                }
            }

            if (fgHandle != _openedFgHandle)
            {
                _fgSrv?.Dispose(); _fgSrv = null;
                _fgTex?.Dispose(); _fgTex = null;
                _openedFgHandle = fgHandle;

                if (fgHandle != 0)
                {
                    try
                    {
                        _fgTex = _device.OpenSharedResource<ID3D11Texture2D>(new IntPtr(fgHandle));
                        _fgSrv = _device.CreateShaderResourceView(_fgTex);
                    }
                    catch
                    {
                        _fgTex?.Dispose(); _fgTex = null;
                        _openedFgHandle = 0;
                    }
                }
            }
        }

        public void UploadWebcamBgra(byte[] bgra, int width, int height)
        {
            if (bgra == null || width <= 0 || height <= 0) return;

            if (_camTex == null || _camW != width || _camH != height)
            {
                _camSrv?.Dispose(); _camSrv = null;
                _camTex?.Dispose(); _camTex = null;

                var desc = new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.Write
                };
                _camTex = _device.CreateTexture2D(desc);
                _camSrv = _device.CreateShaderResourceView(_camTex);
                _camW = width;
                _camH = height;
            }

            var mapped = _context.Map(_camTex, 0, MapMode.WriteDiscard);
            try
            {
                int srcStride = width * 4;
                int dstStride = (int)mapped.RowPitch;
                if (srcStride == dstStride)
                {
                    Marshal.Copy(bgra, 0, mapped.DataPointer, srcStride * height);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(bgra, y * srcStride, mapped.DataPointer + y * dstStride, srcStride);
                    }
                }
            }
            finally
            {
                _context.Unmap(_camTex, 0);
            }
        }

        public void UploadAiMatteR8(byte[] matteR8, int width, int height)
        {
            if (matteR8 == null || width <= 0 || height <= 0) return;

            if (_matteTex == null || _matteW != width || _matteH != height)
            {
                _matteSrv?.Dispose(); _matteSrv = null;
                _matteTex?.Dispose(); _matteTex = null;

                var desc = new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.R8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.Write
                };
                _matteTex = _device.CreateTexture2D(desc);
                _matteSrv = _device.CreateShaderResourceView(_matteTex);
                _matteW = width;
                _matteH = height;
            }

            var mapped = _context.Map(_matteTex, 0, MapMode.WriteDiscard);
            try
            {
                int dstStride = (int)mapped.RowPitch;
                if (width == dstStride)
                {
                    Marshal.Copy(matteR8, 0, mapped.DataPointer, width * height);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(matteR8, y * width, mapped.DataPointer + y * dstStride, width);
                    }
                }
            }
            finally
            {
                _context.Unmap(_matteTex, 0);
            }
        }

        public void UploadGameWindowBgra(byte[] bgra, int width, int height)
        {
            if (bgra == null || width <= 0 || height <= 0) return;

            if (_winTex == null || _winW != width || _winH != height)
            {
                _winSrv?.Dispose(); _winSrv = null;
                _winTex?.Dispose(); _winTex = null;

                var desc = new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.Write
                };
                _winTex = _device.CreateTexture2D(desc);
                _winSrv = _device.CreateShaderResourceView(_winTex);
                _winW = width;
                _winH = height;
            }

            var mapped = _context.Map(_winTex, 0, MapMode.WriteDiscard);
            try
            {
                int srcStride = width * 4;
                int dstStride = (int)mapped.RowPitch;
                if (srcStride == dstStride)
                {
                    Marshal.Copy(bgra, 0, mapped.DataPointer, srcStride * height);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(bgra, y * srcStride, mapped.DataPointer + y * dstStride, srcStride);
                    }
                }
            }
            finally
            {
                _context.Unmap(_winTex, 0);
            }
        }

        /// <summary>
        /// Renders the 3-layer Mixed Reality composite on the GPU into the shared output texture
        /// and copies the BGRA frame into outBgraBuffer for WPF Preview / Pop-Out Window / VirtualCam.
        /// </summary>
        public bool RenderComposite(
            VortexMrSettings cfg,
            PreviewViewMode viewMode,
            bool hasGameConnected,
            bool hasWebcam,
            bool hasAiMatte,
            ref byte[] outBgraBuffer,
            bool hasGameWindow = false)
        {
            if (!IsInitialized || _outputRtv == null) return false;

            // Map EmptyRoomSubtraction (3) to shader AI-matte path (1) since both use texMatte (t3)!
            float shaderKeyMode = cfg.KeyingMode == KeyingMode.EmptyRoomSubtraction ? 1f : (float)cfg.KeyingMode;
            var p = new CompositorParams
            {
                KeyColorAndMode = new Vector4(cfg.KeyColorR, cfg.KeyColorG, cfg.KeyColorB, shaderKeyMode),
                ChromaParams = new Vector4(cfg.ChromaSimilarity, cfg.ChromaSmoothness, cfg.ChromaDespill, cfg.MirrorWebcam ? 1f : 0f),
                CropParams = new Vector4(cfg.CropLeft, cfg.CropRight, cfg.CropTop, cfg.CropBottom),
                AiAndFgParams = new Vector4(cfg.AiThreshold, cfg.AiSoftness, cfg.FgLumaCutoff, (float)viewMode),
                Flags = new Vector4(
                    (hasGameConnected && _bgSrv != null) ? 1f : 0f,
                    (hasGameConnected && _fgSrv != null) ? 1f : 0f,
                    (hasWebcam && _camSrv != null) ? 1f : 0f,
                    (hasAiMatte && _matteSrv != null) ? 1f : 0f),
                GameModeParams = new Vector4(
                    (float)cfg.GameCaptureMode,
                    (hasGameWindow && _winSrv != null) ? 1f : 0f,
                    0f, 0f)
            };

            var cbMap = _context.Map(_cbParams, 0, MapMode.WriteDiscard);
            Marshal.StructureToPtr(p, cbMap.DataPointer, false);
            _context.Unmap(_cbParams, 0);

            _context.OMSetRenderTargets(_outputRtv);
            _context.RSSetViewport(new Viewport(0, 0, _outWidth, _outHeight));
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.IASetInputLayout(null);
            _context.VSSetShader(_vs);
            _context.PSSetShader(_ps);
            _context.PSSetConstantBuffer(0, _cbParams);
            _context.PSSetSampler(0, _sampler);
            _context.PSSetShaderResources(0, new[] { _bgSrv, _fgSrv, _camSrv, _matteSrv, _winSrv });

            _context.Draw(3, 0);
            _context.PSSetShaderResources(0, new ID3D11ShaderResourceView[] { null, null, null, null, null });
            _context.Flush();

            // Copy to CPU staging buffer for WPF Preview, Pop-Out OBS Window & Virtual Camera
            _context.CopyResource(_stagingTex, _outputTex);
            int expectedBytes = _outWidth * _outHeight * 4;
            if (outBgraBuffer == null || outBgraBuffer.Length != expectedBytes)
                outBgraBuffer = new byte[expectedBytes];

            var readMap = _context.Map(_stagingTex, 0, MapMode.Read);
            try
            {
                int rowBytes = _outWidth * 4;
                int srcPitch = (int)readMap.RowPitch;
                if (srcPitch == rowBytes)
                {
                    Marshal.Copy(readMap.DataPointer, outBgraBuffer, 0, expectedBytes);
                }
                else
                {
                    for (int y = 0; y < _outHeight; y++)
                    {
                        Marshal.Copy(readMap.DataPointer + y * srcPitch, outBgraBuffer, y * rowBytes, rowBytes);
                    }
                }
            }
            finally
            {
                _context.Unmap(_stagingTex, 0);
            }

            return true;
        }

        public void Dispose()
        {
            _bgSrv?.Dispose(); _bgTex?.Dispose();
            _fgSrv?.Dispose(); _fgTex?.Dispose();
            _camSrv?.Dispose(); _camTex?.Dispose();
            _matteSrv?.Dispose(); _matteTex?.Dispose();
            _winSrv?.Dispose(); _winTex?.Dispose();
            _outputRtv?.Dispose(); _outputTex?.Dispose();
            _stagingTex?.Dispose();
            _cbParams?.Dispose();
            _sampler?.Dispose();
            _ps?.Dispose();
            _vs?.Dispose();
            _context?.Dispose();
            _device?.Dispose();
            _device = null;
        }
    }
}
