#include "replay_recorder.h"

#include <opus_multistream.h>

#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <wincodec.h>
#include <wrl/client.h>

#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

std::wstring Utf8ToWide(const std::string& utf8) {
    const int n = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    std::wstring out(static_cast<size_t>(n), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), &out[0], n);
    return out;
}

std::string MakeTempDirUtf8() {
    wchar_t tmpRoot[MAX_PATH]{};
    DWORD n = GetTempPathW(MAX_PATH, tmpRoot);
    Check(n > 0 && n < MAX_PATH, "GetTempPathW");
    std::wstring dir = std::wstring(tmpRoot) + L"rd_streamcore_test_" + std::to_wstring(GetCurrentProcessId());
    CreateDirectoryW(dir.c_str(), nullptr);
    const int utf8Len = WideCharToMultiByte(CP_UTF8, 0, dir.data(), static_cast<int>(dir.size()), nullptr, 0, nullptr, nullptr);
    std::string out(static_cast<size_t>(utf8Len), '\0');
    WideCharToMultiByte(CP_UTF8, 0, dir.data(), static_cast<int>(dir.size()), &out[0], utf8Len, nullptr, nullptr);
    return out;
}

std::vector<uint8_t> ReadFileBytes(const std::string& path) {
    std::wstring wp = Utf8ToWide(path);
    FILE* f = _wfopen(wp.c_str(), L"rb");
    Check(f != nullptr, "ReadFileBytes open");
    std::fseek(f, 0, SEEK_END);
    long sz = std::ftell(f);
    Check(sz > 0, "ReadFileBytes size > 0");
    std::fseek(f, 0, SEEK_SET);
    std::vector<uint8_t> buf(static_cast<size_t>(sz));
    Check(std::fread(buf.data(), 1, buf.size(), f) == buf.size(), "ReadFileBytes read");
    std::fclose(f);
    return buf;
}

uint32_t ReadBe32(const uint8_t* p) {
    return (static_cast<uint32_t>(p[0]) << 24) |
           (static_cast<uint32_t>(p[1]) << 16) |
           (static_cast<uint32_t>(p[2]) << 8) |
           static_cast<uint32_t>(p[3]);
}

bool FindFourCCInBytes(const std::vector<uint8_t>& bytes, const char fourcc[4]) {
    if (bytes.size() < 4) return false;
    for (size_t i = 0; i + 4 <= bytes.size(); ++i) {
        if (std::memcmp(bytes.data() + i, fourcc, 4) == 0) {
            return true;
        }
    }
    return false;
}

void VerifyFaststartTopLevelBoxes(const std::vector<uint8_t>& mp4) {
    size_t pos = 0;
    int ftypIdx = -1;
    int moovIdx = -1;
    int mdatIdx = -1;
    int boxIdx = 0;
    while (pos + 8 <= mp4.size()) {
        uint64_t boxSize = ReadBe32(mp4.data() + pos);
        char type[5]{};
        std::memcpy(type, mp4.data() + pos + 4, 4);
        if (boxSize == 1) {
            Check(pos + 16 <= mp4.size(), "64-bit box header in bounds");
            uint64_t hi = ReadBe32(mp4.data() + pos + 8);
            uint64_t lo = ReadBe32(mp4.data() + pos + 12);
            boxSize = (hi << 32) | lo;
        }
        Check(boxSize >= 8 && pos + boxSize <= mp4.size(), "valid top-level MP4 box size");
        if (std::strcmp(type, "ftyp") == 0) ftypIdx = boxIdx;
        if (std::strcmp(type, "moov") == 0) moovIdx = boxIdx;
        if (std::strcmp(type, "mdat") == 0) mdatIdx = boxIdx;
        pos += static_cast<size_t>(boxSize);
        ++boxIdx;
    }
    Check(pos == mp4.size(), "MP4 top-level boxes cover exact file size");
    Check(ftypIdx == 0, "ftyp is first box");
    Check(moovIdx == 1, "moov precedes mdat (faststart)");
    Check(mdatIdx == 2, "mdat follows moov");
}

