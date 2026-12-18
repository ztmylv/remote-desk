#include "linux_video_decoder.h"

#include <array>
#include <cstdio>
#include <cstdlib>

namespace {

// 16x16 H.264 baseline (x264, qp=16, one reference). Two gray bars become
// brighter by 8 each frame. Each P-frame depends on the preceding frame.
char idr[] =
    "\x00\x00\x00\x01\x67\x42\xc0\x0a\xda\x7a\x10\x00\x00\x03\x00\x10\x00\x00\x07\x88\xf1\x22\x6a"
    "\x00\x00\x00\x01\x68\xce\x02\xbc\x80"
    "\x00\x00\x01\x65\x88\x84\x3a\x26\x0e\x00\x02\x36\x20\x00\x20\x3f\xe0";
char predicted[] =
    "\x00\x00\x00\x01\x41\x9a\x22\xbc\x64\x50\x00\xc5\x00\x0c\x50\x00\xc5\x00\x0c\x50\x00\xc5\x00\x0c\x50"
    "\x00\xc5\x00\x0c\x50\x00\xc5\x00\x0c\x50\x00\xc5\x00\x0c\x50\x00\xc5\x00\x0c\x50\x00\xc5\x00\x0e";
int pending;
using Pixels = std::array<uint8_t, 16 * 16 * 4>;

void Check(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "FAIL: %s\n", message);
        std::exit(1);
    }
}

Pixels DecodeSequence(int backlog, int sharpening) {
    Check(RdVideoSetup(VIDEO_FORMAT_H264, 16, 16, 60, nullptr, 16, 16, 0, 1, sharpening) == 0, "setup");
    RdVideoStart();
    Pixels pixels{};
    uint64_t lastSeen = 0;
    pending = backlog;
    for (int i = 0; i < 4; ++i) {
        predicted[6] = static_cast<char>(0x02 + i * 0x20); // frame_num
        LENTRY entry{};
        entry.data = i ? predicted : idr;
        entry.length = i ? sizeof(predicted) - 1 : sizeof(idr) - 1;
        DECODE_UNIT unit{};
        unit.frameType = i ? FRAME_TYPE_PFRAME : FRAME_TYPE_IDR;
        unit.bufferList = &entry;
        unit.fullLength = entry.length;
        unit.colorspace = COLORSPACE_REC_709;
        Check(RdVideoSubmitDecodeUnit(&unit) == DR_OK, "decode");
        RdVideoFrameInfo info{};
        const int copied = RdVideoCopyLatestFrame(lastSeen, pixels.data(), pixels.size(), &info);
        const bool expectFrame = backlog < 2 || i == 0 || i == 3;
        Check(copied == (expectFrame ? 1 : 0), "publish first frame and skip at most two stale presentations");
        lastSeen = info.frame_index;
    }
    RdVideoStop();
    RdVideoCleanup();
    return pixels;
}

} // namespace

extern "C" int LiGetPendingVideoFrames() {
    return pending;
}

int main() {
    const Pixels plain = DecodeSequence(0, 0);
    const Pixels sharp = DecodeSequence(1, 30);
    const int edge = (8 * 16 + 7) * 4;
    Check(sharp[edge] < plain[edge] && sharp[edge + 4] > plain[edge + 4], "CAS enhances both sides of edge");
    Check(sharp[7 * 4] == plain[7 * 4] && sharp[edge + 3] == 255, "preserve border and alpha");
    Check(DecodeSequence(3, 30) == sharp, "skip display without dropping reference frames");
    std::puts("PASS: Linux video sharpening, backlog and reference frames");
}
