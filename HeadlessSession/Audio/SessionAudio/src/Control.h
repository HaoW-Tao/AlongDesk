#pragma once
#include <windows.h>
#include <shlobj.h>
#include <array>
#include <bit>
#include <cmath>
#include <cstring>
#include <string>
#include <span>
#include <limits>

namespace sa {
inline constexpr GUID provider{0xc9aec5f9, 0xb0f0, 0x4dfd, {0x88, 0xaf, 0xe3, 0xae, 0x72, 0x27, 0xc1, 0xa6}};
inline constexpr unsigned maxSpeakers = 32; // WAVEFORMATEXTENSIBLE speaker mask
inline constexpr DWORD version = 0x53410002;
enum class Action : DWORD { pass, relay, scale, receive };
struct Route {
    GUID key{};
    Action action{};
    std::array<float, maxSpeakers> gains{};
};
// A single host writes. The RT reader retries on the next audio block, never spins.
struct Slot {
    volatile LONG revision;
    volatile LONG words[sizeof(Route) / sizeof(LONG)];
    void store(const Route& r) noexcept {
        auto data = std::bit_cast<std::array<LONG, sizeof(Route) / 4>>(r);
        InterlockedIncrement(&revision);
        for (size_t i = 0; i < data.size(); ++i)
            words[i] = data[i];
        InterlockedIncrement(&revision);
    }
    bool load(REFGUID key, Route& r) const noexcept {
        auto v = revision;
        if ((v & 1) || !v || DWORD(words[0]) != key.Data1)
            return false;
        MemoryBarrier();
        std::array<LONG, sizeof(Route) / 4> data;
        for (size_t i = 0; i < data.size(); ++i)
            data[i] = words[i];
        MemoryBarrier();
        if (v != revision)
            return false;
        r = std::bit_cast<Route>(data);
        return r.key == key && key != GUID_NULL;
    }
};
struct Header {
    volatile ULONGLONG heartbeat;
    volatile DWORD abi, broker, ready;
    volatile DWORD muteNew;
    volatile LONG highWater;
    Slot receiver;
};
struct View {
    Header* header = nullptr;
    std::span<Slot> slots;
    View() = default;
    View(const View&) = delete;
    ~View() {
        if (header)
            UnmapViewOfFile(header);
    }
    bool open(bool write) {
        wchar_t root[MAX_PATH];
        if (FAILED(SHGetFolderPathW(nullptr, CSIDL_PROGRAM_FILES, nullptr, SHGFP_TYPE_CURRENT, root)))
            return false;
        HANDLE file = CreateFileW((std::wstring(root) + L"\\WindowsSessionAudio\\Control.bin").c_str(),
                                  GENERIC_READ | (write ? GENERIC_WRITE : 0),
                                  FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
                                  OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file == INVALID_HANDLE_VALUE)
            return false;
        LARGE_INTEGER size{};
        bool ok = GetFileSizeEx(file, &size) && size.QuadPart >= LONGLONG(sizeof(Header) + sizeof(Slot)) &&
                  (size.QuadPart - sizeof(Header)) / sizeof(Slot) <= LONG_MAX;
        HANDLE section =
            ok ? CreateFileMappingW(file, nullptr, write ? PAGE_READWRITE : PAGE_READONLY, 0, 0, nullptr)
               : nullptr;
        CloseHandle(file);
        if (!section)
            return false;
        header =
            static_cast<Header*>(MapViewOfFile(section, write ? FILE_MAP_WRITE : FILE_MAP_READ, 0, 0, 0));
        CloseHandle(section);
        if (!header)
            return false;
        slots = {reinterpret_cast<Slot*>(header + 1),
                 (size_t(size.QuadPart) - sizeof(Header)) / sizeof(Slot)};
        return true;
    }
};
inline bool validVolume(float v) {
    return std::isfinite(v) && v >= 0 && v <= 1;
}
inline Route scaled(REFGUID key, Action action, float level) {
    Route r{key, action};
    r.gains.fill(validVolume(level) ? level : 0);
    return r;
}
} // namespace sa
