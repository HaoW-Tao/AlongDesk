#include "Device.h"
using namespace sa;

struct Player {
    Handle wake{CreateEventW(nullptr, FALSE, FALSE, nullptr)};
    Handle stop{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    Handle started{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    std::thread worker;
    std::atomic<HRESULT> status{E_PENDING};
    std::wstring id, label;
    GUID group{};
    ComPtr<ISimpleAudioVolume> mixer;

    void play(bool muted) {
        auto device = endpoint(id.c_str());
        ComPtr<IAudioClient> client;
        check(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, &client));
        WAVEFORMATEX* p = nullptr;
        check(client->GetMixFormat(&p));
        std::unique_ptr<WAVEFORMATEX, decltype(&CoTaskMemFree)> fmt(p, CoTaskMemFree);
        check(client->Initialize(AUDCLNT_SHAREMODE_SHARED,
                                 AUDCLNT_STREAMFLAGS_NOPERSIST | AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 0, 0, p,
                                 &group));
        check(client->SetEventHandle(wake));
        UINT size = 0;
        check(client->GetBufferSize(&size));
        ComPtr<IAudioRenderClient> render;
        check(client->GetService(IID_PPV_ARGS(&render)));
        if (!label.empty()) {
            ComPtr<IAudioSessionControl> session;
            check(client->GetService(IID_PPV_ARGS(&session)));
            check(session->SetDisplayName(label.c_str(), nullptr));
            check(client->GetService(IID_PPV_ARGS(&mixer)));
            check(mixer->SetMute(muted, nullptr));
        }
        auto fill = [&] {
            UINT pad = 0;
            check(client->GetCurrentPadding(&pad));
            if (pad >= size)
                return;
            BYTE* data = nullptr;
            check(render->GetBuffer(size - pad, &data));
            memset(data, 0, size_t(size - pad) * p->nBlockAlign);
            check(render->ReleaseBuffer(size - pad, 0));
        };
        fill();
        check(client->Start());
        status = S_OK;
        SetEvent(started);
        HANDLE events[]{stop, wake};
        while (WaitForMultipleObjects(2, events, FALSE, INFINITE) == WAIT_OBJECT_0 + 1)
            fill();
        client->Stop();
    }
    virtual void ended() {}
    HRESULT start(PCWSTR device, PCWSTR name, bool muted, DWORD timeout = INFINITE) {
        if (!wake || !stop || !started)
            return E_OUTOFMEMORY;
        id = deviceId(device);
        if (name)
            label = name;
        check(CoCreateGuid(&group));
        worker = std::thread([this, muted] {
            auto hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            if (SUCCEEDED(hr)) {
                try {
                    play(muted);
                } catch (...) {
                    status = failure();
                }
                CoUninitialize();
            } else
                status = hr;
            ended();
            SetEvent(started);
        });
        if (WaitForSingleObject(started, timeout) != WAIT_OBJECT_0)
            return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        return status.load();
    }
    void join() {
        if (worker.joinable()) {
            SetEvent(stop);
            worker.join();
        }
    }
    virtual ~Player() { join(); }
};

struct SA_Receiver final : Player {
    View view;
    DWORD pid = GetCurrentProcessId();
    bool owner = false;
    void ended() override {
        if (owner && view.header->broker == pid) {
            view.header->ready = 0;
            view.header->broker = 0;
        }
    }
    ~SA_Receiver() override {
        join();
        ended();
    }
};
struct SA_Mixer final : Player {
    ~SA_Mixer() override { join(); }
};

HRESULT WINAPI SA_StartReceiver(LPCWSTR id, DWORD timeout, SA_Receiver** result) {
    if (!result)
        return E_POINTER;
    *result = nullptr;
    try {
        if (self() != 0)
            return E_ACCESSDENIED;
        auto r = std::make_unique<SA_Receiver>();
        if (!r->view.open(true))
            return HRESULT_FROM_WIN32(ERROR_NOT_READY);
        auto h = r->view.header;
        if (h->abi != version || GetTickCount64() - h->heartbeat > 1500)
            return HRESULT_FROM_WIN32(ERROR_NOT_READY);
        if (InterlockedCompareExchange(reinterpret_cast<volatile LONG*>(&h->broker), r->pid, 0))
            return HRESULT_FROM_WIN32(ERROR_BUSY);
        r->owner = true;
        h->ready = 0;
        auto start = GetTickCount64();
        check(r->start(id, nullptr, false, timeout));
        while (!h->ready) {
            check(r->status.load());
            if (GetTickCount64() - start >= timeout)
                return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
            Sleep(5);
        }
        *result = r.release();
        return S_OK;
    } catch (...) {
        return failure();
    }
}
void WINAPI SA_StopReceiver(SA_Receiver* r) {
    delete r;
}

HRESULT WINAPI SA_StartMixer(LPCWSTR id, LPCWSTR label, BOOL muted, SA_Mixer** result) {
    if (!result)
        return E_POINTER;
    *result = nullptr;
    if (!label || !*label)
        return E_INVALIDARG;
    try {
        auto m = std::make_unique<SA_Mixer>();
        check(m->start(id, label, !!muted));
        *result = m.release();
        return S_OK;
    } catch (...) {
        return failure();
    }
}
HRESULT WINAPI SA_ReadMixer(SA_Mixer* m, float* volume, BOOL* mute) {
    if (!m || !volume || !mute)
        return E_POINTER;
    auto hr = m->status.load();
    if (SUCCEEDED(hr))
        hr = m->mixer->GetMasterVolume(volume);
    return SUCCEEDED(hr) ? m->mixer->GetMute(mute) : hr;
}
void WINAPI SA_StopMixer(SA_Mixer* m) {
    delete m;
}
