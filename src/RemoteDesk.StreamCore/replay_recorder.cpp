#include "replay_recorder.h"

#include <opus_multistream.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <limits>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#ifdef _WIN32
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mftransform.h>
#include <mferror.h>
#include <wincodec.h>
#include <wrl/client.h>
using Microsoft::WRL::ComPtr;
#elif defined(__APPLE__)
#include <TargetConditionals.h>
#include <AudioToolbox/AudioToolbox.h>
#if TARGET_OS_IPHONE
#include <CoreVideo/CoreVideo.h>
#include "apple_video_decoder.h"
#endif
#include <sys/stat.h>
#include <unistd.h>
#elif defined(__ANDROID__)
#include <media/NdkMediaCodec.h>
#include <media/NdkMediaFormat.h>
#include <sys/stat.h>
#include <unistd.h>
#else
extern "C" {
#include <libavcodec/avcodec.h>
#include <libavutil/avutil.h>
#include <libavutil/channel_layout.h>
#include <libavutil/frame.h>
#include <libavutil/opt.h>
}
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace rd_recorder {

namespace {

// ============================================================================
// Portable UTF-8 File & Time Utilities
// ============================================================================

uint64_t NowSteadyUs() {
    using namespace std::chrono;
    return static_cast<uint64_t>(
        duration_cast<microseconds>(steady_clock::now().time_since_epoch()).count());
}

#ifdef _WIN32
std::wstring Utf8ToWide(const std::string& utf8) {
    if (utf8.empty()) {
        return {};
    }
    const int needed = MultiByteToWideChar(
        CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    if (needed <= 0) {
        return {};
    }
    std::wstring out(static_cast<size_t>(needed), L'\0');
    MultiByteToWideChar(
        CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), &out[0], needed);
    return out;
}
#endif

FILE* OpenFileUtf8(const std::string& path, const char* mode) {
    if (path.empty() || !mode) {
        return nullptr;
    }
#ifdef _WIN32
    std::wstring wpath = Utf8ToWide(path);
    std::wstring wmode = Utf8ToWide(mode);
    if (wpath.empty() || wmode.empty()) {
        return nullptr;
    }
    return _wfopen(wpath.c_str(), wmode.c_str());
#else
    return std::fopen(path.c_str(), mode);
#endif
}

bool SeekFile64(FILE* f, uint64_t offset) {
    if (!f) {
        return false;
    }
#ifdef _WIN32
    return _fseeki64(f, static_cast<__int64>(offset), SEEK_SET) == 0;
#else
    return fseeko(f, static_cast<off_t>(offset), SEEK_SET) == 0;
#endif
}

int64_t TellFile64(FILE* f) {
    if (!f) {
        return -1;
    }
#ifdef _WIN32
    return static_cast<int64_t>(_ftelli64(f));
#else
    return static_cast<int64_t>(ftello(f));
#endif
}

bool RenameFileUtf8(const std::string& src, const std::string& dst) {
#ifdef _WIN32
    std::wstring wsrc = Utf8ToWide(src);
    std::wstring wdst = Utf8ToWide(dst);
    if (wsrc.empty() || wdst.empty()) {
        return false;
    }
    return MoveFileExW(wsrc.c_str(), wdst.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
#else
    return std::rename(src.c_str(), dst.c_str()) == 0;
#endif
}

void DeleteFileUtf8(const std::string& path) {
    if (path.empty()) {
        return;
    }
#ifdef _WIN32
    std::wstring wpath = Utf8ToWide(path);
    if (!wpath.empty()) {
        DeleteFileW(wpath.c_str());
    }
#else
    std::remove(path.c_str());
#endif
}

uint64_t GetFileSizeUtf8(const std::string& path) {
#ifdef _WIN32
    std::wstring wpath = Utf8ToWide(path);
    if (wpath.empty()) {
        return 0;
    }
    WIN32_FILE_ATTRIBUTE_DATA fad{};
    if (!GetFileAttributesExW(wpath.c_str(), GetFileExInfoStandard, &fad)) {
        return 0;
    }
    ULARGE_INTEGER sz{};
    sz.LowPart = fad.nFileSizeLow;
    sz.HighPart = fad.nFileSizeHigh;
    return sz.QuadPart;
#else
    struct stat st{};
    if (stat(path.c_str(), &st) != 0) {
        return 0;
    }
    return static_cast<uint64_t>(st.st_size);
#endif
}

bool WriteAll(FILE* f, const void* data, size_t size) {
    if (!f) {
        return false;
    }
    if (size == 0) {
        return true;
    }
    return std::fwrite(data, 1, size, f) == size;
}

bool ReadAll(FILE* f, void* data, size_t size) {
    if (!f) {
        return false;
    }
    if (size == 0) {
        return true;
    }
    return std::fread(data, 1, size, f) == size;
}

// ============================================================================
// Bitstream Parsing (Annex-B, RBSP, H.264/HEVC SPS, AV1 OBU)
// ============================================================================

struct NalSlice {
    const uint8_t* data = nullptr;
    size_t size = 0;
};

void ParseAnnexBNalUnits(const uint8_t* data, size_t size, std::vector<NalSlice>& out) {
    out.clear();
    if (!data || size < 3) {
        return;
    }

    auto findStartCode = [&](size_t from, size_t& scPos, size_t& scLen) -> bool {
        for (size_t i = from; i + 2 < size; ++i) {
            if (data[i] == 0x00 && data[i + 1] == 0x00) {
                if (i + 3 < size && data[i + 2] == 0x00 && data[i + 3] == 0x01) {
                    scPos = i;
                    scLen = 4;
                    return true;
                }
                if (data[i + 2] == 0x01) {
                    scPos = i;
                    scLen = 3;
                    return true;
                }
            }
        }
        return false;
    };

    size_t scPos = 0;
    size_t scLen = 0;
    if (!findStartCode(0, scPos, scLen)) {
        out.push_back({ data, size });
        return;
    }

    size_t pos = scPos + scLen;
    while (pos < size) {
        size_t nextScPos = 0;
        size_t nextScLen = 0;
        if (findStartCode(pos, nextScPos, nextScLen)) {
            size_t nalEnd = nextScPos;
            while (nalEnd > pos && data[nalEnd - 1] == 0x00) {
                --nalEnd;
            }
            if (nalEnd > pos) {
                out.push_back({ data + pos, nalEnd - pos });
            }
            pos = nextScPos + nextScLen;
        } else {
            size_t nalEnd = size;
            while (nalEnd > pos && data[nalEnd - 1] == 0x00) {
                --nalEnd;
            }
            if (nalEnd > pos) {
                out.push_back({ data + pos, nalEnd - pos });
            }
            break;
        }
    }
}

std::vector<uint8_t> UnescapeRbsp(const uint8_t* data, size_t size) {
    std::vector<uint8_t> rbsp;
    rbsp.reserve(size);
    size_t i = 0;
    while (i < size) {
        if (i + 2 < size && data[i] == 0x00 && data[i + 1] == 0x00 && data[i + 2] == 0x03) {
            rbsp.push_back(0x00);
            rbsp.push_back(0x00);
            i += 3;
        } else {
            rbsp.push_back(data[i]);
            ++i;
        }
    }
    return rbsp;
}

class BitReader {
public:
    BitReader(const uint8_t* data, size_t size) : data_(data), size_(size), bitPos_(0) {}

    bool ReadBits(int count, uint32_t& out) {
        if (count < 0 || count > 32) {
            return false;
        }
        if (bitPos_ + static_cast<size_t>(count) > size_ * 8) {
            return false;
        }
        uint32_t v = 0;
        for (int i = 0; i < count; ++i) {
            const size_t byteIdx = bitPos_ >> 3;
            const int shift = 7 - static_cast<int>(bitPos_ & 7);
            v = (v << 1) | ((data_[byteIdx] >> shift) & 1u);
            ++bitPos_;
        }
        out = v;
        return true;
    }

    bool ReadBits64(int count, uint64_t& out) {
        if (count < 0 || count > 64) {
            return false;
        }
        if (bitPos_ + static_cast<size_t>(count) > size_ * 8) {
            return false;
        }
        uint64_t v = 0;
        for (int i = 0; i < count; ++i) {
            const size_t byteIdx = bitPos_ >> 3;
            const int shift = 7 - static_cast<int>(bitPos_ & 7);
            v = (v << 1) | ((data_[byteIdx] >> shift) & 1u);
            ++bitPos_;
        }
        out = v;
        return true;
    }

    bool SkipBits(size_t count) {
        if (bitPos_ + count > size_ * 8) {
            return false;
        }
        bitPos_ += count;
        return true;
    }

    bool ReadUe(uint32_t& out) {
        int zeros = 0;
        while (true) {
            uint32_t bit = 0;
            if (!ReadBits(1, bit)) {
                return false;
            }
            if (bit != 0) {
                break;
            }
            ++zeros;
            if (zeros > 31) {
                return false;
            }
        }
        if (zeros == 0) {
            out = 0;
            return true;
        }
        uint32_t suffix = 0;
        if (!ReadBits(zeros, suffix)) {
            return false;
        }
        out = ((1u << zeros) - 1u) + suffix;
        return true;
    }

    bool ReadUvlc(uint32_t& out) {
        int leadingZeros = 0;
        while (true) {
            uint32_t bit = 0;
            if (!ReadBits(1, bit)) {
                return false;
            }
            if (bit != 0) {
                break;
            }
            ++leadingZeros;
            if (leadingZeros >= 32) {
                out = 0xFFFFFFFFu;
                return true;
            }
        }
        if (leadingZeros == 0) {
            out = 0;
            return true;
        }
        uint32_t val = 0;
        if (!ReadBits(leadingZeros, val)) {
            return false;
        }
        out = val + ((1u << leadingZeros) - 1u);
        return true;
    }

private:
    const uint8_t* data_;
    size_t size_;
    size_t bitPos_;
};

void AppendBe16(std::vector<uint8_t>& buf, uint16_t v) {
    buf.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
    buf.push_back(static_cast<uint8_t>(v & 0xFF));
}

void AppendBe24(std::vector<uint8_t>& buf, uint32_t v) {
    buf.push_back(static_cast<uint8_t>((v >> 16) & 0xFF));
    buf.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
    buf.push_back(static_cast<uint8_t>(v & 0xFF));
}

void AppendBe32(std::vector<uint8_t>& buf, uint32_t v) {
    buf.push_back(static_cast<uint8_t>((v >> 24) & 0xFF));
    buf.push_back(static_cast<uint8_t>((v >> 16) & 0xFF));
    buf.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
    buf.push_back(static_cast<uint8_t>(v & 0xFF));
}

void AppendBe64(std::vector<uint8_t>& buf, uint64_t v) {
    AppendBe32(buf, static_cast<uint32_t>((v >> 32) & 0xFFFFFFFFu));
    AppendBe32(buf, static_cast<uint32_t>(v & 0xFFFFFFFFu));
}

void AppendFourCC(std::vector<uint8_t>& buf, const char fourcc[4]) {
    buf.push_back(static_cast<uint8_t>(fourcc[0]));
    buf.push_back(static_cast<uint8_t>(fourcc[1]));
    buf.push_back(static_cast<uint8_t>(fourcc[2]));
    buf.push_back(static_cast<uint8_t>(fourcc[3]));
}

void PatchBe32(std::vector<uint8_t>& buf, size_t offset, uint32_t v) {
    buf[offset + 0] = static_cast<uint8_t>((v >> 24) & 0xFF);
    buf[offset + 1] = static_cast<uint8_t>((v >> 16) & 0xFF);
    buf[offset + 2] = static_cast<uint8_t>((v >> 8) & 0xFF);
    buf[offset + 3] = static_cast<uint8_t>(v & 0xFF);
}

void AppendLeb128(std::vector<uint8_t>& dst, uint64_t value) {
    do {
        uint8_t byte = static_cast<uint8_t>(value & 0x7Fu);
        value >>= 7;
        if (value != 0) {
            byte |= 0x80u;
        }
        dst.push_back(byte);
    } while (value != 0);
}

bool ParseAv1SequenceHeader(
    const uint8_t* data,
    size_t size,
    int videoFormat,
    std::vector<uint8_t>& outSeqHeaderObu,
    std::vector<uint8_t>& outAv1C)
{
    size_t pos = 0;
    while (pos < size) {
        const size_t obuStart = pos;
        const uint8_t hdr = data[pos++];
        const uint8_t obuType = (hdr >> 3) & 0x0Fu;
        const bool hasExt = ((hdr >> 2) & 0x01u) != 0;
        const bool hasSize = ((hdr >> 1) & 0x01u) != 0;

        if (hasExt) {
            if (pos >= size) {
                break;
            }
            ++pos;
        }

        size_t payloadSize = 0;
        if (hasSize) {
            uint64_t val = 0;
            bool ok = false;
            for (int i = 0; i < 8 && pos < size; ++i) {
                const uint8_t b = data[pos++];
                val |= static_cast<uint64_t>(b & 0x7Fu) << (i * 7);
                if ((b & 0x80u) == 0) {
                    ok = true;
                    break;
                }
            }
            if (!ok || val > size - pos) {
                break;
            }
            payloadSize = static_cast<size_t>(val);
        } else {
            payloadSize = size - pos;
        }

        const uint8_t* payload = data + pos;

        if (obuType == 1 && payloadSize >= 4) {
            // Re-emit with explicit obu_has_size_field = 1 for AV1-ISOBMFF av1C configOBUs compliance
            outSeqHeaderObu.clear();
            if (hasSize) {
                outSeqHeaderObu.assign(data + obuStart, data + pos + payloadSize);
            } else {
                outSeqHeaderObu.push_back(static_cast<uint8_t>(hdr | 0x02u));
                if (hasExt) {
                    outSeqHeaderObu.push_back(data[obuStart + 1]);
                }
                AppendLeb128(outSeqHeaderObu, payloadSize);
                outSeqHeaderObu.insert(outSeqHeaderObu.end(), payload, payload + payloadSize);
            }

            uint8_t seqProfile = 0;
            uint8_t seqLevelIdx0 = 8;
            uint8_t seqTier0 = 0;
            const uint8_t highBitdepth = (videoFormat & VIDEO_FORMAT_MASK_10BIT) ? 1 : 0;
            const uint8_t twelveBit = 0;
            const uint8_t monoChrome = 0;
            const uint8_t subX = (videoFormat & VIDEO_FORMAT_MASK_YUV444) ? 0 : 1;
            const uint8_t subY = (videoFormat & VIDEO_FORMAT_MASK_YUV444) ? 0 : 1;
            const uint8_t chromaSamplePos = 0;

            BitReader br(payload, payloadSize);
            uint32_t prof = 0, stillPic = 0, reducedHdr = 0;
            if (br.ReadBits(3, prof) && br.ReadBits(1, stillPic) && br.ReadBits(1, reducedHdr)) {
                seqProfile = static_cast<uint8_t>(prof);
                if (reducedHdr) {
                    uint32_t lvl = 0;
                    if (br.ReadBits(5, lvl)) {
                        seqLevelIdx0 = static_cast<uint8_t>(lvl);
                    }
                } else {
                    uint32_t timingPresent = 0;
                    bool ok = br.ReadBits(1, timingPresent);
                    if (ok && timingPresent) {
                        uint32_t equalPic = 0;
                        ok = br.SkipBits(64) && br.ReadBits(1, equalPic);
                        if (ok && equalPic) {
                            uint32_t dummy = 0;
                            ok = br.ReadUvlc(dummy);
                        }
                        uint32_t decModelPresent = 0;
                        if (ok) {
                            ok = br.ReadBits(1, decModelPresent);
                        }
                        if (ok && decModelPresent) {
                            ok = br.SkipBits(5 + 32 + 5 + 5);
                        }
                    }
                    uint32_t initialDisplayPresent = 0;
                    if (ok) {
                        ok = br.ReadBits(1, initialDisplayPresent);
                    }
                    uint32_t opPointsMinus1 = 0;
                    if (ok) {
                        ok = br.ReadBits(5, opPointsMinus1);
                    }
                    if (ok) {
                        uint32_t opIdc = 0, lvl = 0, tier = 0;
                        if (br.ReadBits(12, opIdc) && br.ReadBits(5, lvl)) {
                            seqLevelIdx0 = static_cast<uint8_t>(lvl);
                            if (lvl > 7 && br.ReadBits(1, tier)) {
                                seqTier0 = static_cast<uint8_t>(tier);
                            }
                        }
                    }
                }
            }

            outAv1C.clear();
            outAv1C.reserve(4 + outSeqHeaderObu.size());
            outAv1C.push_back(0x81u);
            outAv1C.push_back(static_cast<uint8_t>(((seqProfile & 0x07u) << 5) | (seqLevelIdx0 & 0x1Fu)));
            outAv1C.push_back(static_cast<uint8_t>(
                ((seqTier0 & 1u) << 7) |
                ((highBitdepth & 1u) << 6) |
                ((twelveBit & 1u) << 5) |
                ((monoChrome & 1u) << 4) |
                ((subX & 1u) << 3) |
                ((subY & 1u) << 2) |
                (chromaSamplePos & 0x03u)));
            outAv1C.push_back(0x00u);
            outAv1C.insert(outAv1C.end(), outSeqHeaderObu.begin(), outSeqHeaderObu.end());
            return true;
        }

        pos += payloadSize;
    }
    return false;
}

bool ExtractCodecConfigAndDetectIdr(
    int videoFormat,
    const uint8_t* data,
    size_t size,
    bool isIdrHint,
    CodecConfigSnapshot& activeCfg)
{
    bool isIdr = isIdrHint;
    if (!data || size == 0) {
        return isIdr;
    }

    if (videoFormat & VIDEO_FORMAT_MASK_AV1) {
        std::vector<uint8_t> seqObu;
        std::vector<uint8_t> av1C;
        if (ParseAv1SequenceHeader(data, size, videoFormat, seqObu, av1C)) {
            activeCfg.av1SeqHeaderObu = std::move(seqObu);
            activeCfg.av1C = std::move(av1C);
            isIdr = true;
        }
        return isIdr;
    }

    std::vector<NalSlice> nals;
    ParseAnnexBNalUnits(data, size, nals);

    if (videoFormat & VIDEO_FORMAT_MASK_H265) {
        std::vector<std::vector<uint8_t>> newVps, newSps, newPps;
        for (const auto& nal : nals) {
            if (nal.size < 2) {
                continue;
            }
            const uint8_t nalType = (nal.data[0] >> 1) & 0x3Fu;
            if (nalType == 32) {
                newVps.emplace_back(nal.data, nal.data + nal.size);
            } else if (nalType == 33) {
                newSps.emplace_back(nal.data, nal.data + nal.size);
            } else if (nalType == 34) {
                newPps.emplace_back(nal.data, nal.data + nal.size);
            } else if (nalType >= 16 && nalType <= 21) {
                isIdr = true;
            }
        }
        if (!newVps.empty()) activeCfg.vps = std::move(newVps);
        if (!newSps.empty()) activeCfg.sps = std::move(newSps);
        if (!newPps.empty()) activeCfg.pps = std::move(newPps);
    } else {
        std::vector<std::vector<uint8_t>> newSps, newPps;
        for (const auto& nal : nals) {
            if (nal.size < 1) {
                continue;
            }
            const uint8_t nalType = nal.data[0] & 0x1Fu;
            if (nalType == 7) {
                newSps.emplace_back(nal.data, nal.data + nal.size);
            } else if (nalType == 8) {
                newPps.emplace_back(nal.data, nal.data + nal.size);
            } else if (nalType == 5) {
                isIdr = true;
            }
        }
        if (!newSps.empty()) activeCfg.sps = std::move(newSps);
        if (!newPps.empty()) activeCfg.pps = std::move(newPps);
    }
    return isIdr;
}

} // namespace

// ============================================================================
// CodecConfigSnapshot & Configuration Box Builders
// ============================================================================

bool CodecConfigSnapshot::HasConfigForCodec() const {
    if (videoFormat & VIDEO_FORMAT_MASK_AV1) {
        return !av1C.empty();
    }
    if (videoFormat & VIDEO_FORMAT_MASK_H265) {
        return !vps.empty() && !sps.empty() && !pps.empty();
    }
    return !sps.empty() && !pps.empty();
}

std::vector<uint8_t> BuildAvcC(const CodecConfigSnapshot& cfg) {
    if (cfg.sps.empty() || cfg.pps.empty() || cfg.sps[0].size() < 4) {
        return {};
    }
    const auto& sps0 = cfg.sps[0];
    const uint8_t profileIdc = sps0[1];
    const uint8_t profileCompat = sps0[2];
    const uint8_t levelIdc = sps0[3];

    std::vector<uint8_t> out;
    out.push_back(1); // configurationVersion
    out.push_back(profileIdc);
    out.push_back(profileCompat);
    out.push_back(levelIdc);
    out.push_back(0xFFu); // 6 reserved 1-bits + lengthSizeMinusOne=3 (4-byte NAL length)

    const size_t spsCount = (std::min)(cfg.sps.size(), static_cast<size_t>(31));
    out.push_back(static_cast<uint8_t>(0xE0u | spsCount));
    for (size_t i = 0; i < spsCount; ++i) {
        AppendBe16(out, static_cast<uint16_t>(cfg.sps[i].size()));
        out.insert(out.end(), cfg.sps[i].begin(), cfg.sps[i].end());
    }

    const size_t ppsCount = (std::min)(cfg.pps.size(), static_cast<size_t>(255));
    out.push_back(static_cast<uint8_t>(ppsCount));
    for (size_t i = 0; i < ppsCount; ++i) {
        AppendBe16(out, static_cast<uint16_t>(cfg.pps[i].size()));
        out.insert(out.end(), cfg.pps[i].begin(), cfg.pps[i].end());
    }

    // ISO/IEC 14496-15 §5.2.4.1.1: High profile extension fields
    const bool isHighProfile =
        profileIdc == 100 || profileIdc == 110 || profileIdc == 122 || profileIdc == 244 ||
        profileIdc == 44 || profileIdc == 83 || profileIdc == 86 || profileIdc == 118 ||
        profileIdc == 128 || profileIdc == 138 || profileIdc == 139 || profileIdc == 134;
    if (isHighProfile) {
        uint8_t chromaFormat = (cfg.videoFormat & VIDEO_FORMAT_MASK_YUV444) ? 3 : 1;
        uint8_t bitDepthLumaMinus8 = 0;
        uint8_t bitDepthChromaMinus8 = 0;

        if (sps0.size() > 4) {
            const auto rbsp = UnescapeRbsp(sps0.data() + 4, sps0.size() - 4);
            BitReader br(rbsp.data(), rbsp.size());
            uint32_t spsId = 0, chromaIdc = 1, lumaBd = 0, chromaBd = 0;
            if (br.ReadUe(spsId) && br.ReadUe(chromaIdc)) {
                chromaFormat = static_cast<uint8_t>(chromaIdc & 0x03u);
                if (chromaIdc == 3) {
                    br.SkipBits(1); // separate_colour_plane_flag
                }
                if (br.ReadUe(lumaBd) && br.ReadUe(chromaBd)) {
                    bitDepthLumaMinus8 = static_cast<uint8_t>(lumaBd & 0x07u);
                    bitDepthChromaMinus8 = static_cast<uint8_t>(chromaBd & 0x07u);
                }
            }
        }

        out.push_back(static_cast<uint8_t>(0xFCu | (chromaFormat & 0x03u)));
        out.push_back(static_cast<uint8_t>(0xF8u | (bitDepthLumaMinus8 & 0x07u)));
        out.push_back(static_cast<uint8_t>(0xF8u | (bitDepthChromaMinus8 & 0x07u)));
        out.push_back(0x00u); // numOfSequenceParameterSetExt
    }

    return out;
}

std::vector<uint8_t> BuildHvcC(const CodecConfigSnapshot& cfg) {
    if (cfg.vps.empty() || cfg.sps.empty() || cfg.pps.empty() || cfg.sps[0].size() < 4) {
        return {};
    }

    uint8_t generalProfileSpace = 0;
    uint8_t generalTierFlag = 0;
    uint8_t generalProfileIdc = (cfg.videoFormat & VIDEO_FORMAT_MASK_YUV444) ? 4
        : ((cfg.videoFormat & VIDEO_FORMAT_MASK_10BIT) ? 2 : 1);
    uint32_t generalProfileCompatFlags = 0x60000000u;
    uint64_t generalConstraintFlags = 0xB00000000000ULL;
    uint8_t generalLevelIdc = 123; // Level 4.1 default fallback
    uint8_t chromaFormat = (cfg.videoFormat & VIDEO_FORMAT_MASK_YUV444) ? 3 : 1;
    uint8_t bitDepthLumaMinus8 = (cfg.videoFormat & VIDEO_FORMAT_MASK_10BIT) ? 2 : 0;
    uint8_t bitDepthChromaMinus8 = (cfg.videoFormat & VIDEO_FORMAT_MASK_10BIT) ? 2 : 0;
    uint8_t numTemporalLayers = 1;
    uint8_t temporalIdNested = 1;

    // Parse HEVC SPS RBSP to populate exact profile_tier_level and chroma/bitdepth
    if (cfg.sps[0].size() > 2) {
        const auto rbsp = UnescapeRbsp(cfg.sps[0].data() + 2, cfg.sps[0].size() - 2);
        BitReader br(rbsp.data(), rbsp.size());
        uint32_t vpsId = 0, maxSubLayersMinus1 = 0, temporalNesting = 0;
        if (br.ReadBits(4, vpsId) &&
            br.ReadBits(3, maxSubLayersMinus1) &&
            br.ReadBits(1, temporalNesting)) {
            numTemporalLayers = static_cast<uint8_t>((maxSubLayersMinus1 + 1) & 0x07u);
            temporalIdNested = static_cast<uint8_t>(temporalNesting & 0x01u);

            uint32_t pSpace = 0, tier = 0, pIdc = 0, pCompat = 0, lvlIdc = 0;
            uint64_t constraint = 0;
            if (br.ReadBits(2, pSpace) &&
                br.ReadBits(1, tier) &&
                br.ReadBits(5, pIdc) &&
                br.ReadBits(32, pCompat) &&
                br.ReadBits64(48, constraint) &&
                br.ReadBits(8, lvlIdc)) {
                generalProfileSpace = static_cast<uint8_t>(pSpace);
                generalTierFlag = static_cast<uint8_t>(tier);
                generalProfileIdc = static_cast<uint8_t>(pIdc);
                generalProfileCompatFlags = pCompat;
                generalConstraintFlags = constraint;
                generalLevelIdc = static_cast<uint8_t>(lvlIdc);

                std::vector<uint32_t> subProfPresent(maxSubLayersMinus1, 0);
                std::vector<uint32_t> subLvlPresent(maxSubLayersMinus1, 0);
                bool ok = true;
                for (uint32_t i = 0; i < maxSubLayersMinus1 && ok; ++i) {
                    ok = br.ReadBits(1, subProfPresent[i]) && br.ReadBits(1, subLvlPresent[i]);
                }
                if (ok && maxSubLayersMinus1 > 0) {
                    ok = br.SkipBits(static_cast<size_t>(2 * (8 - maxSubLayersMinus1)));
                }
                for (uint32_t i = 0; i < maxSubLayersMinus1 && ok; ++i) {
                    if (subProfPresent[i]) ok = br.SkipBits(88);
                    if (ok && subLvlPresent[i]) ok = br.SkipBits(8);
                }

                uint32_t spsId = 0, chromaIdc = 0, picW = 0, picH = 0, confFlag = 0;
                if (ok && br.ReadUe(spsId) && br.ReadUe(chromaIdc)) {
                    chromaFormat = static_cast<uint8_t>(chromaIdc & 0x03u);
                    if (chromaIdc == 3) {
                        ok = br.SkipBits(1); // separate_colour_plane_flag
                    }
                    if (ok && br.ReadUe(picW) && br.ReadUe(picH) && br.ReadBits(1, confFlag)) {
                        if (confFlag) {
                            uint32_t d = 0;
                            ok = br.ReadUe(d) && br.ReadUe(d) && br.ReadUe(d) && br.ReadUe(d);
                        }
                        uint32_t bdLuma = 0, bdChroma = 0;
                        if (ok && br.ReadUe(bdLuma) && br.ReadUe(bdChroma)) {
                            bitDepthLumaMinus8 = static_cast<uint8_t>(bdLuma & 0x07u);
                            bitDepthChromaMinus8 = static_cast<uint8_t>(bdChroma & 0x07u);
                        }
                    }
                }
            }
        }
    }

    std::vector<uint8_t> out;
    out.reserve(64);
    out.push_back(1); // configurationVersion
    out.push_back(static_cast<uint8_t>(
        ((generalProfileSpace & 0x03u) << 6) |
        ((generalTierFlag & 0x01u) << 5) |
        (generalProfileIdc & 0x1Fu)));
    AppendBe32(out, generalProfileCompatFlags);
    out.push_back(static_cast<uint8_t>((generalConstraintFlags >> 40) & 0xFF));
    out.push_back(static_cast<uint8_t>((generalConstraintFlags >> 32) & 0xFF));
    out.push_back(static_cast<uint8_t>((generalConstraintFlags >> 24) & 0xFF));
    out.push_back(static_cast<uint8_t>((generalConstraintFlags >> 16) & 0xFF));
    out.push_back(static_cast<uint8_t>((generalConstraintFlags >> 8) & 0xFF));
    out.push_back(static_cast<uint8_t>(generalConstraintFlags & 0xFF));
    out.push_back(generalLevelIdc);
    AppendBe16(out, 0xF000u); // min_spatial_segmentation_idc = 0
    out.push_back(0xFCu);     // parallelismType = 0
    out.push_back(static_cast<uint8_t>(0xFCu | (chromaFormat & 0x03u)));
    out.push_back(static_cast<uint8_t>(0xF8u | (bitDepthLumaMinus8 & 0x07u)));
    out.push_back(static_cast<uint8_t>(0xF8u | (bitDepthChromaMinus8 & 0x07u)));
    AppendBe16(out, 0x0000u); // avgFrameRate = unspecified
    out.push_back(static_cast<uint8_t>(
        ((numTemporalLayers & 0x07u) << 3) |
        ((temporalIdNested & 0x01u) << 2) |
        0x03u)); // lengthSizeMinusOne = 3 (4-byte NAL length)
    out.push_back(3); // numOfArrays: VPS, SPS, PPS

    auto appendArray = [&](uint8_t nalType, const std::vector<std::vector<uint8_t>>& list) {
        out.push_back(static_cast<uint8_t>(0x80u | (nalType & 0x3Fu))); // array_completeness = 1 (required for hvc1)
        AppendBe16(out, static_cast<uint16_t>(list.size()));
        for (const auto& item : list) {
            AppendBe16(out, static_cast<uint16_t>(item.size()));
            out.insert(out.end(), item.begin(), item.end());
        }
    };
    appendArray(32, cfg.vps);
    appendArray(33, cfg.sps);
    appendArray(34, cfg.pps);

    return out;
}

std::vector<uint8_t> BuildAv1C(const CodecConfigSnapshot& cfg) {
    return cfg.av1C;
}

std::vector<uint8_t> BuildAacAudioSpecificConfig(int sampleRate, int channels) {
    uint8_t freqIdx = 3; // 48000 Hz default
    switch (sampleRate) {
        case 96000: freqIdx = 0; break;
        case 88200: freqIdx = 1; break;
        case 64000: freqIdx = 2; break;
        case 48000: freqIdx = 3; break;
        case 44100: freqIdx = 4; break;
        case 32000: freqIdx = 5; break;
        case 24000: freqIdx = 6; break;
        case 22050: freqIdx = 7; break;
        case 16000: freqIdx = 8; break;
        case 12000: freqIdx = 9; break;
        case 11025: freqIdx = 10; break;
        case 8000:  freqIdx = 11; break;
        default:    freqIdx = 3; break;
    }
    const uint8_t chCfg = static_cast<uint8_t>(std::clamp(channels, 1, 2));
    const uint8_t objType = 2; // AAC-LC
    // 5 bits objType | 4 bits freqIdx | 4 bits chCfg | 3 bits 0
    const uint16_t bits = static_cast<uint16_t>(
        ((objType & 0x1Fu) << 11) |
        ((freqIdx & 0x0Fu) << 7) |
        ((chCfg & 0x0Fu) << 3));
    return {
        static_cast<uint8_t>((bits >> 8) & 0xFFu),
        static_cast<uint8_t>(bits & 0xFFu)
    };
}

bool FormatVideoSampleForMp4(
    int videoFormat,
    const uint8_t* rawData,
    size_t rawSize,
    std::vector<uint8_t>& outSample)
{
    outSample.clear();
    if (!rawData || rawSize == 0) {
        return false;
    }

    if (videoFormat & VIDEO_FORMAT_MASK_AV1) {
        // AV1-ISOBMFF §2.4: strip Temporal Delimiter (type 2) and Padding (type 15) OBUs,
        // and ensure every retained OBU has obu_has_size_field = 1.
        outSample.reserve(rawSize + 8);
        size_t pos = 0;
        while (pos < rawSize) {
            const size_t obuStart = pos;
            const uint8_t hdr = rawData[pos++];
            const uint8_t obuType = (hdr >> 3) & 0x0Fu;
            const bool hasExt = ((hdr >> 2) & 0x01u) != 0;
            const bool hasSize = ((hdr >> 1) & 0x01u) != 0;

            if (hasExt) {
                if (pos >= rawSize) {
                    break;
                }
                ++pos;
            }

            size_t payloadSize = 0;
            if (hasSize) {
                uint64_t val = 0;
                bool ok = false;
                for (int i = 0; i < 8 && pos < rawSize; ++i) {
                    const uint8_t b = rawData[pos++];
                    val |= static_cast<uint64_t>(b & 0x7Fu) << (i * 7);
                    if ((b & 0x80u) == 0) {
                        ok = true;
                        break;
                    }
                }
                if (!ok || val > rawSize - pos) {
                    break;
                }
                payloadSize = static_cast<size_t>(val);
            } else {
                payloadSize = rawSize - pos;
            }

            if (obuType != 2 && obuType != 15) {
                if (hasSize) {
                    outSample.insert(outSample.end(), rawData + obuStart, rawData + pos + payloadSize);
                } else {
                    outSample.push_back(static_cast<uint8_t>(hdr | 0x02u));
                    if (hasExt) {
                        outSample.push_back(rawData[obuStart + 1]);
                    }
                    AppendLeb128(outSample, payloadSize);
                    outSample.insert(outSample.end(), rawData + pos, rawData + pos + payloadSize);
                }
            }
            pos += payloadSize;
        }
        return !outSample.empty();
    }

    std::vector<NalSlice> nals;
    ParseAnnexBNalUnits(rawData, rawSize, nals);
    if (nals.empty()) {
        return false;
    }

    outSample.reserve(rawSize + nals.size() * 4);
    const bool isHevc = (videoFormat & VIDEO_FORMAT_MASK_H265) != 0;
    for (const auto& nal : nals) {
        if (nal.size == 0 || nal.size > 0x7FFFFFFFu) {
            continue;
        }
        if (isHevc) {
            if (nal.size < 2) continue;
            const uint8_t nalType = (nal.data[0] >> 1) & 0x3Fu;
            // hvc1 stores VPS/SPS/PPS in hvcC; strip parameter sets & AUD from sample data
            if (nalType == 32 || nalType == 33 || nalType == 34 || nalType == 35) {
                continue;
            }
        } else {
            const uint8_t nalType = nal.data[0] & 0x1Fu;
            // avc1 stores SPS/PPS in avcC; strip parameter sets & AUD from sample data
            if (nalType == 7 || nalType == 8 || nalType == 9) {
                continue;
            }
        }
        AppendBe32(outSample, static_cast<uint32_t>(nal.size));
        outSample.insert(outSample.end(), nal.data, nal.data + nal.size);
    }

    return !outSample.empty();
}

// ============================================================================
// GopRingBuffer Implementation
// ============================================================================

void GopRingBuffer::Configure(uint64_t durationUs, size_t maxMemoryBytes) {
    durationUs_ = (std::max)(durationUs, static_cast<uint64_t>(1000000ULL));
    maxMemoryBytes_ = (std::max)(maxMemoryBytes, static_cast<size_t>(16 * 1024));
    TrimLocked();
}

void GopRingBuffer::ResetSession(int videoFormat, int width, int height, int fps, bool fullRange) {
    Clear();
    activeCodecConfig_ = CodecConfigSnapshot{};
    activeCodecConfig_.videoFormat = videoFormat;
    activeCodecConfig_.width = width > 0 ? width : 1920;
    activeCodecConfig_.height = height > 0 ? height : 1080;
    activeCodecConfig_.fps = fps > 0 ? fps : 60;
    activeCodecConfig_.fullRange = fullRange;
}

void GopRingBuffer::Clear() {
    gops_.clear();
    audio_.clear();
    gopHead_ = 0;
    audioHead_ = 0;
    videoBytes_ = 0;
    audioBytes_ = 0;
    latestCaptureUs_ = 0;
}

void GopRingBuffer::CompactIfNeeded() {
    if (gopHead_ > 0 && (gopHead_ >= 64 || gopHead_ * 2 >= gops_.size())) {
        gops_.erase(gops_.begin(), gops_.begin() + static_cast<std::ptrdiff_t>(gopHead_));
        gopHead_ = 0;
    }
    if (audioHead_ > 0 && (audioHead_ >= 512 || audioHead_ * 2 >= audio_.size())) {
        audio_.erase(audio_.begin(), audio_.begin() + static_cast<std::ptrdiff_t>(audioHead_));
        audioHead_ = 0;
    }
}

bool GopRingBuffer::PushVideoFrame(
    const uint8_t* data,
    size_t size,
    bool isIdrHint,
    uint64_t captureUs,
    uint64_t ptsUs,
    int colorSpace,
    bool hdrActive)
{
    if (!data || size == 0) {
        return false;
    }

    activeCodecConfig_.colorSpace = colorSpace;
    activeCodecConfig_.hdrActive = hdrActive;

    const bool isIdr = ExtractCodecConfigAndDetectIdr(
        activeCodecConfig_.videoFormat, data, size, isIdrHint, activeCodecConfig_);

    if (captureUs < latestCaptureUs_) {
        captureUs = latestCaptureUs_;
    }
    latestCaptureUs_ = captureUs;

    if (isIdr) {
        if (!activeCodecConfig_.HasConfigForCodec()) {
            // Wait until SPS/PPS (or VPS/SPS/PPS or AV1 sequence header) is available
            return false;
        }
        VideoGop gop{};
        gop.startCaptureUs = captureUs;
        gop.endCaptureUs = captureUs;
        gop.codecConfig = activeCodecConfig_;

        EncodedVideoFrame frame{};
        frame.payload.assign(data, data + size);
        frame.captureUs = captureUs;
        frame.ptsUs = ptsUs;
        frame.isIdr = true;

        gop.totalBytes = size;
        gop.frames.push_back(std::move(frame));
        gops_.push_back(std::move(gop));
        videoBytes_ += size;
    } else {
        if (gopHead_ >= gops_.size()) {
            // Discard leading P-frames before the first keyframe
            return false;
        }
        EncodedVideoFrame frame{};
        frame.payload.assign(data, data + size);
        frame.captureUs = captureUs;
        frame.ptsUs = ptsUs;
        frame.isIdr = false;

        VideoGop& tail = gops_.back();
        tail.endCaptureUs = captureUs;
        tail.totalBytes += size;
        tail.frames.push_back(std::move(frame));
        videoBytes_ += size;
    }

    TrimLocked();

    // If a single GOP alone exceeds the memory cap, drop it and signal caller to request an IDR
    if (GopCount() == 1 && TotalMemoryBytes() > maxMemoryBytes_) {
        Clear();
        return true;
    }
    return false;
}

void GopRingBuffer::PushAudioPacket(const uint8_t* data, size_t size, uint64_t captureUs) {
    if (!data || size == 0) {
        return;
    }
    if (captureUs > latestCaptureUs_) {
        latestCaptureUs_ = captureUs;
    }
    EncodedAudioPacket pkt{};
    pkt.payload.assign(data, data + size);
    pkt.captureUs = captureUs;
    audioBytes_ += size;
    audio_.push_back(std::move(pkt));
    TrimLocked();
}

void GopRingBuffer::TrimLocked() {
    // 1. Duration-based GOP eviction: keep enough GOPs to cover full durationUs_
    while ((gops_.size() - gopHead_) > 1) {
        const uint64_t nextGopStart = gops_[gopHead_ + 1].startCaptureUs;
        if (latestCaptureUs_ >= nextGopStart && (latestCaptureUs_ - nextGopStart) >= durationUs_) {
            videoBytes_ -= gops_[gopHead_].totalBytes;
            gops_[gopHead_] = VideoGop{};
            ++gopHead_;
        } else {
            break;
        }
    }

    // 2. Memory-cap GOP eviction (always on clean GOP boundaries)
    while ((gops_.size() - gopHead_) > 1 && (videoBytes_ + audioBytes_) > maxMemoryBytes_) {
        videoBytes_ -= gops_[gopHead_].totalBytes;
        gops_[gopHead_] = VideoGop{};
        ++gopHead_;
    }

    // 3. Audio eviction aligned with oldest retained video GOP (keep 500 ms slack)
    uint64_t audioCutoffUs = 0;
    if (gopHead_ < gops_.size()) {
        const uint64_t oldestVideoUs = gops_[gopHead_].startCaptureUs;
        audioCutoffUs = (oldestVideoUs > 500000ULL) ? (oldestVideoUs - 500000ULL) : 0ULL;
    } else if (latestCaptureUs_ > durationUs_ + 2000000ULL) {
        audioCutoffUs = latestCaptureUs_ - (durationUs_ + 2000000ULL);
    }

    while (audioHead_ < audio_.size() && audio_[audioHead_].captureUs < audioCutoffUs) {
        audioBytes_ -= audio_[audioHead_].payload.size();
        audio_[audioHead_].payload.clear();
        audio_[audioHead_].payload.shrink_to_fit();
        ++audioHead_;
    }

    // Enforce audio ceiling if no video is present yet
    const size_t maxAudioOnlyBytes = (std::max)(maxMemoryBytes_ / 4, static_cast<size_t>(16 * 1024));
    while (gopHead_ >= gops_.size() && audioHead_ < audio_.size() && audioBytes_ > maxAudioOnlyBytes) {
        audioBytes_ -= audio_[audioHead_].payload.size();
        audio_[audioHead_].payload.clear();
        audio_[audioHead_].payload.shrink_to_fit();
        ++audioHead_;
    }

    CompactIfNeeded();
}

bool GopRingBuffer::Snapshot(
    uint64_t maxDurationUs,
    std::vector<VideoGop>& outGops,
    std::vector<EncodedAudioPacket>& outAudio) const
{
    outGops.clear();
    outAudio.clear();
    if (gopHead_ >= gops_.size()) {
        return false;
    }

    const size_t lastIdx = gops_.size() - 1;
    const auto& latestCfg = gops_[lastIdx].codecConfig;
    const uint64_t endUs = gops_[lastIdx].endCaptureUs;

    // Select the contiguous suffix of GOPs sharing the latest codec/dimensions within maxDurationUs
    size_t startIdx = lastIdx;
    for (size_t i = lastIdx; i > gopHead_; --i) {
        const auto& prev = gops_[i - 1];
        if (prev.codecConfig.videoFormat != latestCfg.videoFormat ||
            prev.codecConfig.width != latestCfg.width ||
            prev.codecConfig.height != latestCfg.height) {
            break;
        }
        if (maxDurationUs > 0 && endUs > gops_[i].startCaptureUs &&
            (endUs - gops_[i].startCaptureUs) >= maxDurationUs) {
            break;
        }
        startIdx = i - 1;
    }

    outGops.reserve(gops_.size() - startIdx);
    for (size_t i = startIdx; i < gops_.size(); ++i) {
        outGops.push_back(gops_[i]);
    }

    const uint64_t sliceStartUs = outGops.front().startCaptureUs;
    const uint64_t sliceEndUs = outGops.back().endCaptureUs + 50000ULL;

    for (size_t i = audioHead_; i < audio_.size(); ++i) {
        if (audio_[i].captureUs >= sliceStartUs && audio_[i].captureUs <= sliceEndUs) {
            outAudio.push_back(audio_[i]);
        }
    }

    return !outGops.empty();
}

bool GopRingBuffer::HasKeyframe() const {
    return gopHead_ < gops_.size();
}

size_t GopRingBuffer::GopCount() const {
    return gops_.size() - gopHead_;
}

size_t GopRingBuffer::VideoFrameCount() const {
    size_t count = 0;
    for (size_t i = gopHead_; i < gops_.size(); ++i) {
        count += gops_[i].frames.size();
    }
    return count;
}

size_t GopRingBuffer::AudioPacketCount() const {
    return audio_.size() - audioHead_;
}

uint64_t GopRingBuffer::BufferedDurationMs() const {
    if (gopHead_ >= gops_.size()) {
        return 0;
    }
    const uint64_t startUs = gops_[gopHead_].startCaptureUs;
    const uint64_t endUs = gops_.back().endCaptureUs;
    if (endUs <= startUs) {
        return 0;
    }
    return (endUs - startUs) / 1000ULL;
}

size_t GopRingBuffer::TotalMemoryBytes() const {
    return videoBytes_ + audioBytes_;
}

// ============================================================================
// Platform-Native Streaming AAC-LC Encoder (PCM int16 -> Raw AAC-LC Access Units)
// ============================================================================

namespace {

// Resample int16 interleaved PCM linearly to targetSampleRate if needed (rare fallback; Sunshine uses 48kHz)
void ResampleInterleavedInt16(
    const int16_t* src,
    size_t srcFrames,
    int channels,
    int srcRate,
    int dstRate,
    std::vector<int16_t>& dst)
{
    dst.clear();
    if (!src || srcFrames == 0 || channels <= 0 || srcRate <= 0 || dstRate <= 0) {
        return;
    }
    if (srcRate == dstRate) {
        dst.assign(src, src + srcFrames * static_cast<size_t>(channels));
        return;
    }
    const size_t dstFrames = static_cast<size_t>(
        (static_cast<uint64_t>(srcFrames) * static_cast<uint64_t>(dstRate)) / static_cast<uint64_t>(srcRate));
    if (dstFrames == 0) {
        return;
    }
    dst.resize(dstFrames * static_cast<size_t>(channels));
    const double ratio = static_cast<double>(srcRate) / static_cast<double>(dstRate);
    for (size_t i = 0; i < dstFrames; ++i) {
        const double pos = i * ratio;
        const size_t idx0 = (std::min)(static_cast<size_t>(pos), srcFrames - 1);
        const size_t idx1 = (std::min)(idx0 + 1, srcFrames - 1);
        const double frac = pos - static_cast<double>(idx0);
        for (int ch = 0; ch < channels; ++ch) {
            const double s0 = src[idx0 * channels + ch];
            const double s1 = src[idx1 * channels + ch];
            const double v = s0 + (s1 - s0) * frac;
            dst[i * channels + ch] = static_cast<int16_t>(std::clamp(static_cast<int>(std::lround(v)), -32768, 32767));
        }
    }
}

void DownmixToStereoInt16(const int16_t* src, size_t frames, int srcChannels, std::vector<int16_t>& dst) {
    dst.resize(frames * 2);
    for (size_t i = 0; i < frames; ++i) {
        const int16_t* p = src + i * static_cast<size_t>(srcChannels);
        double fl = p[0];
        double fr = (srcChannels > 1) ? p[1] : p[0];
        if (srcChannels >= 3) {
            const double c = p[2] * 0.7071;
            fl += c;
            fr += c;
        }
        if (srcChannels >= 6) {
            fl += p[4] * 0.7071;
            fr += p[5] * 0.7071;
        }
        if (srcChannels >= 8) {
            fl += p[6] * 0.5;
            fr += p[7] * 0.5;
        }
        dst[i * 2 + 0] = static_cast<int16_t>(std::clamp(static_cast<int>(std::lround(fl)), -32768, 32767));
        dst[i * 2 + 1] = static_cast<int16_t>(std::clamp(static_cast<int>(std::lround(fr)), -32768, 32767));
    }
}

#ifdef _WIN32

// Fallback GUID in case wmcodecdspuuid.lib is not linked
static const CLSID kClsidAacMftEncoder = {
    0x93af0c51, 0x2275, 0x45d2, { 0xa3, 0x5b, 0xf2, 0xba, 0x21, 0xca, 0xed, 0x00 }
};

class PlatformAacEncoder {
public:
    ~PlatformAacEncoder() { Shutdown(); }

    bool Init(int sampleRate, int channels, std::string& outError) {
        Shutdown();
        sampleRate_ = (sampleRate == 44100 || sampleRate == 48000) ? sampleRate : 48000;
        channels_ = (channels == 1) ? 1 : 2;
        asc_ = BuildAacAudioSpecificConfig(sampleRate_, channels_);

        HRESULT comHr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        comInited_ = SUCCEEDED(comHr);

        if (FAILED(MFStartup(MF_VERSION))) {
            outError = "MFStartup failed for AAC encoder.";
            Shutdown();
            return false;
        }
        mfStarted_ = true;

        MFT_REGISTER_TYPE_INFO inInfo{ MFMediaType_Audio, MFAudioFormat_PCM };
        MFT_REGISTER_TYPE_INFO outInfo{ MFMediaType_Audio, MFAudioFormat_AAC };
        IMFActivate** activates = nullptr;
        UINT32 count = 0;
        HRESULT hr = MFTEnumEx(
            MFT_CATEGORY_AUDIO_ENCODER,
            MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG_SORTANDFILTER,
            &inInfo,
            &outInfo,
            &activates,
            &count);

        if (SUCCEEDED(hr) && count > 0) {
            for (UINT32 i = 0; i < count; ++i) {
                if (!mft_ && activates[i]) {
                    activates[i]->ActivateObject(IID_PPV_ARGS(&mft_));
                }
                if (activates[i]) {
                    activates[i]->Release();
                }
            }
            CoTaskMemFree(activates);
        }

        if (!mft_) {
            CoCreateInstance(kClsidAacMftEncoder, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&mft_));
        }
        if (!mft_) {
            outError = "Windows Media Foundation AAC Encoder MFT is unavailable.";
            Shutdown();
            return false;
        }

        // Microsoft AAC Encoder MFT requires SetInputType BEFORE SetOutputType.
        ComPtr<IMFMediaType> inType;
        if (FAILED(MFCreateMediaType(&inType))) {
            outError = "MFCreateMediaType(in) failed.";
            Shutdown();
            return false;
        }
        const UINT32 blockAlign = static_cast<UINT32>(channels_ * 2);
        inType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        inType->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
        inType->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        inType->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, static_cast<UINT32>(sampleRate_));
        inType->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, static_cast<UINT32>(channels_));
        inType->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, blockAlign);
        inType->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, static_cast<UINT32>(sampleRate_) * blockAlign);
        if (FAILED(mft_->SetInputType(0, inType.Get(), 0))) {
            outError = "AAC MFT SetInputType(PCM) failed.";
            Shutdown();
            return false;
        }

        // Try 128 kbps (16000 B/s) raw AAC-LC first, then 192 kbps (24000 B/s)
        const UINT32 bitratesBps[] = { 16000, 24000, 12000 };
        bool outTypeOk = false;
        for (UINT32 avgBps : bitratesBps) {
            ComPtr<IMFMediaType> outType;
            if (FAILED(MFCreateMediaType(&outType))) {
                continue;
            }
            outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
            outType->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_AAC);
            outType->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
            outType->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, static_cast<UINT32>(sampleRate_));
            outType->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, static_cast<UINT32>(channels_));
            outType->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, avgBps);
            outType->SetUINT32(MF_MT_AAC_PAYLOAD_TYPE, 0); // Raw AAC frames (no ADTS)
            outType->SetUINT32(MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, 0x29); // AAC-LC L2
            if (SUCCEEDED(mft_->SetOutputType(0, outType.Get(), 0))) {
                outTypeOk = true;
                break;
            }
        }
        if (!outTypeOk) {
            outError = "AAC MFT SetOutputType(AAC-LC) failed.";
            Shutdown();
            return false;
        }

        // Extract AudioSpecificConfig from MF_MT_USER_DATA (follows 12-byte HEAACWAVEINFO prefix)
        ComPtr<IMFMediaType> currentOut;
        if (SUCCEEDED(mft_->GetOutputCurrentType(0, &currentOut)) && currentOut) {
            UINT32 userDataLen = 0;
            if (SUCCEEDED(currentOut->GetBlobSize(MF_MT_USER_DATA, &userDataLen)) && userDataLen >= 14) {
                std::vector<uint8_t> blob(userDataLen);
                if (SUCCEEDED(currentOut->GetBlob(MF_MT_USER_DATA, blob.data(), userDataLen, &userDataLen)) &&
                    userDataLen >= 14) {
                    asc_.assign(blob.begin() + 12, blob.begin() + userDataLen);
                }
            }
        }

        mft_->GetOutputStreamInfo(0, &outStreamInfo_);
        mft_->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
        mft_->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
        samplesFed_ = 0;
        pendingPcm_.clear();
        return true;
    }

    bool PushPcm(const int16_t* pcm, size_t framesPerChannel, std::vector<std::vector<uint8_t>>& outFrames, std::string& outError) {
        if (!mft_ || !pcm || framesPerChannel == 0) {
            return true;
        }
        pendingPcm_.insert(pendingPcm_.end(), pcm, pcm + framesPerChannel * static_cast<size_t>(channels_));

        const size_t chunkSamples = 1024;
        const size_t chunkElems = chunkSamples * static_cast<size_t>(channels_);
        size_t offset = 0;
        while (pendingPcm_.size() - offset >= chunkElems) {
            if (!FeedChunk(pendingPcm_.data() + offset, chunkSamples, outFrames, outError)) {
                return false;
            }
            offset += chunkElems;
        }
        if (offset > 0) {
            pendingPcm_.erase(pendingPcm_.begin(), pendingPcm_.begin() + static_cast<std::ptrdiff_t>(offset));
        }
        return true;
    }

    bool Finish(std::vector<std::vector<uint8_t>>& outFrames, std::vector<uint8_t>& outAsc, std::string& outError) {
        if (!mft_) {
            outAsc = asc_;
            return true;
        }
        if (!pendingPcm_.empty()) {
            const size_t framesRemaining = pendingPcm_.size() / static_cast<size_t>(channels_);
            if (framesRemaining > 0) {
                // Zero-pad final partial AAC frame to 1024 samples
                const size_t paddedFrames = 1024;
                pendingPcm_.resize(paddedFrames * static_cast<size_t>(channels_), 0);
                if (!FeedChunk(pendingPcm_.data(), paddedFrames, outFrames, outError)) {
                    Shutdown();
                    return false;
                }
            }
            pendingPcm_.clear();
        }

        mft_->ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
        mft_->ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0);
        DrainOutput(outFrames);

        outAsc = asc_;
        Shutdown();
        return true;
    }

    int SampleRate() const { return sampleRate_; }
    int Channels() const { return channels_; }

