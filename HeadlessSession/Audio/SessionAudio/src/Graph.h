#pragma once
#include "Control.h"
#include <algorithm>
#include <atomic>
#include <evntprov.h>
#include <memory>

namespace sa {
inline REGHANDLE events{};
struct Lane;
inline std::atomic<Lane*> first{};
inline std::atomic<unsigned> readers{};
inline SRWLOCK edits = SRWLOCK_INIT;
inline std::atomic<ULONGLONG> receiverTick{};
inline std::atomic<DWORD> receiverRate{}, receiverChannels{};

// One SPSC ring per actual APO. Allocate while locking the graph, never in APOProcess.
// No prefill. Each callback consumes whatever has already arrived.
struct Lane {
    std::atomic<Lane*> next{};
    GUID key{};
    unsigned rate{}, channels{}, capacity{};
    struct Block {
        ULONGLONG tick;
        unsigned frames;
        size_t slot;
        DWORD broker;
    };
    Block blocks[3]{};
    std::unique_ptr<float[]> samples;
    std::atomic<unsigned> head{}, tail{};
    unsigned offset{};
    bool linked = false;
    bool attach(GUID stream, unsigned hz, unsigned width, unsigned frames) {
        if (!frames || !width || width > maxSpeakers || !hz)
            return false;
        samples.reset(new (std::nothrow) float[size_t(frames) * width * 3]());
        if (!samples)
            return false;
        key = stream;
        rate = hz;
        channels = width;
        capacity = frames;
        offset = head = tail = 0;
        AcquireSRWLockExclusive(&edits);
        next.store(first.load());
        first.store(this);
        linked = true;
        ReleaseSRWLockExclusive(&edits);
        return true;
    }
    void detach() {
        if (!linked)
            return;
        AcquireSRWLockExclusive(&edits);
        auto p = &first;
        while (p->load() != this)
            p = &p->load()->next;
        p->store(next.load());
        while (readers.load())
            SwitchToThread();
        linked = false;
        ReleaseSRWLockExclusive(&edits);
        samples.reset();
    }
    ~Lane() { detach(); }
    float* data(unsigned i) { return samples.get() + size_t(i) * capacity * channels; }
    void push(const float* buffer, unsigned frames, ULONGLONG tick, size_t slot, DWORD broker) noexcept {
        auto w = head.load(std::memory_order_relaxed);
        auto after = (w + 1) % 3;
        if (after == tail.load(std::memory_order_acquire) || frames > capacity)
            return;
        blocks[w] = {tick, frames, slot, broker};
        size_t bytes = size_t(frames) * channels * sizeof(float);
        if (buffer)
            memcpy(data(w), buffer, bytes);
        else
            memset(data(w), 0, bytes);
        head.store(after, std::memory_order_release);
    }
    bool mix(const View& view, float* out, unsigned frames, unsigned width, unsigned hz,
             ULONGLONG tick) noexcept {
        unsigned written = 0;
        auto r = tail.load(std::memory_order_relaxed);
        auto end = head.load(std::memory_order_acquire);
        while (r != end && written < frames) {
            auto& block = blocks[r];
            Route rule;
            if (block.broker == view.header->broker && block.slot < view.slots.size() &&
                view.slots[block.slot].load(key, rule) && rule.action == Action::relay && rate == hz &&
                (channels == width || channels == 1) && tick <= block.tick + 100) {
                auto n = std::min(frames - written, block.frames - offset);
                auto src = data(r) + size_t(offset) * channels;
                for (unsigned i = 0; i < n; ++i) {
                    for (unsigned ch = 0; ch < (channels == 1 ? std::min(2U, width) : width); ++ch)
                        out[size_t(written + i) * width + ch] +=
                            src[size_t(i) * channels + (channels == 1 ? 0 : ch)] * rule.gains[ch];
                }
                written += n;
                offset += n;
                if (offset < block.frames)
                    break;
            }
            offset = 0;
            r = (r + 1) % 3;
            tail.store(r, std::memory_order_release);
        }
        return written != 0;
    }
};

struct Graph {
    View view;
    GUID id{};
    Lane lane;
    size_t slot = SIZE_MAX;
    ULONGLONG pendingUntil = 0;
    void initialize() noexcept {
        if (EventActivityIdControl(EVENT_ACTIVITY_CTRL_GET_ID, &id) || id == GUID_NULL)
            return;
        try {
            if (!view.open(false))
                return;
        } catch (...) {
            return;
        }
        // Only newly opened streams can race their first AudioSrv event.
        // Never stall the render thread or delay already routed audio.
        if (view.header->abi == version && view.header->muteNew)
            pendingUntil = GetTickCount64() + 100;
        if (events && view.header->broker && !view.header->ready)
            EventWriteString(events, 4, 0, L"Stream");
    }
    void process(unsigned frames, APO_CONNECTION_PROPERTY& out, const View& control) noexcept {
        auto h = control.header;
        if (!h || h->abi != version || !lane.linked || !frames || frames > lane.capacity || !out.pBuffer)
            return;
        auto tick = GetTickCount64();
        if (tick - h->heartbeat > 1500)
            return;
        auto dst = reinterpret_cast<float*>(out.pBuffer);
        size_t count = size_t(frames) * lane.channels;
        Route route;
        if (h->broker && h->ready && h->receiver.load(id, route)) {
            receiverRate = lane.rate;
            receiverChannels = lane.channels;
            receiverTick = tick;
            if (out.u32BufferFlags != BUFFER_VALID)
                memset(dst, 0, count * sizeof(float));
            bool any = false;
            ++readers;
            for (auto p = first.load(); p; p = p->next.load())
                any |= p->mix(control, dst, frames, lane.channels, lane.rate, tick);
            --readers;
            if (any) {
                for (size_t k = 0; k < count; ++k)
                    dst[k] = std::clamp(dst[k], -1.f, 1.f);
                out.u32BufferFlags = BUFFER_VALID;
            }
            return;
        }
        if (slot >= control.slots.size() || !control.slots[slot].load(id, route)) {
            size_t end = std::min(control.slots.size(), size_t(h->highWater));
            for (slot = 0; slot < end; ++slot)
                if (control.slots[slot].load(id, route))
                    break;
            if (slot == end) {
                if (h->muteNew && tick < pendingUntil)
                    out.u32BufferFlags = BUFFER_SILENT;
                return;
            }
            pendingUntil = 0;
        }
        if (route.action == Action::scale) {
            if (route.gains[0] == 0)
                out.u32BufferFlags = BUFFER_SILENT;
            else if (out.u32BufferFlags == BUFFER_VALID)
                for (size_t k = 0; k < count; ++k)
                    dst[k] *= route.gains[0];
        } else if (route.action == Action::relay && h->broker && h->ready &&
                   tick - receiverTick.load() <= 100 && receiverRate == lane.rate &&
                   (receiverChannels == lane.channels || lane.channels == 1)) {
            lane.push(out.u32BufferFlags == BUFFER_VALID ? dst : nullptr, frames, tick, slot, h->broker);
            out.u32BufferFlags = BUFFER_SILENT;
        }
    }
};
} // namespace sa
