#pragma once
#include <windows.h>
#include <mmdeviceapi.h>
#include <audiopolicy.h>
#include <wrl/client.h>
#include <atomic>
#include <set>
#include <string>
#include <thread>
#include <vector>
#include <memory>

namespace along_audio {
using Microsoft::WRL::ComPtr;

inline bool matchesDesktop(IAudioSessionControl2* session, DWORD login, DWORD* owner = nullptr) {
    DWORD pid = 0, sid = MAXDWORD;
    if (!login || login == MAXDWORD || session->IsSystemSoundsSession() != S_FALSE ||
        session->GetProcessId(&pid) != S_OK || !pid ||
        !ProcessIdToSessionId(pid, &sid) || sid != login) return false;
    if (owner) *owner = pid;
    return true;
}

// Enumerate after registration as required by IAudioSessionManager2. Notifications
// wake the owner MTA. Never block the Audio service callback on another COM call.
struct Wake final : IAudioSessionNotification {
    std::atomic<ULONG> refs{1};
    HANDLE event = nullptr;
    explicit Wake(HANDLE original = nullptr) {
        if (!original) event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        else if (!DuplicateHandle(GetCurrentProcess(), original, GetCurrentProcess(), &event, 0, FALSE,
                                  DUPLICATE_SAME_ACCESS)) event = nullptr;
    }
    ~Wake() { if (event) CloseHandle(event); }
    STDMETHODIMP QueryInterface(REFIID iid, void** object) override {
        if (!object) return E_POINTER;
        *object = nullptr;
        if (iid != IID_IUnknown && iid != __uuidof(IAudioSessionNotification)) return E_NOINTERFACE;
        *object = static_cast<IAudioSessionNotification*>(this);
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs; }
    STDMETHODIMP_(ULONG) Release() override { auto n = --refs; if (!n) delete this; return n; }
    STDMETHODIMP OnSessionCreated(IAudioSessionControl*) override { SetEvent(event); return S_OK; }
};

class FullMute {
    struct Watch {
        ComPtr<IAudioSessionManager2> manager;
        ComPtr<Wake> callback;
        ~Watch() { if (callback) manager->UnregisterSessionNotification(callback.Get()); }
    };
    DWORD login;
    HANDLE stop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HANDLE ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    std::thread worker;
    std::set<std::wstring> seen;
    std::atomic<bool> active{false};
    // One application may own several independent mixer entries. Never use a process
    // name, app identity or saved session identifier as the per-instance mute key.
    void scan(IAudioSessionManager2* manager, std::set<std::wstring>& present) {
        ComPtr<IAudioSessionEnumerator> list;
        int count = 0;
        if (FAILED(manager->GetSessionEnumerator(&list)) || FAILED(list->GetCount(&count))) return;
        for (int i = 0; i < count; ++i) {
            ComPtr<IAudioSessionControl> raw;
            ComPtr<IAudioSessionControl2> session;
            if (FAILED(list->GetSession(i, &raw)) || FAILED(raw.As(&session)) ||
                !matchesDesktop(session.Get(), login)) continue;
            LPWSTR key = nullptr;
            if (FAILED(session->GetSessionInstanceIdentifier(&key)) || !key) continue;
            std::wstring id(key);
            CoTaskMemFree(key);
            if (id.empty()) continue;
            present.insert(id);
            if (seen.contains(id)) continue;
            ComPtr<ISimpleAudioVolume> volume;
            BOOL muted = FALSE;
            if (FAILED(session.As(&volume)) || FAILED(volume->GetMute(&muted))) continue;
            if (!muted) {
                if (login == WTSGetActiveConsoleSessionId() || !matchesDesktop(session.Get(), login)) return;
                if (FAILED(volume->SetMute(TRUE, nullptr))) continue;
                ++changed;
            }
            seen.insert(id);
            ++observed;
        }
    }
    void loop() {
        ComPtr<Wake> wake;
        wake.Attach(new Wake);
        if (!wake->event) return;
        ComPtr<IMMDeviceEnumerator> devices;
        if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&devices)))) return;
        std::vector<std::unique_ptr<Watch>> watches;
        HANDLE events[]{stop, wake->event};
        ULONGLONG nextRefresh = 0;
        while (login != WTSGetActiveConsoleSessionId() && WaitForSingleObject(stop, 0) == WAIT_TIMEOUT) {
            if (GetTickCount64() >= nextRefresh) {
                ComPtr<IMMDeviceCollection> outputs;
                UINT count = 0;
                if (SUCCEEDED(devices->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &outputs))
                    && SUCCEEDED(outputs->GetCount(&count))) {
                    std::vector<std::unique_ptr<Watch>> fresh;
                    for (UINT i = 0; i < count; ++i) {
                        ComPtr<IMMDevice> device;
                        auto item = std::make_unique<Watch>();
                        if (FAILED(outputs->Item(i, &device)) ||
                            FAILED(device->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr,
                                                  &item->manager))) continue;
                        ComPtr<Wake> callback;
                        callback.Attach(new Wake(wake->event));
                        if (callback->event && SUCCEEDED(item->manager->RegisterSessionNotification(callback.Get())))
                            item->callback = callback;
                        fresh.emplace_back(std::move(item));
                    }
                    watches.swap(fresh);
                }
                nextRefresh = GetTickCount64() + 2500;
            }
            std::set<std::wstring> present;
            for (auto& w : watches) scan(w->manager.Get(), present);
            // Preserve user overrides across transient failures or device reconnection.
            if (seen.size() > 4096 && !present.empty())
                std::erase_if(seen, [&](const auto& key){return !present.contains(key);});
            active = !watches.empty();
            SetEvent(ready);
            if (WaitForMultipleObjects(2, events, FALSE, 250) == WAIT_OBJECT_0) break;
        }
    }
public:
    std::atomic<UINT> observed{}, changed{};
    explicit FullMute(DWORD session) : login(session) {}
    FullMute(const FullMute&) = delete;
    bool start() {
        DWORD own = 0;
        if (!ready || !stop || worker.joinable() || !login || login == WTSGetActiveConsoleSessionId() ||
            !ProcessIdToSessionId(GetCurrentProcessId(), &own) || own != login) return false;
        worker = std::thread([this]() {
            if (SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) {
                try { loop(); } catch (...) {}
                CoUninitialize();
            }
            active = false;
            SetEvent(ready);
        });
        return WaitForSingleObject(ready, 3000) == WAIT_OBJECT_0 && active;
    }
    ~FullMute() {
        if (worker.joinable()) { SetEvent(stop); worker.join(); }
        if (stop) CloseHandle(stop);
        if (ready) CloseHandle(ready);
    }
};
}