private:
    bool FeedChunk(const int16_t* pcm, size_t frames, std::vector<std::vector<uint8_t>>& outFrames, std::string& outError) {
        const DWORD byteLen = static_cast<DWORD>(frames * static_cast<size_t>(channels_) * sizeof(int16_t));
        ComPtr<IMFMediaBuffer> buf;
        ComPtr<IMFSample> sample;
        if (FAILED(MFCreateMemoryBuffer(byteLen, &buf)) || FAILED(MFCreateSample(&sample))) {
            outError = "Failed to allocate MF AAC input buffer.";
            return false;
        }
        BYTE* dst = nullptr;
        if (FAILED(buf->Lock(&dst, nullptr, nullptr)) || !dst) {
            outError = "Failed to lock MF AAC input buffer.";
            return false;
        }
        std::memcpy(dst, pcm, byteLen);
        buf->Unlock();
        buf->SetCurrentLength(byteLen);
        sample->AddBuffer(buf.Get());
        sample->SetSampleTime(static_cast<LONGLONG>((samplesFed_ * 10000000ULL) / static_cast<uint64_t>(sampleRate_)));
        sample->SetSampleDuration(static_cast<LONGLONG>((frames * 10000000ULL) / static_cast<uint64_t>(sampleRate_)));
        samplesFed_ += frames;

        HRESULT hr = mft_->ProcessInput(0, sample.Get(), 0);
        if (hr == MF_E_NOTACCEPTING) {
            DrainOutput(outFrames);
            hr = mft_->ProcessInput(0, sample.Get(), 0);
        }
        if (FAILED(hr)) {
            outError = "AAC MFT ProcessInput failed.";
            return false;
        }
        DrainOutput(outFrames);
        return true;
    }

    void DrainOutput(std::vector<std::vector<uint8_t>>& outFrames) {
        while (true) {
            MFT_OUTPUT_DATA_BUFFER outBuf{};
            ComPtr<IMFSample> callerSample;
            const bool mftProvides =
                (outStreamInfo_.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
            if (!mftProvides) {
                if (FAILED(MFCreateSample(&callerSample))) {
                    break;
                }
                const DWORD allocSize = (std::max)(outStreamInfo_.cbSize, static_cast<DWORD>(8192));
                ComPtr<IMFMediaBuffer> mb;
                if (FAILED(MFCreateMemoryBuffer(allocSize, &mb))) {
                    break;
                }
                callerSample->AddBuffer(mb.Get());
                outBuf.pSample = callerSample.Get();
            }

            DWORD status = 0;
            const HRESULT hr = mft_->ProcessOutput(0, 1, &outBuf, &status);
            if (outBuf.pEvents) {
                outBuf.pEvents->Release();
                outBuf.pEvents = nullptr;
            }
            if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
                mft_->GetOutputStreamInfo(0, &outStreamInfo_);
                if (outBuf.pSample && !callerSample) {
                    outBuf.pSample->Release();
                }
                continue;
            }
            if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT || FAILED(hr)) {
                if (outBuf.pSample && !callerSample) {
                    outBuf.pSample->Release();
                }
                break;
            }

            if (outBuf.pSample) {
                ComPtr<IMFMediaBuffer> contig;
                if (SUCCEEDED(outBuf.pSample->ConvertToContiguousBuffer(&contig)) && contig) {
                    BYTE* ptr = nullptr;
                    DWORD maxLen = 0, curLen = 0;
                    if (SUCCEEDED(contig->Lock(&ptr, &maxLen, &curLen)) && ptr && curLen > 0) {
                        outFrames.emplace_back(ptr, ptr + curLen);
                        contig->Unlock();
                    }
                }
                if (!callerSample) {
                    outBuf.pSample->Release();
                }
            }
        }
    }

    void Shutdown() {
        mft_.Reset();
        if (mfStarted_) {
            MFShutdown();
            mfStarted_ = false;
        }
        if (comInited_) {
            CoUninitialize();
            comInited_ = false;
        }
        pendingPcm_.clear();
    }

    ComPtr<IMFTransform> mft_;
    MFT_OUTPUT_STREAM_INFO outStreamInfo_{};
    bool mfStarted_ = false;
    bool comInited_ = false;
    int sampleRate_ = 48000;
    int channels_ = 2;
    uint64_t samplesFed_ = 0;
    std::vector<int16_t> pendingPcm_;
    std::vector<uint8_t> asc_;
};

