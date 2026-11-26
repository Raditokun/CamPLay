#pragma once

#include <windows.h>
#include <cstdint>

namespace camplay {
inline constexpr wchar_t cameraName[] = L"Camplay Virtual Camera";
inline constexpr GUID cameraId = {0xf4a87aa9,0x065f,0x49ea,{0xa5,0x57,0xea,0x0b,0xae,0x35,0x83,0x44}};
inline constexpr wchar_t mapName[] = L"Local\\Camplay.f4a87aa9.frames.v1";
inline constexpr wchar_t lockName[] = L"Local\\Camplay.f4a87aa9.frame-lock.v1";
inline bool isOutputId(REFGUID id) { return id.Data1 == cameraId.Data1; }

// Preserve the original shared memory names for existing installations.
struct FrameNames {
    wchar_t map[80]{};
    wchar_t lock[80]{};
    explicit FrameNames(REFGUID id) {
        if (id == cameraId) {
            wcscpy_s(map, mapName);
            wcscpy_s(lock, lockName);
            return;
        }
        wchar_t guid[39]{};
        StringFromGUID2(id, guid, ARRAYSIZE(guid));
        wchar_t token[33]{};
        size_t length = 0;
        for (const auto ch : guid) {
            if ((ch >= L'0' && ch <= L'9') || (ch >= L'A' && ch <= L'F'))
                token[length++] = ch >= L'A' ? ch + (L'a' - L'A') : ch;
            else if (ch >= L'a' && ch <= L'f') token[length++] = ch;
        }
        swprintf_s(map, L"Local\\Camplay.%s.frames.v1", token);
        swprintf_s(lock, L"Local\\Camplay.%s.frame-lock.v1", token);
    }
};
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