// Verify generated MP4 actually opens & decodes BOTH H.264 video AND AAC audio via Windows Media Foundation!
void VerifyMp4WithMediaFoundation(const std::string& mp4Path, bool expectAudio) {
    HRESULT comHr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    Check(SUCCEEDED(MFStartup(MF_VERSION)), "MFStartup for verification");

    std::wstring wpath = Utf8ToWide(mp4Path);
    ComPtr<IMFSourceReader> reader;
    HRESULT hr = MFCreateSourceReaderFromURL(wpath.c_str(), nullptr, &reader);
    Check(SUCCEEDED(hr) && reader != nullptr, "MFCreateSourceReaderFromURL opens generated MP4");

    // Configure decoded video output (NV12) and decoded audio output (16-bit PCM)
    ComPtr<IMFMediaType> videoNative;
    Check(SUCCEEDED(reader->GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &videoNative)), "MP4 has video stream");
    GUID videoSubtype{};
    Check(SUCCEEDED(videoNative->GetGUID(MF_MT_SUBTYPE, &videoSubtype)), "video stream has subtype");
    Check(IsEqualGUID(videoSubtype, MFVideoFormat_H264), "video stream subtype is H.264");

    ComPtr<IMFMediaType> videoOut;
    Check(SUCCEEDED(MFCreateMediaType(&videoOut)), "MFCreateMediaType videoOut");
    videoOut->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    videoOut->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
    Check(SUCCEEDED(reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, videoOut.Get())),
          "MF video decoder accepts MP4 H.264 track");

    int decodedVideoFrames = 0;
    for (int i = 0; i < 64; ++i) {
        DWORD flags = 0;
        LONGLONG ts = 0;
        ComPtr<IMFSample> sample;
        hr = reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, &flags, &ts, &sample);
        if (FAILED(hr)) {
            std::fprintf(stderr, "ReadSample(video) iter=%d hr=0x%08lx flags=0x%lx\n", i, (unsigned long)hr, (unsigned long)flags);
        }
        Check(SUCCEEDED(hr), "ReadSample(video) succeeded");
        if (sample) {
            ++decodedVideoFrames;
        }
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) {
            break;
        }
    }
    if (decodedVideoFrames < 2) {
        std::fprintf(stderr, "DEBUG: decodedVideoFrames=%d\n", decodedVideoFrames);
    }
    Check(decodedVideoFrames >= 2, "MF decoded >= 2 video frames from generated MP4");

    if (expectAudio) {
        ComPtr<IMFMediaType> audioNative;
        Check(SUCCEEDED(reader->GetNativeMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, &audioNative)), "MP4 has audio stream");
        GUID audioSubtype{};
        Check(SUCCEEDED(audioNative->GetGUID(MF_MT_SUBTYPE, &audioSubtype)), "audio stream has subtype");
        Check(IsEqualGUID(audioSubtype, MFAudioFormat_AAC), "audio stream subtype is AAC");

        ComPtr<IMFMediaType> audioOut;
        Check(SUCCEEDED(MFCreateMediaType(&audioOut)), "MFCreateMediaType audioOut");
        audioOut->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        audioOut->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
        audioOut->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        Check(SUCCEEDED(reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, nullptr, audioOut.Get())),
              "MF audio decoder accepts MP4 AAC track");

        int decodedAudioSamples = 0;
        int64_t peakAbs = 0;
        for (int i = 0; i < 256; ++i) {
            DWORD flags = 0;
            LONGLONG ts = 0;
            ComPtr<IMFSample> sample;
            hr = reader->ReadSample(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, nullptr, &flags, &ts, &sample);
            Check(SUCCEEDED(hr), "ReadSample(audio) succeeded");
            if (sample) {
                ComPtr<IMFMediaBuffer> buf;
                if (SUCCEEDED(sample->ConvertToContiguousBuffer(&buf)) && buf) {
                    BYTE* ptr = nullptr;
                    DWORD curLen = 0;
                    if (SUCCEEDED(buf->Lock(&ptr, nullptr, &curLen)) && ptr && curLen >= 2) {
                        const auto* pcm = reinterpret_cast<const int16_t*>(ptr);
                        const size_t count = curLen / sizeof(int16_t);
                        for (size_t k = 0; k < count; ++k) {
                            const int64_t v = std::abs(static_cast<int>(pcm[k]));
                            if (v > peakAbs) peakAbs = v;
                        }
                        decodedAudioSamples += static_cast<int>(count);
                        buf->Unlock();
                    }
                }
            }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) {
                break;
            }
        }
        Check(decodedAudioSamples > 4000, "MF decoded PCM audio samples from AAC track");
        Check(peakAbs > 1000, "Decoded AAC audio contains actual 440Hz tone (not silence)");
    }

    reader.Reset();
    MFShutdown();
    if (SUCCEEDED(comHr)) {
        CoUninitialize();
    }
}

void VerifyPngPixelsWithWic(const std::string& pngPath, const uint8_t* expectedBgra, int width, int height, int stride) {
    HRESULT comHr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    ComPtr<IWICImagingFactory> factory;
    Check(SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory))), "WIC factory");

    std::wstring wp = Utf8ToWide(pngPath);
    ComPtr<IWICBitmapDecoder> decoder;
    Check(SUCCEEDED(factory->CreateDecoderFromFilename(wp.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnLoad, &decoder)), "WIC PNG decode open");

    ComPtr<IWICBitmapFrameDecode> frame;
    Check(SUCCEEDED(decoder->GetFrame(0, &frame)), "WIC PNG GetFrame");

    UINT decW = 0, decH = 0;
    Check(SUCCEEDED(frame->GetSize(&decW, &decH)), "WIC PNG GetSize");
    Check(decW == static_cast<UINT>(width) && decH == static_cast<UINT>(height), "WIC PNG dimensions match");

    ComPtr<IWICFormatConverter> conv;
    Check(SUCCEEDED(factory->CreateFormatConverter(&conv)), "WIC converter");
    Check(SUCCEEDED(conv->Initialize(frame.Get(), GUID_WICPixelFormat32bppBGRA, WICBitmapDitherTypeNone, nullptr, 0.0, WICBitmapPaletteTypeCustom)), "WIC convert BGRA");

    std::vector<uint8_t> decoded(static_cast<size_t>(width) * static_cast<size_t>(height) * 4);
    Check(SUCCEEDED(conv->CopyPixels(nullptr, static_cast<UINT>(width * 4), static_cast<UINT>(decoded.size()), decoded.data())), "WIC CopyPixels");

    for (int y = 0; y < height; ++y) {
        const uint8_t* expRow = expectedBgra + static_cast<size_t>(y) * static_cast<size_t>(stride);
        const uint8_t* gotRow = decoded.data() + static_cast<size_t>(y) * static_cast<size_t>(width * 4);
        for (int x = 0; x < width; ++x) {
            Check(gotRow[x * 4 + 0] == expRow[x * 4 + 0] &&
                  gotRow[x * 4 + 1] == expRow[x * 4 + 1] &&
                  gotRow[x * 4 + 2] == expRow[x * 4 + 2],
                  "Lossless PNG RGB pixel matches source exactly");
        }
    }

    conv.Reset();
    frame.Reset();
    decoder.Reset();
    factory.Reset();
    if (SUCCEEDED(comHr)) {
        CoUninitialize();
    }
}