#elif defined(__APPLE__)

namespace apple_aac {

// Parse AudioSpecificConfig (tag 0x05) from AudioToolbox ESDS magic cookie
std::vector<uint8_t> ExtractAscFromMagicCookie(const uint8_t* data, size_t size) {
    if (!data || size < 2) {
        return {};
    }
    if (size <= 5) {
        return std::vector<uint8_t>(data, data + size);
    }
    size_t i = 0;
    while (i + 2 < size) {
        const uint8_t tag = data[i++];
        size_t len = 0;
        for (int k = 0; k < 4 && i < size; ++k) {
            const uint8_t b = data[i++];
            len = (len << 7) | (b & 0x7Fu);
            if ((b & 0x80u) == 0) {
                break;
            }
        }
        if (tag == 0x05 && len >= 2 && i + len <= size) {
            return std::vector<uint8_t>(data + i, data + i + len);
        }
        if (tag == 0x03) {
            if (i + 3 > size) break;
            const uint8_t flags = data[i + 2];
            i += 3;
            if (flags & 0x80u) i += 2;
            if (flags & 0x40u) {
                if (i >= size) break;
                i += 1 + data[i];
            }
            if (flags & 0x20u) i += 2;
        } else if (tag == 0x04) {
            if (i + 13 > size) break;
            i += 13;
        } else {
            if (i + len > size) break;
            i += len;
        }
    }
    return {};
}

constexpr OSStatus kNoMoreInputDataErr = 0x6E646174; // 'ndat': temporarily out of input (NOT EOF)

struct InputCtx {
    const int16_t* pcm = nullptr;
    size_t totalFrames = 0;
    size_t offsetFrames = 0;
    int channels = 2;
    bool isFlush = false;
};

OSStatus FillInputProc(
    AudioConverterRef /*inAudioConverter*/,
    UInt32* ioNumberDataPackets,
    AudioBufferList* ioData,
    AudioStreamPacketDescription** /*outDataPacketDescription*/,
    void* inUserData)
{
    auto* ctx = static_cast<InputCtx*>(inUserData);
    if (!ctx || ctx->offsetFrames >= ctx->totalFrames) {
        *ioNumberDataPackets = 0;
        ioData->mBuffers[0].mData = nullptr;
        ioData->mBuffers[0].mDataByteSize = 0;
        // CoreAudio convention: noErr + 0 packets signals permanent EOF/EOS.
        // During streaming batches (isFlush == false), return a custom non-zero status
        // so AudioConverter preserves lookahead/priming state for subsequent PushPcm() calls.
        return (ctx && ctx->isFlush) ? noErr : kNoMoreInputDataErr;
    }
    const size_t remaining = ctx->totalFrames - ctx->offsetFrames;
    const UInt32 frames = static_cast<UInt32>((std::min)(static_cast<size_t>(*ioNumberDataPackets), remaining));
    const size_t bytesPerFrame = static_cast<size_t>(ctx->channels) * sizeof(int16_t);
    ioData->mBuffers[0].mNumberChannels = static_cast<UInt32>(ctx->channels);
    ioData->mBuffers[0].mData = const_cast<int16_t*>(ctx->pcm + ctx->offsetFrames * static_cast<size_t>(ctx->channels));
    ioData->mBuffers[0].mDataByteSize = static_cast<UInt32>(frames * bytesPerFrame);
    ctx->offsetFrames += frames;
    *ioNumberDataPackets = frames;
    return noErr;
}

} // namespace apple_aac

class PlatformAacEncoder {
public:
    ~PlatformAacEncoder() { Shutdown(); }

    bool Init(int sampleRate, int channels, std::string& outError) {
        Shutdown();
        sampleRate_ = (sampleRate == 44100 || sampleRate == 48000) ? sampleRate : 48000;
        channels_ = (channels == 1) ? 1 : 2;
        asc_ = BuildAacAudioSpecificConfig(sampleRate_, channels_);

        AudioStreamBasicDescription inDesc{};
        inDesc.mSampleRate = static_cast<Float64>(sampleRate_);
        inDesc.mFormatID = kAudioFormatLinearPCM;
        inDesc.mFormatFlags = kLinearPCMFormatFlagIsSignedInteger | kLinearPCMFormatFlagIsPacked;
        inDesc.mBitsPerChannel = 16;
        inDesc.mChannelsPerFrame = static_cast<UInt32>(channels_);
        inDesc.mFramesPerPacket = 1;
        inDesc.mBytesPerFrame = static_cast<UInt32>(channels_ * 2);
        inDesc.mBytesPerPacket = inDesc.mBytesPerFrame;

        AudioStreamBasicDescription outDesc{};
        outDesc.mSampleRate = static_cast<Float64>(sampleRate_);
        outDesc.mFormatID = kAudioFormatMPEG4AAC;
        outDesc.mFormatFlags = kMPEG4Object_AAC_LC;
        outDesc.mChannelsPerFrame = static_cast<UInt32>(channels_);
        outDesc.mFramesPerPacket = 1024;

        OSStatus st = AudioConverterNew(&inDesc, &outDesc, &converter_);
        if (st != noErr || !converter_) {
            outError = "AudioConverterNew(AAC-LC) failed.";
            Shutdown();
            return false;
        }

        UInt32 bitrate = 128000;
        (void)AudioConverterSetProperty(converter_, kAudioConverterEncodeBitRate, sizeof(bitrate), &bitrate);

        UInt32 maxPktSize = 0;
        UInt32 propSize = sizeof(maxPktSize);
        if (AudioConverterGetProperty(converter_, kAudioConverterPropertyMaximumOutputPacketSize, &propSize, &maxPktSize) == noErr &&
            maxPktSize > 0) {
            maxPacketBytes_ = maxPktSize;
        } else {
            maxPacketBytes_ = 4096;
        }

        UInt32 cookieSize = 0;
        if (AudioConverterGetPropertyInfo(converter_, kAudioConverterCompressionMagicCookie, &cookieSize, nullptr) == noErr &&
            cookieSize >= 2) {
            std::vector<uint8_t> cookie(cookieSize);
            if (AudioConverterGetProperty(converter_, kAudioConverterCompressionMagicCookie, &cookieSize, cookie.data()) == noErr) {
                auto parsed = apple_aac::ExtractAscFromMagicCookie(cookie.data(), cookieSize);
                if (parsed.size() >= 2) {
                    asc_ = std::move(parsed);
                }
            }
        }

        pendingPcm_.clear();
        hasFedAnyPcm_ = false;
        return true;
    }

    bool PushPcm(const int16_t* pcm, size_t framesPerChannel, std::vector<std::vector<uint8_t>>& outFrames, std::string& outError) {
        if (!converter_ || !pcm || framesPerChannel == 0) {
            return true;
        }
        hasFedAnyPcm_ = true;
        pendingPcm_.insert(pendingPcm_.end(), pcm, pcm + framesPerChannel * static_cast<size_t>(channels_));
        const size_t minBatchFrames = 4096;
        if (pendingPcm_.size() >= minBatchFrames * static_cast<size_t>(channels_)) {
            return EncodePending(false, outFrames, outError);
        }
        return true;
    }

    bool Finish(std::vector<std::vector<uint8_t>>& outFrames, std::vector<uint8_t>& outAsc, std::string& outError) {
        if (!converter_) {
            outAsc = asc_;
            return true;
        }
        const bool ok = hasFedAnyPcm_ ? EncodePending(true, outFrames, outError) : true;
        outAsc = asc_;
        Shutdown();
        return ok;
    }

    int SampleRate() const { return sampleRate_; }
    int Channels() const { return channels_; }

private:
    bool EncodePending(bool flush, std::vector<std::vector<uint8_t>>& outFrames, std::string& outError) {
        size_t totalFrames = pendingPcm_.size() / static_cast<size_t>(channels_);
        if (flush && totalFrames > 0) {
            const size_t rem = totalFrames % 1024;
            if (rem != 0) {
                pendingPcm_.resize((totalFrames + (1024 - rem)) * static_cast<size_t>(channels_), 0);
                totalFrames = pendingPcm_.size() / static_cast<size_t>(channels_);
            }
        }
        if (!flush && totalFrames == 0) {
            return true;
        }

        apple_aac::InputCtx ctx{};
        ctx.pcm = pendingPcm_.empty() ? nullptr : pendingPcm_.data();
        ctx.totalFrames = totalFrames;
        ctx.offsetFrames = 0;
        ctx.channels = channels_;
        ctx.isFlush = flush;

        std::vector<uint8_t> packetBuf(maxPacketBytes_);
        while (ctx.offsetFrames < ctx.totalFrames || flush) {
            AudioBufferList outList{};
            outList.mNumberBuffers = 1;
            outList.mBuffers[0].mNumberChannels = static_cast<UInt32>(channels_);
            outList.mBuffers[0].mData = packetBuf.data();
            outList.mBuffers[0].mDataByteSize = static_cast<UInt32>(packetBuf.size());

            AudioStreamPacketDescription pktDesc{};
            UInt32 outPacketCount = 1;
            const OSStatus st = AudioConverterFillComplexBuffer(
                converter_,
                apple_aac::FillInputProc,
                &ctx,
                &outPacketCount,
                &outList,
                &pktDesc);

            if (outPacketCount > 0 && pktDesc.mDataByteSize > 0) {
                const uint8_t* start = packetBuf.data() + pktDesc.mStartOffset;
                outFrames.emplace_back(start, start + pktDesc.mDataByteSize);
            }

            if (st == apple_aac::kNoMoreInputDataErr) {
                // Streaming batch drained available PCM without signaling EOF; wait for next PushPcm().
                break;
            }
            if (st != noErr) {
                outError = "AudioConverterFillComplexBuffer failed.";
                return false;
            }
            if (outPacketCount == 0) {
                // True EOF drain complete (st == noErr && outPacketCount == 0).
                break;
            }
            if (!flush && (ctx.totalFrames - ctx.offsetFrames) < 1024) {
                break;
            }
        }

        if (ctx.offsetFrames > 0) {
            const size_t consumedElems = (std::min)(ctx.offsetFrames * static_cast<size_t>(channels_), pendingPcm_.size());
            pendingPcm_.erase(pendingPcm_.begin(), pendingPcm_.begin() + static_cast<std::ptrdiff_t>(consumedElems));
        }
        return true;
    }

    void Shutdown() {
        if (converter_) {
            AudioConverterDispose(converter_);
            converter_ = nullptr;
        }
        pendingPcm_.clear();
        hasFedAnyPcm_ = false;
    }

    AudioConverterRef converter_ = nullptr;
    int sampleRate_ = 48000;
    int channels_ = 2;
    size_t maxPacketBytes_ = 4096;
    bool hasFedAnyPcm_ = false;
    std::vector<int16_t> pendingPcm_;
    std::vector<uint8_t> asc_;
};

#elif defined(__ANDROID__)

class PlatformAacEncoder {
public:
    ~PlatformAacEncoder() { Shutdown(); }

    bool Init(int sampleRate, int channels, std::string& outError) {
        Shutdown();
        sampleRate_ = (sampleRate == 44100 || sampleRate == 48000) ? sampleRate : 48000;
        channels_ = (channels == 1) ? 1 : 2;
        asc_ = BuildAacAudioSpecificConfig(sampleRate_, channels_);

        codec_ = AMediaCodec_createEncoderByType("audio/mp4a-latm");
        if (!codec_) {
            outError = "AMediaCodec_createEncoderByType(audio/mp4a-latm) failed.";
            return false;
        }

        AMediaFormat* fmt = AMediaFormat_new();
        if (!fmt) {
            outError = "AMediaFormat_new failed for AAC encoder.";
            Shutdown();
            return false;
        }
        AMediaFormat_setString(fmt, AMEDIAFORMAT_KEY_MIME, "audio/mp4a-latm");
        AMediaFormat_setInt32(fmt, AMEDIAFORMAT_KEY_SAMPLE_RATE, sampleRate_);
        AMediaFormat_setInt32(fmt, AMEDIAFORMAT_KEY_CHANNEL_COUNT, channels_);
        AMediaFormat_setInt32(fmt, AMEDIAFORMAT_KEY_BIT_RATE, 128000);
        AMediaFormat_setInt32(fmt, AMEDIAFORMAT_KEY_AAC_PROFILE, 2); // AACObjectLC
        AMediaFormat_setInt32(fmt, AMEDIAFORMAT_KEY_MAX_INPUT_SIZE, 16384);

        const media_status_t cfgStatus = AMediaCodec_configure(
            codec_, fmt, nullptr, nullptr, AMEDIACODEC_CONFIGURE_FLAG_ENCODE);
        AMediaFormat_delete(fmt);

        if (cfgStatus != AMEDIA_OK || AMediaCodec_start(codec_) != AMEDIA_OK) {
            outError = "AMediaCodec configure/start failed for AAC encoder.";
            Shutdown();
            return false;
        }
        started_ = true;
        samplesFed_ = 0;
        return true;
    }

