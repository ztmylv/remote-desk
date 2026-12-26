#include "d3d11_mf_video.h"

#include <d3d11.h>
#include <d3d11_1.h>
#include <d3dcompiler.h>
#include <dxgi1_2.h>
#include <dxgi1_6.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mftransform.h>
#include <mferror.h>
#include <codecapi.h>
#include <icodecapi.h>
#include <wrl/client.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstring>
#include <mutex>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {

// Fallback GUID definitions if missing in older SDK headers.
static const GUID kCodecApiAvLowLatencyMode = { 0x9c27891a, 0xed7a, 0x40e1, { 0x88, 0xe8, 0xb2, 0x27, 0x27, 0xa0, 0x24, 0xee } };
static const GUID kMfLowLatency = { 0x9c27891a, 0xed7a, 0x40e1, { 0x88, 0xe8, 0xb2, 0x27, 0x27, 0xa0, 0x24, 0xee } };
static const GUID kMfTransformAsync = { 0xf81a699a, 0x649a, 0x497d, { 0x8c, 0x73, 0x29, 0xf8, 0xfe, 0xd6, 0xad, 0x7a } };
static const GUID kMfTransformAsyncUnlock = { 0xe5666d6b, 0x3422, 0x4eb6, { 0xa4, 0x21, 0xda, 0x7d, 0xb1, 0xf8, 0xe2, 0x07 } };

static const char* kVideoVertexShaderHlsl = R"HLSL(
struct VSOut {
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VSOut main(uint vid : SV_VertexID) {
    VSOut o;
    float2 grid = float2((vid << 1) & 2, vid & 2);
    o.pos = float4(grid * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.uv = grid;
    return o;
}
)HLSL";

static const char* kVideoPixelShaderHlsl = R"HLSL(
Texture2D texY  : register(t0);
Texture2D texUV : register(t1);
SamplerState samLinear : register(s0);

cbuffer Params : register(b0) {
    float2 texScale;
    float2 invTexSize;
    int formatMode;   // 0=NV12, 1=P010, 2=AYUV, 3=Y410
    int fullRange;    // 1=Full (0-255), 0=Limited (16-235)
    int colorSpace;   // 0=Rec601, 1=Rec709, 2=Rec2020
    int hdrMode;      // 0=SDR, 1=HDR10 passthrough, 2=HDR10->SDR tonemap
    float sharpness;  // 0..1
    float is10Bit;    // 1.0 for P010/Y410, 0.0 for NV12/AYUV
    float2 texOrigin;
};

float3 HdrPqToLinear(float3 pq) {
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float3 p = pow(max(pq, 0.0), 1.0 / m2);
    float3 num = max(p - c1, 0.0);
    float3 den = max(c2 - c3 * p, 1e-6);
    return pow(num / den, 1.0 / m1);
}

float3 LinearToSrgb(float3 c) {
    c = saturate(c);
    float3 lo = 12.92 * c;
    float3 hi = 1.055 * pow(max(c, 1e-6), 1.0 / 2.4) - 0.055;
    return lerp(lo, hi, step(0.0031308, c));
}

float3 AcesFilm(float3 x) {
    return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
}

float3 SampleRgb(float2 rawUv) {
    float2 maxUv = texOrigin + texScale;
    float2 uv = clamp(rawUv, texOrigin + 0.5 * invTexSize, maxUv - 0.5 * invTexSize);

    float y = 0.0;
    float cb = 0.5;
    float cr = 0.5;

    if (formatMode == 0 || formatMode == 1) {
        y = texY.SampleLevel(samLinear, uv, 0).r;
        // A 4:2:0 chroma texel spans two luma pixels in each direction.
        float2 chromaUv = clamp(rawUv, texOrigin + invTexSize, maxUv - invTexSize);
        float2 uvSample = texUV.SampleLevel(samLinear, chromaUv, 0).rg;
        cb = uvSample.x;
        cr = uvSample.y;
    } else if (formatMode == 2) {
        // DXGI_FORMAT_AYUV -> R8G8B8A8_UNORM: r=V, g=U, b=Y
        float4 ayuv = texY.SampleLevel(samLinear, uv, 0);
        y = ayuv.b;
        cb = ayuv.g;
        cr = ayuv.r;
    } else {
        // DXGI_FORMAT_Y410 -> R10G10B10A2_UNORM: r=U, g=Y, b=V
        float4 y410 = texY.SampleLevel(samLinear, uv, 0);
        y = y410.g;
        cb = y410.r;
        cr = y410.b;
    }

    if (fullRange != 0) {
        float mid = (is10Bit >= 0.5) ? (512.0 / 1023.0) : (128.0 / 255.0);
        cb -= mid;
        cr -= mid;
    } else {
        if (is10Bit >= 0.5) {
            y = (y - 64.0 / 1023.0) * (1023.0 / 876.0);
            cb = (cb - 512.0 / 1023.0) * (1023.0 / 896.0);
            cr = (cr - 512.0 / 1023.0) * (1023.0 / 896.0);
        } else {
            y = (y - 16.0 / 255.0) * (255.0 / 219.0);
            cb = (cb - 128.0 / 255.0) * (255.0 / 224.0);
            cr = (cr - 128.0 / 255.0) * (255.0 / 224.0);
        }
    }

    float3 rgb;
    if (colorSpace == 0) {
        // Rec.601
        rgb.r = y + 1.402 * cr;
        rgb.g = y - 0.344136 * cb - 0.714136 * cr;
        rgb.b = y + 1.772 * cb;
    } else if (colorSpace == 2) {
        // Rec.2020
        rgb.r = y + 1.4746 * cr;
        rgb.g = y - 0.164553 * cb - 0.571353 * cr;
        rgb.b = y + 1.8814 * cb;
    } else {
        // Rec.709
        rgb.r = y + 1.5748 * cr;
        rgb.g = y - 0.187324 * cb - 0.468124 * cr;
        rgb.b = y + 1.8556 * cb;
    }
    rgb = saturate(rgb);

    if (hdrMode == 2) {
        float3 lin2020 = HdrPqToLinear(rgb) * 40.0; // ~250 nits reference white
        float3 lin709;
        lin709.r =  1.660491 * lin2020.r - 0.587641 * lin2020.g - 0.072850 * lin2020.b;
        lin709.g = -0.124550 * lin2020.r + 1.132900 * lin2020.g - 0.008349 * lin2020.b;
        lin709.b = -0.018151 * lin2020.r - 0.100579 * lin2020.g + 1.118730 * lin2020.b;
        rgb = LinearToSrgb(AcesFilm(max(lin709, 0.0)));
    }
    return rgb;
}

float4 main(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target {
    float2 baseUv = texOrigin + uv * texScale;
    float3 c = SampleRgb(baseUv);

    if (sharpness > 0.001) {
        float3 n = SampleRgb(baseUv + float2(0.0, -invTexSize.y));
        float3 s = SampleRgb(baseUv + float2(0.0,  invTexSize.y));
        float3 w = SampleRgb(baseUv + float2(-invTexSize.x, 0.0));
        float3 e = SampleRgb(baseUv + float2( invTexSize.x, 0.0));

        float3 mn = min(c, min(min(n, s), min(w, e)));
        float3 mx = max(c, max(max(n, s), max(w, e)));

        float3 amp = sqrt(saturate(min(mn, 1.0 - mx) / max(mx, 1e-4)));
        float3 peak = -lerp(0.0, 0.18, saturate(sharpness));
        float3 weight = amp * peak;

        c = saturate((c + weight * (n + s + w + e)) / (1.0 + 4.0 * weight));
    }

    return float4(c, 1.0);
}
)HLSL";

struct ShaderParamsCB {
    float texScaleX;
    float texScaleY;
    float invTexW;
    float invTexH;
    int formatMode;
    int fullRange;
    int colorSpace;
    int hdrMode;
    float sharpness;
    float is10Bit;
    float texOriginX;
    float texOriginY;
};

static_assert(sizeof(ShaderParamsCB) == 48, "ShaderParamsCB must be 16-byte aligned");

struct VideoState {
    HWND hwnd = nullptr;
    int viewportW = 1280;
    int viewportH = 720;
    int streamW = 1920;
    int streamH = 1080;
    // MF buffers can include alignment padding outside the negotiated picture.
    int codedW = 1920;
    int codedH = 1080;
    RECT visible{0, 0, 1920, 1080};
    int redrawRate = 60;
    int videoFormat = VIDEO_FORMAT_H264;
    bool preferHw = true;
    bool fullColorRange = true;
    int activeColorSpace = COLORSPACE_REC_709;
    bool hdrActive = false;
    bool displaySupportsHdr = false;
    bool swapChain10Bit = false;
    bool hwAccelerated = false;
    bool isAsyncMft = false;
    bool mfStarted = false;
    bool comInited = false;
    DWORD comInitThreadId = 0;
    bool streamStarted = false;
    bool shaderReady = false;
    bool usingShaderRenderer = false;
    GUID outputSubtype = MFVideoFormat_NV12;
    DXGI_COLOR_SPACE_TYPE currentSwapChainColorSpace = DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709;

    ComPtr<ID3D11Device> d3dDevice;
    ComPtr<ID3D11DeviceContext> d3dContext;
    ComPtr<IDXGISwapChain1> swapChain;
    ComPtr<ID3D11RenderTargetView> backBufferRtv;
    ComPtr<ID3D11VideoDevice> videoDevice;
    ComPtr<ID3D11VideoContext> videoContext;
    ComPtr<ID3D11VideoProcessorEnumerator> vpEnum;
    ComPtr<ID3D11VideoProcessor> videoProcessor;

    // Embedded HLSL shader resources
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11SamplerState> linearSampler;
    ComPtr<ID3D11Buffer> psConstBuf;
    ComPtr<ID3D11Texture2D> shaderStagingTex;
    DXGI_FORMAT shaderStagingFmt = DXGI_FORMAT_UNKNOWN;
    UINT shaderStagingW = 0;
    UINT shaderStagingH = 0;
    ComPtr<ID3D11ShaderResourceView> cachedSrvY;
    ComPtr<ID3D11ShaderResourceView> cachedSrvUV;
    ID3D11Texture2D* cachedSrvTexPtr = nullptr;
    UINT cachedSrvSubIdx = UINT_MAX;
    DXGI_FORMAT cachedSrvFmt = DXGI_FORMAT_UNKNOWN;