// Encode real 128x128 NV12 frames into Annex-B H.264 using Windows inbox H.264 Encoder MFT
// (Windows MF H.264 decoder requires >= 48x48 resolution, so 128x128 enables full end-to-end decode verification).
struct SyntheticH264Frame {
    std::vector<uint8_t> annexB;
    bool isIdr = false;
};

std::vector<SyntheticH264Frame> GenerateRealH264Frames128x128(int numFrames, int fps) {
    HRESULT comHr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    Check(SUCCEEDED(MFStartup(MF_VERSION)), "MFStartup for H.264 test generator");

    MFT_REGISTER_TYPE_INFO outInfo{ MFMediaType_Video, MFVideoFormat_H264 };
    IMFActivate** activates = nullptr;
    UINT32 count = 0;
    Check(SUCCEEDED(MFTEnumEx(
        MFT_CATEGORY_VIDEO_ENCODER,
        MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER,
        nullptr, &outInfo, &activates, &count)) && count > 0,
        "MFTEnumEx found H.264 video encoder");

    ComPtr<IMFTransform> enc;
    for (UINT32 i = 0; i < count; ++i) {
        if (!enc && activates[i]) {
            activates[i]->ActivateObject(IID_PPV_ARGS(&enc));
        }
        if (activates[i]) activates[i]->Release();
    }
    CoTaskMemFree(activates);
    Check(enc != nullptr, "Activated H.264 encoder MFT");

    const UINT32 w = 128, h = 128;
    ComPtr<IMFMediaType> outType;
    Check(SUCCEEDED(MFCreateMediaType(&outType)), "H.264 enc outType");
    outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    outType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264);
    outType->SetUINT32(MF_MT_AVG_BITRATE, 400000);
    outType->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    MFSetAttributeSize(outType.Get(), MF_MT_FRAME_SIZE, w, h);
    MFSetAttributeRatio(outType.Get(), MF_MT_FRAME_RATE, static_cast<UINT32>(fps), 1);
    MFSetAttributeRatio(outType.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    Check(SUCCEEDED(enc->SetOutputType(0, outType.Get(), 0)), "H.264 enc SetOutputType");

    ComPtr<IMFMediaType> inType;
    Check(SUCCEEDED(MFCreateMediaType(&inType)), "H.264 enc inType");
    inType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    inType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
    inType->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    MFSetAttributeSize(inType.Get(), MF_MT_FRAME_SIZE, w, h);
    MFSetAttributeRatio(inType.Get(), MF_MT_FRAME_RATE, static_cast<UINT32>(fps), 1);
    MFSetAttributeRatio(inType.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    Check(SUCCEEDED(enc->SetInputType(0, inType.Get(), 0)), "H.264 enc SetInputType");

    MFT_OUTPUT_STREAM_INFO osInfo{};
    enc->GetOutputStreamInfo(0, &osInfo);
    enc->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
    enc->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);

    std::vector<SyntheticH264Frame> encoded;
    auto drain = [&]() {
        while (true) {
            MFT_OUTPUT_DATA_BUFFER ob{};
            ComPtr<IMFSample> callerSample;
            if (!(osInfo.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES))) {
                MFCreateSample(&callerSample);
                ComPtr<IMFMediaBuffer> mb;
                MFCreateMemoryBuffer((std::max)(osInfo.cbSize, static_cast<DWORD>(65536)), &mb);
                callerSample->AddBuffer(mb.Get());
                ob.pSample = callerSample.Get();
            }
            DWORD st = 0;
            HRESULT hr = enc->ProcessOutput(0, 1, &ob, &st);
            if (ob.pEvents) ob.pEvents->Release();
            if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT || FAILED(hr)) {
                if (ob.pSample && !callerSample) ob.pSample->Release();
                break;
            }
            if (ob.pSample) {
                UINT32 cleanPt = 0;
                ob.pSample->GetUINT32(MFSampleExtension_CleanPoint, &cleanPt);
                ComPtr<IMFMediaBuffer> contig;
                if (SUCCEEDED(ob.pSample->ConvertToContiguousBuffer(&contig)) && contig) {
                    BYTE* p = nullptr;
                    DWORD maxL = 0, curL = 0;
                    if (SUCCEEDED(contig->Lock(&p, &maxL, &curL)) && p && curL > 0) {
                        SyntheticH264Frame f{};
                        f.annexB.assign(p, p + curL);
                        f.isIdr = (cleanPt != 0) || encoded.empty();
                        encoded.push_back(std::move(f));
                        contig->Unlock();
                    }
                }
                if (!callerSample) ob.pSample->Release();
            }
        }
    };

    const DWORD nv12Size = w * h * 3 / 2;
    const LONGLONG frameDur = 10000000LL / fps;
    for (int i = 0; i < numFrames; ++i) {
        ComPtr<IMFMediaBuffer> mb;
        ComPtr<IMFSample> smp;
        Check(SUCCEEDED(MFCreateMemoryBuffer(nv12Size, &mb)) && SUCCEEDED(MFCreateSample(&smp)), "alloc NV12");
        BYTE* dst = nullptr;
        Check(SUCCEEDED(mb->Lock(&dst, nullptr, nullptr)), "lock NV12");
        std::memset(dst, static_cast<uint8_t>(32 + (i * 6) % 180), w * h);
        std::memset(dst + w * h, 128, w * h / 2);
        mb->Unlock();
        mb->SetCurrentLength(nv12Size);
        smp->AddBuffer(mb.Get());
        smp->SetSampleTime(static_cast<LONGLONG>(i) * frameDur);
        smp->SetSampleDuration(frameDur);
        HRESULT hr = enc->ProcessInput(0, smp.Get(), 0);
        if (hr == MF_E_NOTACCEPTING) {
            drain();
            hr = enc->ProcessInput(0, smp.Get(), 0);
        }
        Check(SUCCEEDED(hr), "H.264 enc ProcessInput");
        drain();
    }
    enc->ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
    enc->ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0);
    drain();

    enc.Reset();
    MFShutdown();
    if (SUCCEEDED(comHr)) CoUninitialize();
    Check(encoded.size() >= 10, "H.264 encoder produced >= 10 frames");
    return encoded;
}

