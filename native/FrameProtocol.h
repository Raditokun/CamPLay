#pragma once

#include <windows.h>
#include <cstdint>

namespace camplay {
inline constexpr wchar_t cameraName[] = L"Camplay Virtual Camera";
inline constexpr GUID cameraId = {0xf4a87aa9,0x065f,0x49ea,{0xa5,0x57,0xea,0x0b,0xae,0x35,0x83,0x44}};
inline constexpr wchar_t mapName[] = L"Local\\Camplay.f4a87aa9.frames.v1";
inline constexpr wchar_t lockName[] = L"Local\\Camplay.f4a87aa9.frame-lock.v1";
inline constexpr int width = 1280;
inline constexpr int height = 720;
inline constexpr int stride = width * 4;
inline constexpr int frameBytes = stride * height;
inline constexpr REFERENCE_TIME interval = 333333;
inline constexpr std::uint64_t magic = 0x3159414C504D4143ULL;

// Pixels are top-down BGRX. Tick is GetTickCount64 in milliseconds.
struct Frame {
    std::uint64_t signature;
    std::uint64_t tick;
    unsigned char pixels[frameBytes];
};
static_assert(sizeof(Frame) == frameBytes + 16);
}