    bool PushPcm(const int16_t* pcm, size_t framesPerChannel, std::vector<std::vector<uint8_t>>& outFrames, std::string& outError) {
        if (!codec_ || !pcm || framesPerChannel == 0) {
            return true;
        }
        const uint8_t* src = reinterpret_cast<const uint8_t*>(pcm);
        size_t bytesLeft = framesPerChannel * static_cast<size_t>(channels_) * sizeof(int16_t);
        const size_t bytesPerFrame = static_cast<size_t>(channels_) * sizeof(int16_t);

        while (bytesLeft > 0) {
            const ssize_t inIdx = AMediaCodec_dequeueInputBuffer(codec_, 10000);
            if (inIdx >= 0) {
                size_t bufSize = 0;
                uint8_t* dst = AMediaCodec_getInputBuffer(codec_, static_cast<size_t>(inIdx), &bufSize);
                if (!dst || bufSize < bytesPerFrame) {
                    outError = "AMediaCodec_getInputBuffer returned invalid buffer.";
                    return false;
                }
                size_t toWrite = (std::min)(bytesLeft, bufSize);
                toWrite -= (toWrite % bytesPerFrame);
                std::memcpy(dst, src, toWrite);
                const uint64_t ptsUs = (samplesFed_ * 1000000ULL) / static_cast<uint64_t>(sampleRate_);
                const media_status_t qst = AMediaCodec_queueInputBuffer(
                    codec_, static_cast<size_t>(inIdx), 0, toWrite, ptsUs, 0);
                if (qst != AMEDIA_OK) {
                    outError = "AMediaCodec_queueInputBuffer failed.";
                    return false;
                }
                samplesFed_ += toWrite / bytesPerFrame;
                src += toWrite;
                bytesLeft -= toWrite;
            }
            DrainOutput(false, outFrames);
        }
        return true;
    }

    bool Finish(std::vector<std::vector<uint8_t>>& outFrames, std::vector<uint8_t>& outAsc, std::string& outError) {
        if (!codec_) {
            outAsc = asc_;
            return true;
        }
        // Queue EOS
        for (int tries = 0; tries < 100; ++tries) {
            const ssize_t inIdx = AMediaCodec_dequeueInputBuffer(codec_, 10000);
            if (inIdx >= 0) {
                const uint64_t ptsUs = (samplesFed_ * 1000000ULL) / static_cast<uint64_t>(sampleRate_);
                AMediaCodec_queueInputBuffer(
                    codec_, static_cast<size_t>(inIdx), 0, 0, ptsUs, AMEDIACODEC_BUFFER_FLAG_END_OF_STREAM);
                break;
            }
            DrainOutput(false, outFrames);
        }
        DrainOutput(true, outFrames);
        outAsc = asc_;
        (void)outError;
        Shutdown();
        return true;
    }

    int SampleRate() const { return sampleRate_; }
    int Channels() const { return channels_; }

private:
    void DrainOutput(bool waitForEos, std::vector<std::vector<uint8_t>>& outFrames) {
        int emptyTries = 0;
        while (true) {
            AMediaCodecBufferInfo info{};
            const ssize_t outIdx = AMediaCodec_dequeueOutputBuffer(codec_, &info, waitForEos ? 20000 : 0);
            if (outIdx >= 0) {
                emptyTries = 0;
                size_t bufSize = 0;
                uint8_t* ptr = AMediaCodec_getOutputBuffer(codec_, static_cast<size_t>(outIdx), &bufSize);
                if (ptr && info.size > 0 && static_cast<size_t>(info.offset + info.size) <= bufSize) {
                    const uint8_t* slice = ptr + info.offset;
                    if (info.flags & AMEDIACODEC_BUFFER_FLAG_CODEC_CONFIG) {
                        if (info.size >= 2) {
                            asc_.assign(slice, slice + info.size);
                        }
                    } else {
                        outFrames.emplace_back(slice, slice + info.size);
                    }
                }
                AMediaCodec_releaseOutputBuffer(codec_, static_cast<size_t>(outIdx), false);
                if (info.flags & AMEDIACODEC_BUFFER_FLAG_END_OF_STREAM) {
                    break;
                }
            } else if (outIdx == AMEDIACODEC_INFO_OUTPUT_FORMAT_CHANGED) {
                AMediaFormat* outFmt = AMediaCodec_getOutputFormat(codec_);
                if (outFmt) {
                    void* csdData = nullptr;
                    size_t csdSize = 0;
                    if (AMediaFormat_getBuffer(outFmt, AMEDIAFORMAT_KEY_CSD_0, &csdData, &csdSize) &&
                        csdData && csdSize >= 2) {
                        const auto* bytes = static_cast<const uint8_t*>(csdData);
                        asc_.assign(bytes, bytes + csdSize);
                    }
                    AMediaFormat_delete(outFmt);
                }
            } else if (outIdx == AMEDIACODEC_INFO_TRY_AGAIN_LATER) {
                if (!waitForEos || ++emptyTries >= 50) {
                    break;
                }
            } else {
                break;
            }
        }
    }

    void Shutdown() {
        if (codec_) {
            if (started_) {
                AMediaCodec_stop(codec_);
                started_ = false;
            }
            AMediaCodec_delete(codec_);
            codec_ = nullptr;
        }
    }

    AMediaCodec* codec_ = nullptr;
    bool started_ = false;
    int sampleRate_ = 48000;
    int channels_ = 2;
    uint64_t samplesFed_ = 0;
    std::vector<uint8_t> asc_;
};

#else // Linux / Ubuntu (FFmpeg libavcodec)

class PlatformAacEncoder {
public:
    ~PlatformAacEncoder() { Shutdown(); }

    bool Init(int sampleRate, int channels, std::string& outError) {
        Shutdown();
        sampleRate_ = (sampleRate == 44100 || sampleRate == 48000) ? sampleRate : 48000;
        channels_ = (channels == 1) ? 1 : 2;
        asc_ = BuildAacAudioSpecificConfig(sampleRate_, channels_);

        const AVCodec* codec = avcodec_find_encoder(AV_CODEC_ID_AAC);
        if (!codec) {
            outError = "FFmpeg AAC encoder (AV_CODEC_ID_AAC) not found.";
            return false;
        }

        ctx_ = avcodec_alloc_context3(codec);
        if (!ctx_) {
            outError = "avcodec_alloc_context3 failed.";
            return false;
        }

        ctx_->sample_rate = sampleRate_;
        ctx_->bit_rate = 128000;
        ctx_->sample_fmt = AV_SAMPLE_FMT_FLTP;
        ctx_->time_base = AVRational{ 1, sampleRate_ };
        ctx_->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
#ifdef FF_PROFILE_AAC_LOW
        ctx_->profile = FF_PROFILE_AAC_LOW;
#elif defined(AV_PROFILE_AAC_LOW)
        ctx_->profile = AV_PROFILE_AAC_LOW;
#endif
#if LIBAVUTIL_VERSION_INT >= AV_VERSION_INT(57, 28, 100)
        av_channel_layout_default(&ctx_->ch_layout, channels_);
#else
        ctx_->channels = channels_;
        ctx_->channel_layout = av_get_default_channel_layout(channels_);
#endif

        if (avcodec_open2(ctx_, codec, nullptr) < 0) {
            outError = "avcodec_open2(AAC) failed.";
            Shutdown();
            return false;
        }

        frameSize_ = ctx_->frame_size > 0 ? ctx_->frame_size : 1024;
        if (ctx_->extradata && ctx_->extradata_size >= 2) {
            asc_.assign(ctx_->extradata, ctx_->extradata + ctx_->extradata_size);
        }

        frame_ = av_frame_alloc();
        pkt_ = av_packet_alloc();
        if (!frame_ || !pkt_) {
            outError = "Failed to allocate AVFrame/AVPacket.";
            Shutdown();
            return false;
        }

        frame_->format = ctx_->sample_fmt;
        frame_->sample_rate = sampleRate_;
        frame_->nb_samples = frameSize_;
#if LIBAVUTIL_VERSION_INT >= AV_VERSION_INT(57, 28, 100)
        av_channel_layout_copy(&frame_->ch_layout, &ctx_->ch_layout);
#else
        frame_->channels = channels_;
        frame_->channel_layout = ctx_->channel_layout;
#endif
        if (av_frame_get_buffer(frame_, 0) < 0) {
            outError = "av_frame_get_buffer failed.";
            Shutdown();
            return false;
        }

        samplesFed_ = 0;
        pendingPcm_.clear();
        return true;
    }

    bool PushPcm(const int16_t* pcm, size_t framesPerChannel, std::vector<std::vector<uint8_t>>& outFrames, std::string& outError) {
        if (!ctx_ || !pcm || framesPerChannel == 0) {
            return true;
        }
        pendingPcm_.insert(pendingPcm_.end(), pcm, pcm + framesPerChannel * static_cast<size_t>(channels_));

        const size_t chunkSamples = static_cast<size_t>(frameSize_);
        const size_t chunkElems = chunkSamples * static_cast<size_t>(channels_);
        size_t offset = 0;
        while (pendingPcm_.size() - offset >= chunkElems) {
            if (!SendFrame(pendingPcm_.data() + offset, chunkSamples, outFrames, outError)) {
                return false;
            }
            offset += chunkElems;
        }
        if (offset > 0) {
            pendingPcm_.erase(pendingPcm_.begin(), pendingPcm_.begin() + static_cast<std::ptrdiff_t>(offset));
        }
        return true;
    }

    bool Finish(std::vector<std::vector<uint8_t>>& outFrames, std::vector<uint8_t>& outAsc, std::string& outError) {
        if (!ctx_) {
            outAsc = asc_;
            return true;
        }
        if (!pendingPcm_.empty()) {
            const size_t chunkSamples = static_cast<size_t>(frameSize_);
            pendingPcm_.resize(chunkSamples * static_cast<size_t>(channels_), 0);
            if (!SendFrame(pendingPcm_.data(), chunkSamples, outFrames, outError)) {
                Shutdown();
                return false;
            }
            pendingPcm_.clear();
        }
        if (avcodec_send_frame(ctx_, nullptr) >= 0) {
            DrainPackets(outFrames);
        }
        outAsc = asc_;
        Shutdown();
        return true;
    }

    int SampleRate() const { return sampleRate_; }
    int Channels() const { return channels_; }

private:
    bool SendFrame(const int16_t* pcm, size_t samples, std::vector<std::vector<uint8_t>>& outFrames, std::string& outError) {
        if (av_frame_make_writable(frame_) < 0) {
            outError = "av_frame_make_writable failed.";
            return false;
        }
        frame_->nb_samples = static_cast<int>(samples);
        frame_->pts = static_cast<int64_t>(samplesFed_);
        samplesFed_ += samples;

        for (int ch = 0; ch < channels_; ++ch) {
            auto* dst = reinterpret_cast<float*>(frame_->data[ch]);
            for (size_t i = 0; i < samples; ++i) {
                dst[i] = static_cast<float>(pcm[i * static_cast<size_t>(channels_) + static_cast<size_t>(ch)]) * (1.0f / 32768.0f);
            }
        }

        if (avcodec_send_frame(ctx_, frame_) < 0) {
            outError = "avcodec_send_frame(AAC) failed.";
            return false;
        }
        DrainPackets(outFrames);
        return true;
    }

    void DrainPackets(std::vector<std::vector<uint8_t>>& outFrames) {
        while (avcodec_receive_packet(ctx_, pkt_) == 0) {
            if (pkt_->data && pkt_->size > 0) {
                outFrames.emplace_back(pkt_->data, pkt_->data + pkt_->size);
            }
            av_packet_unref(pkt_);
        }
    }

    void Shutdown() {
        if (pkt_) {
            av_packet_free(&pkt_);
        }
        if (frame_) {
            av_frame_free(&frame_);
        }
        if (ctx_) {
            avcodec_free_context(&ctx_);
        }
        pendingPcm_.clear();
    }

    AVCodecContext* ctx_ = nullptr;
    AVFrame* frame_ = nullptr;
    AVPacket* pkt_ = nullptr;
    int sampleRate_ = 48000;
    int channels_ = 2;
    int frameSize_ = 1024;
    uint64_t samplesFed_ = 0;
    std::vector<int16_t> pendingPcm_;
    std::vector<uint8_t> asc_;
};

#endif

// Streaming helper combining libopus multistream decoding + PlatformAacEncoder
class OpusToAacStreamingTranscoder {
public:
    ~OpusToAacStreamingTranscoder() { DestroyDecoder(); }

    bool Init(const AudioTrackConfig& cfg, uint64_t videoStartCaptureUs, std::string& outError) {
        DestroyDecoder();
        cfg_ = cfg;
        videoStartCaptureUs_ = videoStartCaptureUs;
        firstAudioHandled_ = false;
        if (!cfg_.valid || cfg_.channels <= 0 || cfg_.channels > AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT) {
            return false;
        }

        int opusErr = 0;
        decoder_ = opus_multistream_decoder_create(
            cfg_.sampleRate,
            cfg_.channels,
            cfg_.streams,
            cfg_.coupledStreams,
            cfg_.mapping,
            &opusErr);
        if (!decoder_ || opusErr != OPUS_OK) {
            outError = "opus_multistream_decoder_create failed.";
            DestroyDecoder();
            return false;
        }

        const int targetChannels = (cfg_.channels == 1) ? 1 : 2;
        if (!encoder_.Init(cfg_.sampleRate, targetChannels, outError)) {
            DestroyDecoder();
            return false;
        }

        // Max Opus frame is 120ms = 5760 samples at 48kHz
        decodeBuf_.resize(5760ULL * static_cast<size_t>(cfg_.channels));
        return true;
    }

    bool FeedOpusPacket(
        const uint8_t* data,
        size_t size,
        uint64_t captureUs,
        std::vector<std::vector<uint8_t>>& outAacFrames,
        std::string& outError)
    {
        if (!decoder_ || !data || size == 0) {
            return true;
        }

        if (!firstAudioHandled_) {
            firstAudioHandled_ = true;
            // Align audio start if the first audio packet arrived noticeably after the starting video IDR
            if (videoStartCaptureUs_ > 0 && captureUs > videoStartCaptureUs_ + static_cast<uint64_t>(20000ULL)) {
                const uint64_t gapUs = (std::min)(captureUs - videoStartCaptureUs_, static_cast<uint64_t>(2000000ULL));
                const size_t silentFrames = static_cast<size_t>(
                    (gapUs * static_cast<uint64_t>(encoder_.SampleRate())) / 1000000ULL);
                if (silentFrames > 0) {
                    std::vector<int16_t> zeros(silentFrames * static_cast<size_t>(encoder_.Channels()), 0);
                    if (!encoder_.PushPcm(zeros.data(), silentFrames, outAacFrames, outError)) {
                        return false;
                    }
                }
            }
        }

        const int decoded = opus_multistream_decode(
            decoder_,
            data,
            static_cast<opus_int32>(size),
            decodeBuf_.data(),
            5760,
            0);
        if (decoded <= 0) {
            return true; // Skip corrupt/empty Opus packet gracefully
        }

        const int16_t* pcmPtr = decodeBuf_.data();
        size_t pcmFrames = static_cast<size_t>(decoded);
        int pcmChannels = cfg_.channels;

        if (pcmChannels > 2) {
            DownmixToStereoInt16(pcmPtr, pcmFrames, pcmChannels, downmixBuf_);
            pcmPtr = downmixBuf_.data();
            pcmChannels = 2;
        }

        if (cfg_.sampleRate != encoder_.SampleRate()) {
            ResampleInterleavedInt16(
                pcmPtr, pcmFrames, pcmChannels, cfg_.sampleRate, encoder_.SampleRate(), resampleBuf_);
            pcmPtr = resampleBuf_.data();
            pcmFrames = resampleBuf_.size() / static_cast<size_t>(pcmChannels);
        }

        return encoder_.PushPcm(pcmPtr, pcmFrames, outAacFrames, outError);
    }

    bool Finish(
        std::vector<std::vector<uint8_t>>& outAacFrames,
        std::vector<uint8_t>& outAsc,
        int& outSampleRate,
        int& outChannels,
        std::string& outError)
    {
        outSampleRate = encoder_.SampleRate();
        outChannels = encoder_.Channels();
        const bool ok = encoder_.Finish(outAacFrames, outAsc, outError);
        DestroyDecoder();
        return ok;
    }

private:
    void DestroyDecoder() {
        if (decoder_) {
            opus_multistream_decoder_destroy(decoder_);
            decoder_ = nullptr;
        }
    }

    AudioTrackConfig cfg_{};
    uint64_t videoStartCaptureUs_ = 0;
    bool firstAudioHandled_ = false;
    OpusMSDecoder* decoder_ = nullptr;
    PlatformAacEncoder encoder_;
    std::vector<int16_t> decodeBuf_;
    std::vector<int16_t> downmixBuf_;
    std::vector<int16_t> resampleBuf_;
};

// ============================================================================
// Standard ISO-BMFF (faststart MP4) Muxer (avc1 / hvc1 / av01 + mp4a AAC-LC)
// ============================================================================

struct Mp4VideoSampleMeta {
    uint32_t size = 0;
    uint32_t durationTicks = 1500; // in 90 kHz timescale
    bool isSync = false;
};

struct Mp4ChunkPlan {
    bool isVideo = true;
    uint32_t firstSample = 0;
    uint32_t sampleCount = 0;
    uint64_t relMdatOffset = 0;
    uint64_t byteSize = 0;
};

class BoxWriter {
public:
    explicit BoxWriter(std::vector<uint8_t>& out, const char type[4])
        : out_(out), start_(out.size()) {
        AppendBe32(out_, 0);
        AppendFourCC(out_, type);
    }

    ~BoxWriter() {
        const size_t total = out_.size() - start_;
        PatchBe32(out_, start_, static_cast<uint32_t>(total));
    }

    BoxWriter(const BoxWriter&) = delete;
    BoxWriter& operator=(const BoxWriter&) = delete;

private:
    std::vector<uint8_t>& out_;
    size_t start_;
};

std::vector<uint8_t> BuildFtypBox(int videoFormat) {
    std::vector<uint8_t> buf;
    buf.reserve(32);
    {
        BoxWriter ftyp(buf, "ftyp");
        AppendFourCC(buf, "isom");
        AppendBe32(buf, 0x00000200u);
        AppendFourCC(buf, "isom");
        AppendFourCC(buf, "iso2");
        if (videoFormat & VIDEO_FORMAT_MASK_AV1) {
            AppendFourCC(buf, "av01");
        } else if (videoFormat & VIDEO_FORMAT_MASK_H265) {
            AppendFourCC(buf, "hvc1");
        } else {
            AppendFourCC(buf, "avc1");
        }
        AppendFourCC(buf, "mp41");
    }
    return buf;
}

void AppendFullBoxHeader(std::vector<uint8_t>& buf, uint8_t version, uint32_t flags) {
    buf.push_back(version);
    AppendBe24(buf, flags);
}

void AppendIdentityMatrix(std::vector<uint8_t>& buf) {
    AppendBe32(buf, 0x00010000u);
    AppendBe32(buf, 0);
    AppendBe32(buf, 0);
    AppendBe32(buf, 0);
    AppendBe32(buf, 0x00010000u);
    AppendBe32(buf, 0);
    AppendBe32(buf, 0);
    AppendBe32(buf, 0);
    AppendBe32(buf, 0x40000000u);
}

void AppendDinfBox(std::vector<uint8_t>& buf) {
    BoxWriter dinf(buf, "dinf");
    BoxWriter dref(buf, "dref");
    AppendFullBoxHeader(buf, 0, 0);
    AppendBe32(buf, 1); // entry count
    {
        BoxWriter url(buf, "url ");
        AppendFullBoxHeader(buf, 0, 0x000001u); // self-contained
    }
}

void AppendStscBox(std::vector<uint8_t>& buf, const std::vector<uint32_t>& chunkSampleCounts) {
    BoxWriter stsc(buf, "stsc");
    AppendFullBoxHeader(buf, 0, 0);
    struct StscRun {
        uint32_t firstChunk;
        uint32_t samplesPerChunk;
    };
    std::vector<StscRun> runs;
    for (uint32_t i = 0; i < chunkSampleCounts.size(); ++i) {
        const uint32_t cnt = chunkSampleCounts[i];
        if (runs.empty() || runs.back().samplesPerChunk != cnt) {
            runs.push_back({ i + 1, cnt });
        }
    }
    AppendBe32(buf, static_cast<uint32_t>(runs.size()));
    for (const auto& r : runs) {
        AppendBe32(buf, r.firstChunk);
        AppendBe32(buf, r.samplesPerChunk);
        AppendBe32(buf, 1); // sample_description_index
    }
}

void AppendStcoOrCo64Box(
    std::vector<uint8_t>& buf,
    bool use64Bit,
    const std::vector<uint64_t>& chunkOffsets)
{
    if (use64Bit) {
        BoxWriter co64(buf, "co64");
        AppendFullBoxHeader(buf, 0, 0);
        AppendBe32(buf, static_cast<uint32_t>(chunkOffsets.size()));
        for (uint64_t off : chunkOffsets) {
            AppendBe64(buf, off);
        }
    } else {
        BoxWriter stco(buf, "stco");
        AppendFullBoxHeader(buf, 0, 0);
        AppendBe32(buf, static_cast<uint32_t>(chunkOffsets.size()));
        for (uint64_t off : chunkOffsets) {
            AppendBe32(buf, static_cast<uint32_t>(off));
        }
    }
}

void AppendEsdsBox(std::vector<uint8_t>& buf, const std::vector<uint8_t>& asc) {
    BoxWriter esds(buf, "esds");
    AppendFullBoxHeader(buf, 0, 0);

    // Clamp ascLen to 100 so esDescrLen (23 + ascLen <= 123) stays strictly within
    // ISO/IEC 14496-1 single-byte expandable descriptor length (< 128).
    const uint8_t ascLen = static_cast<uint8_t>((std::min)(asc.size(), static_cast<size_t>(100)));
    const uint8_t decCfgLen = static_cast<uint8_t>(13 + 2 + ascLen);
    const uint8_t esDescrLen = static_cast<uint8_t>(3 + 2 + decCfgLen + 3);

    // ES_Descriptor
    buf.push_back(0x03u);
    buf.push_back(esDescrLen);
    AppendBe16(buf, 0x0002u); // ES_ID
    buf.push_back(0x00u);     // flags

    // DecoderConfigDescriptor
    buf.push_back(0x04u);
    buf.push_back(decCfgLen);
    buf.push_back(0x40u); // objectTypeIndication: MPEG-4 Audio
    buf.push_back(0x15u); // streamType: AudioStream (5 << 2) | 1
    AppendBe24(buf, 6144u); // bufferSizeDB
    AppendBe32(buf, 192000u); // maxBitrate
    AppendBe32(buf, 128000u); // avgBitrate

    // DecoderSpecificInfo
    buf.push_back(0x05u);
    buf.push_back(ascLen);
    buf.insert(buf.end(), asc.begin(), asc.begin() + ascLen);

    // SLConfigDescriptor
    buf.push_back(0x06u);
    buf.push_back(0x01u);
    buf.push_back(0x02u); // predefined = MP4
}

std::vector<Mp4ChunkPlan> PlanInterleavedChunks(
    const std::vector<Mp4VideoSampleMeta>& videoMeta,
    const std::vector<std::vector<uint8_t>>& aacFrames,
    uint64_t& outTotalMdatPayload)
{
    std::vector<Mp4ChunkPlan> plan;
    size_t vIdx = 0;
    size_t aIdx = 0;
    uint64_t cursor = 0;
    const size_t kVideoChunkMax = 30;
    const size_t kAudioChunkMax = 24;

    while (vIdx < videoMeta.size() || aIdx < aacFrames.size()) {
        if (vIdx < videoMeta.size()) {
            const size_t cnt = (std::min)(kVideoChunkMax, videoMeta.size() - vIdx);
            uint64_t bytes = 0;
            for (size_t i = 0; i < cnt; ++i) {
                bytes += videoMeta[vIdx + i].size;
            }
            plan.push_back({ true, static_cast<uint32_t>(vIdx), static_cast<uint32_t>(cnt), cursor, bytes });
            cursor += bytes;
            vIdx += cnt;
        }
        if (aIdx < aacFrames.size()) {
            const size_t cnt = (std::min)(kAudioChunkMax, aacFrames.size() - aIdx);
            uint64_t bytes = 0;
            for (size_t i = 0; i < cnt; ++i) {
                bytes += aacFrames[aIdx + i].size();
            }
            plan.push_back({ false, static_cast<uint32_t>(aIdx), static_cast<uint32_t>(cnt), cursor, bytes });
            cursor += bytes;
            aIdx += cnt;
        }
    }
    outTotalMdatPayload = cursor;
    return plan;
}