// Valid 16x16 H.264 Annex-B IDR (SPS + PPS + IDR slice) and P-frame from linux_video_decoder_test.cpp
const uint8_t kH264Idr[] = {
    0x00,0x00,0x00,0x01,0x67,0x42,0xc0,0x0a,0xda,0x7a,0x10,0x00,0x00,0x03,0x00,0x10,0x00,0x00,0x07,0x88,0xf1,0x22,0x6a,
    0x00,0x00,0x00,0x01,0x68,0xce,0x02,0xbc,0x80,
    0x00,0x00,0x01,0x65,0x88,0x84,0x3a,0x26,0x0e,0x00,0x02,0x36,0x20,0x00,0x20,0x3f,0xe0
};

std::vector<uint8_t> MakeH264PFrame(int frameNum) {
    std::vector<uint8_t> p = {
        0x00,0x00,0x00,0x01,0x41,0x9a,0x22,0xbc,0x64,0x50,0x00,0xc5,0x00,0x0c,0x50,0x00,0xc5,0x00,0x0c,0x50,0x00,0xc5,0x00,0x0c,0x50,
        0x00,0xc5,0x00,0x0c,0x50,0x00,0xc5,0x00,0x0c,0x50,0x00,0xc5,0x00,0x0c,0x50,0x00,0xc5,0x00,0x0c,0x50,0x00,0xc5,0x00,0x0e
    };
    p[6] = static_cast<uint8_t>(0x02 + (frameNum & 0x07) * 0x20);
    return p;
}

std::vector<rd_recorder::EncodedAudioPacket> GenerateOpusSineWavePackets(
    int durationMs,
    uint64_t startCaptureUs,
    rd_recorder::AudioTrackConfig& outCfg)
{
    outCfg = rd_recorder::AudioTrackConfig{};
    outCfg.valid = true;
    outCfg.sampleRate = 48000;
    outCfg.channels = 2;
    outCfg.streams = 1;
    outCfg.coupledStreams = 1;
    outCfg.samplesPerFrame = 240; // 5ms Sunshine stereo packet
    outCfg.mapping[0] = 0;
    outCfg.mapping[1] = 1;

    int err = 0;
    OpusMSEncoder* enc = opus_multistream_encoder_create(
        outCfg.sampleRate, outCfg.channels, outCfg.streams, outCfg.coupledStreams, outCfg.mapping,
        OPUS_APPLICATION_AUDIO, &err);
    Check(enc != nullptr && err == OPUS_OK, "opus_multistream_encoder_create");

    const int totalPackets = durationMs / 5;
    std::vector<int16_t> pcm(static_cast<size_t>(outCfg.samplesPerFrame) * 2);
    std::vector<uint8_t> opusOut(1024);
    std::vector<rd_recorder::EncodedAudioPacket> result;
    result.reserve(static_cast<size_t>(totalPackets));

    constexpr double kTwoPi = 6.283185307179586;
    uint64_t sampleIdx = 0;
    for (int p = 0; p < totalPackets; ++p) {
        for (int i = 0; i < outCfg.samplesPerFrame; ++i) {
            const double t = static_cast<double>(sampleIdx++) / 48000.0;
            const int16_t val = static_cast<int16_t>(std::sin(kTwoPi * 440.0 * t) * 16000.0);
            pcm[static_cast<size_t>(i) * 2 + 0] = val;
            pcm[static_cast<size_t>(i) * 2 + 1] = val;
        }
        const int encodedBytes = opus_multistream_encode(
            enc, pcm.data(), outCfg.samplesPerFrame, opusOut.data(), static_cast<opus_int32>(opusOut.size()));
        Check(encodedBytes > 0, "opus_multistream_encode");

        rd_recorder::EncodedAudioPacket pkt{};
        pkt.payload.assign(opusOut.data(), opusOut.data() + encodedBytes);
        pkt.captureUs = startCaptureUs + static_cast<uint64_t>(p) * 5000ULL;
        result.push_back(std::move(pkt));
    }

    opus_multistream_encoder_destroy(enc);
    return result;
}