    // CPU upload fallback texture (software MFT)
    ComPtr<ID3D11Texture2D> cpuUploadTex;
    DXGI_FORMAT cpuUploadFmt = DXGI_FORMAT_UNKNOWN;
    UINT cpuUploadW = 0;
    UINT cpuUploadH = 0;
    std::vector<uint8_t> cpuUploadBuffer;

    // Latest decoded native-resolution surface for original-quality screenshots
    ComPtr<ID3D11Texture2D> snapshotSrcTex;
    DXGI_FORMAT snapshotSrcFmt = DXGI_FORMAT_UNKNOWN;
    UINT snapshotSrcW = 0;
    UINT snapshotSrcH = 0;
    RECT snapshotVisible{ 0, 0, 0, 0 };
    int snapshotColorSpace = COLORSPACE_REC_709;
    bool snapshotFullRange = true;
    bool snapshotHdrActive = false;
    uint64_t latestFrameIndex = 0;

    // On-demand native-resolution BGRA capture target + CPU staging texture
    ComPtr<ID3D11Texture2D> snapshotRtTex;
    ComPtr<ID3D11RenderTargetView> snapshotRtv;
    ComPtr<ID3D11Texture2D> snapshotCpuTex;
    UINT snapshotOutW = 0;
    UINT snapshotOutH = 0;

    ComPtr<IMFDXGIDeviceManager> dxgiManager;
    UINT dxgiResetToken = 0;
    ComPtr<IMFTransform> decoder;
    ComPtr<IMFMediaEventGenerator> eventGen;

    unsigned skippedPresentations = 0;

    // Telemetry (protected by g_videoMutex)
    double lastRxFps = 0.0;
    double lastTxFps = 0.0;
    double lastDecodeMs = 0.0;
    uint32_t lastBitrateKbps = 0;
    std::chrono::steady_clock::time_point windowStart = std::chrono::steady_clock::now();
};

std::mutex g_videoMutex;
VideoState g_video;
std::atomic<int> g_sharpeningPercent{ 30 };
std::atomic<bool> g_stopping{ false };
std::atomic<uint64_t> g_pendingResizeDims{ 0 };
std::atomic<bool> g_resizePending{ false };
std::atomic<uint64_t> g_rxFramesInWindow{ 0 };
std::atomic<uint64_t> g_txFramesInWindow{ 0 };
std::atomic<uint64_t> g_bytesInWindow{ 0 };
std::atomic<uint32_t> g_droppedFrames{ 0 };

void ResetRenderCaches(VideoState& s) {
    s.cachedSrvY.Reset();
    s.cachedSrvUV.Reset();
    s.cachedSrvTexPtr = nullptr;
    s.cachedSrvSubIdx = UINT_MAX;
    s.cachedSrvFmt = DXGI_FORMAT_UNKNOWN;
    s.shaderStagingTex.Reset();
    s.shaderStagingFmt = DXGI_FORMAT_UNKNOWN;
    s.shaderStagingW = 0;
    s.shaderStagingH = 0;
}

GUID FormatToMfSubtype(int videoFormat) {
    if (videoFormat & VIDEO_FORMAT_MASK_AV1) return MFVideoFormat_AV1;
    if (videoFormat & VIDEO_FORMAT_MASK_H265) return MFVideoFormat_HEVC;
    return MFVideoFormat_H264;
}

int FormatToPrefCodec(int videoFormat) {
    if (videoFormat & VIDEO_FORMAT_MASK_AV1) return RD_PREF_CODEC_AV1;
    if (videoFormat & VIDEO_FORMAT_MASK_H265) return RD_PREF_CODEC_HEVC;
    return RD_PREF_CODEC_H264;
}

bool ProbeMftForSubtype(const GUID& inSubtype, const GUID& outSubtype) {
    MFT_REGISTER_TYPE_INFO inInfo{ MFMediaType_Video, inSubtype };
    MFT_REGISTER_TYPE_INFO outInfo{ MFMediaType_Video, outSubtype };
    IMFActivate** activates = nullptr;
    UINT32 count = 0;
    UINT32 flags = MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER;
    HRESULT hr = MFTEnumEx(MFT_CATEGORY_VIDEO_DECODER, flags, &inInfo, &outInfo, &activates, &count);
    if (FAILED(hr) || count == 0) {
        return false;
    }
    for (UINT32 i = 0; i < count; ++i) {
        if (activates[i]) activates[i]->Release();
    }
    CoTaskMemFree(activates);
    return true;
}

void DetectDisplayHdrSupport(VideoState& s) {
    s.displaySupportsHdr = false;
    if (!s.swapChain) {
        return;
    }
    ComPtr<IDXGIOutput> output;
    if (FAILED(s.swapChain->GetContainingOutput(&output)) || !output) {
        return;
    }
    ComPtr<IDXGIOutput6> output6;
    if (SUCCEEDED(output.As(&output6)) && output6) {
        DXGI_OUTPUT_DESC1 desc1{};
        if (SUCCEEDED(output6->GetDesc1(&desc1))) {
            s.displaySupportsHdr = (desc1.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020);
        }
    }
}

void ApplySwapChainColorSpace(VideoState& s) {
    if (!s.swapChain) {
        return;
    }
    ComPtr<IDXGISwapChain3> sc3;
    if (FAILED(s.swapChain.As(&sc3)) || !sc3) {
        return;
    }
    DXGI_COLOR_SPACE_TYPE target = (s.swapChain10Bit && s.hdrActive && s.displaySupportsHdr)
        ? DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020
        : DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709;
    UINT support = 0;
    if (SUCCEEDED(sc3->CheckColorSpaceSupport(target, &support)) &&
        (support & DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT)) {
        if (SUCCEEDED(sc3->SetColorSpace1(target))) {
            s.currentSwapChainColorSpace = target;
        }
    }
}

bool InitShaderPipeline(VideoState& s) {
    s.shaderReady = false;
    if (!s.d3dDevice) {
        return false;
    }

    ComPtr<ID3DBlob> vsBlob;
    ComPtr<ID3DBlob> psBlob;
    ComPtr<ID3DBlob> errBlob;

    UINT compileFlags = D3DCOMPILE_OPTIMIZATION_LEVEL3;
    HRESULT hr = D3DCompile(
        kVideoVertexShaderHlsl, std::strlen(kVideoVertexShaderHlsl),
        nullptr, nullptr, nullptr, "main", "vs_5_0", compileFlags, 0, &vsBlob, &errBlob);
    if (FAILED(hr)) {
        errBlob.Reset();
        hr = D3DCompile(
            kVideoVertexShaderHlsl, std::strlen(kVideoVertexShaderHlsl),
            nullptr, nullptr, nullptr, "main", "vs_4_0", compileFlags, 0, &vsBlob, &errBlob);
        if (FAILED(hr)) {
            return false;
        }
    }

    errBlob.Reset();
    hr = D3DCompile(
        kVideoPixelShaderHlsl, std::strlen(kVideoPixelShaderHlsl),
        nullptr, nullptr, nullptr, "main", "ps_5_0", compileFlags, 0, &psBlob, &errBlob);
    if (FAILED(hr)) {
        errBlob.Reset();
        hr = D3DCompile(
            kVideoPixelShaderHlsl, std::strlen(kVideoPixelShaderHlsl),
            nullptr, nullptr, nullptr, "main", "ps_4_0", compileFlags, 0, &psBlob, &errBlob);
        if (FAILED(hr)) {
            return false;
        }
    }

    if (FAILED(s.d3dDevice->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &s.vs)) ||
        FAILED(s.d3dDevice->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &s.ps))) {
        return false;
    }

    D3D11_SAMPLER_DESC sampDesc{};
    sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    sampDesc.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.MaxLOD = D3D11_FLOAT32_MAX;
    if (FAILED(s.d3dDevice->CreateSamplerState(&sampDesc, &s.linearSampler))) {
        return false;
    }

    D3D11_BUFFER_DESC cbDesc{};
    cbDesc.ByteWidth = sizeof(ShaderParamsCB);
    cbDesc.Usage = D3D11_USAGE_DEFAULT;
    cbDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    if (FAILED(s.d3dDevice->CreateBuffer(&cbDesc, nullptr, &s.psConstBuf))) {
        return false;
    }

    s.shaderReady = true;
    return true;
}

bool CreateBackBufferAndVp(VideoState& s) {
    s.backBufferRtv.Reset();
    ResetRenderCaches(s);

    ComPtr<ID3D11Texture2D> backBuffer;
    if (FAILED(s.swapChain->GetBuffer(0, IID_PPV_ARGS(&backBuffer)))) {
        return false;
    }
    if (FAILED(s.d3dDevice->CreateRenderTargetView(backBuffer.Get(), nullptr, &s.backBufferRtv))) {
        return false;
    }

    s.vpEnum.Reset();
    s.videoProcessor.Reset();

    if (s.videoDevice && s.videoContext) {
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc{};
        desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        desc.InputWidth = static_cast<UINT>((std::max)(16, s.codedW));
        desc.InputHeight = static_cast<UINT>((std::max)(16, s.codedH));
        desc.OutputWidth = static_cast<UINT>((std::max)(16, s.viewportW));
        desc.OutputHeight = static_cast<UINT>((std::max)(16, s.viewportH));
        desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

        if (SUCCEEDED(s.videoDevice->CreateVideoProcessorEnumerator(&desc, &s.vpEnum))) {
            s.videoDevice->CreateVideoProcessor(s.vpEnum.Get(), 0, &s.videoProcessor);
        }
    }

    DetectDisplayHdrSupport(s);
    ApplySwapChainColorSpace(s);
    return true;
}