std::vector<uint8_t> BuildMoovBox(
    const CodecConfigSnapshot& codecCfg,
    const std::vector<uint8_t>& videoConfigBoxPayload,
    const std::vector<Mp4VideoSampleMeta>& videoMeta,
    const std::vector<std::vector<uint8_t>>& aacFrames,
    const std::vector<uint8_t>& aacAsc,
    int aacSampleRate,
    int aacChannels,
    const std::vector<Mp4ChunkPlan>& chunkPlan,
    uint64_t mdatPayloadFileOffset,
    bool use64BitOffsets,
    uint64_t& outMovieDurationMs)
{
    constexpr uint32_t kMovieTimescale = 1000u;
    constexpr uint32_t kVideoTimescale = 90000u;

    uint64_t videoDurationTicks = 0;
    for (const auto& m : videoMeta) {
        videoDurationTicks += m.durationTicks;
    }
    const uint64_t videoDurationMs = (videoDurationTicks * kMovieTimescale) / kVideoTimescale;

    const bool hasAudio = !aacFrames.empty() && aacSampleRate > 0 && aacChannels > 0 && !aacAsc.empty();
    const uint64_t audioDurationSamples = static_cast<uint64_t>(aacFrames.size()) * 1024ULL;
    const uint64_t audioDurationMs = hasAudio
        ? (audioDurationSamples * kMovieTimescale) / static_cast<uint64_t>(aacSampleRate)
        : 0ULL;

    const uint64_t movieDurationMs = (std::max)(videoDurationMs, audioDurationMs);
    outMovieDurationMs = movieDurationMs;

    std::vector<uint32_t> videoChunkCounts;
    std::vector<uint64_t> videoChunkOffsets;
    std::vector<uint32_t> audioChunkCounts;
    std::vector<uint64_t> audioChunkOffsets;

    for (const auto& c : chunkPlan) {
        if (c.isVideo) {
            videoChunkCounts.push_back(c.sampleCount);
            videoChunkOffsets.push_back(mdatPayloadFileOffset + c.relMdatOffset);
        } else {
            audioChunkCounts.push_back(c.sampleCount);
            audioChunkOffsets.push_back(mdatPayloadFileOffset + c.relMdatOffset);
        }
    }

    std::vector<uint8_t> moov;
    moov.reserve(4096 + videoMeta.size() * 8 + aacFrames.size() * 4);
    {
        BoxWriter moovBox(moov, "moov");

        // mvhd (version 0 for <= 49 days, version 1 otherwise)
        {
            BoxWriter mvhd(moov, "mvhd");
            const bool v1 = movieDurationMs > 0xFFFFFFFFULL;
            AppendFullBoxHeader(moov, v1 ? 1 : 0, 0);
            if (v1) {
                AppendBe64(moov, 0); // creation_time
                AppendBe64(moov, 0); // modification_time
                AppendBe32(moov, kMovieTimescale);
                AppendBe64(moov, movieDurationMs);
            } else {
                AppendBe32(moov, 0);
                AppendBe32(moov, 0);
                AppendBe32(moov, kMovieTimescale);
                AppendBe32(moov, static_cast<uint32_t>(movieDurationMs));
            }
            AppendBe32(moov, 0x00010000u); // rate 1.0
            AppendBe16(moov, 0x0100u);     // volume 1.0
            AppendBe16(moov, 0);           // reserved
            AppendBe32(moov, 0);
            AppendBe32(moov, 0);
            AppendIdentityMatrix(moov);
            for (int i = 0; i < 6; ++i) AppendBe32(moov, 0); // pre_defined
            AppendBe32(moov, hasAudio ? 3u : 2u); // next_track_ID
        }

        // Video Track (ID = 1)
        {
            BoxWriter trak(moov, "trak");
            {
                BoxWriter tkhd(moov, "tkhd");
                const bool v1 = videoDurationMs > 0xFFFFFFFFULL;
                AppendFullBoxHeader(moov, v1 ? 1 : 0, 0x000003u); // enabled | in_movie
                if (v1) {
                    AppendBe64(moov, 0);
                    AppendBe64(moov, 0);
                    AppendBe32(moov, 1u);
                    AppendBe32(moov, 0);
                    AppendBe64(moov, videoDurationMs);
                } else {
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 1u);
                    AppendBe32(moov, 0);
                    AppendBe32(moov, static_cast<uint32_t>(videoDurationMs));
                }
                AppendBe32(moov, 0);
                AppendBe32(moov, 0);
                AppendBe16(moov, 0); // layer
                AppendBe16(moov, 0); // alternate_group
                AppendBe16(moov, 0); // volume (video = 0)
                AppendBe16(moov, 0);
                AppendIdentityMatrix(moov);
                AppendBe32(moov, static_cast<uint32_t>(codecCfg.width) << 16);
                AppendBe32(moov, static_cast<uint32_t>(codecCfg.height) << 16);
            }
            {
                BoxWriter mdia(moov, "mdia");
                {
                    BoxWriter mdhd(moov, "mdhd");
                    const bool v1 = videoDurationTicks > 0xFFFFFFFFULL;
                    AppendFullBoxHeader(moov, v1 ? 1 : 0, 0);
                    if (v1) {
                        AppendBe64(moov, 0);
                        AppendBe64(moov, 0);
                        AppendBe32(moov, kVideoTimescale);
                        AppendBe64(moov, videoDurationTicks);
                    } else {
                        AppendBe32(moov, 0);
                        AppendBe32(moov, 0);
                        AppendBe32(moov, kVideoTimescale);
                        AppendBe32(moov, static_cast<uint32_t>(videoDurationTicks));
                    }
                    AppendBe16(moov, 0x55C4u); // language 'und'
                    AppendBe16(moov, 0);
                }
                {
                    BoxWriter hdlr(moov, "hdlr");
                    AppendFullBoxHeader(moov, 0, 0);
                    AppendBe32(moov, 0);
                    AppendFourCC(moov, "vide");
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 0);
                    const char* name = "VideoHandler";
                    moov.insert(moov.end(), name, name + std::strlen(name) + 1);
                }
                {
                    BoxWriter minf(moov, "minf");
                    {
                        BoxWriter vmhd(moov, "vmhd");
                        AppendFullBoxHeader(moov, 0, 0x000001u);
                        AppendBe16(moov, 0);
                        AppendBe16(moov, 0);
                        AppendBe16(moov, 0);
                        AppendBe16(moov, 0);
                    }
                    AppendDinfBox(moov);
                    {
                        BoxWriter stbl(moov, "stbl");
                        // stsd
                        {
                            BoxWriter stsd(moov, "stsd");
                            AppendFullBoxHeader(moov, 0, 0);
                            AppendBe32(moov, 1u);

                            const char* entryType = "avc1";
                            const char* cfgType = "avcC";
                            if (codecCfg.videoFormat & VIDEO_FORMAT_MASK_AV1) {
                                entryType = "av01";
                                cfgType = "av1C";
                            } else if (codecCfg.videoFormat & VIDEO_FORMAT_MASK_H265) {
                                entryType = "hvc1";
                                cfgType = "hvcC";
                            }

                            BoxWriter entry(moov, entryType);
                            for (int i = 0; i < 6; ++i) moov.push_back(0);
                            AppendBe16(moov, 1u); // data_reference_index
                            for (int i = 0; i < 16; ++i) moov.push_back(0);
                            AppendBe16(moov, static_cast<uint16_t>(codecCfg.width));
                            AppendBe16(moov, static_cast<uint16_t>(codecCfg.height));
                            AppendBe32(moov, 0x00480000u); // horiz 72 dpi
                            AppendBe32(moov, 0x00480000u); // vert 72 dpi
                            AppendBe32(moov, 0);
                            AppendBe16(moov, 1u); // frame_count
                            for (int i = 0; i < 32; ++i) moov.push_back(0); // compressorname
                            AppendBe16(moov, 0x0018u); // depth = 24
                            AppendBe16(moov, 0xFFFFu); // pre_defined = -1

                            {
                                BoxWriter cfgBox(moov, cfgType);
                                moov.insert(moov.end(), videoConfigBoxPayload.begin(), videoConfigBoxPayload.end());
                            }
                            {
                                BoxWriter colr(moov, "colr");
                                AppendFourCC(moov, "nclx");
                                if (codecCfg.hdrActive) {
                                    AppendBe16(moov, 9);  // BT.2020 primaries
                                    AppendBe16(moov, 16); // SMPTE ST 2084 PQ
                                    AppendBe16(moov, 9);  // BT.2020 NCL
                                } else if (codecCfg.colorSpace == COLORSPACE_REC_601) {
                                    AppendBe16(moov, 6);  // BT.601
                                    AppendBe16(moov, 6);
                                    AppendBe16(moov, 6);
                                } else {
                                    AppendBe16(moov, 1);  // BT.709
                                    AppendBe16(moov, 1);
                                    AppendBe16(moov, 1);
                                }
                                moov.push_back(codecCfg.fullRange ? 0x80u : 0x00u);
                            }
                            {
                                BoxWriter pasp(moov, "pasp");
                                AppendBe32(moov, 1u);
                                AppendBe32(moov, 1u);
                            }
                        }

                        // stts (RLE sample deltas)
                        {
                            BoxWriter stts(moov, "stts");
                            AppendFullBoxHeader(moov, 0, 0);
                            std::vector<std::pair<uint32_t, uint32_t>> runs;
                            for (const auto& m : videoMeta) {
                                if (!runs.empty() && runs.back().second == m.durationTicks) {
                                    ++runs.back().first;
                                } else {
                                    runs.push_back({ 1u, m.durationTicks });
                                }
                            }
                            AppendBe32(moov, static_cast<uint32_t>(runs.size()));
                            for (const auto& r : runs) {
                                AppendBe32(moov, r.first);
                                AppendBe32(moov, r.second);
                            }
                        }

                        // stss (1-based sync sample indices)
                        {
                            std::vector<uint32_t> syncs;
                            for (uint32_t i = 0; i < videoMeta.size(); ++i) {
                                if (videoMeta[i].isSync) {
                                    syncs.push_back(i + 1u);
                                }
                            }
                            if (!syncs.empty()) {
                                BoxWriter stss(moov, "stss");
                                AppendFullBoxHeader(moov, 0, 0);
                                AppendBe32(moov, static_cast<uint32_t>(syncs.size()));
                                for (uint32_t idx : syncs) {
                                    AppendBe32(moov, idx);
                                }
                            }
                        }

                        // stsc
                        AppendStscBox(moov, videoChunkCounts);

                        // stsz
                        {
                            BoxWriter stsz(moov, "stsz");
                            AppendFullBoxHeader(moov, 0, 0);
                            AppendBe32(moov, 0); // variable sample sizes
                            AppendBe32(moov, static_cast<uint32_t>(videoMeta.size()));
                            for (const auto& m : videoMeta) {
                                AppendBe32(moov, m.size);
                            }
                        }

                        // stco / co64
                        AppendStcoOrCo64Box(moov, use64BitOffsets, videoChunkOffsets);
                    }
                }
            }
        }

        // Audio Track (ID = 2, AAC-LC mp4a)
        if (hasAudio) {
            BoxWriter trak(moov, "trak");
            {
                BoxWriter tkhd(moov, "tkhd");
                const bool v1 = audioDurationMs > 0xFFFFFFFFULL;
                AppendFullBoxHeader(moov, v1 ? 1 : 0, 0x000003u); // enabled | in_movie
                if (v1) {
                    AppendBe64(moov, 0);
                    AppendBe64(moov, 0);
                    AppendBe32(moov, 2u);
                    AppendBe32(moov, 0);
                    AppendBe64(moov, audioDurationMs);
                } else {
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 2u);
                    AppendBe32(moov, 0);
                    AppendBe32(moov, static_cast<uint32_t>(audioDurationMs));
                }
                AppendBe32(moov, 0);
                AppendBe32(moov, 0);
                AppendBe16(moov, 0);
                AppendBe16(moov, 1u); // alternate_group
                AppendBe16(moov, 0x0100u); // volume = 1.0
                AppendBe16(moov, 0);
                AppendIdentityMatrix(moov);
                AppendBe32(moov, 0);
                AppendBe32(moov, 0);
            }
            {
                BoxWriter mdia(moov, "mdia");
                {
                    BoxWriter mdhd(moov, "mdhd");
                    const bool v1 = audioDurationSamples > 0xFFFFFFFFULL;
                    AppendFullBoxHeader(moov, v1 ? 1 : 0, 0);
                    if (v1) {
                        AppendBe64(moov, 0);
                        AppendBe64(moov, 0);
                        AppendBe32(moov, static_cast<uint32_t>(aacSampleRate));
                        AppendBe64(moov, audioDurationSamples);
                    } else {
                        AppendBe32(moov, 0);
                        AppendBe32(moov, 0);
                        AppendBe32(moov, static_cast<uint32_t>(aacSampleRate));
                        AppendBe32(moov, static_cast<uint32_t>(audioDurationSamples));
                    }
                    AppendBe16(moov, 0x55C4u); // language 'und'
                    AppendBe16(moov, 0);
                }
                {
                    BoxWriter hdlr(moov, "hdlr");
                    AppendFullBoxHeader(moov, 0, 0);
                    AppendBe32(moov, 0);
                    AppendFourCC(moov, "soun");
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 0);
                    AppendBe32(moov, 0);
                    const char* name = "SoundHandler";
                    moov.insert(moov.end(), name, name + std::strlen(name) + 1);
                }
                {
                    BoxWriter minf(moov, "minf");
                    {
                        BoxWriter smhd(moov, "smhd");
                        AppendFullBoxHeader(moov, 0, 0);
                        AppendBe16(moov, 0);
                        AppendBe16(moov, 0);
                    }
                    AppendDinfBox(moov);
                    {
                        BoxWriter stbl(moov, "stbl");
                        {
                            BoxWriter stsd(moov, "stsd");
                            AppendFullBoxHeader(moov, 0, 0);
                            AppendBe32(moov, 1u);

                            BoxWriter mp4a(moov, "mp4a");
                            for (int i = 0; i < 6; ++i) moov.push_back(0);
                            AppendBe16(moov, 1u); // data_reference_index
                            AppendBe32(moov, 0);  // reserved
                            AppendBe32(moov, 0);  // reserved
                            AppendBe16(moov, static_cast<uint16_t>(aacChannels));
                            AppendBe16(moov, 16u); // sampleSize
                            AppendBe16(moov, 0);
                            AppendBe16(moov, 0);
                            AppendBe32(moov, static_cast<uint32_t>(aacSampleRate) << 16);
                            AppendEsdsBox(moov, aacAsc);
                        }
                        {
                            BoxWriter stts(moov, "stts");
                            AppendFullBoxHeader(moov, 0, 0);
                            AppendBe32(moov, 1u);
                            AppendBe32(moov, static_cast<uint32_t>(aacFrames.size()));
                            AppendBe32(moov, 1024u); // AAC-LC samples per frame
                        }
                        AppendStscBox(moov, audioChunkCounts);
                        {
                            BoxWriter stsz(moov, "stsz");
                            AppendFullBoxHeader(moov, 0, 0);
                            AppendBe32(moov, 0);
                            AppendBe32(moov, static_cast<uint32_t>(aacFrames.size()));
                            for (const auto& f : aacFrames) {
                                AppendBe32(moov, static_cast<uint32_t>(f.size()));
                            }
                        }
                        AppendStcoOrCo64Box(moov, use64BitOffsets, audioChunkOffsets);
                    }
                }
            }
        }
    }
    return moov;
}

std::vector<uint8_t> BuildVideoCodecConfigPayload(const CodecConfigSnapshot& cfg) {
    if (cfg.videoFormat & VIDEO_FORMAT_MASK_AV1) {
        return BuildAv1C(cfg);
    }
    if (cfg.videoFormat & VIDEO_FORMAT_MASK_H265) {
        return BuildHvcC(cfg);
    }
    return BuildAvcC(cfg);
}

void ComputeVideoSampleDurations(
    const std::vector<uint64_t>& ptsUs,
    int fallbackFps,
    std::vector<Mp4VideoSampleMeta>& meta)
{
    const uint32_t defaultTicks = static_cast<uint32_t>(90000 / (std::max)(1, fallbackFps));
    uint32_t lastGoodDelta = defaultTicks;
    for (size_t i = 0; i < meta.size(); ++i) {
        uint32_t delta = lastGoodDelta;
        if (i + 1 < ptsUs.size() && ptsUs[i + 1] > ptsUs[i]) {
            const uint64_t diffUs = ptsUs[i + 1] - ptsUs[i];
            if (diffUs <= 500000ULL) { // Sanity cap 500 ms per frame
                const uint64_t ticks = (diffUs * 90000ULL + 500000ULL) / 1000000ULL;
                if (ticks >= 1 && ticks <= 45000) {
                    delta = static_cast<uint32_t>(ticks);
                    lastGoodDelta = delta;
                }
            }
        }
        meta[i].durationTicks = (std::max)(delta, 1u);
    }
}

bool WriteFaststartHeaderAndPlan(
    FILE* outFile,
    const CodecConfigSnapshot& codecCfg,
    const std::vector<Mp4VideoSampleMeta>& videoMeta,
    const std::vector<std::vector<uint8_t>>& aacFrames,
    const std::vector<uint8_t>& aacAsc,
    int aacSampleRate,
    int aacChannels,
    std::vector<Mp4ChunkPlan>& outPlan,
    uint64_t& outMovieDurationMs,
    std::string& outError)
{
    const std::vector<uint8_t> videoCfgPayload = BuildVideoCodecConfigPayload(codecCfg);
    if (videoCfgPayload.empty()) {
        outError = "Missing codec configuration record (avcC/hvcC/av1C).";
        return false;
    }

    uint64_t totalMdatPayload = 0;
    outPlan = PlanInterleavedChunks(videoMeta, aacFrames, totalMdatPayload);

    const std::vector<uint8_t> ftyp = BuildFtypBox(codecCfg.videoFormat);
    const bool mdatUse64 = (totalMdatPayload + 8ULL) > 0xFFFFFFFFULL;
    const uint64_t mdatHeaderSize = mdatUse64 ? 16ULL : 8ULL;

    // Pass 1: measure moov size with 32-bit offsets, upgrade to 64-bit co64 if total file > 4 GB
    bool use64BitOffsets = false;
    std::vector<uint8_t> probeMoov = BuildMoovBox(
        codecCfg, videoCfgPayload, videoMeta, aacFrames, aacAsc, aacSampleRate, aacChannels,
        outPlan, 0, false, outMovieDurationMs);

    uint64_t mdatPayloadOffset = ftyp.size() + probeMoov.size() + mdatHeaderSize;
    if (mdatPayloadOffset + totalMdatPayload > 0xFFFFFFFFULL) {
        use64BitOffsets = true;
        probeMoov = BuildMoovBox(
            codecCfg, videoCfgPayload, videoMeta, aacFrames, aacAsc, aacSampleRate, aacChannels,
            outPlan, 0, true, outMovieDurationMs);
        mdatPayloadOffset = ftyp.size() + probeMoov.size() + mdatHeaderSize;
    }

    // Pass 2: build final moov with exact mdat chunk offsets (size invariant)
    const std::vector<uint8_t> finalMoov = BuildMoovBox(
        codecCfg, videoCfgPayload, videoMeta, aacFrames, aacAsc, aacSampleRate, aacChannels,
        outPlan, mdatPayloadOffset, use64BitOffsets, outMovieDurationMs);

    if (finalMoov.size() != probeMoov.size()) {
        outError = "Internal MP4 moov offset calculation mismatch.";
        return false;
    }

    // Write ftyp + moov + mdat header
    if (!WriteAll(outFile, ftyp.data(), ftyp.size()) ||
        !WriteAll(outFile, finalMoov.data(), finalMoov.size())) {
        outError = "Failed writing MP4 ftyp/moov header.";
        return false;
    }

    std::vector<uint8_t> mdatHdr;
    if (mdatUse64) {
        AppendBe32(mdatHdr, 1u);
        AppendFourCC(mdatHdr, "mdat");
        AppendBe64(mdatHdr, totalMdatPayload + 16ULL);
    } else {
        AppendBe32(mdatHdr, static_cast<uint32_t>(totalMdatPayload + 8ULL));
        AppendFourCC(mdatHdr, "mdat");
    }
    if (!WriteAll(outFile, mdatHdr.data(), mdatHdr.size())) {
        outError = "Failed writing MP4 mdat header.";
        return false;
    }
    return true;
}

// ============================================================================
// Portable Lossless PNG Writer (CRC32 + Adler32 + Valid Zlib Stored-Block Deflate)
// + Windows WIC Native PNG Encoder
// ============================================================================

uint32_t ComputeCrc32(const uint8_t* data, size_t size, uint32_t seed = 0) {
    static const uint32_t kTable[256] = {
        0x00000000u,0x77073096u,0xEE0E612Cu,0x990951BAu,0x076DC419u,0x706AF48Fu,0xE963A535u,0x9E6495A3u,
        0x0EDB8832u,0x79DCB8A4u,0xE0D5E91Eu,0x97D2D988u,0x09B64C2Bu,0x7EB17CBDu,0xE7B82D07u,0x90BF1D91u,
        0x1DB71064u,0x6AB020F2u,0xF3B97148u,0x84BE41DEu,0x1ADAD47Du,0x6DDDE4EBu,0xF4D4B551u,0x83D385C7u,
        0x136C9856u,0x646BA8C0u,0xFD62F97Au,0x8A65C9ECu,0x14015C4Fu,0x63066CD9u,0xFA0F3D63u,0x8D080DF5u,
        0x3B6E20C8u,0x4C69105Eu,0xD56041E4u,0xA2677172u,0x3C03E4D1u,0x4B04D447u,0xD20D85FDu,0xA50AB56Bu,
        0x35B5A8FAu,0x42B2986Cu,0xDBBBC9D6u,0xACBCF940u,0x32D86CE3u,0x45DF5C75u,0xDCD60DCFu,0xABD13D59u,
        0x26D930ACu,0x51DE003Au,0xC8D75180u,0xBFD06116u,0x21B4F4B5u,0x56B3C423u,0xCFBA9599u,0xB8BDA50Fu,
        0x2802B89Eu,0x5F058808u,0xC60CD9B2u,0xB10BE924u,0x2F6F7C87u,0x58684C11u,0xC1611DABu,0xB6662D3Du,
        0x76DC4190u,0x01DB7106u,0x98D220BCu,0xEFD5102Au,0x71B18589u,0x06B6B51Fu,0x9FBFE4A5u,0xE8B8D433u,
        0x7807C9A2u,0x0F00F934u,0x9609A88Eu,0xE10E9818u,0x7F6A0DBBu,0x086D3D2Du,0x91646C97u,0xE6635C01u,
        0x6B6B51F4u,0x1C6C6162u,0x856530D8u,0xF262004Eu,0x6C0695EDu,0x1B01A57Bu,0x8208F4C1u,0xF50FC457u,
        0x65B0D9C6u,0x12B7E950u,0x8BBEB8EAu,0xFCB9887Cu,0x62DD1DDFu,0x15DA2D49u,0x8CD37CF3u,0xFBD44C65u,
        0x4DB26158u,0x3AB551CEu,0xA3BC0074u,0xD4BB30E2u,0x4ADFA541u,0x3DD895D7u,0xA4D1C46Du,0xD3D6F4FBu,
        0x4369E96Au,0x346ED9FCu,0xAD678846u,0xDA60B8D0u,0x44042D73u,0x33031DE5u,0xAA0A4C5Fu,0xDD0D7CC9u,
        0x5005713Cu,0x270241AAu,0xBE0B1010u,0xC90C2086u,0x5768B525u,0x206F85B3u,0xB966D409u,0xCE61E49Fu,
        0x5EDEF90Eu,0x29D9C998u,0xB0D09822u,0xC7D7A8B4u,0x59B33D17u,0x2EB40D81u,0xB7BD5C3Bu,0xC0BA6CADu,
        0xEDB88320u,0x9ABFB3B6u,0x03B6E20Cu,0x74B1D29Au,0xEAD54739u,0x9DD277AFu,0x04DB2615u,0x73DC1683u,
        0xE3630B12u,0x94643B84u,0x0D6D6A3Eu,0x7A6A5AA8u,0xE40ECF0Bu,0x9309FF9Du,0x0A00AE27u,0x7D079EB1u,
        0xF00F9344u,0x8708A3D2u,0x1E01F268u,0x6906C2FEu,0xF762575Du,0x806567CBu,0x196C3671u,0x6E6B06E7u,
        0xFED41B76u,0x89D32BE0u,0x10DA7A5Au,0x67DD4ACCu,0xF9B9DF6Fu,0x8EBEEFF9u,0x17B7BE43u,0x60B08ED5u,
        0xD6D6A3E8u,0xA1D1937Eu,0x38D8C2C4u,0x4FDFF252u,0xD1BB67F1u,0xA6BC5767u,0x3FB506DDu,0x48B2364Bu,
        0xD80D2BDAu,0xAF0A1B4Cu,0x36034AF6u,0x41047A60u,0xDF60EFC3u,0xA867DF55u,0x316E8EEFu,0x4669BE79u,
        0xCB61B38Cu,0xBC66831Au,0x256FD2A0u,0x5268E236u,0xCC0C7795u,0xBB0B4703u,0x220216B9u,0x5505262Fu,
        0xC5BA3BBEu,0xB2BD0B28u,0x2BB45A92u,0x5CB36A04u,0xC2D7FFA7u,0xB5D0CF31u,0x2CD99E8Bu,0x5BDEAE1Du,
        0x9B64C2B0u,0xEC63F226u,0x756AA39Cu,0x026D930Au,0x9C0906A9u,0xEB0E363Fu,0x72076785u,0x05005713u,
        0x95BF4A82u,0xE2B87A14u,0x7BB12BAEu,0x0CB61B38u,0x92D28E9Bu,0xE5D5BE0Du,0x7CDCEFB7u,0x0BDBDF21u,
        0x86D3D2D4u,0xF1D4E242u,0x68DDB3F8u,0x1FDA836Eu,0x81BE16CDu,0xF6B9265Bu,0x6FB077E1u,0x18B74777u,
        0x88085AE6u,0xFF0F6A70u,0x66063BCAu,0x11010B5Cu,0x8F659EFFu,0xF862AE69u,0x616BFFD3u,0x166CCF45u,
        0xA00AE278u,0xD70DD2EEu,0x4E048354u,0x3903B3C2u,0xA7672661u,0xD06016F7u,0x4969474Du,0x3E6E77DBu,
        0xAED16A4Au,0xD9D65ADCu,0x40DF0B66u,0x37D83BF0u,0xA9BCAE53u,0xDEBB9EC5u,0x47B2CF7Fu,0x30B5FFE9u,
        0xBDBDF21Cu,0xCABAC28Au,0x53B39330u,0x24B4A3A6u,0xBAD03605u,0xCDD70693u,0x54DE5729u,0x23D967BFu,
        0xB3667A2Eu,0xC4614AB8u,0x5D681B02u,0x2A6F2B94u,0xB40BBE37u,0xC30C8EA1u,0x5A05DF1Bu,0x2D02EF8Du
    };
    uint32_t c = seed ^ 0xFFFFFFFFu;
    for (size_t i = 0; i < size; ++i) {
        c = kTable[(c ^ data[i]) & 0xFFu] ^ (c >> 8);
    }
    return c ^ 0xFFFFFFFFu;
}