void TestRingBufferGopTrimAndMemoryCap() {
    rd_recorder::GopRingBuffer ring;
    ring.ResetSession(VIDEO_FORMAT_H264, 16, 16, 60, true);
    ring.Configure(4ULL * 1000000ULL, 1024ULL * 1024ULL); // 4 seconds window

    // 1. Leading P-frame before first IDR must be discarded
    auto p0 = MakeH264PFrame(1);
    ring.PushVideoFrame(p0.data(), p0.size(), false, 1000000ULL, 0, COLORSPACE_REC_709, false);
    Check(!ring.HasKeyframe() && ring.GopCount() == 0, "leading P-frame discarded before first IDR");

    // 2. Push 6 GOPs (1 second each, 4 frames/GOP) -> duration window 4s should evict GOP 0 cleanly on GOP boundary
    uint64_t tUs = 1000000ULL;
    for (int g = 0; g < 6; ++g) {
        ring.PushVideoFrame(kH264Idr, sizeof(kH264Idr), true, tUs, tUs, COLORSPACE_REC_709, false);
        for (int f = 1; f < 4; ++f) {
            auto pf = MakeH264PFrame(f);
            ring.PushVideoFrame(pf.data(), pf.size(), false, tUs + static_cast<uint64_t>(f) * 250000ULL,
                                tUs + static_cast<uint64_t>(f) * 250000ULL, COLORSPACE_REC_709, false);
        }
        tUs += 1000000ULL;
    }

    std::vector<rd_recorder::VideoGop> snapGops;
    std::vector<rd_recorder::EncodedAudioPacket> snapAudio;
    Check(ring.Snapshot(4ULL * 1000000ULL, snapGops, snapAudio), "ring snapshot succeeded");
    Check(snapGops.size() >= 4 && snapGops.size() <= 5, "duration trim retained >=4s on GOP boundaries");
    Check(snapGops.front().frames.front().isIdr, "first frame after GOP trim is IDR");
    Check(snapGops.front().codecConfig.HasConfigForCodec(), "codec config attached to trimmed GOP");

    // 3. Memory cap eviction: set tiny cap (20 KB) and push 5 GOPs of ~8 KB each
    ring.ResetSession(VIDEO_FORMAT_H264, 16, 16, 60, true);
    ring.Configure(60ULL * 1000000ULL, 20ULL * 1024ULL);
    std::vector<uint8_t> bigP(2048, 0xAB);
    bigP[0] = 0x00; bigP[1] = 0x00; bigP[2] = 0x00; bigP[3] = 0x01; bigP[4] = 0x41;

    for (int g = 0; g < 5; ++g) {
        const uint64_t base = static_cast<uint64_t>(g + 1) * 1000000ULL;
        ring.PushVideoFrame(kH264Idr, sizeof(kH264Idr), true, base, base, COLORSPACE_REC_709, false);
        for (int f = 1; f <= 3; ++f) {
            ring.PushVideoFrame(bigP.data(), bigP.size(), false, base + f * 100000ULL, base + f * 100000ULL, COLORSPACE_REC_709, false);
        }
    }
    Check(ring.TotalMemoryBytes() <= 20ULL * 1024ULL, "memory cap strictly enforced on GOP boundaries");
    Check(ring.HasKeyframe() && ring.GopCount() >= 1 && ring.GopCount() <= 3, "older GOPs evicted cleanly under memory cap");
    std::puts("PASS [1/5]: RingBuffer GOP boundary trimming & memory cap protection");
}

void TestOpusToAacAndFaststartMp4(const std::string& tmpDir, const std::vector<SyntheticH264Frame>& h264Frames) {
    rd_recorder::AudioTrackConfig audioCfg{};
    auto opusPackets = GenerateOpusSineWavePackets(1000, 1000000ULL, audioCfg);

    std::vector<std::vector<uint8_t>> aacFrames;
    std::vector<uint8_t> asc;
    int aacSr = 0, aacCh = 0;
    std::string err;
    Check(rd_recorder::TranscodeOpusPacketsToAac(audioCfg, opusPackets, 1000000ULL, aacFrames, asc, aacSr, aacCh, err),
          "TranscodeOpusPacketsToAac succeeded");
    Check(aacSr == 48000 && aacCh == 2, "AAC output is 48kHz stereo");
    Check(asc.size() >= 2 && asc[0] == 0x11 && asc[1] == 0x90, "AudioSpecificConfig is AAC-LC 48kHz stereo (0x11 0x90)");
    Check(aacFrames.size() >= 45, "produced >=45 AAC frames for 1s audio");
    // Verify raw AAC frames (no ADTS syncword 0xFFF)
    Check(!(aacFrames[0].size() >= 2 && aacFrames[0][0] == 0xFF && (aacFrames[0][1] & 0xF0) == 0xF0),
          "AAC frames are raw MP4 payloads without ADTS header");

    // Build 1s of real 128x128 H.264 video @ 30fps
    rd_recorder::GopRingBuffer ring;
    ring.ResetSession(VIDEO_FORMAT_H264, 128, 128, 30, true);
    ring.Configure(30ULL * 1000000ULL, 32ULL * 1024ULL * 1024ULL);
    for (size_t i = 0; i < h264Frames.size(); ++i) {
        const uint64_t ts = 1000000ULL + static_cast<uint64_t>(i) * 33333ULL;
        ring.PushVideoFrame(
            h264Frames[i].annexB.data(), h264Frames[i].annexB.size(), h264Frames[i].isIdr,
            ts, ts, COLORSPACE_REC_709, false);
    }
    std::vector<rd_recorder::VideoGop> gops;
    std::vector<rd_recorder::EncodedAudioPacket> unusedAudio;
    Check(ring.Snapshot(30ULL * 1000000ULL, gops, unusedAudio), "snapshot video GOPs");

    const std::string mp4Path = tmpDir + "\\unit_h264_aac.mp4";
    uint64_t durMs = 0, fileSize = 0;
    Check(rd_recorder::WriteFaststartMp4FromMemory(mp4Path, gops, aacFrames, asc, aacSr, aacCh, durMs, fileSize, err),
          "WriteFaststartMp4FromMemory succeeded");
    Check(durMs >= 800 && durMs <= 1400, "MP4 duration ~1000ms");
    Check(fileSize > 1000, "MP4 file size > 1000 bytes");

    auto mp4Bytes = ReadFileBytes(mp4Path);
    VerifyFaststartTopLevelBoxes(mp4Bytes);
    Check(FindFourCCInBytes(mp4Bytes, "avc1") && FindFourCCInBytes(mp4Bytes, "avcC"), "H.264 avc1/avcC boxes present");
    Check(FindFourCCInBytes(mp4Bytes, "mp4a") && FindFourCCInBytes(mp4Bytes, "esds"), "AAC mp4a/esds boxes present");
    Check(FindFourCCInBytes(mp4Bytes, "stss") && FindFourCCInBytes(mp4Bytes, "colr"), "stss & colr boxes present");

    VerifyMp4WithMediaFoundation(mp4Path, true);
    std::puts("PASS [2/5]: Opus->AAC MFT transcode + Faststart H.264/AAC MP4 verified by Windows Media Foundation");
}

