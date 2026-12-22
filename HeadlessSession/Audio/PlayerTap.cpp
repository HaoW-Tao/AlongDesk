// Stereo LADSPA filter for hosts which opt into the AlongDesk relay. ABI per
// https://www.ladspa.org/ladspa_sdk/ladspa.h.txt . No changes to the player binary.
#include "SourceRing.hpp"
#include <new>
using namespace along_audio;
namespace {
struct Hint { int flags; float low, high; };
struct Descriptor {
    unsigned long id;
    const char* label;
    int properties;
    const char *name, *author, *copyright;
    unsigned long count;
    const int* types;
    const char* const* names;
    const Hint* ranges;
    void* data;
    void* (*create)(const Descriptor*, unsigned long);
    void (*bind)(void*, unsigned long, float*);
    void (*activate)(void*);
    void (*process)(void*, unsigned long);
    void (*add)(void*, unsigned long);
    void (*gain)(void*, float);
    void (*deactivate)(void*);
    void (*dispose)(void*);
};
struct Tap {
    HANDLE mapping = nullptr;
    SourceRing* ring = nullptr;
    float* ports[4]{};
    ~Tap() {
        if (ring) UnmapViewOfFile(ring);
        if (mapping) CloseHandle(mapping);
    }
};
void* create(const Descriptor*, unsigned long rate) {
    wchar_t key[33]{};
    if (rate != 48000 || GetEnvironmentVariableW(L"ALONGDESK_AUDIO", key, 33) != 32 ||
        !validKey(key)) return nullptr;
    try {
        auto name = ringName(key);
        auto tap = new Tap;
        tap->mapping = OpenFileMappingW(FILE_MAP_WRITE, FALSE, name.c_str());
        if (tap->mapping)
            tap->ring = static_cast<SourceRing*>(MapViewOfFile(tap->mapping, FILE_MAP_WRITE, 0, 0, sizeof(SourceRing)));
        if (!tap->ring) { delete tap; return nullptr; }
        unsigned expected = 0;
        if (!tap->ring->player.compare_exchange_strong(expected, GetCurrentProcessId()) &&
            expected != GetCurrentProcessId()) { delete tap; return nullptr; }
        return tap;
    } catch (...) { return nullptr; }
}
void bind(void* p, unsigned long i, float* samples) {
    if (i < 4) static_cast<Tap*>(p)->ports[i] = samples;
}
void process(void* p, unsigned long n) {
    auto& tap = *static_cast<Tap*>(p);
    auto& ring = *tap.ring;
    auto& b = tap.ports;
    if (ring.detached || GetTickCount64() - ring.heartbeat.load() > 1500) {
        ring.detached = 1;
        for (int c = 0; c < 2; ++c)
            if (b[c] != b[c+2]) memcpy(b[c+2], b[c], n * sizeof(float));
        return;
    }
    ring.push(b[0], b[1], n);
    // Keep the player's Windows audio session and clock. Avoid simultaneous direct output.
    memset(b[2], 0, n * sizeof(float));
    memset(b[3], 0, n * sizeof(float));
}
void dispose(void* p) { delete static_cast<Tap*>(p); }
const int kinds[]{9, 9, 10, 10};
const char* names[]{"Left", "Right", "Left out", "Right out"};
const Hint ranges[4]{};
const Descriptor descriptor{57123, "alongdesk", 0, "AlongDesk PCM relay", "AlongDesk", "GPL-3.0", 4,
    kinds, names, ranges, nullptr, create, bind, nullptr, process, nullptr, nullptr, nullptr, dispose};
}
extern "C" __declspec(dllexport) const Descriptor* ladspa_descriptor(unsigned long i) {
    return i == 0 ? &descriptor : nullptr;
}
