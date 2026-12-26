#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

#include "Limelight.h"
#include "stream_core_api.h"

// Hooks called by stream_core.cpp (must be zero-blocking on media receive threads)
void RdRecorderOnVideoSetup(int videoFormat, int width, int height, int redrawRate, int fullColorRange);
void RdRecorderOnVideoUnit(PDECODE_UNIT decodeUnit);
void RdRecorderOnAudioInit(int audioConfiguration, const POPUS_MULTISTREAM_CONFIGURATION opusConfig);
void RdRecorderOnAudioPacket(const char* sampleData, int sampleLength);
void RdRecorderOnStreamStopped(void);

// Decoupled callbacks wired by stream_core.cpp (or mocked by unit tests)
void RdRecorderSetKeyframeRequester(void (*requester)(void));
void RdRecorderSetFrameProvider(int (*copyFrame)(uint64_t, uint8_t*, int, RdVideoFrameInfo*));

// C ABI implementations forwarded from stream_core.cpp
void RdRecorderSetCallback(RdRecorderEventCallback callback);
int RdRecorderSetReplayConfig(int enabled, int durationSec, int maxMemoryMb);
int RdRecorderSaveReplay(const char* outputPath);
int RdRecorderStartRecording(const char* outputPath);
int RdRecorderStopRecording(void);
int RdRecorderCaptureScreenshot(const char* outputPath);
int RdRecorderGetStatus(RdRecorderStatus* outStatus);

// Internal modular types & utilities exposed for native C++ unit tests
namespace rd_recorder {

struct CodecConfigSnapshot {
    int videoFormat = VIDEO_FORMAT_H264;
    int width = 1920;
    int height = 1080;
    int fps = 60;
    int colorSpace = COLORSPACE_REC_709;
    bool fullRange = true;
    bool hdrActive = false;

    std::vector<std::vector<uint8_t>> vps;
    std::vector<std::vector<uint8_t>> sps;
    std::vector<std::vector<uint8_t>> pps;
    std::vector<uint8_t> av1SeqHeaderObu;
    std::vector<uint8_t> av1C;

    bool HasConfigForCodec() const;
};

struct AudioTrackConfig {
    bool valid = false;
    int sampleRate = 48000;
    int channels = 2;
    int streams = 1;
    int coupledStreams = 1;
    int samplesPerFrame = 240;
    unsigned char mapping[AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT]{ 0, 1, 0, 0, 0, 0, 0, 0 };
};

struct EncodedVideoFrame {
    std::vector<uint8_t> payload; // Original compressed Annex-B (H.264/HEVC) or OBU (AV1)
    uint64_t captureUs = 0;       // Monotonic wall-clock capture time (microseconds)
    uint64_t ptsUs = 0;           // Presentation timestamp (microseconds)
    bool isIdr = false;
};

struct EncodedAudioPacket {
    std::vector<uint8_t> payload; // Original Opus packet
    uint64_t captureUs = 0;       // Monotonic wall-clock capture time (microseconds)
};

struct VideoGop {
    uint64_t startCaptureUs = 0;
    uint64_t endCaptureUs = 0;
    size_t totalBytes = 0;
    CodecConfigSnapshot codecConfig;
    std::vector<EncodedVideoFrame> frames;
};

class GopRingBuffer {
public:
    void Configure(uint64_t durationUs, size_t maxMemoryBytes);
    void ResetSession(int videoFormat, int width, int height, int fps, bool fullRange);
    void Clear();

    // Returns true if a new GOP exceeded memory cap alone and a fresh keyframe should be requested.
    bool PushVideoFrame(
        const uint8_t* data,
        size_t size,
        bool isIdrHint,
        uint64_t captureUs,
        uint64_t ptsUs,
        int colorSpace,
        bool hdrActive);

    void PushAudioPacket(const uint8_t* data, size_t size, uint64_t captureUs);

    bool Snapshot(
        uint64_t maxDurationUs,
        std::vector<VideoGop>& outGops,
        std::vector<EncodedAudioPacket>& outAudio) const;

    bool HasKeyframe() const;
    size_t GopCount() const;
    size_t VideoFrameCount() const;
    size_t AudioPacketCount() const;
    uint64_t BufferedDurationMs() const;
    size_t TotalMemoryBytes() const;
    const CodecConfigSnapshot& LatestCodecConfig() const { return activeCodecConfig_; }

private:
    void TrimLocked();

    uint64_t durationUs_ = 60ULL * 1000000ULL;
    size_t maxMemoryBytes_ = 256ULL * 1024ULL * 1024ULL;

    CodecConfigSnapshot activeCodecConfig_;
    std::vector<VideoGop> gops_;
    std::vector<EncodedAudioPacket> audio_;
    size_t videoBytes_ = 0;
    size_t audioBytes_ = 0;
    size_t gopHead_ = 0;
    size_t audioHead_ = 0;
    uint64_t latestCaptureUs_ = 0;

    void CompactIfNeeded();
};

// Bitstream helpers
std::vector<uint8_t> BuildAvcC(const CodecConfigSnapshot& cfg);
std::vector<uint8_t> BuildHvcC(const CodecConfigSnapshot& cfg);
std::vector<uint8_t> BuildAv1C(const CodecConfigSnapshot& cfg);
std::vector<uint8_t> BuildAacAudioSpecificConfig(int sampleRate, int channels);

// Format one compressed video frame (Annex-B H.264/HEVC -> 4-byte length-prefixed AVCC/HVCC, or AV1 OBU cleanup)
bool FormatVideoSampleForMp4(
    int videoFormat,
    const uint8_t* rawData,
    size_t rawSize,
    std::vector<uint8_t>& outSample);

// Decode Opus packets with libopus and encode to raw AAC-LC frames using the platform-native AAC encoder
bool TranscodeOpusPacketsToAac(
    const AudioTrackConfig& audioCfg,
    const std::vector<EncodedAudioPacket>& packets,
    uint64_t videoStartCaptureUs,
    std::vector<std::vector<uint8_t>>& outAacFrames,
    std::vector<uint8_t>& outAudioSpecificConfig,
    int& outSampleRate,
    int& outChannels,
    std::string& outError);

// Faststart ISO-BMFF MP4 writer (ftyp -> moov -> mdat) from in-memory GOPs + AAC frames
bool WriteFaststartMp4FromMemory(
    const std::string& outputPath,
    const std::vector<VideoGop>& gops,
    const std::vector<std::vector<uint8_t>>& aacFrames,
    const std::vector<uint8_t>& aacAsc,
    int aacSampleRate,
    int aacChannels,
    uint64_t& outDurationMs,
    uint64_t& outFileSize,
    std::string& outError);

// Lossless PNG screenshot writers (BGRA top-down input)
bool WritePngBgra(
    const std::string& outputPath,
    const uint8_t* bgra,
    int width,
    int height,
    int stride,
    uint64_t& outFileSize,
    std::string& outError);

bool WritePngBgraPortable(
    const std::string& outputPath,
    const uint8_t* bgra,
    int width,
    int height,
    int stride,
    uint64_t& outFileSize,
    std::string& outError);

// Test hooks for deterministic end-to-end verification
void PushSyntheticVideoForTest(
    const uint8_t* data,
    size_t size,
    bool isIdr,
    uint64_t captureUs,
    uint64_t ptsUs,
    int colorSpace,
    bool hdrActive);
void PushSyntheticAudioForTest(const uint8_t* data, size_t size, uint64_t captureUs);
void FlushWorkersForTest();

} // namespace rd_recorder