bool InitD3D11(VideoState& s, HWND hwnd, int viewportW, int viewportH) {
    s.hwnd = hwnd;
    s.viewportW = (std::max)(16, viewportW);
    s.viewportH = (std::max)(16, viewportH);

    UINT createFlags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
    D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
    D3D_FEATURE_LEVEL obtainedLevel = D3D_FEATURE_LEVEL_11_0;

    HRESULT hr = D3D11CreateDevice(
        nullptr,
        D3D_DRIVER_TYPE_HARDWARE,
        nullptr,
        createFlags,
        levels,
        ARRAYSIZE(levels),
        D3D11_SDK_VERSION,
        &s.d3dDevice,
        &obtainedLevel,
        &s.d3dContext);

    if (FAILED(hr)) {
        hr = D3D11CreateDevice(
            nullptr,
            D3D_DRIVER_TYPE_WARP,
            nullptr,
            createFlags,
            levels,
            ARRAYSIZE(levels),
            D3D11_SDK_VERSION,
            &s.d3dDevice,
            &obtainedLevel,
            &s.d3dContext);
        if (FAILED(hr)) {
            return false;
        }
    }

    ComPtr<ID3D10Multithread> mt;
    if (SUCCEEDED(s.d3dDevice.As(&mt)) && mt) {
        mt->SetMultithreadProtected(TRUE);
    }

    // VideoDevice/Context are optional when using the HLSL shader pipeline, so don't fail InitD3D11 if unavailable.
    s.d3dDevice.As(&s.videoDevice);
    s.d3dContext.As(&s.videoContext);

    ComPtr<IDXGIDevice> dxgiDevice;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<IDXGIFactory2> factory;
    if (FAILED(s.d3dDevice.As(&dxgiDevice)) ||
        FAILED(dxgiDevice->GetAdapter(&adapter)) ||
        FAILED(adapter->GetParent(IID_PPV_ARGS(&factory)))) {
        return false;
    }

    auto tryCreateSwapChain = [&](DXGI_FORMAT fmt, DXGI_SCALING scaling) -> bool {
        DXGI_SWAP_CHAIN_DESC1 scDesc{};
        scDesc.Width = static_cast<UINT>(s.viewportW);
        scDesc.Height = static_cast<UINT>(s.viewportH);
        scDesc.Format = fmt;
        scDesc.SampleDesc.Count = 1;
        scDesc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        scDesc.BufferCount = 2;
        scDesc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        scDesc.Scaling = scaling;
        scDesc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        return SUCCEEDED(factory->CreateSwapChainForHwnd(s.d3dDevice.Get(), hwnd, &scDesc, nullptr, nullptr, &s.swapChain));
    };

    bool scCreated = false;
    s.swapChain10Bit = false;
    if (s.videoFormat & VIDEO_FORMAT_MASK_10BIT) {
        if (tryCreateSwapChain(DXGI_FORMAT_R10G10B10A2_UNORM, DXGI_SCALING_NONE) ||
            tryCreateSwapChain(DXGI_FORMAT_R10G10B10A2_UNORM, DXGI_SCALING_STRETCH)) {
            scCreated = true;
            s.swapChain10Bit = true;
        }
    }
    if (!scCreated) {
        if (tryCreateSwapChain(DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SCALING_NONE) ||
            tryCreateSwapChain(DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SCALING_STRETCH)) {
            scCreated = true;
        }
    }
    if (!scCreated) {
        return false;
    }

    factory->MakeWindowAssociation(hwnd, DXGI_MWA_NO_ALT_ENTER);

    if (FAILED(MFCreateDXGIDeviceManager(&s.dxgiResetToken, &s.dxgiManager))) {
        return false;
    }
    if (FAILED(s.dxgiManager->ResetDevice(s.d3dDevice.Get(), s.dxgiResetToken))) {
        return false;
    }

    InitShaderPipeline(s);
    return CreateBackBufferAndVp(s);
}

std::vector<GUID> BuildDesiredOutputSubtypes(int videoFormat) {
    const bool want444 = (videoFormat & VIDEO_FORMAT_MASK_YUV444) != 0;
    const bool want10 = (videoFormat & VIDEO_FORMAT_MASK_10BIT) != 0;

    std::vector<GUID> list;
    if (want444 && want10) {
        list = { MFVideoFormat_Y410, MFVideoFormat_AYUV, MFVideoFormat_P010, MFVideoFormat_NV12 };
    } else if (want444) {
        list = { MFVideoFormat_AYUV, MFVideoFormat_Y410, MFVideoFormat_NV12 };
    } else if (want10) {
        list = { MFVideoFormat_P010, MFVideoFormat_NV12 };
    } else {
        list = { MFVideoFormat_NV12 };
    }
    return list;
}

bool SelectDecoderOutputType(IMFTransform* mft, int videoFormat, GUID& chosenSubtype) {
    auto desired = BuildDesiredOutputSubtypes(videoFormat);

    std::vector<ComPtr<IMFMediaType>> available;
    for (DWORD i = 0; ; ++i) {
        ComPtr<IMFMediaType> outType;
        HRESULT hr = mft->GetOutputAvailableType(0, i, &outType);
        if (hr == MF_E_NO_MORE_TYPES || FAILED(hr)) {
            break;
        }
        available.push_back(outType);
    }

    for (const GUID& pref : desired) {
        for (const auto& outType : available) {
            GUID subtype{};
            if (SUCCEEDED(outType->GetGUID(MF_MT_SUBTYPE, &subtype)) && IsEqualGUID(subtype, pref)) {
                if (SUCCEEDED(mft->SetOutputType(0, outType.Get(), 0))) {
                    chosenSubtype = pref;
                    return true;
                }
            }
        }
    }
    return false;
}

bool TryCreateDecoderMft(VideoState& s, const GUID& subtype, const GUID* enumOutSubtype, UINT32 flags, bool attachDxgi) {
    MFT_REGISTER_TYPE_INFO inInfo{ MFMediaType_Video, subtype };
    MFT_REGISTER_TYPE_INFO outInfo{ MFMediaType_Video, enumOutSubtype ? *enumOutSubtype : MFVideoFormat_NV12 };
    IMFActivate** activates = nullptr;
    UINT32 count = 0;
    if (FAILED(MFTEnumEx(MFT_CATEGORY_VIDEO_DECODER, flags, &inInfo, enumOutSubtype ? &outInfo : nullptr, &activates, &count)) || count == 0) {
        return false;
    }

    bool ok = false;
    for (UINT32 i = 0; i < count && !ok; ++i) {
        ComPtr<IMFTransform> candidate;
        if (!activates[i] || FAILED(activates[i]->ActivateObject(IID_PPV_ARGS(&candidate)))) {
            continue;
        }

        ComPtr<IMFAttributes> attrs;
        UINT32 isAsync = 0;
        if (SUCCEEDED(candidate->GetAttributes(&attrs)) && attrs) {
            attrs->GetUINT32(kMfTransformAsync, &isAsync);
            if (isAsync) {
                attrs->SetUINT32(kMfTransformAsyncUnlock, TRUE);
            }
            attrs->SetUINT32(kMfLowLatency, TRUE);
        }

        ComPtr<ICodecAPI> codecApi;
        if (SUCCEEDED(candidate.As(&codecApi)) && codecApi) {
            VARIANT var;
            VariantInit(&var);
            var.vt = VT_BOOL;
            var.boolVal = VARIANT_TRUE;
            codecApi->SetValue(&kCodecApiAvLowLatencyMode, &var);
        }

        bool d3dBound = false;
        if (attachDxgi && s.dxgiManager) {
            if (SUCCEEDED(candidate->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, reinterpret_cast<ULONG_PTR>(s.dxgiManager.Get())))) {
                d3dBound = true;
            }
        }

        ComPtr<IMFMediaType> inputType;
        if (SUCCEEDED(MFCreateMediaType(&inputType))) {
            inputType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            inputType->SetGUID(MF_MT_SUBTYPE, subtype);
            MFSetAttributeSize(inputType.Get(), MF_MT_FRAME_SIZE, static_cast<UINT32>(s.streamW), static_cast<UINT32>(s.streamH));
            MFSetAttributeRatio(inputType.Get(), MF_MT_FRAME_RATE, static_cast<UINT32>(s.redrawRate), 1);
            inputType->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
            inputType->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, s.fullColorRange ? MFNominalRange_0_255 : MFNominalRange_16_235);
            inputType->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
            inputType->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);

            GUID chosenOut = MFVideoFormat_NV12;
            if (SUCCEEDED(candidate->SetInputType(0, inputType.Get(), 0)) && SelectDecoderOutputType(candidate.Get(), s.videoFormat, chosenOut)) {
                candidate->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
                candidate->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);

                s.decoder = candidate;
                s.outputSubtype = chosenOut;
                s.isAsyncMft = (isAsync != 0);
                if (s.isAsyncMft) {
                    s.decoder.As(&s.eventGen);
                }
                s.hwAccelerated = d3dBound;
                ok = true;
            }
        }

        if (!ok) {
            activates[i]->ShutdownObject();
        }
    }

    for (UINT32 i = 0; i < count; ++i) {
        if (activates[i]) activates[i]->Release();
    }
    CoTaskMemFree(activates);
    return ok;
}

void UpdateDecoderLayout(VideoState& s) {
    ComPtr<IMFMediaType> type;
    UINT32 w = 0, h = 0;
    if (FAILED(s.decoder->GetOutputCurrentType(0, &type)) ||
        FAILED(MFGetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, &w, &h)) ||
        !w || !h || w > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION || h > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION) {
        return;
    }

    const bool resized = w != static_cast<UINT32>(s.codedW) || h != static_cast<UINT32>(s.codedH);
    s.codedW = static_cast<int>(w);
    s.codedH = static_cast<int>(h);
    // Some MFTs omit the aperture or repeat the entire padded frame. Moonlight
    // negotiates the visible size at setup (e.g. 2160 lines in a 2176-line buffer).
    s.visible = {0, 0, std::min(s.streamW, s.codedW), std::min(s.streamH, s.codedH)};
    for (const auto& key : {MF_MT_MINIMUM_DISPLAY_APERTURE, MF_MT_GEOMETRIC_APERTURE}) {
        MFVideoArea area{};
        UINT32 size = 0;
        if (FAILED(type->GetBlob(key, reinterpret_cast<BYTE*>(&area), sizeof(area), &size)) ||
            size != sizeof(area)) continue;
        const LONG x = area.OffsetX.value, y = area.OffsetY.value;
        const LONG width = area.Area.cx, height = area.Area.cy;
        if (x < 0 || y < 0 || width <= 0 || height <= 0 ||
            width > s.codedW - x || height > s.codedH - y ||
            (width == s.codedW && height == s.codedH)) continue;
        s.visible = {x, y, x + width, y + height};
        break;
    }
    if (resized) CreateBackBufferAndVp(s);
}

bool InitDecoder(VideoState& s) {
    GUID subtype = FormatToMfSubtype(s.videoFormat);
    auto desiredOutputs = BuildDesiredOutputSubtypes(s.videoFormat);
    const GUID* primaryOut = desiredOutputs.empty() ? nullptr : &desiredOutputs[0];

    // Prefer synchronous MFT with D3D11VA hardware acceleration first, then async HW, then broader enum, then software fallback.
    if (s.preferHw) {
        if (TryCreateDecoderMft(s, subtype, primaryOut, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER, true)) {
            return true;
        }
        if (TryCreateDecoderMft(s, subtype, primaryOut, MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER, true)) {
            return true;
        }
        if (TryCreateDecoderMft(s, subtype, nullptr, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER, true)) {
            return true;
        }
    }

    if (TryCreateDecoderMft(s, subtype, primaryOut, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER, false)) {
        return true;
    }
    return TryCreateDecoderMft(s, subtype, nullptr, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER, false);
}