void TestHevcAndAv1Mp4BoxMuxing(const std::string& tmpDir) {
    // Minimal synthetic HEVC VPS/SPS/PPS/IDR Annex-B stream
    const uint8_t hevcFrame[] = {
        0x00,0x00,0x00,0x01, 0x40,0x01, 0x0C,0x01,0xFF,0xFF,0x01,0x60,0x00,0x00,0x03,0x00,0x90,0x00,0x00,0x03,0x00,0x00,0x03,0x00,0x5D,0xAC,0x09,
        0x00,0x00,0x00,0x01, 0x42,0x01, 0x01,0x01,0x60,0x00,0x00,0x03,0x00,0x90,0x00,0x00,0x03,0x00,0x00,0x03,0x00,0x5D,0xA0,0x02,0x80,0x80,0x2D,0x16,0x59,0x59,0xA4,0x93,0x2B,0xC0,0x40,0x40,0x00,0x00,0xFA,0x40,0x00,0x17,0x70,0x02,
        0x00,0x00,0x00,0x01, 0x44,0x01, 0xC1,0x73,0xD1,0x89,
        0x00,0x00,0x00,0x01, 0x26,0x01, 0xAF,0x08,0x42,0x10
    };
    rd_recorder::GopRingBuffer hevcRing;
    hevcRing.ResetSession(VIDEO_FORMAT_H265, 1280, 720, 60, true);
    hevcRing.Configure(30ULL * 1000000ULL, 16ULL * 1024ULL * 1024ULL);
    hevcRing.PushVideoFrame(hevcFrame, sizeof(hevcFrame), true, 1000000ULL, 0, COLORSPACE_REC_709, false);
    std::vector<rd_recorder::VideoGop> hevcGops;
    std::vector<rd_recorder::EncodedAudioPacket> noAudio;
    Check(hevcRing.Snapshot(30ULL * 1000000ULL, hevcGops, noAudio), "HEVC snapshot");
    const std::string hevcMp4 = tmpDir + "\\unit_hevc.mp4";
    uint64_t dur = 0, sz = 0;
    std::string err;
    Check(rd_recorder::WriteFaststartMp4FromMemory(hevcMp4, hevcGops, {}, {}, 0, 0, dur, sz, err), "HEVC MP4 write");
    auto hevcBytes = ReadFileBytes(hevcMp4);
    VerifyFaststartTopLevelBoxes(hevcBytes);
    Check(FindFourCCInBytes(hevcBytes, "hvc1") && FindFourCCInBytes(hevcBytes, "hvcC"), "HEVC hvc1/hvcC boxes present");

    // Minimal synthetic AV1 Sequence Header OBU (type=1, has_size=1) + Frame OBU (type=6, has_size=1)
    const uint8_t av1Frame[] = {
        0x12, 0x00,                               // Temporal Delimiter OBU (should be stripped)
        0x0A, 0x06, 0x00, 0x00, 0x00, 0x42, 0xAB, 0xBF, // Sequence Header OBU (type 1, size 6)
        0x32, 0x04, 0x10, 0x20, 0x30, 0x40        // Frame OBU (type 6, size 4)
    };
    rd_recorder::GopRingBuffer av1Ring;
    av1Ring.ResetSession(VIDEO_FORMAT_AV1_MAIN8, 1920, 1080, 60, true);
    av1Ring.Configure(30ULL * 1000000ULL, 16ULL * 1024ULL * 1024ULL);
    av1Ring.PushVideoFrame(av1Frame, sizeof(av1Frame), true, 1000000ULL, 0, COLORSPACE_REC_709, false);
    std::vector<rd_recorder::VideoGop> av1Gops;
    Check(av1Ring.Snapshot(30ULL * 1000000ULL, av1Gops, noAudio), "AV1 snapshot");
    const std::string av1Mp4 = tmpDir + "\\unit_av1.mp4";
    Check(rd_recorder::WriteFaststartMp4FromMemory(av1Mp4, av1Gops, {}, {}, 0, 0, dur, sz, err), "AV1 MP4 write");
    auto av1Bytes = ReadFileBytes(av1Mp4);
    VerifyFaststartTopLevelBoxes(av1Bytes);
    Check(FindFourCCInBytes(av1Bytes, "av01") && FindFourCCInBytes(av1Bytes, "av1C"), "AV1 av01/av1C boxes present");
    std::puts("PASS [3/5]: HEVC (hvc1/hvcC) & AV1 (av01/av1C) faststart MP4 muxing verified");
}

struct CapturedEvent {
    int eventType = 0;
    int errorCode = 0;
    std::string path;
    std::string message;
    uint64_t durationMs = 0;
    uint64_t fileSize = 0;
};