uint32_t ComputeAdler32(const uint8_t* data, size_t size) {
    uint32_t s1 = 1;
    uint32_t s2 = 0;
    constexpr uint32_t kMod = 65521u;
    size_t i = 0;
    while (i < size) {
        const size_t block = (std::min)(size - i, static_cast<size_t>(5552));
        for (size_t j = 0; j < block; ++j) {
            s1 += data[i + j];
            s2 += s1;
        }
        s1 %= kMod;
        s2 %= kMod;
        i += block;
    }
    return (s2 << 16) | s1;
}

bool WritePngChunk(FILE* f, const char type[4], const uint8_t* payload, size_t size) {
    uint8_t hdr[8]{};
    hdr[0] = static_cast<uint8_t>((size >> 24) & 0xFF);
    hdr[1] = static_cast<uint8_t>((size >> 16) & 0xFF);
    hdr[2] = static_cast<uint8_t>((size >> 8) & 0xFF);
    hdr[3] = static_cast<uint8_t>(size & 0xFF);
    std::memcpy(hdr + 4, type, 4);

    uint32_t crc = ComputeCrc32(hdr + 4, 4, 0);
    if (size > 0) {
        crc = ComputeCrc32(payload, size, crc);
    }

    uint8_t crcBytes[4]{
        static_cast<uint8_t>((crc >> 24) & 0xFF),
        static_cast<uint8_t>((crc >> 16) & 0xFF),
        static_cast<uint8_t>((crc >> 8) & 0xFF),
        static_cast<uint8_t>(crc & 0xFF)
    };

    return WriteAll(f, hdr, 8) && WriteAll(f, payload, size) && WriteAll(f, crcBytes, 4);
}

#ifdef _WIN32
bool WritePngBgraWic(
    const std::string& outputPath,
    const uint8_t* bgra,
    int width,
    int height,
    int stride,
    uint64_t& outFileSize,
    std::string& outError)
{
    HRESULT comHr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    const bool comInited = SUCCEEDED(comHr);

    bool ok = false;
    const std::string partPath = outputPath + ".part";
    const std::wstring wPartPath = Utf8ToWide(partPath);

    if (!wPartPath.empty()) {
        ComPtr<IWICImagingFactory> factory;
        if (SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory))) &&
            factory) {
            ComPtr<IWICStream> stream;
            ComPtr<IWICBitmapEncoder> encoder;
            ComPtr<IWICBitmapFrameEncode> frame;
            ComPtr<IPropertyBag2> props;

            if (SUCCEEDED(factory->CreateStream(&stream)) &&
                SUCCEEDED(stream->InitializeFromFilename(wPartPath.c_str(), GENERIC_WRITE)) &&
                SUCCEEDED(factory->CreateEncoder(GUID_ContainerFormatPng, nullptr, &encoder)) &&
                SUCCEEDED(encoder->Initialize(stream.Get(), WICBitmapEncoderNoCache)) &&
                SUCCEEDED(encoder->CreateNewFrame(&frame, &props)) &&
                SUCCEEDED(frame->Initialize(props.Get())) &&
                SUCCEEDED(frame->SetSize(static_cast<UINT>(width), static_cast<UINT>(height)))) {

                // Pack BGRA -> 24-bit BGR so PNG is compact and opaque
                WICPixelFormatGUID pixFmt = GUID_WICPixelFormat24bppBGR;
                if (SUCCEEDED(frame->SetPixelFormat(&pixFmt))) {
                    if (IsEqualGUID(pixFmt, GUID_WICPixelFormat24bppBGR)) {
                        const UINT bgrStride = static_cast<UINT>(width) * 3;
                        std::vector<uint8_t> bgr(static_cast<size_t>(bgrStride) * static_cast<size_t>(height));
                        for (int y = 0; y < height; ++y) {
                            const uint8_t* srcRow = bgra + static_cast<size_t>(y) * static_cast<size_t>(stride);
                            uint8_t* dstRow = bgr.data() + static_cast<size_t>(y) * static_cast<size_t>(bgrStride);
                            for (int x = 0; x < width; ++x) {
                                dstRow[x * 3 + 0] = srcRow[x * 4 + 0];
                                dstRow[x * 3 + 1] = srcRow[x * 4 + 1];
                                dstRow[x * 3 + 2] = srcRow[x * 4 + 2];
                            }
                        }
                        if (SUCCEEDED(frame->WritePixels(
                                static_cast<UINT>(height), bgrStride, static_cast<UINT>(bgr.size()), bgr.data())) &&
                            SUCCEEDED(frame->Commit()) &&
                            SUCCEEDED(encoder->Commit())) {
                            ok = true;
                        }
                    } else {
                        // Fallback if WIC requests 32bppBGRA
                        if (SUCCEEDED(frame->WritePixels(
                                static_cast<UINT>(height),
                                static_cast<UINT>(stride),
                                static_cast<UINT>(static_cast<size_t>(stride) * static_cast<size_t>(height)),
                                const_cast<BYTE*>(bgra))) &&
                            SUCCEEDED(frame->Commit()) &&
                            SUCCEEDED(encoder->Commit())) {
                            ok = true;
                        }
                    }
                }
            }
        }
    }

    if (comInited) {
        CoUninitialize();
    }

    if (!ok) {
        DeleteFileUtf8(partPath);
        outError = "WIC PNG encoding failed.";
        return false;
    }

    if (!RenameFileUtf8(partPath, outputPath)) {
        DeleteFileUtf8(partPath);
        outError = "Failed to finalize screenshot file.";
        return false;
    }

    outFileSize = GetFileSizeUtf8(outputPath);
    return true;
}
#endif

} // namespace

// ============================================================================
// Publicly Testable Transcode / Mux / PNG Functions
// ============================================================================

bool TranscodeOpusPacketsToAac(
    const AudioTrackConfig& audioCfg,
    const std::vector<EncodedAudioPacket>& packets,
    uint64_t videoStartCaptureUs,
    std::vector<std::vector<uint8_t>>& outAacFrames,
    std::vector<uint8_t>& outAudioSpecificConfig,
    int& outSampleRate,
    int& outChannels,
    std::string& outError)
{
    outAacFrames.clear();
    outAudioSpecificConfig.clear();
    outSampleRate = 0;
    outChannels = 0;

    if (!audioCfg.valid || packets.empty()) {
        return true; // No audio available; video-only MP4 is valid
    }

    OpusToAacStreamingTranscoder transcoder;
    if (!transcoder.Init(audioCfg, videoStartCaptureUs, outError)) {
        return false;
    }

    for (const auto& pkt : packets) {
        if (!transcoder.FeedOpusPacket(pkt.payload.data(), pkt.payload.size(), pkt.captureUs, outAacFrames, outError)) {
            return false;
        }
    }

    return transcoder.Finish(outAacFrames, outAudioSpecificConfig, outSampleRate, outChannels, outError);
}

bool WriteFaststartMp4FromMemory(
    const std::string& outputPath,
    const std::vector<VideoGop>& gops,
    const std::vector<std::vector<uint8_t>>& aacFrames,
    const std::vector<uint8_t>& aacAsc,
    int aacSampleRate,
    int aacChannels,
    uint64_t& outDurationMs,
    uint64_t& outFileSize,
    std::string& outError)
{
    outDurationMs = 0;
    outFileSize = 0;

    if (outputPath.empty() || gops.empty()) {
        outError = "No video GOPs available for MP4 muxing.";
        return false;
    }

    const CodecConfigSnapshot& codecCfg = gops.front().codecConfig;
    std::vector<std::vector<uint8_t>> formattedVideoSamples;
    std::vector<Mp4VideoSampleMeta> videoMeta;
    std::vector<uint64_t> videoPtsUs;
    std::vector<uint64_t> videoCaptureUs;

    size_t totalFrames = 0;
    for (const auto& g : gops) {
        totalFrames += g.frames.size();
    }
    formattedVideoSamples.reserve(totalFrames);
    videoMeta.reserve(totalFrames);
    videoPtsUs.reserve(totalFrames);
    videoCaptureUs.reserve(totalFrames);

    for (const auto& g : gops) {
        for (const auto& f : g.frames) {
            std::vector<uint8_t> sample;
            if (!FormatVideoSampleForMp4(codecCfg.videoFormat, f.payload.data(), f.payload.size(), sample)) {
                continue;
            }
            Mp4VideoSampleMeta meta{};
            meta.size = static_cast<uint32_t>(sample.size());
            meta.isSync = f.isIdr;
            videoMeta.push_back(meta);
            videoPtsUs.push_back(f.ptsUs);
            videoCaptureUs.push_back(f.captureUs);
            formattedVideoSamples.push_back(std::move(sample));
        }
    }

    if (videoMeta.empty()) {
        outError = "No valid video access units formatted for MP4.";
        return false;
    }

    const bool usePts = videoPtsUs.size() >= 2 && videoPtsUs.back() > videoPtsUs.front();
    ComputeVideoSampleDurations(usePts ? videoPtsUs : videoCaptureUs, codecCfg.fps, videoMeta);

    const std::string partPath = outputPath + ".part";
    FILE* f = OpenFileUtf8(partPath, "wb");
    if (!f) {
        outError = "Failed to open temporary MP4 output file.";
        return false;
    }

    std::vector<Mp4ChunkPlan> plan;
    bool ok = WriteFaststartHeaderAndPlan(
        f, codecCfg, videoMeta, aacFrames, aacAsc, aacSampleRate, aacChannels,
        plan, outDurationMs, outError);

    if (ok) {
        for (const auto& chunk : plan) {
            if (chunk.isVideo) {
                for (uint32_t i = 0; i < chunk.sampleCount; ++i) {
                    const auto& s = formattedVideoSamples[chunk.firstSample + i];
                    if (!WriteAll(f, s.data(), s.size())) {
                        outError = "Disk write failed while writing video samples.";
                        ok = false;
                        break;
                    }
                }
            } else {
                for (uint32_t i = 0; i < chunk.sampleCount; ++i) {
                    const auto& a = aacFrames[chunk.firstSample + i];
                    if (!WriteAll(f, a.data(), a.size())) {
                        outError = "Disk write failed while writing AAC audio samples.";
                        ok = false;
                        break;
                    }
                }
            }
            if (!ok) {
                break;
            }
        }
    }

    if (std::fflush(f) != 0) {
        ok = false;
        if (outError.empty()) outError = "Failed to flush MP4 file.";
    }
    std::fclose(f);

    if (!ok) {
        DeleteFileUtf8(partPath);
        return false;
    }

    if (!RenameFileUtf8(partPath, outputPath)) {
        DeleteFileUtf8(partPath);
        outError = "Failed to finalize MP4 output file.";
        return false;
    }

    outFileSize = GetFileSizeUtf8(outputPath);
    return true;
}

bool WritePngBgraPortable(
    const std::string& outputPath,
    const uint8_t* bgra,
    int width,
    int height,
    int stride,
    uint64_t& outFileSize,
    std::string& outError)
{
    outFileSize = 0;
    if (outputPath.empty() || !bgra || width <= 0 || height <= 0 || stride < width * 4) {
        outError = "Invalid PNG image arguments.";
        return false;
    }

    // Build unfiltered RGB24 scanlines (filter byte 0 + R,G,B per pixel)
    const size_t rowBytes = 1 + static_cast<size_t>(width) * 3;
    std::vector<uint8_t> raw(rowBytes * static_cast<size_t>(height));
    for (int y = 0; y < height; ++y) {
        const uint8_t* srcRow = bgra + static_cast<size_t>(y) * static_cast<size_t>(stride);
        uint8_t* dstRow = raw.data() + static_cast<size_t>(y) * rowBytes;
        dstRow[0] = 0; // Filter type 0 (None)
        for (int x = 0; x < width; ++x) {
            dstRow[1 + x * 3 + 0] = srcRow[x * 4 + 2]; // R
            dstRow[1 + x * 3 + 1] = srcRow[x * 4 + 1]; // G
            dstRow[1 + x * 3 + 2] = srcRow[x * 4 + 0]; // B
        }
    }

    // Wrap raw scanlines in valid RFC-1950 zlib stream with RFC-1951 stored deflate blocks
    const size_t maxBlock = 65535;
    const size_t numBlocks = (raw.size() + maxBlock - 1) / maxBlock;
    std::vector<uint8_t> zlibData;
    zlibData.reserve(2 + raw.size() + numBlocks * 5 + 4);
    zlibData.push_back(0x78u); // CMF: deflate, 32K window
    zlibData.push_back(0x01u); // FLG: no dict, check bits valid ((0x78*256 + 0x01) % 31 == 0)

    size_t pos = 0;
    while (pos < raw.size()) {
        const size_t len = (std::min)(maxBlock, raw.size() - pos);
        const bool isFinal = (pos + len) >= raw.size();
        const uint16_t len16 = static_cast<uint16_t>(len);
        const uint16_t nlen16 = static_cast<uint16_t>(~len16);
        zlibData.push_back(isFinal ? 0x01u : 0x00u);
        zlibData.push_back(static_cast<uint8_t>(len16 & 0xFFu));
        zlibData.push_back(static_cast<uint8_t>((len16 >> 8) & 0xFFu));
        zlibData.push_back(static_cast<uint8_t>(nlen16 & 0xFFu));
        zlibData.push_back(static_cast<uint8_t>((nlen16 >> 8) & 0xFFu));
        zlibData.insert(zlibData.end(), raw.data() + pos, raw.data() + pos + len);
        pos += len;
    }

    const uint32_t adler = ComputeAdler32(raw.data(), raw.size());
    AppendBe32(zlibData, adler);

    const std::string partPath = outputPath + ".part";
    FILE* f = OpenFileUtf8(partPath, "wb");
    if (!f) {
        outError = "Failed to open temporary PNG output file.";
        return false;
    }

    static const uint8_t kPngSig[8] = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    std::vector<uint8_t> ihdr;
    AppendBe32(ihdr, static_cast<uint32_t>(width));
    AppendBe32(ihdr, static_cast<uint32_t>(height));
    ihdr.push_back(8); // bit depth
    ihdr.push_back(2); // color type: Truecolor RGB
    ihdr.push_back(0); // compression
    ihdr.push_back(0); // filter
    ihdr.push_back(0); // interlace

    bool ok = WriteAll(f, kPngSig, 8) &&
              WritePngChunk(f, "IHDR", ihdr.data(), ihdr.size()) &&
              WritePngChunk(f, "IDAT", zlibData.data(), zlibData.size()) &&
              WritePngChunk(f, "IEND", nullptr, 0) &&
              (std::fflush(f) == 0);
    std::fclose(f);

    if (!ok) {
        DeleteFileUtf8(partPath);
        outError = "Failed writing PNG file.";
        return false;
    }

    if (!RenameFileUtf8(partPath, outputPath)) {
        DeleteFileUtf8(partPath);
        outError = "Failed to finalize PNG file.";
        return false;
    }

    outFileSize = GetFileSizeUtf8(outputPath);
    return true;
}

bool WritePngBgra(
    const std::string& outputPath,
    const uint8_t* bgra,
    int width,
    int height,
    int stride,
    uint64_t& outFileSize,
    std::string& outError)
{
    if (outputPath.empty() || !bgra || width <= 0 || height <= 0 || stride < width * 4) {
        outError = "Invalid PNG image arguments.";
        return false;
    }
#ifdef _WIN32
    std::string wicErr;
    if (WritePngBgraWic(outputPath, bgra, width, height, stride, outFileSize, wicErr)) {
        return true;
    }
#endif
    return WritePngBgraPortable(outputPath, bgra, width, height, stride, outFileSize, outError);
}

// ============================================================================
// Disk-Backed Spool Format & Streaming Faststart Exporter for Manual Recording
// ============================================================================

namespace {

constexpr uint8_t kSpoolMagic[8] = { 'R', 'D', 'R', 'E', 'C', '0', '0', '1' };
constexpr uint8_t kSpoolRecVideo = 1;
constexpr uint8_t kSpoolRecAudio = 2;

#pragma pack(push, 1)
struct SpoolFileHeader {
    uint8_t magic[8];
    int32_t videoFormat;
    int32_t width;
    int32_t height;
    int32_t fps;
    int32_t fullRange;
    int32_t audioValid;
    int32_t audioSampleRate;
    int32_t audioChannels;
    int32_t audioStreams;
    int32_t audioCoupledStreams;
    int32_t audioSamplesPerFrame;
    uint8_t audioMapping[AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT];
};

struct SpoolRecordHeader {
    uint8_t type;       // kSpoolRecVideo or kSpoolRecAudio
    uint8_t flags;      // bit 0 = isIdr, bit 1 = hdrActive
    uint8_t colorSpace; // COLORSPACE_*
    uint8_t reserved;
    uint64_t captureUs;
    uint64_t ptsUs;
    uint32_t payloadSize;
};
#pragma pack(pop)

struct SpoolVideoIndex {
    uint64_t payloadOffset = 0;
    uint32_t rawSize = 0;
    uint32_t formattedSize = 0;
};

bool ExportSpoolToFaststartMp4(
    const std::string& spoolPath,
    const std::string& outputPath,
    const CodecConfigSnapshot& initialCodecCfg,
    uint64_t& outDurationMs,
    uint64_t& outFileSize,
    int& outErrorCode,
    std::string& outError)
{
    outDurationMs = 0;
    outFileSize = 0;
    outErrorCode = RD_RECORDER_OK;

    FILE* spool = OpenFileUtf8(spoolPath, "rb");
    if (!spool) {
        outErrorCode = RD_RECORDER_ERR_IO;
        outError = "Failed to open temporary recording spool file.";
        return false;
    }

    SpoolFileHeader hdr{};
    if (!ReadAll(spool, &hdr, sizeof(hdr)) || std::memcmp(hdr.magic, kSpoolMagic, sizeof(kSpoolMagic)) != 0) {
        std::fclose(spool);
        outErrorCode = RD_RECORDER_ERR_IO;
        outError = "Corrupt temporary recording spool header.";
        return false;
    }

    CodecConfigSnapshot codecCfg = initialCodecCfg;
    codecCfg.videoFormat = hdr.videoFormat;
    codecCfg.width = hdr.width > 0 ? hdr.width : 1920;
    codecCfg.height = hdr.height > 0 ? hdr.height : 1080;
    codecCfg.fps = hdr.fps > 0 ? hdr.fps : 60;
    codecCfg.fullRange = hdr.fullRange != 0;

    AudioTrackConfig audioCfg{};
    audioCfg.valid = hdr.audioValid != 0;
    audioCfg.sampleRate = hdr.audioSampleRate;
    audioCfg.channels = hdr.audioChannels;
    audioCfg.streams = hdr.audioStreams;
    audioCfg.coupledStreams = hdr.audioCoupledStreams;
    audioCfg.samplesPerFrame = hdr.audioSamplesPerFrame;
    std::memcpy(audioCfg.mapping, hdr.audioMapping, AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT);

    std::vector<SpoolVideoIndex> videoIndex;
    std::vector<Mp4VideoSampleMeta> videoMeta;
    std::vector<uint64_t> videoPtsUs;
    std::vector<uint64_t> videoCaptureUs;
    std::vector<std::vector<uint8_t>> aacFrames;
    std::vector<uint8_t> aacAsc;
    int aacSampleRate = 0;
    int aacChannels = 0;

    OpusToAacStreamingTranscoder audioTranscoder;
    bool audioTranscoderReady = false;
    bool audioFailed = false;
    uint64_t firstVideoCaptureUs = 0;

    std::vector<uint8_t> rawBuf;
    std::vector<uint8_t> fmtBuf;

    // Pass 1: index video frames (exact formatted sizes + timestamps) and stream-transcode Opus -> AAC
    while (true) {
        SpoolRecordHeader rec{};
        if (!ReadAll(spool, &rec, sizeof(rec))) {
            break;
        }
        const int64_t payloadPos = TellFile64(spool);
        if (payloadPos < 0 || rec.payloadSize > 64u * 1024u * 1024u) {
            break;
        }
        rawBuf.resize(rec.payloadSize);
        if (!ReadAll(spool, rawBuf.data(), rec.payloadSize)) {
            break;
        }

        if (rec.type == kSpoolRecVideo) {
            const bool isIdrHint = (rec.flags & 0x01u) != 0;
            const bool hdrActive = (rec.flags & 0x02u) != 0;
            if (videoMeta.empty()) {
                codecCfg.colorSpace = rec.colorSpace;
                codecCfg.hdrActive = hdrActive;
            }
            const bool isIdr = ExtractCodecConfigAndDetectIdr(
                codecCfg.videoFormat, rawBuf.data(), rawBuf.size(), isIdrHint, codecCfg);
            if (videoMeta.empty() && !isIdr) {
                continue;
            }
            if (!FormatVideoSampleForMp4(codecCfg.videoFormat, rawBuf.data(), rawBuf.size(), fmtBuf)) {
                continue;
            }
            if (videoMeta.empty()) {
                firstVideoCaptureUs = rec.captureUs;
                if (audioCfg.valid) {
                    std::string audioErr;
                    audioTranscoderReady = audioTranscoder.Init(audioCfg, firstVideoCaptureUs, audioErr);
                    if (!audioTranscoderReady) {
                        audioFailed = true;
                    }
                }
            }
            SpoolVideoIndex idx{};
            idx.payloadOffset = static_cast<uint64_t>(payloadPos);
            idx.rawSize = rec.payloadSize;
            idx.formattedSize = static_cast<uint32_t>(fmtBuf.size());
            videoIndex.push_back(idx);

            Mp4VideoSampleMeta meta{};
            meta.size = idx.formattedSize;
            meta.isSync = isIdr;
            videoMeta.push_back(meta);
            videoPtsUs.push_back(rec.ptsUs);
            videoCaptureUs.push_back(rec.captureUs);
        } else if (rec.type == kSpoolRecAudio) {
            if (audioTranscoderReady && !audioFailed && rec.captureUs >= firstVideoCaptureUs) {
                std::string audioErr;
                if (!audioTranscoder.FeedOpusPacket(rawBuf.data(), rawBuf.size(), rec.captureUs, aacFrames, audioErr)) {
                    audioFailed = true;
                }
            }
        }
    }

    if (audioTranscoderReady && !audioFailed) {
        std::string audioErr;
        if (!audioTranscoder.Finish(aacFrames, aacAsc, aacSampleRate, aacChannels, audioErr)) {
            aacFrames.clear();
            aacAsc.clear();
        }
    }

    if (videoMeta.empty()) {
        std::fclose(spool);
        outErrorCode = RD_RECORDER_ERR_NO_KEYFRAME;
        outError = "No keyframe captured during recording.";
        return false;
    }

    const bool usePts = videoPtsUs.size() >= 2 && videoPtsUs.back() > videoPtsUs.front();
    ComputeVideoSampleDurations(usePts ? videoPtsUs : videoCaptureUs, codecCfg.fps, videoMeta);

    const std::string partPath = outputPath + ".part";
    FILE* outFile = OpenFileUtf8(partPath, "wb");
    if (!outFile) {
        std::fclose(spool);
        outErrorCode = RD_RECORDER_ERR_IO;
        outError = "Failed to create output MP4 file.";
        return false;
    }

    std::vector<Mp4ChunkPlan> plan;
    bool ok = WriteFaststartHeaderAndPlan(
        outFile, codecCfg, videoMeta, aacFrames, aacAsc, aacSampleRate, aacChannels,
        plan, outDurationMs, outError);

    // Pass 2: stream formatted video chunks from spool + AAC chunks into mdat
    if (ok) {
        for (const auto& chunk : plan) {
            if (chunk.isVideo) {
                for (uint32_t i = 0; i < chunk.sampleCount; ++i) {
                    const auto& vi = videoIndex[chunk.firstSample + i];
                    rawBuf.resize(vi.rawSize);
                    if (!SeekFile64(spool, vi.payloadOffset) ||
                        !ReadAll(spool, rawBuf.data(), vi.rawSize) ||
                        !FormatVideoSampleForMp4(codecCfg.videoFormat, rawBuf.data(), rawBuf.size(), fmtBuf) ||
                        fmtBuf.size() != vi.formattedSize ||
                        !WriteAll(outFile, fmtBuf.data(), fmtBuf.size())) {
                        outErrorCode = RD_RECORDER_ERR_IO;
                        outError = "Failed streaming video payload to MP4.";
                        ok = false;
                        break;
                    }
                }
            } else {
                for (uint32_t i = 0; i < chunk.sampleCount; ++i) {
                    const auto& a = aacFrames[chunk.firstSample + i];
                    if (!WriteAll(outFile, a.data(), a.size())) {
                        outErrorCode = RD_RECORDER_ERR_IO;
                        outError = "Failed writing AAC audio payload to MP4.";
                        ok = false;
                        break;
                    }
                }
            }
            if (!ok) {
                break;
            }
        }
    }

    if (std::fflush(outFile) != 0) {
        ok = false;
        outErrorCode = RD_RECORDER_ERR_IO;
        if (outError.empty()) outError = "Failed flushing MP4 file.";
    }
    std::fclose(outFile);
    std::fclose(spool);

    if (!ok) {
        DeleteFileUtf8(partPath);
        if (outErrorCode == RD_RECORDER_OK) outErrorCode = RD_RECORDER_ERR_IO;
        return false;
    }

    if (!RenameFileUtf8(partPath, outputPath)) {
        DeleteFileUtf8(partPath);
        outErrorCode = RD_RECORDER_ERR_IO;
        outError = "Failed finalizing MP4 output file.";
        return false;
    }

    outFileSize = GetFileSizeUtf8(outputPath);
    return true;
}

// ============================================================================
// Asynchronous Zero-Blocking Recorder Engine (Ingest Thread + Export Thread)
// ============================================================================

constexpr size_t kMaxIngestQueueBytes = 128ULL * 1024ULL * 1024ULL;

struct IngestItem {
    enum class Kind {
        VideoFrame,
        AudioPacket,
        ResetVideoSession,
        SetAudioConfig,
        ApplyReplayConfig,
        SaveReplay,
        StartRecording,
        StopRecording,
        StreamStopped
    };