void ComputeLetterboxRect(int hostW, int hostH, int videoW, int videoH, RECT& outRect) {
    if (hostW <= 0 || hostH <= 0 || videoW <= 0 || videoH <= 0) {
        outRect = { 0, 0, (std::max)(1, hostW), (std::max)(1, hostH) };
        return;
    }

    double hostAspect = static_cast<double>(hostW) / hostH;
    double videoAspect = static_cast<double>(videoW) / videoH;
    int drawW = hostW;
    int drawH = hostH;
    int offX = 0;
    int offY = 0;

    if (hostAspect > videoAspect) {
        drawH = hostH;
        drawW = static_cast<int>(hostH * videoAspect + 0.5);
        offX = (hostW - drawW) / 2;
    } else if (hostAspect < videoAspect) {
        drawW = hostW;
        drawH = static_cast<int>(hostW / videoAspect + 0.5);
        offY = (hostH - drawH) / 2;
    }

    outRect.left = offX;
    outRect.top = offY;
    outRect.right = offX + drawW;
    outRect.bottom = offY + drawH;
}

bool GetShaderFormatInfo(DXGI_FORMAT dxgiFmt, int& formatMode, DXGI_FORMAT& srvY, DXGI_FORMAT& srvUV, bool& is10Bit) {
    switch (dxgiFmt) {
        case DXGI_FORMAT_NV12:
            formatMode = 0;
            srvY = DXGI_FORMAT_R8_UNORM;
            srvUV = DXGI_FORMAT_R8G8_UNORM;
            is10Bit = false;
            return true;
        case DXGI_FORMAT_P010:
            formatMode = 1;
            srvY = DXGI_FORMAT_R16_UNORM;
            srvUV = DXGI_FORMAT_R16G16_UNORM;
            is10Bit = true;
            return true;
        case DXGI_FORMAT_AYUV:
            formatMode = 2;
            srvY = DXGI_FORMAT_R8G8B8A8_UNORM;
            srvUV = DXGI_FORMAT_UNKNOWN;
            is10Bit = false;
            return true;
        case DXGI_FORMAT_Y410:
            formatMode = 3;
            srvY = DXGI_FORMAT_R10G10B10A2_UNORM;
            srvUV = DXGI_FORMAT_UNKNOWN;
            is10Bit = true;
            return true;
        default:
            return false;
    }
}