std::mutex g_evMutex;
std::vector<CapturedEvent> g_events;
std::atomic<int> g_keyframeRequests{ 0 };
std::vector<uint8_t> g_mockBgra;
int g_mockW = 64;
int g_mockH = 48;

void RD_CALL OnTestRecorderEvent(const RdRecorderEvent* ev) {
    if (!ev) return;
    std::lock_guard<std::mutex> lock(g_evMutex);
    CapturedEvent c{};
    c.eventType = ev->event_type;
    c.errorCode = ev->error_code;
    c.path = ev->output_path ? ev->output_path : "";
    c.message = ev->message ? ev->message : "";
    c.durationMs = ev->duration_ms;
    c.fileSize = ev->file_size_bytes;
    g_events.push_back(std::move(c));
}

void OnTestRequestKeyframe() {
    g_keyframeRequests.fetch_add(1, std::memory_order_relaxed);
}

int MockCopyLatestFrame(uint64_t lastSeen, uint8_t* dst, int cap, RdVideoFrameInfo* outInfo) {
    if (outInfo) {
        outInfo->width = g_mockW;
        outInfo->height = g_mockH;
        outInfo->stride = g_mockW * 4;
        outInfo->frame_index = 1;
    }
    if (lastSeen >= 1) return 0;
    const int req = g_mockW * g_mockH * 4;
    if (!dst || cap < req) return -1;
    std::memcpy(dst, g_mockBgra.data(), static_cast<size_t>(req));
    return 1;
}

