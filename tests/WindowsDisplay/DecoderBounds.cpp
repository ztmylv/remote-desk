// Run from a VS x64 Developer Command Prompt at the repository root.
// cl /std:c++17 /EHsc /utf-8 /DNOMINMAX /DWIN32_LEAN_AND_MEAN /Ithird_party/moonlight-common-c/src /Isrc/RemoteDesk.StreamCore tests/WindowsDisplay/DecoderBounds.cpp src/RemoteDesk.StreamCore/d3d11_mf_video.cpp /Foartifacts/ /Feartifacts/DecoderBounds.exe d3d11.lib dxgi.lib d3dcompiler.lib mfplat.lib mfuuid.lib ole32.lib oleaut32.lib user32.lib
// ffmpeg -f lavfi -i "color=white:s=3840x2176,format=yuv444p" -frames:v 1 -c:v libx265 -bsf:v hevc_metadata=crop_bottom=16 artifacts/padded.hevc
// ffmpeg -f lavfi -i "color=white:s=1920x1080" -frames:v 1 -c:v libx264 artifacts/1080.h264
// artifacts\DecoderBounds.exe artifacts\padded.hevc artifacts\1080.h264
#include "d3d11_mf_video.h"
#include <cstdio>
#include <fstream>
#include <iterator>
#include <vector>

// This test feeds one IDR at a time without a Moonlight network queue.
int LiGetPendingVideoFrames() { return 0; }

static bool Check(HWND hwnd, const char* path, int format, int width, int height) {
    std::ifstream input(path, std::ios::binary);
    std::vector<char> frame((std::istreambuf_iterator<char>(input)), {});
    if (frame.empty() || RdVideoSetup(format, width, height, 60, hwnd, 1280, 720, 1, 1, 25) != 0)
        return false;

    LENTRY entry{};
    entry.data = frame.data();
    entry.length = static_cast<int>(frame.size());
    DECODE_UNIT unit{};
    unit.bufferList = &entry;
    unit.fullLength = entry.length;
    unit.frameType = FRAME_TYPE_IDR;
    RdStreamStats stats{};
    RdVideoStart();
    for (int i = 0; i < 60; ++i) {
        unit.presentationTimeUs = i * 16667;
        RdVideoSubmitDecodeUnit(&unit);
        RdVideoGetSnapshot(&stats);
        if (stats.rendered_fps > 0) break;
        Sleep(16);
    }
    RdVideoStop();
    RdVideoCleanup();
    std::printf("%s: %dx%d, %.1f fps\n", path, stats.video_width, stats.video_height, stats.rendered_fps);
    return stats.rendered_fps > 0 && stats.video_width == width && stats.video_height == height;
}

int main(int argc, char** argv) {
    if (argc != 3) return 2;
    HWND hwnd = CreateWindowExW(WS_EX_NOACTIVATE, L"STATIC", L"", WS_POPUP, 0, 0, 1280, 720,
                                nullptr, nullptr, nullptr, nullptr);
    if (!hwnd) return 2;
    bool hevc = Check(hwnd, argv[1], VIDEO_FORMAT_H265_REXT8_444, 3840, 2160);
    bool h264 = Check(hwnd, argv[2], VIDEO_FORMAT_H264, 1920, 1080);
    DestroyWindow(hwnd);
    return hevc && h264 ? 0 : 1;
}