    Kind kind = Kind::VideoFrame;
    std::vector<uint8_t> payload;
    uint64_t captureUs = 0;
    uint64_t ptsUs = 0;
    bool isIdr = false;
    bool hdrActive = false;
    int colorSpace = COLORSPACE_REC_709;

    // Session / config / control fields
    int intArg0 = 0;
    int intArg1 = 0;
    int intArg2 = 0;
    int intArg3 = 0;
    int intArg4 = 0;
    AudioTrackConfig audioCfg{};
    std::string path;
    std::string spoolPath;
    FILE* preOpenedSpool = nullptr;
};

struct ExportJob {
    enum class Kind {
        ReplayMp4,
        SpoolMp4,
        ScreenshotPng
    };

    Kind kind = Kind::ReplayMp4;
    std::string outputPath;
    std::string spoolPath;
    std::vector<VideoGop> gops;
    std::vector<EncodedAudioPacket> audioPackets;
    CodecConfigSnapshot codecCfg;
    AudioTrackConfig audioCfg;
    uint64_t videoStartCaptureUs = 0;
};

class RecorderEngine {
public:
    RecorderEngine() = default;

    void SetCallback(RdRecorderEventCallback cb) {
        std::lock_guard<std::mutex> lock(cbMutex_);
        callback_ = cb;
    }

    void SetKeyframeRequester(void (*requester)(void)) {
        std::lock_guard<std::mutex> lock(cbMutex_);
        keyframeRequester_ = requester;
    }

    void SetFrameProvider(int (*provider)(uint64_t, uint8_t*, int, RdVideoFrameInfo*)) {
        std::lock_guard<std::mutex> lock(cbMutex_);
        frameProvider_ = provider;
    }

    int SetReplayConfig(int enabled, int durationSec, int maxMemoryMb) {
        const bool en = (enabled != 0);
        const int dur = (durationSec <= 0) ? 60 : std::clamp(durationSec, 5, 300);
        const int mem = (maxMemoryMb <= 0) ? 256 : std::clamp(maxMemoryMb, 1, 4096);

        {
            std::lock_guard<std::mutex> lock(stateMutex_);
            replayEnabled_ = en;
            replayDurationSec_ = dur;
            replayMaxMemoryMb_ = mem;
            UpdateCaptureActiveAtomicLocked();
        }

        EnsureWorkersStarted();

        IngestItem cmd{};
        cmd.kind = IngestItem::Kind::ApplyReplayConfig;
        cmd.intArg0 = en ? 1 : 0;
        cmd.intArg1 = dur;
        cmd.intArg2 = mem;
        EnqueueIngestControl(std::move(cmd));
        return RD_RECORDER_OK;
    }

    void OnVideoSetup(int videoFormat, int width, int height, int redrawRate, int fullColorRange) {
        {
            std::lock_guard<std::mutex> lock(stateMutex_);
            streamingActive_ = true;
            sessionVideoFormat_ = videoFormat;
            sessionWidth_ = width > 0 ? width : 1920;
            sessionHeight_ = height > 0 ? height : 1080;
            sessionFps_ = redrawRate > 0 ? redrawRate : 60;
            sessionFullRange_ = fullColorRange != 0;
            sessionStartUs_ = NowSteadyUs();
            UpdateCaptureActiveAtomicLocked();
        }

        if (!workersStarted_.load(std::memory_order_acquire) && !captureActive_.load(std::memory_order_acquire)) {
            return;
        }
        EnsureWorkersStarted();

        IngestItem cmd{};
        cmd.kind = IngestItem::Kind::ResetVideoSession;
        cmd.intArg0 = videoFormat;
        cmd.intArg1 = width > 0 ? width : 1920;
        cmd.intArg2 = height > 0 ? height : 1080;
        cmd.intArg3 = redrawRate > 0 ? redrawRate : 60;
        cmd.intArg4 = fullColorRange != 0 ? 1 : 0;
        EnqueueIngestControl(std::move(cmd));
    }

    void OnAudioInit(int /*audioConfiguration*/, const POPUS_MULTISTREAM_CONFIGURATION opusConfig) {
        AudioTrackConfig cfg{};
        if (opusConfig && opusConfig->channelCount > 0 &&
            opusConfig->channelCount <= AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT) {
            cfg.valid = true;
            cfg.sampleRate = opusConfig->sampleRate > 0 ? opusConfig->sampleRate : 48000;
            cfg.channels = opusConfig->channelCount;
            cfg.streams = opusConfig->streams > 0 ? opusConfig->streams : 1;
            cfg.coupledStreams = opusConfig->coupledStreams >= 0 ? opusConfig->coupledStreams : 0;
            cfg.samplesPerFrame = opusConfig->samplesPerFrame > 0 ? opusConfig->samplesPerFrame : 240;
            std::memcpy(cfg.mapping, opusConfig->mapping, AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT);
        }

        {
            std::lock_guard<std::mutex> lock(stateMutex_);
            sessionAudioCfg_ = cfg;
        }

        if (!workersStarted_.load(std::memory_order_acquire)) {
            return;
        }
        IngestItem cmd{};
        cmd.kind = IngestItem::Kind::SetAudioConfig;
        cmd.audioCfg = cfg;
        EnqueueIngestControl(std::move(cmd));
    }

    // Zero-blocking hot path called from Moonlight video decode callback
    void OnVideoUnit(PDECODE_UNIT decodeUnit) {
        if (!decodeUnit || decodeUnit->fullLength <= 0 || !decodeUnit->bufferList) {
            return;
        }
        if (!captureActive_.load(std::memory_order_acquire)) {
            return;
        }

        const size_t totalLen = static_cast<size_t>(decodeUnit->fullLength);
        if (ingestQueueBytes_.load(std::memory_order_relaxed) + totalLen > kMaxIngestQueueBytes) {
            // Protect network thread & RAM: never block on disk/CPU pressure
            return;
        }

        IngestItem item{};
        item.kind = IngestItem::Kind::VideoFrame;
        item.payload.resize(totalLen);
        size_t offset = 0;
        for (PLENTRY entry = decodeUnit->bufferList; entry; entry = entry->next) {
            if (!entry->data || entry->length <= 0 || static_cast<size_t>(entry->length) > totalLen - offset) {
                return;
            }
            std::memcpy(item.payload.data() + offset, entry->data, static_cast<size_t>(entry->length));
            offset += static_cast<size_t>(entry->length);
        }
        if (offset != totalLen) {
            return;
        }

        item.captureUs = NowSteadyUs();
        item.ptsUs = decodeUnit->presentationTimeUs;
        item.isIdr = (decodeUnit->frameType == FRAME_TYPE_IDR);
        item.hdrActive = decodeUnit->hdrActive;
        item.colorSpace = static_cast<int>(decodeUnit->colorspace);

        EnqueueIngestMedia(std::move(item));
    }

    // Zero-blocking hot path called directly from Moonlight audio receive thread
    void OnAudioPacket(const char* sampleData, int sampleLength) {
        if (!sampleData || sampleLength <= 0) {
            return;
        }
        if (!captureActive_.load(std::memory_order_acquire)) {
            return;
        }

        const size_t len = static_cast<size_t>(sampleLength);
        if (ingestQueueBytes_.load(std::memory_order_relaxed) + len > kMaxIngestQueueBytes) {
            return;
        }

        IngestItem item{};
        item.kind = IngestItem::Kind::AudioPacket;
        item.payload.assign(
            reinterpret_cast<const uint8_t*>(sampleData),
            reinterpret_cast<const uint8_t*>(sampleData) + len);
        item.captureUs = NowSteadyUs();

        EnqueueIngestMedia(std::move(item));
    }

    void OnStreamStopped() {
        bool needNotify = false;
        {
            std::lock_guard<std::mutex> lock(stateMutex_);
            streamingActive_ = false;
            if (recordingActive_) {
                needNotify = true;
            }
            recordingActive_ = false;
            UpdateCaptureActiveAtomicLocked();
        }

        if (!workersStarted_.load(std::memory_order_acquire)) {
            return;
        }

        IngestItem cmd{};
        cmd.kind = IngestItem::Kind::StreamStopped;
        if (needNotify) {
            activeExportJobs_.fetch_add(1, std::memory_order_acq_rel);
            cmd.intArg0 = 1; // Finalize active recording
        }
        EnqueueIngestControl(std::move(cmd));
    }

    int SaveReplay(const char* outputPath) {
        if (!outputPath || outputPath[0] == '\0') {
            return RD_RECORDER_ERR_INVALID_ARG;
        }

        {
            std::lock_guard<std::mutex> lock(stateMutex_);
            if (!replayEnabled_) {
                return RD_RECORDER_ERR_NOT_STREAMING;
            }
        }
        if (!hasBufferedKeyframe_.load(std::memory_order_acquire)) {
            std::lock_guard<std::mutex> il(ingestMutex_);
            if (ingestQueue_.empty() && !ingestBusy_) {
                return RD_RECORDER_ERR_NO_KEYFRAME;
            }
        }

        EnsureWorkersStarted();
        activeExportJobs_.fetch_add(1, std::memory_order_acq_rel);

        IngestItem cmd{};
        cmd.kind = IngestItem::Kind::SaveReplay;
        cmd.path = outputPath;
        EnqueueIngestControl(std::move(cmd));
        return RD_RECORDER_OK;
    }

    int StartRecording(const char* outputPath) {
        if (!outputPath || outputPath[0] == '\0') {
            return RD_RECORDER_ERR_INVALID_ARG;
        }

        const std::string outStr = outputPath;
        const std::string spoolStr = outStr + ".rdrec.tmp";
        FILE* spoolFile = nullptr;

        {
            std::lock_guard<std::mutex> lock(stateMutex_);
            if (!streamingActive_) {
                return RD_RECORDER_ERR_NOT_STREAMING;
            }
            if (recordingActive_) {
                return RD_RECORDER_ERR_ALREADY_RECORDING;
            }

            spoolFile = OpenFileUtf8(spoolStr, "wb");
            if (!spoolFile) {
                return RD_RECORDER_ERR_IO;
            }
            // Write initial spool header immediately so path/permissions are verified up front
            SpoolFileHeader hdr{};
            std::memcpy(hdr.magic, kSpoolMagic, sizeof(kSpoolMagic));
            hdr.videoFormat = sessionVideoFormat_;
            hdr.width = sessionWidth_;
            hdr.height = sessionHeight_;
            hdr.fps = sessionFps_;
            hdr.fullRange = sessionFullRange_ ? 1 : 0;
            hdr.audioValid = sessionAudioCfg_.valid ? 1 : 0;
            hdr.audioSampleRate = sessionAudioCfg_.sampleRate;
            hdr.audioChannels = sessionAudioCfg_.channels;
            hdr.audioStreams = sessionAudioCfg_.streams;
            hdr.audioCoupledStreams = sessionAudioCfg_.coupledStreams;
            hdr.audioSamplesPerFrame = sessionAudioCfg_.samplesPerFrame;
            std::memcpy(hdr.audioMapping, sessionAudioCfg_.mapping, AUDIO_CONFIGURATION_MAX_CHANNEL_COUNT);
            if (!WriteAll(spoolFile, &hdr, sizeof(hdr))) {
                std::fclose(spoolFile);
                DeleteFileUtf8(spoolStr);
                return RD_RECORDER_ERR_IO;
            }

            recordingActive_ = true;
            recordingDurationMs_.store(0, std::memory_order_relaxed);
            recordingBytes_.store(0, std::memory_order_relaxed);
            UpdateCaptureActiveAtomicLocked();
        }

        EnsureWorkersStarted();

        IngestItem cmd{};
        cmd.kind = IngestItem::Kind::StartRecording;
        cmd.path = outStr;
        cmd.spoolPath = spoolStr;
        cmd.preOpenedSpool = spoolFile;
        EnqueueIngestControl(std::move(cmd));

        // Request an immediate IDR frame so recording starts cleanly within milliseconds
        RequestKeyframeSafe();
        return RD_RECORDER_OK;
    }

    int StopRecording() {
        {
            std::lock_guard<std::mutex> lock(stateMutex_);
            if (!recordingActive_) {
                return RD_RECORDER_ERR_NOT_RECORDING;
            }
            recordingActive_ = false;
            UpdateCaptureActiveAtomicLocked();
        }

        EnsureWorkersStarted();
        activeExportJobs_.fetch_add(1, std::memory_order_acq_rel);

        IngestItem cmd{};
        cmd.kind = IngestItem::Kind::StopRecording;
        EnqueueIngestControl(std::move(cmd));
        return RD_RECORDER_OK;
    }

    int CaptureScreenshot(const char* outputPath) {
        if (!outputPath || outputPath[0] == '\0') {
            return RD_RECORDER_ERR_INVALID_ARG;
        }

        EnsureWorkersStarted();
        activeExportJobs_.fetch_add(1, std::memory_order_acq_rel);

        ExportJob job{};
        job.kind = ExportJob::Kind::ScreenshotPng;
        job.outputPath = outputPath;
        EnqueueExportJob(std::move(job));
        return RD_RECORDER_OK;
    }

    int GetStatus(RdRecorderStatus* outStatus) {
        if (!outStatus) {
            return RD_RECORDER_ERR_INVALID_ARG;
        }
        std::memset(outStatus, 0, sizeof(*outStatus));
        std::lock_guard<std::mutex> lock(stateMutex_);
        outStatus->replay_enabled = replayEnabled_ ? 1 : 0;
        outStatus->replay_duration_sec = replayDurationSec_;
        outStatus->replay_max_memory_mb = replayMaxMemoryMb_;
        outStatus->is_recording = recordingActive_ ? 1 : 0;
        outStatus->is_exporting = (activeExportJobs_.load(std::memory_order_acquire) > 0) ? 1 : 0;
        outStatus->replay_buffered_ms = replayBufferedMs_.load(std::memory_order_relaxed);
        outStatus->replay_memory_bytes = replayMemoryBytes_.load(std::memory_order_relaxed);
        outStatus->recording_duration_ms = recordingDurationMs_.load(std::memory_order_relaxed);
        outStatus->recording_bytes = recordingBytes_.load(std::memory_order_relaxed);
        return RD_RECORDER_OK;
    }

    void PushSyntheticVideoForTest(
        const uint8_t* data,
        size_t size,
        bool isIdr,
        uint64_t captureUs,
        uint64_t ptsUs,
        int colorSpace,
        bool hdrActive)
    {
        if (!data || size == 0 || !captureActive_.load(std::memory_order_acquire)) {
            return;
        }
        EnsureWorkersStarted();
        IngestItem item{};
        item.kind = IngestItem::Kind::VideoFrame;
        item.payload.assign(data, data + size);
        item.captureUs = captureUs;
        item.ptsUs = ptsUs;
        item.isIdr = isIdr;
        item.colorSpace = colorSpace;
        item.hdrActive = hdrActive;
        EnqueueIngestMedia(std::move(item));
    }

    void PushSyntheticAudioForTest(const uint8_t* data, size_t size, uint64_t captureUs) {
        if (!data || size == 0 || !captureActive_.load(std::memory_order_acquire)) {
            return;
        }
        EnsureWorkersStarted();
        IngestItem item{};
        item.kind = IngestItem::Kind::AudioPacket;
        item.payload.assign(data, data + size);
        item.captureUs = captureUs;
        EnqueueIngestMedia(std::move(item));
    }

    void FlushWorkersForTest() {
        if (!workersStarted_.load(std::memory_order_acquire)) {
            return;
        }
        {
            std::unique_lock<std::mutex> lock(ingestMutex_);
            ingestIdleCv_.wait(lock, [this]() { return ingestQueue_.empty() && !ingestBusy_; });
        }
        {
            std::unique_lock<std::mutex> lock(exportMutex_);
            exportIdleCv_.wait(lock, [this]() {
                return exportQueue_.empty() && !exportBusy_ && activeExportJobs_.load(std::memory_order_acquire) == 0;
            });
        }
    }

private:
    void UpdateCaptureActiveAtomicLocked() {
        const bool active = streamingActive_ && (replayEnabled_ || recordingActive_);
        captureActive_.store(active, std::memory_order_release);
    }

    void EnsureWorkersStarted() {
        if (workersStarted_.load(std::memory_order_acquire)) {
            return;
        }
        std::lock_guard<std::mutex> lock(workerInitMutex_);
        if (workersStarted_.load(std::memory_order_relaxed)) {
            return;
        }

        // Sync initial session config before processing media
        IngestItem initSession{};
        IngestItem initAudio{};
        IngestItem initReplay{};
        bool hasSession = false;
        bool hasAudio = false;
        {
            std::lock_guard<std::mutex> sl(stateMutex_);
            initReplay.kind = IngestItem::Kind::ApplyReplayConfig;
            initReplay.intArg0 = replayEnabled_ ? 1 : 0;
            initReplay.intArg1 = replayDurationSec_;
            initReplay.intArg2 = replayMaxMemoryMb_;

            if (streamingActive_) {
                hasSession = true;
                initSession.kind = IngestItem::Kind::ResetVideoSession;
                initSession.intArg0 = sessionVideoFormat_;
                initSession.intArg1 = sessionWidth_;
                initSession.intArg2 = sessionHeight_;
                initSession.intArg3 = sessionFps_;
                initSession.intArg4 = sessionFullRange_ ? 1 : 0;
            }
            if (sessionAudioCfg_.valid) {
                hasAudio = true;
                initAudio.kind = IngestItem::Kind::SetAudioConfig;
                initAudio.audioCfg = sessionAudioCfg_;
            }
        }
        {
            std::lock_guard<std::mutex> il(ingestMutex_);
            ingestQueue_.push_back(std::move(initReplay));
            if (hasSession) ingestQueue_.push_back(std::move(initSession));
            if (hasAudio) ingestQueue_.push_back(std::move(initAudio));
        }

        ingestThread_ = std::thread([this]() { IngestLoop(); });
        exportThread_ = std::thread([this]() { ExportLoop(); });
        workersStarted_.store(true, std::memory_order_release);
    }

    void EnqueueIngestMedia(IngestItem&& item) {
        const size_t sz = item.payload.size();
        {
            std::lock_guard<std::mutex> lock(ingestMutex_);
            ingestQueue_.push_back(std::move(item));
            ingestQueueBytes_.fetch_add(sz, std::memory_order_relaxed);
        }
        ingestCv_.notify_one();
    }

    void EnqueueIngestControl(IngestItem&& item) {
        {
            std::lock_guard<std::mutex> lock(ingestMutex_);
            ingestQueue_.push_back(std::move(item));
        }
        ingestCv_.notify_one();
    }

    void EnqueueExportJob(ExportJob&& job) {
        {
            std::lock_guard<std::mutex> lock(exportMutex_);
            exportQueue_.push_back(std::move(job));
        }
        exportCv_.notify_one();
    }

    void RequestKeyframeSafe() {
        void (*req)(void) = nullptr;
        {
            std::lock_guard<std::mutex> lock(cbMutex_);
            req = keyframeRequester_;
        }
        if (req) {
            req();
        }
    }

    void EmitEvent(
        int eventType,
        int errorCode,
        const std::string& outputPath,
        const std::string& message,
        uint64_t durationMs,
        uint64_t fileSizeBytes)
    {
        RdRecorderEventCallback cb = nullptr;
        {
            std::lock_guard<std::mutex> lock(cbMutex_);
            cb = callback_;
        }
        if (!cb) {
            return;
        }
        RdRecorderEvent ev{};
        ev.event_type = eventType;
        ev.error_code = errorCode;
        ev.output_path = outputPath.c_str();
        ev.message = message.empty() ? nullptr : message.c_str();
        ev.duration_ms = durationMs;
        ev.file_size_bytes = fileSizeBytes;
        cb(&ev);
    }