bool RenderWithShader(VideoState& s, ID3D11Texture2D* srcTex, const D3D11_TEXTURE2D_DESC& srcDesc, UINT subresourceIdx) {
    if (!s.shaderReady || !s.swapChain || !s.backBufferRtv || !s.vs || !s.ps || !s.linearSampler || !s.psConstBuf) {
        return false;
    }

    int formatMode = 0;
    DXGI_FORMAT srvYFmt = DXGI_FORMAT_UNKNOWN;
    DXGI_FORMAT srvUVFmt = DXGI_FORMAT_UNKNOWN;
    bool is10Bit = false;
    if (!GetShaderFormatInfo(srcDesc.Format, formatMode, srvYFmt, srvUVFmt, is10Bit)) {
        return false;
    }

    ID3D11Texture2D* sampleTex = srcTex;
    UINT sampleSub = subresourceIdx;

    if ((srcDesc.BindFlags & D3D11_BIND_SHADER_RESOURCE) == 0 || srcDesc.ArraySize > 1) {
        if (!s.shaderStagingTex ||
            s.shaderStagingFmt != srcDesc.Format ||
            s.shaderStagingW != srcDesc.Width ||
            s.shaderStagingH != srcDesc.Height) {
            s.shaderStagingTex.Reset();
            s.cachedSrvY.Reset();
            s.cachedSrvUV.Reset();
            s.cachedSrvTexPtr = nullptr;

            D3D11_TEXTURE2D_DESC stDesc{};
            stDesc.Width = srcDesc.Width;
            stDesc.Height = srcDesc.Height;
            stDesc.MipLevels = 1;
            stDesc.ArraySize = 1;
            stDesc.Format = srcDesc.Format;
            stDesc.SampleDesc.Count = 1;
            stDesc.Usage = D3D11_USAGE_DEFAULT;
            stDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;

            if (FAILED(s.d3dDevice->CreateTexture2D(&stDesc, nullptr, &s.shaderStagingTex))) {
                return false;
            }
            s.shaderStagingFmt = srcDesc.Format;
            s.shaderStagingW = srcDesc.Width;
            s.shaderStagingH = srcDesc.Height;
        }

        s.d3dContext->CopySubresourceRegion(s.shaderStagingTex.Get(), 0, 0, 0, 0, srcTex, subresourceIdx, nullptr);
        sampleTex = s.shaderStagingTex.Get();
        sampleSub = 0;
    }

    if (s.cachedSrvTexPtr != sampleTex ||
        s.cachedSrvSubIdx != sampleSub ||
        s.cachedSrvFmt != srcDesc.Format ||
        !s.cachedSrvY) {
        s.cachedSrvY.Reset();
        s.cachedSrvUV.Reset();

        D3D11_SHADER_RESOURCE_VIEW_DESC yDesc{};
        yDesc.Format = srvYFmt;
        yDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        yDesc.Texture2D.MostDetailedMip = 0;
        yDesc.Texture2D.MipLevels = 1;
        if (FAILED(s.d3dDevice->CreateShaderResourceView(sampleTex, &yDesc, &s.cachedSrvY))) {
            return false;
        }

        if (srvUVFmt != DXGI_FORMAT_UNKNOWN) {
            D3D11_SHADER_RESOURCE_VIEW_DESC uvDesc{};
            uvDesc.Format = srvUVFmt;
            uvDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
            uvDesc.Texture2D.MostDetailedMip = 0;
            uvDesc.Texture2D.MipLevels = 1;
            if (FAILED(s.d3dDevice->CreateShaderResourceView(sampleTex, &uvDesc, &s.cachedSrvUV))) {
                s.cachedSrvY.Reset();
                return false;
            }
        }

        s.cachedSrvTexPtr = sampleTex;
        s.cachedSrvSubIdx = sampleSub;
        s.cachedSrvFmt = srcDesc.Format;
    }

    const float clearColor[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
    ID3D11RenderTargetView* rtv = s.backBufferRtv.Get();
    s.d3dContext->OMSetRenderTargets(1, &rtv, nullptr);
    s.d3dContext->ClearRenderTargetView(rtv, clearColor);

    RECT dstRect{};
    ComputeLetterboxRect(s.viewportW, s.viewportH, s.visible.right - s.visible.left, s.visible.bottom - s.visible.top, dstRect);

    D3D11_VIEWPORT vp{};
    vp.TopLeftX = static_cast<FLOAT>(dstRect.left);
    vp.TopLeftY = static_cast<FLOAT>(dstRect.top);
    vp.Width = static_cast<FLOAT>((std::max)(1L, dstRect.right - dstRect.left));
    vp.Height = static_cast<FLOAT>((std::max)(1L, dstRect.bottom - dstRect.top));
    vp.MinDepth = 0.0f;
    vp.MaxDepth = 1.0f;
    s.d3dContext->RSSetViewports(1, &vp);

    ShaderParamsCB cb{};
    cb.invTexW = 1.0f / static_cast<float>((std::max)(1u, srcDesc.Width));
    cb.invTexH = 1.0f / static_cast<float>((std::max)(1u, srcDesc.Height));
    cb.texOriginX = s.visible.left * cb.invTexW;
    cb.texOriginY = s.visible.top * cb.invTexH;
    cb.texScaleX = (s.visible.right - s.visible.left) * cb.invTexW;
    cb.texScaleY = (s.visible.bottom - s.visible.top) * cb.invTexH;
    cb.formatMode = formatMode;
    cb.fullRange = s.fullColorRange ? 1 : 0;
    cb.colorSpace = s.hdrActive ? COLORSPACE_REC_2020 : s.activeColorSpace;
    cb.hdrMode = s.hdrActive ? ((s.swapChain10Bit && s.displaySupportsHdr) ? 1 : 2) : 0;
    cb.sharpness = static_cast<float>(std::clamp(g_sharpeningPercent.load(std::memory_order_relaxed), 0, 100)) / 100.0f;
    cb.is10Bit = is10Bit ? 1.0f : 0.0f;
    s.d3dContext->UpdateSubresource(s.psConstBuf.Get(), 0, nullptr, &cb, 0, 0);

    ID3D11ShaderResourceView* srvs[2] = { s.cachedSrvY.Get(), s.cachedSrvUV.Get() };
    ID3D11SamplerState* samplers[1] = { s.linearSampler.Get() };
    ID3D11Buffer* cbs[1] = { s.psConstBuf.Get() };

    s.d3dContext->IASetInputLayout(nullptr);
    s.d3dContext->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    s.d3dContext->VSSetShader(s.vs.Get(), nullptr, 0);
    s.d3dContext->PSSetShader(s.ps.Get(), nullptr, 0);
    s.d3dContext->PSSetConstantBuffers(0, 1, cbs);
    s.d3dContext->PSSetShaderResources(0, 2, srvs);
    s.d3dContext->PSSetSamplers(0, 1, samplers);

    s.d3dContext->Draw(3, 0);

    ID3D11ShaderResourceView* nullSrvs[2] = { nullptr, nullptr };
    s.d3dContext->PSSetShaderResources(0, 2, nullSrvs);

    s.swapChain->Present(0, 0);
    s.usingShaderRenderer = true;
    return true;
}

bool RenderWithVideoProcessor(VideoState& s, ID3D11Texture2D* srcTex, UINT subresourceIdx) {
    if (!s.swapChain || !s.backBufferRtv || !s.videoDevice || !s.videoContext || !s.videoProcessor || !s.vpEnum) {
        return false;
    }

    ComPtr<ID3D11Texture2D> backBuffer;
    if (FAILED(s.swapChain->GetBuffer(0, IID_PPV_ARGS(&backBuffer)))) {
        return false;
    }

    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inViewDesc{};
    inViewDesc.FourCC = 0;
    inViewDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    inViewDesc.Texture2D.MipSlice = 0;
    inViewDesc.Texture2D.ArraySlice = subresourceIdx;

    ComPtr<ID3D11VideoProcessorInputView> inputView;
    if (FAILED(s.videoDevice->CreateVideoProcessorInputView(srcTex, s.vpEnum.Get(), &inViewDesc, &inputView))) {
        return false;
    }

    D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outViewDesc{};
    outViewDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
    outViewDesc.Texture2D.MipSlice = 0;

    ComPtr<ID3D11VideoProcessorOutputView> outputView;
    if (FAILED(s.videoDevice->CreateVideoProcessorOutputView(backBuffer.Get(), s.vpEnum.Get(), &outViewDesc, &outputView))) {
        return false;
    }

    // Disable driver auto-processing (prevents unwanted blur/denoise/auto-contrast)
    s.videoContext->VideoProcessorSetStreamAutoProcessingMode(s.videoProcessor.Get(), 0, FALSE);

    ComPtr<ID3D11VideoContext1> vc1;
    if (SUCCEEDED(s.videoContext.As(&vc1)) && vc1) {
        DXGI_COLOR_SPACE_TYPE inCs = DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P709;
        if (s.hdrActive) {
            inCs = s.fullColorRange
                ? DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P2020
                : DXGI_COLOR_SPACE_YCBCR_STUDIO_G2084_LEFT_P2020;
        } else if (s.activeColorSpace == COLORSPACE_REC_601) {
            inCs = s.fullColorRange
                ? DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P601
                : DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P601;
        } else {
            inCs = s.fullColorRange
                ? DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P709
                : DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709;
        }
        vc1->VideoProcessorSetStreamColorSpace1(s.videoProcessor.Get(), 0, inCs);
        vc1->VideoProcessorSetOutputColorSpace1(s.videoProcessor.Get(), s.currentSwapChainColorSpace);
    } else {
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE streamCs{};
        streamCs.Usage = 0; // playback
        streamCs.RGB_Range = 0;
        streamCs.YCbCr_Matrix = (s.activeColorSpace == COLORSPACE_REC_601) ? 0 : 1; // 1 = BT.709
        streamCs.YCbCr_xvYCC = 0;
        streamCs.Nominal_Range = s.fullColorRange
            ? D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255
            : D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        s.videoContext->VideoProcessorSetStreamColorSpace(s.videoProcessor.Get(), 0, &streamCs);

        D3D11_VIDEO_PROCESSOR_COLOR_SPACE outCs{};
        outCs.Usage = 0;
        outCs.RGB_Range = 0; // Full 0-255 RGB output
        outCs.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        s.videoContext->VideoProcessorSetOutputColorSpace(s.videoProcessor.Get(), &outCs);
    }

    const float clearColor[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
    s.d3dContext->ClearRenderTargetView(s.backBufferRtv.Get(), clearColor);

    const RECT& srcRect = s.visible;
    RECT dstRect{};
    ComputeLetterboxRect(s.viewportW, s.viewportH, srcRect.right - srcRect.left, srcRect.bottom - srcRect.top, dstRect);

    s.videoContext->VideoProcessorSetStreamSourceRect(s.videoProcessor.Get(), 0, TRUE, &srcRect);
    s.videoContext->VideoProcessorSetStreamDestRect(s.videoProcessor.Get(), 0, TRUE, &dstRect);
    s.videoContext->VideoProcessorSetOutputTargetRect(s.videoProcessor.Get(), TRUE, &dstRect);

    D3D11_VIDEO_PROCESSOR_STREAM streamData{};
    streamData.Enable = TRUE;
    streamData.pInputSurface = inputView.Get();

    if (FAILED(s.videoContext->VideoProcessorBlt(s.videoProcessor.Get(), outputView.Get(), 0, 1, &streamData))) {
        return false;
    }

    s.swapChain->Present(0, 0);
    s.usingShaderRenderer = false;
    return true;
}

void ApplyPendingResizeLocked(VideoState& s) {
    if (!g_resizePending.exchange(false, std::memory_order_acq_rel)) {
        return;
    }

    const uint64_t packed = g_pendingResizeDims.load(std::memory_order_acquire);
    const int width = static_cast<int>(static_cast<uint32_t>(packed >> 32));
    const int height = static_cast<int>(static_cast<uint32_t>(packed & 0xFFFFFFFFu));
    if (!s.swapChain || width < 16 || height < 16) {
        return;
    }
    if (width == s.viewportW && height == s.viewportH) {
        return;
    }

    if (s.d3dContext) {
        s.d3dContext->OMSetRenderTargets(0, nullptr, nullptr);
    }
    s.backBufferRtv.Reset();
    ResetRenderCaches(s);

    const int prevW = s.viewportW;
    const int prevH = s.viewportH;
    if (SUCCEEDED(s.swapChain->ResizeBuffers(0, static_cast<UINT>(width), static_cast<UINT>(height), DXGI_FORMAT_UNKNOWN, 0))) {
        s.viewportW = width;
        s.viewportH = height;
    } else {
        s.viewportW = prevW;
        s.viewportH = prevH;
    }
    CreateBackBufferAndVp(s);
}

void UpdateSnapshotSurfaceLocked(VideoState& s, ID3D11Texture2D* srcTex, const D3D11_TEXTURE2D_DESC& srcDesc, UINT subresourceIdx) {
    if (!srcTex || !s.d3dDevice || !s.d3dContext) {
        return;
    }
    const LONG visW = s.visible.right - s.visible.left;
    const LONG visH = s.visible.bottom - s.visible.top;
    if (visW <= 0 || visH <= 0) {
        return;
    }

    if (!s.snapshotSrcTex ||
        s.snapshotSrcFmt != srcDesc.Format ||
        s.snapshotSrcW != srcDesc.Width ||
        s.snapshotSrcH != srcDesc.Height) {
        s.snapshotSrcTex.Reset();
        s.snapshotSrcFmt = DXGI_FORMAT_UNKNOWN;
        s.snapshotSrcW = 0;
        s.snapshotSrcH = 0;

        auto tryCreate = [&](UINT bindFlags) -> bool {
            D3D11_TEXTURE2D_DESC td{};
            td.Width = srcDesc.Width;
            td.Height = srcDesc.Height;
            td.MipLevels = 1;
            td.ArraySize = 1;
            td.Format = srcDesc.Format;
            td.SampleDesc.Count = 1;
            td.Usage = D3D11_USAGE_DEFAULT;
            td.BindFlags = bindFlags;
            return SUCCEEDED(s.d3dDevice->CreateTexture2D(&td, nullptr, &s.snapshotSrcTex));
        };

        if (!tryCreate(D3D11_BIND_SHADER_RESOURCE) && !tryCreate(0)) {
            return;
        }
        s.snapshotSrcFmt = srcDesc.Format;
        s.snapshotSrcW = srcDesc.Width;
        s.snapshotSrcH = srcDesc.Height;
    }

    s.d3dContext->CopySubresourceRegion(s.snapshotSrcTex.Get(), 0, 0, 0, 0, srcTex, subresourceIdx, nullptr);
    s.snapshotVisible = s.visible;
    s.snapshotColorSpace = s.activeColorSpace;
    s.snapshotFullRange = s.fullColorRange;
    s.snapshotHdrActive = s.hdrActive;
    ++s.latestFrameIndex;
}

bool CaptureSnapshotBgraLocked(VideoState& s, uint8_t* dstBgra, int dstStride) {
    if (!s.d3dDevice || !s.d3dContext || !s.snapshotSrcTex || !dstBgra) {
        return false;
    }
    const LONG visW = s.snapshotVisible.right - s.snapshotVisible.left;
    const LONG visH = s.snapshotVisible.bottom - s.snapshotVisible.top;
    if (visW <= 0 || visH <= 0 || dstStride < visW * 4) {
        return false;
    }

    const UINT outW = static_cast<UINT>(visW);
    const UINT outH = static_cast<UINT>(visH);

    if (!s.snapshotRtTex || !s.snapshotRtv || !s.snapshotCpuTex ||
        s.snapshotOutW != outW || s.snapshotOutH != outH) {
        s.snapshotCpuTex.Reset();
        s.snapshotRtv.Reset();
        s.snapshotRtTex.Reset();
        s.snapshotOutW = 0;
        s.snapshotOutH = 0;

        D3D11_TEXTURE2D_DESC rtDesc{};
        rtDesc.Width = outW;
        rtDesc.Height = outH;
        rtDesc.MipLevels = 1;
        rtDesc.ArraySize = 1;
        rtDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        rtDesc.SampleDesc.Count = 1;
        rtDesc.Usage = D3D11_USAGE_DEFAULT;
        rtDesc.BindFlags = D3D11_BIND_RENDER_TARGET;
        if (FAILED(s.d3dDevice->CreateTexture2D(&rtDesc, nullptr, &s.snapshotRtTex)) ||
            FAILED(s.d3dDevice->CreateRenderTargetView(s.snapshotRtTex.Get(), nullptr, &s.snapshotRtv))) {
            s.snapshotRtTex.Reset();
            s.snapshotRtv.Reset();
            return false;
        }

        D3D11_TEXTURE2D_DESC cpuDesc = rtDesc;
        cpuDesc.Usage = D3D11_USAGE_STAGING;
        cpuDesc.BindFlags = 0;
        cpuDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(s.d3dDevice->CreateTexture2D(&cpuDesc, nullptr, &s.snapshotCpuTex))) {
            s.snapshotRtTex.Reset();
            s.snapshotRtv.Reset();
            return false;
        }

        s.snapshotOutW = outW;
        s.snapshotOutH = outH;
    }

    bool converted = false;

    D3D11_TEXTURE2D_DESC srcDesc{};
    s.snapshotSrcTex->GetDesc(&srcDesc);

    if (s.shaderReady && s.vs && s.ps && s.linearSampler && s.psConstBuf &&
        (srcDesc.BindFlags & D3D11_BIND_SHADER_RESOURCE) != 0) {
        int formatMode = 0;
        DXGI_FORMAT srvYFmt = DXGI_FORMAT_UNKNOWN;
        DXGI_FORMAT srvUVFmt = DXGI_FORMAT_UNKNOWN;
        bool is10Bit = false;
        if (GetShaderFormatInfo(srcDesc.Format, formatMode, srvYFmt, srvUVFmt, is10Bit)) {
            ComPtr<ID3D11ShaderResourceView> srvY;
            ComPtr<ID3D11ShaderResourceView> srvUV;

            D3D11_SHADER_RESOURCE_VIEW_DESC yDesc{};
            yDesc.Format = srvYFmt;
            yDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
            yDesc.Texture2D.MostDetailedMip = 0;
            yDesc.Texture2D.MipLevels = 1;
            bool srvsOk = SUCCEEDED(s.d3dDevice->CreateShaderResourceView(s.snapshotSrcTex.Get(), &yDesc, &srvY));
            if (srvsOk && srvUVFmt != DXGI_FORMAT_UNKNOWN) {
                D3D11_SHADER_RESOURCE_VIEW_DESC uvDesc{};
                uvDesc.Format = srvUVFmt;
                uvDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
                uvDesc.Texture2D.MostDetailedMip = 0;
                uvDesc.Texture2D.MipLevels = 1;
                srvsOk = SUCCEEDED(s.d3dDevice->CreateShaderResourceView(s.snapshotSrcTex.Get(), &uvDesc, &srvUV));
            }

            if (srvsOk) {
                ID3D11RenderTargetView* rtv = s.snapshotRtv.Get();
                s.d3dContext->OMSetRenderTargets(1, &rtv, nullptr);

                D3D11_VIEWPORT vp{};
                vp.TopLeftX = 0.0f;
                vp.TopLeftY = 0.0f;
                vp.Width = static_cast<FLOAT>(outW);
                vp.Height = static_cast<FLOAT>(outH);
                vp.MinDepth = 0.0f;
                vp.MaxDepth = 1.0f;
                s.d3dContext->RSSetViewports(1, &vp);

                ShaderParamsCB cb{};
                cb.invTexW = 1.0f / static_cast<float>((std::max)(1u, srcDesc.Width));
                cb.invTexH = 1.0f / static_cast<float>((std::max)(1u, srcDesc.Height));
                cb.texOriginX = s.snapshotVisible.left * cb.invTexW;
                cb.texOriginY = s.snapshotVisible.top * cb.invTexH;
                cb.texScaleX = static_cast<float>(outW) * cb.invTexW;
                cb.texScaleY = static_cast<float>(outH) * cb.invTexH;
                cb.formatMode = formatMode;
                cb.fullRange = s.snapshotFullRange ? 1 : 0;
                cb.colorSpace = s.snapshotHdrActive ? COLORSPACE_REC_2020 : s.snapshotColorSpace;
                cb.hdrMode = s.snapshotHdrActive ? 2 : 0; // Always tonemap HDR10 to SDR sRGB for 8-bit PNG
                cb.sharpness = 0.0f; // Original-quality screenshot without artificial sharpening
                cb.is10Bit = is10Bit ? 1.0f : 0.0f;
                s.d3dContext->UpdateSubresource(s.psConstBuf.Get(), 0, nullptr, &cb, 0, 0);

                ID3D11ShaderResourceView* srvs[2] = { srvY.Get(), srvUV.Get() };
                ID3D11SamplerState* samplers[1] = { s.linearSampler.Get() };
                ID3D11Buffer* cbs[1] = { s.psConstBuf.Get() };

                s.d3dContext->IASetInputLayout(nullptr);
                s.d3dContext->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                s.d3dContext->VSSetShader(s.vs.Get(), nullptr, 0);
                s.d3dContext->PSSetShader(s.ps.Get(), nullptr, 0);
                s.d3dContext->PSSetConstantBuffers(0, 1, cbs);
                s.d3dContext->PSSetShaderResources(0, 2, srvs);
                s.d3dContext->PSSetSamplers(0, 1, samplers);

                s.d3dContext->Draw(3, 0);

                ID3D11ShaderResourceView* nullSrvs[2] = { nullptr, nullptr };
                s.d3dContext->PSSetShaderResources(0, 2, nullSrvs);
                s.d3dContext->OMSetRenderTargets(0, nullptr, nullptr);
                converted = true;
            }
        }
    }

    if (!converted && s.videoDevice && s.videoContext) {
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc{};
        desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        desc.InputWidth = srcDesc.Width;
        desc.InputHeight = srcDesc.Height;
        desc.OutputWidth = outW;
        desc.OutputHeight = outH;
        desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

        ComPtr<ID3D11VideoProcessorEnumerator> snapVpEnum;
        ComPtr<ID3D11VideoProcessor> snapVp;
        if (SUCCEEDED(s.videoDevice->CreateVideoProcessorEnumerator(&desc, &snapVpEnum)) &&
            SUCCEEDED(s.videoDevice->CreateVideoProcessor(snapVpEnum.Get(), 0, &snapVp))) {
            D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inDesc{};
            inDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
            ComPtr<ID3D11VideoProcessorInputView> inView;

            D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outDesc{};
            outDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
            ComPtr<ID3D11VideoProcessorOutputView> outView;

            if (SUCCEEDED(s.videoDevice->CreateVideoProcessorInputView(s.snapshotSrcTex.Get(), snapVpEnum.Get(), &inDesc, &inView)) &&
                SUCCEEDED(s.videoDevice->CreateVideoProcessorOutputView(s.snapshotRtTex.Get(), snapVpEnum.Get(), &outDesc, &outView))) {
                RECT dstRect{ 0, 0, static_cast<LONG>(outW), static_cast<LONG>(outH) };
                s.videoContext->VideoProcessorSetStreamAutoProcessingMode(snapVp.Get(), 0, FALSE);
                s.videoContext->VideoProcessorSetStreamSourceRect(snapVp.Get(), 0, TRUE, &s.snapshotVisible);
                s.videoContext->VideoProcessorSetStreamDestRect(snapVp.Get(), 0, TRUE, &dstRect);
                s.videoContext->VideoProcessorSetOutputTargetRect(snapVp.Get(), TRUE, &dstRect);

                D3D11_VIDEO_PROCESSOR_STREAM stream{};
                stream.Enable = TRUE;
                stream.pInputSurface = inView.Get();
                converted = SUCCEEDED(s.videoContext->VideoProcessorBlt(snapVp.Get(), outView.Get(), 0, 1, &stream));
            }
        }
    }

    if (!converted) {
        return false;
    }

    s.d3dContext->CopyResource(s.snapshotCpuTex.Get(), s.snapshotRtTex.Get());

    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (FAILED(s.d3dContext->Map(s.snapshotCpuTex.Get(), 0, D3D11_MAP_READ, 0, &mapped)) || !mapped.pData) {
        return false;
    }

    const size_t rowBytes = static_cast<size_t>(outW) * 4;
    const uint8_t* srcPtr = static_cast<const uint8_t*>(mapped.pData);
    for (UINT y = 0; y < outH; ++y) {
        std::memcpy(
            dstBgra + static_cast<size_t>(y) * static_cast<size_t>(dstStride),
            srcPtr + static_cast<size_t>(y) * static_cast<size_t>(mapped.RowPitch),
            rowBytes);
    }
    s.d3dContext->Unmap(s.snapshotCpuTex.Get(), 0);
    return true;
}

bool RenderTextureToSwapChain(VideoState& s, ID3D11Texture2D* srcTex, UINT subresourceIdx) {
    if (!srcTex) {
        return false;
    }

    ApplyPendingResizeLocked(s);

    D3D11_TEXTURE2D_DESC srcDesc{};
    srcTex->GetDesc(&srcDesc);
    if (s.visible.right > static_cast<LONG>(srcDesc.Width) ||
        s.visible.bottom > static_cast<LONG>(srcDesc.Height)) return false;

    const bool rendered = RenderWithShader(s, srcTex, srcDesc, subresourceIdx) ||
                          RenderWithVideoProcessor(s, srcTex, subresourceIdx);
    if (rendered) {
        UpdateSnapshotSurfaceLocked(s, srcTex, srcDesc, subresourceIdx);
    }
    return rendered;
}

void GetCpuUploadLayout(const GUID& subtype, UINT texW, UINT texH, DXGI_FORMAT& outFmt, size_t& outTightRow, UINT& outTotalRows) {
    if (IsEqualGUID(subtype, MFVideoFormat_P010)) {
        outFmt = DXGI_FORMAT_P010;
        outTightRow = static_cast<size_t>(texW) * 2;
        outTotalRows = texH + texH / 2;
    } else if (IsEqualGUID(subtype, MFVideoFormat_AYUV)) {
        outFmt = DXGI_FORMAT_AYUV;
        outTightRow = static_cast<size_t>(texW) * 4;
        outTotalRows = texH;
    } else if (IsEqualGUID(subtype, MFVideoFormat_Y410)) {
        outFmt = DXGI_FORMAT_Y410;
        outTightRow = static_cast<size_t>(texW) * 4;
        outTotalRows = texH;
    } else {
        outFmt = DXGI_FORMAT_NV12;
        outTightRow = texW;
        outTotalRows = texH + texH / 2;
    }
}

bool RenderOutputSample(VideoState& s, IMFSample* sample) {
    ComPtr<IMFMediaBuffer> mediaBuffer;
    if (FAILED(sample->GetBufferByIndex(0, &mediaBuffer))) {
        return false;
    }

    ComPtr<IMFDXGIBuffer> dxgiBuffer;
    if (SUCCEEDED(mediaBuffer.As(&dxgiBuffer)) && dxgiBuffer) {
        ComPtr<ID3D11Texture2D> tex;
        UINT subIdx = 0;
        if (SUCCEEDED(dxgiBuffer->GetResource(IID_PPV_ARGS(&tex))) &&
            SUCCEEDED(dxgiBuffer->GetSubresourceIndex(&subIdx))) {
            return RenderTextureToSwapChain(s, tex.Get(), subIdx);
        }
    }

    // CPU buffer upload fallback (software MFT)
    UINT texW = static_cast<UINT>((std::max)(16, (s.codedW + 1) & ~1));
    UINT texH = static_cast<UINT>((std::max)(16, (s.codedH + 1) & ~1));
    DXGI_FORMAT uploadFmt = DXGI_FORMAT_NV12;
    size_t tightRow = 0;
    UINT totalRows = 0;
    GetCpuUploadLayout(s.outputSubtype, texW, texH, uploadFmt, tightRow, totalRows);

    if (!s.cpuUploadTex || s.cpuUploadFmt != uploadFmt || s.cpuUploadW != texW || s.cpuUploadH != texH) {
        s.cpuUploadTex.Reset();
        auto tryCreateUpload = [&](UINT bindFlags) -> bool {
            D3D11_TEXTURE2D_DESC td{};
            td.Width = texW;
            td.Height = texH;
            td.MipLevels = 1;
            td.ArraySize = 1;
            td.Format = uploadFmt;
            td.SampleDesc.Count = 1;
            td.Usage = D3D11_USAGE_DEFAULT;
            td.BindFlags = bindFlags;
            return SUCCEEDED(s.d3dDevice->CreateTexture2D(&td, nullptr, &s.cpuUploadTex));
        };
        if (!tryCreateUpload(D3D11_BIND_SHADER_RESOURCE) &&
            !tryCreateUpload(D3D11_BIND_DECODER) &&
            !tryCreateUpload(0)) {
            return false;
        }
        s.cpuUploadFmt = uploadFmt;
        s.cpuUploadW = texW;
        s.cpuUploadH = texH;
    }

    size_t tightTotal = tightRow * totalRows;
    s.cpuUploadBuffer.resize(tightTotal);

    ComPtr<IMF2DBuffer> buf2d;
    if (SUCCEEDED(mediaBuffer.As(&buf2d)) && buf2d) {
        BYTE* scan0 = nullptr;
        LONG pitch = 0;
        if (SUCCEEDED(buf2d->Lock2D(&scan0, &pitch))) {
            for (UINT r = 0; r < totalRows; ++r) {
                std::memcpy(s.cpuUploadBuffer.data() + r * tightRow, scan0 + static_cast<size_t>(r) * pitch, tightRow);
            }
            buf2d->Unlock2D();
        } else {
            return false;
        }
    } else {
        BYTE* rawPtr = nullptr;
        DWORD maxLen = 0, curLen = 0;
        if (SUCCEEDED(mediaBuffer->Lock(&rawPtr, &maxLen, &curLen))) {
            size_t toCopy = (std::min)(tightTotal, static_cast<size_t>(curLen));
            std::memcpy(s.cpuUploadBuffer.data(), rawPtr, toCopy);
            mediaBuffer->Unlock();
        } else {
            return false;
        }
    }

    s.d3dContext->UpdateSubresource(s.cpuUploadTex.Get(), 0, nullptr, s.cpuUploadBuffer.data(), static_cast<UINT>(tightRow), 0);
    return RenderTextureToSwapChain(s, s.cpuUploadTex.Get(), 0);
}

bool DrainDecoderOutput(VideoState& s) {
    bool renderedAny = false;
    while (!g_stopping.load(std::memory_order_acquire)) {
        MFT_OUTPUT_STREAM_INFO info{};
        s.decoder->GetOutputStreamInfo(0, &info);

        MFT_OUTPUT_DATA_BUFFER outBuf{};
        ComPtr<IMFSample> callerSample;
        if (!(info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES))) {
            if (FAILED(MFCreateSample(&callerSample))) {
                break;
            }
            DWORD fallbackSize = static_cast<DWORD>(s.codedW * s.codedH * 4);
            ComPtr<IMFMediaBuffer> mb;
            if (FAILED(MFCreateMemoryBuffer(info.cbSize > 0 ? info.cbSize : fallbackSize, &mb))) {
                break;
            }
            callerSample->AddBuffer(mb.Get());
            outBuf.pSample = callerSample.Get();
        }

        DWORD status = 0;
        HRESULT hr = s.decoder->ProcessOutput(0, 1, &outBuf, &status);
        if (outBuf.pEvents) {
            outBuf.pEvents->Release();
            outBuf.pEvents = nullptr;
        }

        if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
            GUID newSub = s.outputSubtype;
            if (SelectDecoderOutputType(s.decoder.Get(), s.videoFormat, newSub)) {
                s.outputSubtype = newSub;
                UpdateDecoderLayout(s);
            }
            if (outBuf.pSample && !callerSample) outBuf.pSample->Release();
            continue;
        }

        if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT || FAILED(hr)) {
            if (outBuf.pSample && !callerSample) outBuf.pSample->Release();
            break;
        }

        if (outBuf.pSample) {
            // Decode all reference frames. During bursts skip only stale presentations,
            // and still show at least one in three frames under sustained overload.
            if (s.skippedPresentations < 2 && LiGetPendingVideoFrames() >= 2) {
                ++s.skippedPresentations;
            } else {
                s.skippedPresentations = 0;
                if (RenderOutputSample(s, outBuf.pSample)) {
                    g_txFramesInWindow.fetch_add(1, std::memory_order_relaxed);
                    renderedAny = true;
                }
            }
            if (!callerSample) {
                outBuf.pSample->Release();
            }
        }
    }
    return renderedAny;
}

