#pragma once
#define NOMINMAX
#include <windows.h>
#include <array>
#include <atomic>
#include <cstdint>
#include <string>

namespace along_audio {
constexpr unsigned frames = 480;
using Chunk = std::array<float, frames * 2>;
static_assert(std::atomic<unsigned>::is_always_lock_free);
// One explicitly started player, one console reader. Positions count stereo frames.
// Wrap at 2^32 is intentional. Never wait for another process on the filter thread.
struct SourceRing {
    static constexpr unsigned capacity = 1u << 17;
    std::atomic<unsigned> written{}, consumed{}, player{}, dropped{}, detached{};
    std::atomic<ULONGLONG> heartbeat{};
    float audio[capacity][2]{};
    unsigned available() const { return written.load() - consumed.load(); }
    bool push(const float* l, const float* r, unsigned n) {
        unsigned pos = written.load(std::memory_order_relaxed);
        if (n > capacity || pos - consumed.load(std::memory_order_acquire) > capacity - n) {
            ++dropped;
            return false;
        }
        for (unsigned k = 0; k < n; ++k) {
            auto& pair = audio[(pos + k) & (capacity - 1)];
            pair[0] = l[k];
            pair[1] = r[k];
        }
        written.store(pos + n, std::memory_order_release);
        return true;
    }
    unsigned pop(Chunk& out, bool flush) {
        unsigned pos = consumed.load(std::memory_order_relaxed);
        unsigned n = written.load(std::memory_order_acquire) - pos;
        if (n > capacity || (n < frames && !flush)) return 0;
        if (n > frames) n = frames;
        for (unsigned k = 0; k < n; ++k) {
            const auto& pair = audio[(pos + k) & (capacity - 1)];
            out[k * 2] = pair[0];
            out[k * 2 + 1] = pair[1];
        }
        consumed.store(pos + n, std::memory_order_release);
        return n;
    }
};
inline bool validKey(PCWSTR key) {
    return key && wcslen(key) == 32 && wcsspn(key, L"0123456789abcdef") == 32;
}
inline std::wstring ringName(PCWSTR key) { return std::wstring(L"Local\\AlongDesk-Audio-") + key; }
}