    void UpdateRingStatsFromWorker() {
        hasBufferedKeyframe_.store(ring_.HasKeyframe(), std::memory_order_release);
        replayBufferedMs_.store(ring_.BufferedDurationMs(), std::memory_order_relaxed);
        replayMemoryBytes_.store(ring_.TotalMemoryBytes(), std::memory_order_relaxed);
    }

    void CloseManualSpoolOnWorker(bool finalizeToMp4) {
        if (!workerSpoolFile_) {
            if (finalizeToMp4) {
                activeExportJobs_.fetch_sub(1, std::memory_order_acq_rel);
                EmitEvent(RD_RECORDER_EVENT_ERROR, RD_RECORDER_ERR_NOT_RECORDING,
                          workerOutputPath_, "Recording file was not open.", 0, 0);
            }
            return;
        }

        std::fflush(workerSpoolFile_);
        std::fclose(workerSpoolFile_);
        workerSpoolFile_ = nullptr;

        const std::string spoolPath = std::move(workerSpoolPath_);
        const std::string outputPath = std::move(workerOutputPath_);
        const CodecConfigSnapshot codecCfg = workerManualCodecCfg_;
        workerSpoolPath_.clear();
        workerOutputPath_.clear();
        workerManualHasIdr_ = false;
        workerManualStartUs_ = 0;
        workerManualAudioPending_.clear();
        recordingDurationMs_.store(0, std::memory_order_relaxed);
        recordingBytes_.store(0, std::memory_order_relaxed);

        if (finalizeToMp4) {
            ExportJob job{};
            job.kind = ExportJob::Kind::SpoolMp4;
            job.outputPath = outputPath;
            job.spoolPath = spoolPath;
            job.codecCfg = codecCfg;
            EnqueueExportJob(std::move(job));
        } else {
            DeleteFileUtf8(spoolPath);
        }
    }

    void WriteSpoolRecord(
        uint8_t type,
        uint8_t flags,
        uint8_t colorSpace,
        uint64_t captureUs,
        uint64_t ptsUs,
        const uint8_t* data,
        size_t size)
    {
        if (!workerSpoolFile_ || !data || size == 0 || size > 0xFFFFFFFFu) {
            return;
        }
        SpoolRecordHeader rec{};
        rec.type = type;
        rec.flags = flags;
        rec.colorSpace = colorSpace;
        rec.reserved = 0;
        rec.captureUs = captureUs;
        rec.ptsUs = ptsUs;
        rec.payloadSize = static_cast<uint32_t>(size);

        if (WriteAll(workerSpoolFile_, &rec, sizeof(rec)) && WriteAll(workerSpoolFile_, data, size)) {
            recordingBytes_.fetch_add(size, std::memory_order_relaxed);
            if (workerManualStartUs_ > 0 && captureUs >= workerManualStartUs_) {
                recordingDurationMs_.store((captureUs - workerManualStartUs_) / 1000ULL, std::memory_order_relaxed);
            }
        }
    }

    void IngestLoop() {
        while (true) {
            IngestItem item{};
            {
                std::unique_lock<std::mutex> lock(ingestMutex_);
                if (ingestQueue_.empty()) {
                    ingestBusy_ = false;
                    ingestIdleCv_.notify_all();
                    ingestCv_.wait(lock, [this]() { return !ingestQueue_.empty(); });
                }
                ingestBusy_ = true;
                item = std::move(ingestQueue_.front());
                ingestQueue_.pop_front();
                if (!item.payload.empty()) {
                    ingestQueueBytes_.fetch_sub(item.payload.size(), std::memory_order_relaxed);
                }
            }

            switch (item.kind) {
                case IngestItem::Kind::ApplyReplayConfig: {
                    workerReplayEnabled_ = (item.intArg0 != 0);
                    workerReplayDurationUs_ = static_cast<uint64_t>(item.intArg1) * 1000000ULL;
                    const size_t maxBytes = static_cast<size_t>(item.intArg2) * 1024ULL * 1024ULL;
                    ring_.Configure(workerReplayDurationUs_, maxBytes);
                    if (!workerReplayEnabled_) {
                        ring_.Clear();
                    }
                    UpdateRingStatsFromWorker();
                    break;
                }

                case IngestItem::Kind::ResetVideoSession: {
                    ring_.ResetSession(item.intArg0, item.intArg1, item.intArg2, item.intArg3, item.intArg4 != 0);
                    workerManualCodecCfg_ = ring_.LatestCodecConfig();
                    UpdateRingStatsFromWorker();
                    break;
                }

                case IngestItem::Kind::SetAudioConfig: {
                    workerAudioCfg_ = item.audioCfg;
                    break;
                }

                case IngestItem::Kind::VideoFrame: {
                    if (workerReplayEnabled_) {
                        const bool needIdr = ring_.PushVideoFrame(
                            item.payload.data(),
                            item.payload.size(),
                            item.isIdr,
                            item.captureUs,
                            item.ptsUs,
                            item.colorSpace,
                            item.hdrActive);
                        UpdateRingStatsFromWorker();
                        if (needIdr) {
                            RequestKeyframeSafe();
                        }
                    }

                    if (workerSpoolFile_) {
                        const bool isIdr = ExtractCodecConfigAndDetectIdr(
                            workerManualCodecCfg_.videoFormat,
                            item.payload.data(),
                            item.payload.size(),
                            item.isIdr,
                            workerManualCodecCfg_);
                        bool flushPendingAudioAfterIdr = false;
                        if (!workerManualHasIdr_ && isIdr && workerManualCodecCfg_.HasConfigForCodec()) {
                            workerManualHasIdr_ = true;
                            workerManualStartUs_ = item.captureUs;
                            flushPendingAudioAfterIdr = true;
                        }
                        if (workerManualHasIdr_) {
                            const uint8_t flags = static_cast<uint8_t>((isIdr ? 0x01u : 0x00u) | (item.hdrActive ? 0x02u : 0x00u));
                            WriteSpoolRecord(
                                kSpoolRecVideo,
                                flags,
                                static_cast<uint8_t>(item.colorSpace & 0xFF),
                                item.captureUs,
                                item.ptsUs,
                                item.payload.data(),
                                item.payload.size());
                            if (flushPendingAudioAfterIdr) {
                                // Write buffered audio AFTER the opening IDR video record so Pass 1 initializes audio transcoder first
                                for (const auto& ap : workerManualAudioPending_) {
                                    if (ap.captureUs >= workerManualStartUs_) {
                                        WriteSpoolRecord(
                                            kSpoolRecAudio, 0, 0, ap.captureUs, 0,
                                            ap.payload.data(), ap.payload.size());
                                    }
                                }
                                workerManualAudioPending_.clear();
                            }
                        }
                    }
                    break;
                }

                case IngestItem::Kind::AudioPacket: {
                    if (workerReplayEnabled_) {
                        ring_.PushAudioPacket(item.payload.data(), item.payload.size(), item.captureUs);
                        UpdateRingStatsFromWorker();
                    }
                    if (workerSpoolFile_) {
                        if (workerManualHasIdr_) {
                            WriteSpoolRecord(
                                kSpoolRecAudio, 0, 0, item.captureUs, 0,
                                item.payload.data(), item.payload.size());
                        } else {
                            // Keep a short sliding window (~500ms) while waiting for initial IDR
                            EncodedAudioPacket ap{};
                            ap.payload = std::move(item.payload);
                            ap.captureUs = item.captureUs;
                            workerManualAudioPending_.push_back(std::move(ap));
                            while (workerManualAudioPending_.size() > 120) {
                                workerManualAudioPending_.pop_front();
                            }
                        }
                    }
                    break;
                }

                case IngestItem::Kind::SaveReplay: {
                    std::vector<VideoGop> gops;
                    std::vector<EncodedAudioPacket> audioPkts;
                    if (!ring_.Snapshot(workerReplayDurationUs_, gops, audioPkts)) {
                        activeExportJobs_.fetch_sub(1, std::memory_order_acq_rel);
                        EmitEvent(
                            RD_RECORDER_EVENT_ERROR,
                            RD_RECORDER_ERR_NO_KEYFRAME,
                            item.path,
                            "No keyframe available in replay buffer.",
                            0,
                            0);
                        break;
                    }
                    ExportJob job{};
                    job.kind = ExportJob::Kind::ReplayMp4;
                    job.outputPath = std::move(item.path);
                    job.videoStartCaptureUs = gops.front().startCaptureUs;
                    job.gops = std::move(gops);
                    job.audioPackets = std::move(audioPkts);
                    job.audioCfg = workerAudioCfg_;
                    EnqueueExportJob(std::move(job));
                    break;
                }

                case IngestItem::Kind::StartRecording: {
                    if (workerSpoolFile_) {
                        CloseManualSpoolOnWorker(false);
                    }
                    workerSpoolFile_ = item.preOpenedSpool;
                    workerOutputPath_ = std::move(item.path);
                    workerSpoolPath_ = std::move(item.spoolPath);
                    workerManualHasIdr_ = false;
                    workerManualStartUs_ = 0;
                    workerManualAudioPending_.clear();
                    // Seed with current session SPS/PPS/VPS/AV1 config if already learned
                    workerManualCodecCfg_ = ring_.LatestCodecConfig();
                    break;
                }

                case IngestItem::Kind::StopRecording: {
                    CloseManualSpoolOnWorker(true);
                    break;
                }

                case IngestItem::Kind::StreamStopped: {
                    if (workerSpoolFile_) {
                        CloseManualSpoolOnWorker(item.intArg0 != 0);
                    }
                    ring_.Clear();
                    UpdateRingStatsFromWorker();
                    break;
                }
            }
        }
    }

    void ExportLoop() {
        while (true) {
            ExportJob job{};
            {
                std::unique_lock<std::mutex> lock(exportMutex_);
                if (exportQueue_.empty()) {
                    exportBusy_ = false;
                    exportIdleCv_.notify_all();
                    exportCv_.wait(lock, [this]() { return !exportQueue_.empty(); });
                }
                exportBusy_ = true;
                job = std::move(exportQueue_.front());
                exportQueue_.pop_front();
            }

            switch (job.kind) {
                case ExportJob::Kind::ReplayMp4: {
                    std::vector<std::vector<uint8_t>> aacFrames;
                    std::vector<uint8_t> aacAsc;
                    int aacSampleRate = 0;
                    int aacChannels = 0;
                    std::string err;

                    if (job.audioCfg.valid && !job.audioPackets.empty()) {
                        std::string audioErr;
                        if (!TranscodeOpusPacketsToAac(
                                job.audioCfg,
                                job.audioPackets,
                                job.videoStartCaptureUs,
                                aacFrames,
                                aacAsc,
                                aacSampleRate,
                                aacChannels,
                                audioErr)) {
                            // Fall back to video-only MP4 if audio transcode fails on unusual setup
                            aacFrames.clear();
                            aacAsc.clear();
                        }
                    }

                    uint64_t durationMs = 0;
                    uint64_t fileSize = 0;
                    const bool ok = WriteFaststartMp4FromMemory(
                        job.outputPath,
                        job.gops,
                        aacFrames,
                        aacAsc,
                        aacSampleRate,
                        aacChannels,
                        durationMs,
                        fileSize,
                        err);

                    activeExportJobs_.fetch_sub(1, std::memory_order_acq_rel);
                    if (ok) {
                        EmitEvent(RD_RECORDER_EVENT_REPLAY_SAVED, RD_RECORDER_OK, job.outputPath, "", durationMs, fileSize);
                    } else {
                        EmitEvent(RD_RECORDER_EVENT_ERROR, RD_RECORDER_ERR_IO, job.outputPath, err, 0, 0);
                    }
                    break;
                }

                case ExportJob::Kind::SpoolMp4: {
                    uint64_t durationMs = 0;
                    uint64_t fileSize = 0;
                    int errCode = RD_RECORDER_OK;
                    std::string err;

                    const bool ok = ExportSpoolToFaststartMp4(
                        job.spoolPath,
                        job.outputPath,
                        job.codecCfg,
                        durationMs,
                        fileSize,
                        errCode,
                        err);
                    DeleteFileUtf8(job.spoolPath);

                    activeExportJobs_.fetch_sub(1, std::memory_order_acq_rel);
                    if (ok) {
                        EmitEvent(RD_RECORDER_EVENT_RECORDING_STOPPED, RD_RECORDER_OK, job.outputPath, "", durationMs, fileSize);
                    } else {
                        EmitEvent(RD_RECORDER_EVENT_ERROR, errCode != 0 ? errCode : RD_RECORDER_ERR_IO, job.outputPath, err, 0, 0);
                    }
                    break;
                }

                case ExportJob::Kind::ScreenshotPng: {
                    HandleScreenshotJob(job.outputPath);
                    break;
                }
            }
        }
    }

    void HandleScreenshotJob(const std::string& outputPath) {
        int (*provider)(uint64_t, uint8_t*, int, RdVideoFrameInfo*) = nullptr;
        {
            std::lock_guard<std::mutex> lock(cbMutex_);
            provider = frameProvider_;
        }

        std::vector<uint8_t> bgra;
        int width = 0;
        int height = 0;
        int stride = 0;
        bool gotFrame = false;

        if (provider) {
            RdVideoFrameInfo info{};
            const int probe = provider(0, nullptr, 0, &info);
            if (probe == -1 && info.width > 0 && info.height > 0 && info.stride >= info.width * 4) {
                const size_t cap = static_cast<size_t>(info.stride) * static_cast<size_t>(info.height);
                bgra.resize(cap);
                RdVideoFrameInfo copyInfo{};
                const int rc = provider(0, bgra.data(), static_cast<int>(cap), &copyInfo);
                if (rc == 1 && copyInfo.width > 0 && copyInfo.height > 0 && copyInfo.stride >= copyInfo.width * 4) {
                    width = copyInfo.width;
                    height = copyInfo.height;
                    stride = copyInfo.stride;
                    gotFrame = true;
                }
            }
        }

#if defined(__APPLE__) && TARGET_OS_IPHONE
        if (!gotFrame) {
            void* rawPb = nullptr;
            RdVideoFrameInfo info{};
            if (RdVideoAcquireLatestPixelBuffer(0, &rawPb, &info) == 1 && rawPb) {
                CVPixelBufferRef pb = static_cast<CVPixelBufferRef>(rawPb);
                if (CVPixelBufferLockBaseAddress(pb, kCVPixelBufferLock_ReadOnly) == kCVReturnSuccess) {
                    const int w = static_cast<int>(CVPixelBufferGetWidth(pb));
                    const int h = static_cast<int>(CVPixelBufferGetHeight(pb));
                    const OSType fmt = CVPixelBufferGetPixelFormatType(pb);
                    if (w > 0 && h > 0 &&
                        (fmt == kCVPixelFormatType_420YpCbCr8BiPlanarFullRange ||
                         fmt == kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange)) {
                        const bool fullRange = (fmt == kCVPixelFormatType_420YpCbCr8BiPlanarFullRange);
                        const uint8_t* yPlane = static_cast<const uint8_t*>(CVPixelBufferGetBaseAddressOfPlane(pb, 0));
                        const uint8_t* uvPlane = static_cast<const uint8_t*>(CVPixelBufferGetBaseAddressOfPlane(pb, 1));
                        const size_t yStride = CVPixelBufferGetBytesPerRowOfPlane(pb, 0);
                        const size_t uvStride = CVPixelBufferGetBytesPerRowOfPlane(pb, 1);
                        if (yPlane && uvPlane) {
                            width = w;
                            height = h;
                            stride = w * 4;
                            bgra.resize(static_cast<size_t>(stride) * static_cast<size_t>(height));
                            for (int y = 0; y < h; ++y) {
                                const uint8_t* yRow = yPlane + static_cast<size_t>(y) * yStride;
                                const uint8_t* uvRow = uvPlane + static_cast<size_t>(y / 2) * uvStride;
                                uint8_t* dstRow = bgra.data() + static_cast<size_t>(y) * static_cast<size_t>(stride);
                                for (int x = 0; x < w; ++x) {
                                    float fy = yRow[x] / 255.0f;
                                    float cb = uvRow[(x & ~1) + 0] / 255.0f;
                                    float cr = uvRow[(x & ~1) + 1] / 255.0f;
                                    if (fullRange) {
                                        cb -= 128.0f / 255.0f;
                                        cr -= 128.0f / 255.0f;
                                    } else {
                                        fy = (fy - 16.0f / 255.0f) * (255.0f / 219.0f);
                                        cb = (cb - 128.0f / 255.0f) * (255.0f / 224.0f);
                                        cr = (cr - 128.0f / 255.0f) * (255.0f / 224.0f);
                                    }
                                    const float r = std::clamp(fy + 1.5748f * cr, 0.0f, 1.0f);
                                    const float g = std::clamp(fy - 0.187324f * cb - 0.468124f * cr, 0.0f, 1.0f);
                                    const float b = std::clamp(fy + 1.8556f * cb, 0.0f, 1.0f);
                                    dstRow[x * 4 + 0] = static_cast<uint8_t>(b * 255.0f + 0.5f);
                                    dstRow[x * 4 + 1] = static_cast<uint8_t>(g * 255.0f + 0.5f);
                                    dstRow[x * 4 + 2] = static_cast<uint8_t>(r * 255.0f + 0.5f);
                                    dstRow[x * 4 + 3] = 255;
                                }
                            }
                            gotFrame = true;
                        }
                    }
                    CVPixelBufferUnlockBaseAddress(pb, kCVPixelBufferLock_ReadOnly);
                }
                CFRelease(pb);
            }
        }
#endif

        if (!gotFrame) {
            activeExportJobs_.fetch_sub(1, std::memory_order_acq_rel);
            EmitEvent(
                RD_RECORDER_EVENT_ERROR,
                RD_RECORDER_ERR_NO_FRAME,
                outputPath,
                "No decoded video frame available for screenshot.",
                0,
                0);
            return;
        }

        uint64_t fileSize = 0;
        std::string err;
        const bool ok = WritePngBgra(outputPath, bgra.data(), width, height, stride, fileSize, err);

        activeExportJobs_.fetch_sub(1, std::memory_order_acq_rel);
        if (ok) {
            EmitEvent(RD_RECORDER_EVENT_SCREENSHOT_SAVED, RD_RECORDER_OK, outputPath, "", 0, fileSize);
        } else {
            EmitEvent(RD_RECORDER_EVENT_ERROR, RD_RECORDER_ERR_IO, outputPath, err, 0, 0);
        }
    }

    // Immortal singleton state (never joins threads inside DllMain loader lock)
    std::mutex cbMutex_;
    RdRecorderEventCallback callback_ = nullptr;
    void (*keyframeRequester_)(void) = nullptr;
    int (*frameProvider_)(uint64_t, uint8_t*, int, RdVideoFrameInfo*) = nullptr;

    std::mutex stateMutex_;
    bool streamingActive_ = false;
    bool replayEnabled_ = false;
    int replayDurationSec_ = 60;
    int replayMaxMemoryMb_ = 256;
    bool recordingActive_ = false;
    int sessionVideoFormat_ = VIDEO_FORMAT_H264;
    int sessionWidth_ = 1920;
    int sessionHeight_ = 1080;
    int sessionFps_ = 60;
    bool sessionFullRange_ = true;
    uint64_t sessionStartUs_ = 0;
    AudioTrackConfig sessionAudioCfg_{};

    std::atomic<bool> captureActive_{ false };
    std::atomic<bool> hasBufferedKeyframe_{ false };
    std::atomic<int> activeExportJobs_{ 0 };
    std::atomic<uint64_t> replayBufferedMs_{ 0 };
    std::atomic<uint64_t> replayMemoryBytes_{ 0 };
    std::atomic<uint64_t> recordingDurationMs_{ 0 };
    std::atomic<uint64_t> recordingBytes_{ 0 };
    std::atomic<size_t> ingestQueueBytes_{ 0 };

    std::mutex workerInitMutex_;
    std::atomic<bool> workersStarted_{ false };
    std::thread ingestThread_;
    std::thread exportThread_;

    std::mutex ingestMutex_;
    std::condition_variable ingestCv_;
    std::condition_variable ingestIdleCv_;
    std::deque<IngestItem> ingestQueue_;
    bool ingestBusy_ = false;

    std::mutex exportMutex_;
    std::condition_variable exportCv_;
    std::condition_variable exportIdleCv_;
    std::deque<ExportJob> exportQueue_;
    bool exportBusy_ = false;

    // Exclusively owned by ingestThread_ (zero contention with callers or receive threads)
    GopRingBuffer ring_;
    bool workerReplayEnabled_ = false;
    uint64_t workerReplayDurationUs_ = 60ULL * 1000000ULL;
    AudioTrackConfig workerAudioCfg_{};

    FILE* workerSpoolFile_ = nullptr;
    std::string workerSpoolPath_;
    std::string workerOutputPath_;
    CodecConfigSnapshot workerManualCodecCfg_{};
    bool workerManualHasIdr_ = false;
    uint64_t workerManualStartUs_ = 0;
    std::deque<EncodedAudioPacket> workerManualAudioPending_;
};

RecorderEngine& GetEngine() {
    static RecorderEngine* instance = new RecorderEngine();
    return *instance;
}

} // namespace

void PushSyntheticVideoForTest(
    const uint8_t* data,
    size_t size,
    bool isIdr,
    uint64_t captureUs,
    uint64_t ptsUs,
    int colorSpace,
    bool hdrActive)
{
    GetEngine().PushSyntheticVideoForTest(data, size, isIdr, captureUs, ptsUs, colorSpace, hdrActive);
}

void PushSyntheticAudioForTest(const uint8_t* data, size_t size, uint64_t captureUs) {
    GetEngine().PushSyntheticAudioForTest(data, size, captureUs);
}

void FlushWorkersForTest() {
    GetEngine().FlushWorkersForTest();
}

} // namespace rd_recorder

// ============================================================================
// Hook & C ABI Bridge Entrypoints
// ============================================================================

void RdRecorderOnVideoSetup(int videoFormat, int width, int height, int redrawRate, int fullColorRange) {
    rd_recorder::GetEngine().OnVideoSetup(videoFormat, width, height, redrawRate, fullColorRange);
}

void RdRecorderOnVideoUnit(PDECODE_UNIT decodeUnit) {
    rd_recorder::GetEngine().OnVideoUnit(decodeUnit);
}

void RdRecorderOnAudioInit(int audioConfiguration, const POPUS_MULTISTREAM_CONFIGURATION opusConfig) {
    rd_recorder::GetEngine().OnAudioInit(audioConfiguration, opusConfig);
}

void RdRecorderOnAudioPacket(const char* sampleData, int sampleLength) {
    rd_recorder::GetEngine().OnAudioPacket(sampleData, sampleLength);
}

void RdRecorderOnStreamStopped(void) {
    rd_recorder::GetEngine().OnStreamStopped();
}

void RdRecorderSetKeyframeRequester(void (*requester)(void)) {
    rd_recorder::GetEngine().SetKeyframeRequester(requester);
}

void RdRecorderSetFrameProvider(int (*copyFrame)(uint64_t, uint8_t*, int, RdVideoFrameInfo*)) {
    rd_recorder::GetEngine().SetFrameProvider(copyFrame);
}

void RdRecorderSetCallback(RdRecorderEventCallback callback) {
    rd_recorder::GetEngine().SetCallback(callback);
}

int RdRecorderSetReplayConfig(int enabled, int durationSec, int maxMemoryMb) {
    return rd_recorder::GetEngine().SetReplayConfig(enabled, durationSec, maxMemoryMb);
}

int RdRecorderSaveReplay(const char* outputPath) {
    return rd_recorder::GetEngine().SaveReplay(outputPath);
}

int RdRecorderStartRecording(const char* outputPath) {
    return rd_recorder::GetEngine().StartRecording(outputPath);
}

int RdRecorderStopRecording(void) {
    return rd_recorder::GetEngine().StopRecording();
}

int RdRecorderCaptureScreenshot(const char* outputPath) {
    return rd_recorder::GetEngine().CaptureScreenshot(outputPath);
}

int RdRecorderGetStatus(RdRecorderStatus* outStatus) {
    return rd_recorder::GetEngine().GetStatus(outStatus);
}