void UpdateTelemetryWindow(VideoState& s, double decodeMs) {
    s.lastDecodeMs = (s.lastDecodeMs == 0.0) ? decodeMs : (s.lastDecodeMs * 0.8 + decodeMs * 0.2);

    auto now = std::chrono::steady_clock::now();
    auto elapsedMs = std::chrono::duration_cast<std::chrono::milliseconds>(now - s.windowStart).count();
    if (elapsedMs >= 500) {
        double secs = elapsedMs / 1000.0;
        uint64_t rx = g_rxFramesInWindow.exchange(0, std::memory_order_relaxed);
        uint64_t tx = g_txFramesInWindow.exchange(0, std::memory_order_relaxed);
        uint64_t bytes = g_bytesInWindow.exchange(0, std::memory_order_relaxed);
        s.lastRxFps = rx / secs;
        s.lastTxFps = tx / secs;
        s.lastBitrateKbps = static_cast<uint32_t>((bytes * 8.0) / (secs * 1000.0));
        s.windowStart = now;
    }
}

// Unlocked cleanup helper: operates on an owned VideoState without acquiring g_videoMutex.
void RdVideoCleanupLocked(VideoState& s) {
    s.streamStarted = false;

    if (s.decoder) {
        s.decoder->ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
        s.decoder->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
    }
    s.eventGen.Reset();
    s.decoder.Reset();
    s.dxgiManager.Reset();
    ResetRenderCaches(s);
    s.psConstBuf.Reset();
    s.linearSampler.Reset();
    s.ps.Reset();
    s.vs.Reset();
    s.shaderReady = false;
    s.usingShaderRenderer = false;
    s.cpuUploadTex.Reset();
    s.cpuUploadFmt = DXGI_FORMAT_UNKNOWN;
    s.cpuUploadW = 0;
    s.cpuUploadH = 0;
    s.snapshotCpuTex.Reset();
    s.snapshotRtv.Reset();
    s.snapshotRtTex.Reset();
    s.snapshotSrcTex.Reset();
    s.snapshotSrcFmt = DXGI_FORMAT_UNKNOWN;
    s.snapshotSrcW = 0;
    s.snapshotSrcH = 0;
    s.snapshotOutW = 0;
    s.snapshotOutH = 0;
    s.latestFrameIndex = 0;
    s.videoProcessor.Reset();
    s.vpEnum.Reset();
    s.videoContext.Reset();
    s.videoDevice.Reset();
    if (s.d3dContext) {
        s.d3dContext->OMSetRenderTargets(0, nullptr, nullptr);
    }
    s.backBufferRtv.Reset();
    s.swapChain.Reset();
    s.d3dContext.Reset();
    s.d3dDevice.Reset();
    s.cpuUploadBuffer.clear();

    if (s.mfStarted) {
        MFShutdown();
        s.mfStarted = false;
    }
    if (s.comInited) {
        if (s.comInitThreadId == GetCurrentThreadId()) {
            CoUninitialize();
        }
        s.comInited = false;
        s.comInitThreadId = 0;
    }
}

} // namespace