void TestAsyncEngineReplayManualAndScreenshot(const std::string& tmpDir, const std::vector<SyntheticH264Frame>& h264Frames) {
    RdRecorderSetCallback(&OnTestRecorderEvent);
    RdRecorderSetKeyframeRequester(&OnTestRequestKeyframe);
    RdRecorderSetFrameProvider(&MockCopyLatestFrame);

    // Prepare audio config & 500ms Opus packets
    rd_recorder::AudioTrackConfig audioCfg{};
    auto opusPkts = GenerateOpusSineWavePackets(500, 2000000ULL, audioCfg);
    OPUS_MULTISTREAM_CONFIGURATION mlAudio{};
    mlAudio.sampleRate = audioCfg.sampleRate;
    mlAudio.channelCount = audioCfg.channels;
    mlAudio.streams = audioCfg.streams;
    mlAudio.coupledStreams = audioCfg.coupledStreams;
    mlAudio.samplesPerFrame = audioCfg.samplesPerFrame;
    std::memcpy(mlAudio.mapping, audioCfg.mapping, AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT);

    Check(RdRecorderSetReplayConfig(1, 30, 64) == RD_RECORDER_OK, "SetReplayConfig");
    RdRecorderOnVideoSetup(VIDEO_FORMAT_H264, 128, 128, 30, 1);
    RdRecorderOnAudioInit(AUDIO_CONFIGURATION_STEREO, &mlAudio);

    // Push real 128x128 video frames (~1s) + Opus audio packets (500ms)
    const size_t replayFrameCount = (std::min)(h264Frames.size(), static_cast<size_t>(20));
    for (size_t i = 0; i < replayFrameCount; ++i) {
        const uint64_t ts = 2000000ULL + static_cast<uint64_t>(i) * 33333ULL;
        rd_recorder::PushSyntheticVideoForTest(
            h264Frames[i].annexB.data(), h264Frames[i].annexB.size(), h264Frames[i].isIdr,
            ts, ts, COLORSPACE_REC_709, false);
    }
    for (const auto& ap : opusPkts) {
        rd_recorder::PushSyntheticAudioForTest(ap.payload.data(), ap.payload.size(), ap.captureUs);
    }
    rd_recorder::FlushWorkersForTest();

    RdRecorderStatus st{};
    Check(RdRecorderGetStatus(&st) == RD_RECORDER_OK, "GetStatus");
    Check(st.replay_enabled == 1 && st.replay_duration_sec == 30 && st.replay_max_memory_mb == 64, "status replay config");
    Check(st.replay_buffered_ms >= 300 && st.replay_memory_bytes > 0, "status replay buffered");

    // 1. Async Instant Replay with UTF-8 Chinese filename!
    const std::string replayPath = tmpDir + "\\\xE6\x97\xB6\xE5\x85\x89\xE5\x9B\x9E\xE6\x94\xBE_test.mp4"; // 时光回放_test.mp4
    Check(RdRecorderSaveReplay(replayPath.c_str()) == RD_RECORDER_OK, "SaveReplay");
    rd_recorder::FlushWorkersForTest();

    {
        std::lock_guard<std::mutex> lock(g_evMutex);
        Check(g_events.size() == 1, "replay event received");
        Check(g_events[0].eventType == RD_RECORDER_EVENT_REPLAY_SAVED && g_events[0].errorCode == RD_RECORDER_OK,
              "replay event succeeded");
        Check(g_events[0].path == replayPath && g_events[0].durationMs >= 300 && g_events[0].fileSize > 1000,
              "replay event metadata valid");
    }
    VerifyMp4WithMediaFoundation(replayPath, true);

    // 2. Async Manual Long Recording (disk spool -> faststart MP4)
    const std::string recPath = tmpDir + "\\\xE6\x89\x8B\xE5\x8A\xA8\xE5\xBD\x95\xE5\x88\xB6_test.mp4"; // 手动录制_test.mp4
    const int prevKfReq = g_keyframeRequests.load();
    Check(RdRecorderStartRecording(recPath.c_str()) == RD_RECORDER_OK, "StartRecording");
    Check(g_keyframeRequests.load() > prevKfReq, "StartRecording requests immediate IDR frame");
    Check(RdRecorderStartRecording(recPath.c_str()) == RD_RECORDER_ERR_ALREADY_RECORDING, "reject duplicate StartRecording");

    // Feed a leading P-frame (should be skipped until IDR), then real IDR + P-frames + audio
    if (h264Frames.size() > 1) {
        rd_recorder::PushSyntheticVideoForTest(
            h264Frames[1].annexB.data(), h264Frames[1].annexB.size(), false, 3000000ULL, 0, COLORSPACE_REC_709, false);
    }
    auto recOpus = GenerateOpusSineWavePackets(500, 3050000ULL, audioCfg);
    for (size_t i = 0; i < replayFrameCount; ++i) {
        const uint64_t ts = 3050000ULL + static_cast<uint64_t>(i) * 33333ULL;
        rd_recorder::PushSyntheticVideoForTest(
            h264Frames[i].annexB.data(), h264Frames[i].annexB.size(), h264Frames[i].isIdr,
            ts, static_cast<uint64_t>(i) * 33333ULL, COLORSPACE_REC_709, false);
    }
    for (const auto& ap : recOpus) {
        rd_recorder::PushSyntheticAudioForTest(ap.payload.data(), ap.payload.size(), ap.captureUs);
    }

    Check(RdRecorderStopRecording() == RD_RECORDER_OK, "StopRecording");
    rd_recorder::FlushWorkersForTest();

    {
        std::lock_guard<std::mutex> lock(g_evMutex);
        Check(g_events.size() == 2, "recording stopped event received");
        Check(g_events[1].eventType == RD_RECORDER_EVENT_RECORDING_STOPPED && g_events[1].errorCode == RD_RECORDER_OK,
              "recording stopped event succeeded");
        Check(g_events[1].path == recPath && g_events[1].durationMs >= 300 && g_events[1].fileSize > 1000,
              "recording event metadata valid");
    }
    // Verify spool file was cleaned up
    std::wstring wSpool = Utf8ToWide(recPath + ".rdrec.tmp");
    Check(GetFileAttributesW(wSpool.c_str()) == INVALID_FILE_ATTRIBUTES, "temporary spool file cleaned up");
    VerifyMp4WithMediaFoundation(recPath, true);
    std::puts("PASS [4/5]: Async Instant Replay & Disk-Spool Manual Recording (UTF-8 paths + MF decode verified)");

    // 3. Lossless PNG Screenshots (both async WIC path and portable cross-platform PNG writer)
    g_mockBgra.resize(static_cast<size_t>(g_mockW) * static_cast<size_t>(g_mockH) * 4);
    for (int y = 0; y < g_mockH; ++y) {
        for (int x = 0; x < g_mockW; ++x) {
            const size_t idx = (static_cast<size_t>(y) * static_cast<size_t>(g_mockW) + static_cast<size_t>(x)) * 4;
            g_mockBgra[idx + 0] = static_cast<uint8_t>((x * 4) & 0xFF);        // B
            g_mockBgra[idx + 1] = static_cast<uint8_t>((y * 5) & 0xFF);        // G
            g_mockBgra[idx + 2] = static_cast<uint8_t>(((x + y) * 3) & 0xFF);  // R
            g_mockBgra[idx + 3] = 255;                                         // A
        }
    }

    const std::string wicPng = tmpDir + "\\\xE5\x8E\x9F\xE7\x94\xBB\xE6\x88\xAA\xE5\x9B\xBE_wic.png"; // 原画截图_wic.png
    Check(RdRecorderCaptureScreenshot(wicPng.c_str()) == RD_RECORDER_OK, "CaptureScreenshot");
    rd_recorder::FlushWorkersForTest();

    {
        std::lock_guard<std::mutex> lock(g_evMutex);
        Check(g_events.size() == 3, "screenshot event received");
        Check(g_events[2].eventType == RD_RECORDER_EVENT_SCREENSHOT_SAVED && g_events[2].errorCode == RD_RECORDER_OK,
              "screenshot event succeeded");
        Check(g_events[2].path == wicPng && g_events[2].fileSize > 100, "screenshot metadata valid");
    }
    VerifyPngPixelsWithWic(wicPng, g_mockBgra.data(), g_mockW, g_mockH, g_mockW * 4);

    const std::string portablePng = tmpDir + "\\unit_portable.png";
    uint64_t portableSz = 0;
    std::string pngErr;
    Check(rd_recorder::WritePngBgraPortable(portablePng, g_mockBgra.data(), g_mockW, g_mockH, g_mockW * 4, portableSz, pngErr),
          "WritePngBgraPortable succeeded");
    Check(portableSz > 100, "portable PNG size > 100");
    VerifyPngPixelsWithWic(portablePng, g_mockBgra.data(), g_mockW, g_mockH, g_mockW * 4);

    RdRecorderOnStreamStopped();
    rd_recorder::FlushWorkersForTest();
    std::puts("PASS [5/5]: Lossless PNG Screenshots (Windows WIC + Portable cross-platform writer pixel-exact verified)");
}

} // namespace

int main() {
    const std::string tmpDir = MakeTempDirUtf8();
    const auto h264Frames = GenerateRealH264Frames128x128(30, 30);
    TestRingBufferGopTrimAndMemoryCap();
    TestOpusToAacAndFaststartMp4(tmpDir, h264Frames);
    TestHevcAndAv1Mp4BoxMuxing(tmpDir);
    TestAsyncEngineReplayManualAndScreenshot(tmpDir, h264Frames);
    std::puts("ALL REPLAY_RECORDER TESTS PASSED!");
    return 0;
}