uint32_t RdQuerySupportedVideoCodecs() {
    HRESULT comHr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    HRESULT mfHr = MFStartup(MF_VERSION);

    uint32_t mask = RD_CODEC_H264; // Always claim H.264 (inbox MS decoder available on Win10/11)
    if (SUCCEEDED(mfHr)) {
        if (ProbeMftForSubtype(MFVideoFormat_H264, MFVideoFormat_NV12)) mask |= RD_CODEC_H264;
        if (ProbeMftForSubtype(MFVideoFormat_HEVC, MFVideoFormat_NV12)) mask |= RD_CODEC_HEVC;
        if (ProbeMftForSubtype(MFVideoFormat_AV1,  MFVideoFormat_NV12)) mask |= RD_CODEC_AV1;

        if (ProbeMftForSubtype(MFVideoFormat_HEVC, MFVideoFormat_P010)) mask |= RD_CODEC_HEVC_10BIT;
        if (ProbeMftForSubtype(MFVideoFormat_AV1,  MFVideoFormat_P010)) mask |= RD_CODEC_AV1_10BIT;

        if (ProbeMftForSubtype(MFVideoFormat_H264, MFVideoFormat_AYUV)) {
            mask |= RD_CODEC_H264_444;
        }
        if (ProbeMftForSubtype(MFVideoFormat_HEVC, MFVideoFormat_AYUV) ||
            ProbeMftForSubtype(MFVideoFormat_HEVC, MFVideoFormat_Y410)) {
            mask |= RD_CODEC_HEVC_444;
        }
        if (ProbeMftForSubtype(MFVideoFormat_AV1, MFVideoFormat_AYUV) ||
            ProbeMftForSubtype(MFVideoFormat_AV1, MFVideoFormat_Y410)) {
            mask |= RD_CODEC_AV1_444;
        }
        MFShutdown();
    }
    if (SUCCEEDED(comHr)) {
        CoUninitialize();
    }
    return mask;
}

int RdVideoSetup(int videoFormat, int width, int height, int redrawRate, HWND hwnd, int viewportW, int viewportH, int hardwareDecode, int fullColorRange, int sharpeningPercent) {
    // 1. Move any prior pipeline out under lock and tear it down outside g_videoMutex.
    VideoState previous{};
    {
        std::lock_guard<std::mutex> lock(g_videoMutex);
        previous = std::move(g_video);
        g_video = VideoState{};
        g_stopping.store(false, std::memory_order_release);
        g_sharpeningPercent.store(std::clamp(sharpeningPercent, 0, 100), std::memory_order_relaxed);
        g_rxFramesInWindow.store(0, std::memory_order_relaxed);
        g_txFramesInWindow.store(0, std::memory_order_relaxed);
        g_bytesInWindow.store(0, std::memory_order_relaxed);
        g_droppedFrames.store(0, std::memory_order_relaxed);
    }
    RdVideoCleanupLocked(previous);

    // 2. Stage D3D11, DXGI SwapChain (CreateSwapChainForHwnd / MakeWindowAssociation may
    //    synchronously SendMessage to hwnd), shaders, and MFT decoder WITHOUT holding g_videoMutex.
    VideoState staged{};
    staged.videoFormat = videoFormat;
    staged.streamW = width;
    staged.streamH = height;
    staged.codedW = width;
    staged.codedH = height;
    staged.visible = {0, 0, width, height};
    staged.redrawRate = redrawRate > 0 ? redrawRate : 60;
    staged.preferHw = (hardwareDecode != 0);
    staged.fullColorRange = (fullColorRange != 0);
    staged.activeColorSpace = COLORSPACE_REC_709;
    staged.hdrActive = false;
    staged.usingShaderRenderer = false;
    staged.outputSubtype = MFVideoFormat_NV12;
    staged.windowStart = std::chrono::steady_clock::now();

    int initW = viewportW;
    int initH = viewportH;
    if (g_resizePending.load(std::memory_order_acquire)) {
        const uint64_t packed = g_pendingResizeDims.load(std::memory_order_acquire);
        const int pw = static_cast<int>(static_cast<uint32_t>(packed >> 32));
        const int ph = static_cast<int>(static_cast<uint32_t>(packed & 0xFFFFFFFFu));
        if (pw >= 16 && ph >= 16) {
            initW = pw;
            initH = ph;
        }
    }

    HRESULT comHr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    staged.comInited = SUCCEEDED(comHr);
    staged.comInitThreadId = staged.comInited ? GetCurrentThreadId() : 0;

    if (SUCCEEDED(MFStartup(MF_VERSION))) {
        staged.mfStarted = true;
    } else {
        RdVideoCleanupLocked(staged);
        return -1;
    }

    if (g_stopping.load(std::memory_order_acquire)) {
        RdVideoCleanupLocked(staged);
        return -2;
    }

    if (!InitD3D11(staged, hwnd, initW, initH)) {
        RdVideoCleanupLocked(staged);
        return -2;
    }

    if (g_stopping.load(std::memory_order_acquire)) {
        RdVideoCleanupLocked(staged);
        return -3;
    }

    if (!InitDecoder(staged)) {
        RdVideoCleanupLocked(staged);
        return -3;
    }

    UpdateDecoderLayout(staged);

    // 3. Commit staged pipeline into g_video under lock.
    {
        std::lock_guard<std::mutex> lock(g_videoMutex);
        if (!g_stopping.load(std::memory_order_acquire)) {
            g_video = std::move(staged);
            return 0;
        }
    }

    RdVideoCleanupLocked(staged);
    return -4;
}

void RdVideoStart() {
    std::lock_guard<std::mutex> lock(g_videoMutex);
    g_video.streamStarted = true;
}

void RdVideoStop() {
    g_stopping.store(true, std::memory_order_release);
    std::lock_guard<std::mutex> lock(g_videoMutex);
    g_video.streamStarted = false;
    if (g_video.decoder) {
        g_video.decoder->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
    }
}

void RdVideoCleanup() {
    g_stopping.store(true, std::memory_order_release);
    g_resizePending.store(false, std::memory_order_release);
    g_pendingResizeDims.store(0, std::memory_order_release);

    VideoState toDestroy{};
    {
        std::lock_guard<std::mutex> lock(g_videoMutex);
        toDestroy = std::move(g_video);
        g_video = VideoState{};
    }
    RdVideoCleanupLocked(toDestroy);
}

int RdVideoSubmitDecodeUnit(PDECODE_UNIT decodeUnit) {
    if (!decodeUnit || g_stopping.load(std::memory_order_acquire)) {
        return DR_OK;
    }

    auto t0 = std::chrono::steady_clock::now();
    std::lock_guard<std::mutex> lock(g_videoMutex);
    if (!g_video.decoder || g_stopping.load(std::memory_order_acquire)) {
        return DR_OK;
    }

    if (decodeUnit->hdrActive != g_video.hdrActive) {
        g_video.hdrActive = decodeUnit->hdrActive;
        ApplySwapChainColorSpace(g_video);
    }
    g_video.activeColorSpace = static_cast<int>(decodeUnit->colorspace);

    if (decodeUnit->fullLength <= 0) return DR_NEED_IDR;
    const auto length = static_cast<DWORD>(decodeUnit->fullLength);
    g_rxFramesInWindow.fetch_add(1, std::memory_order_relaxed);
    g_bytesInWindow.fetch_add(length, std::memory_order_relaxed);

    ComPtr<IMFMediaBuffer> inBuf;
    ComPtr<IMFSample> inSample;
    if (FAILED(MFCreateMemoryBuffer(length, &inBuf)) ||
        FAILED(MFCreateSample(&inSample))) {
        return DR_NEED_IDR;
    }

    BYTE* dst = nullptr;
    if (FAILED(inBuf->Lock(&dst, nullptr, nullptr))) {
        return DR_NEED_IDR;
    }
    // Copy fragments straight to the MFT buffer, including on large keyframes.
    DWORD offset = 0;
    for (auto entry = decodeUnit->bufferList; entry; entry = entry->next) {
        if (!entry->data || entry->length <= 0 || static_cast<DWORD>(entry->length) > length - offset) {
            inBuf->Unlock();
            return DR_NEED_IDR;
        }
        std::memcpy(dst + offset, entry->data, entry->length);
        offset += entry->length;
    }
    inBuf->Unlock();
    if (offset != length || FAILED(inBuf->SetCurrentLength(length))) return DR_NEED_IDR;

    inSample->AddBuffer(inBuf.Get());
    inSample->SetSampleTime(static_cast<LONGLONG>(decodeUnit->presentationTimeUs * 10));
    inSample->SetSampleDuration(10000000LL / (std::max)(1, g_video.redrawRate));
    if (decodeUnit->frameType == FRAME_TYPE_IDR) {
        inSample->SetUINT32(MFSampleExtension_CleanPoint, TRUE);
    }

    if (g_video.isAsyncMft && g_video.eventGen) {
        // Pump pending async events briefly so HW async MFT accepts input and produces output.
        for (int iter = 0; iter < 8; ++iter) {
            ComPtr<IMFMediaEvent> ev;
            HRESULT evHr = g_video.eventGen->GetEvent(MF_EVENT_FLAG_NO_WAIT, &ev);
            if (evHr == MF_E_NO_EVENTS_AVAILABLE || FAILED(evHr) || !ev) {
                break;
            }
            MediaEventType met = MEUnknown;
            ev->GetType(&met);
            if (met == METransformHaveOutput) {
                DrainDecoderOutput(g_video);
            }
        }
    }

    HRESULT hr = g_video.decoder->ProcessInput(0, inSample.Get(), 0);
    if (hr == MF_E_NOTACCEPTING) {
        DrainDecoderOutput(g_video);
        hr = g_video.decoder->ProcessInput(0, inSample.Get(), 0);
    }
    if (FAILED(hr)) {
        g_droppedFrames.fetch_add(1, std::memory_order_relaxed);
        return DR_NEED_IDR;
    }

    DrainDecoderOutput(g_video);

    auto t1 = std::chrono::steady_clock::now();
    double decodeMs = std::chrono::duration_cast<std::chrono::microseconds>(t1 - t0).count() / 1000.0;
    UpdateTelemetryWindow(g_video, decodeMs);
    return DR_OK;
}

void RdVideoResize(int width, int height) {
    // Lock-free: WPF UI thread (WM_SIZE) must never block on g_videoMutex.
    if (width < 16 || height < 16) {
        return;
    }
    const uint64_t packed = (static_cast<uint64_t>(static_cast<uint32_t>(width)) << 32) |
                            static_cast<uint64_t>(static_cast<uint32_t>(height));
    g_pendingResizeDims.store(packed, std::memory_order_release);
    g_resizePending.store(true, std::memory_order_release);
}

void RdVideoSetSharpening(int sharpeningPercent) {
    g_sharpeningPercent.store(std::clamp(sharpeningPercent, 0, 100), std::memory_order_relaxed);
}

void RdVideoGetSnapshot(RdStreamStats* outStats) {
    if (!outStats) {
        return;
    }

    std::lock_guard<std::mutex> lock(g_videoMutex);
    outStats->received_fps = g_video.lastRxFps;
    outStats->rendered_fps = g_video.lastTxFps;
    outStats->decode_time_ms = g_video.lastDecodeMs;
    outStats->bitrate_kbps = g_video.lastBitrateKbps;
    outStats->dropped_frames = g_droppedFrames.load(std::memory_order_relaxed);
    outStats->video_width = g_video.visible.right - g_video.visible.left;
    outStats->video_height = g_video.visible.bottom - g_video.visible.top;
    outStats->active_codec = FormatToPrefCodec(g_video.videoFormat);
    outStats->hw_accelerated = g_video.hwAccelerated ? 1 : 0;
    outStats->active_bit_depth = (g_video.videoFormat & VIDEO_FORMAT_MASK_10BIT) ? 10 : 8;
    outStats->active_chroma_444 = (g_video.videoFormat & VIDEO_FORMAT_MASK_YUV444) ? 1 : 0;
    outStats->active_full_range = g_video.fullColorRange ? 1 : 0;
    outStats->active_hdr = g_video.hdrActive ? 1 : 0;
    outStats->renderer_shader = g_video.usingShaderRenderer ? 1 : 0;
}

int RdVideoCopyLatestFrame(uint64_t lastSeenFrameIndex, uint8_t* dstBgra, int dstCapacityBytes, RdVideoFrameInfo* outInfo) {
    std::lock_guard<std::mutex> lock(g_videoMutex);
    const int width = static_cast<int>(g_video.snapshotVisible.right - g_video.snapshotVisible.left);
    const int height = static_cast<int>(g_video.snapshotVisible.bottom - g_video.snapshotVisible.top);
    const int stride = width > 0 ? width * 4 : 0;

    if (outInfo) {
        outInfo->width = width > 0 ? width : 0;
        outInfo->height = height > 0 ? height : 0;
        outInfo->stride = stride;
        outInfo->frame_index = g_video.latestFrameIndex;
    }

    if (g_video.latestFrameIndex == 0 ||
        g_video.latestFrameIndex <= lastSeenFrameIndex ||
        width <= 0 ||
        height <= 0 ||
        !g_video.snapshotSrcTex) {
        return 0;
    }

    const int64_t requiredBytes64 = static_cast<int64_t>(stride) * static_cast<int64_t>(height);
    if (!dstBgra || dstCapacityBytes <= 0 || static_cast<int64_t>(dstCapacityBytes) < requiredBytes64) {
        return -1;
    }

    return CaptureSnapshotBgraLocked(g_video, dstBgra, stride) ? 1 : 0;
}
