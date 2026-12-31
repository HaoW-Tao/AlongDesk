// User-mode player host + session-0 renderer. Only the user host starts a player.
// The renderer accepts fixed-size stereo blocks, never executable paths or commands.
#include "SourceRing.hpp"
#include "../../native/StandardApplication.h"
#pragma comment(lib, "user32.lib")
#include <map>
#include <mutex>
#include "FullMute.hpp"
#include <sddl.h>
#include <timeapi.h>
#include <avrt.h>
#pragma comment(lib, "avrt.lib")
#include <cmath>
#include <cstdio>
#include <algorithm>
#include <new>
#include <stdexcept>

namespace {
using namespace along_audio;
void check(HRESULT h) { if (FAILED(h)) throw h; }
void require(bool value) { if (!value) throw E_INVALIDARG; }
void win(BOOL value) { if (!value) throw HRESULT_FROM_WIN32(GetLastError()); }
DWORD login() {
    DWORD id = MAXDWORD;
    win(ProcessIdToSessionId(GetCurrentProcessId(), &id));
    return id;
}
struct Handle {
    HANDLE h = nullptr;
    ~Handle() { if (h && h != INVALID_HANDLE_VALUE) CloseHandle(h); }
    Handle() = default;
    Handle(const Handle&) = delete;
};
ComPtr<IMMDevice> output() {
    ComPtr<IMMDeviceEnumerator> devices;
    check(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&devices)));
    ComPtr<IMMDevice> d;
    check(devices->GetDefaultAudioEndpoint(eRender, eConsole, &d));
    return d;
}
struct Hello {
    unsigned protocol = 1;
    wchar_t endpoint[512]{};
    void fill(IMMDevice* device) {
        LPWSTR p = nullptr;
        check(device->GetId(&p));
        bool fits = p && wcslen(p) < std::size(endpoint);
        if (fits) wcscpy_s(endpoint, p);
        CoTaskMemFree(p);
        require(fits);
    }
};
struct Packet { unsigned serial{}; unsigned n{}; Chunk data{}; };
struct Status { unsigned accepted{}, underflows{}; };
struct AudioScheduling {
    DWORD index{};
    HANDLE mm=AvSetMmThreadCharacteristicsW(L"Audio",&index);
    ~AudioScheduling(){if(mm)AvRevertMmThreadCharacteristics(mm);}
};
struct Pipe : Handle {
    Handle done;
    Pipe() {
        done.h = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        win(done.h != nullptr);
    }
    template<class F> void transfer(F begin, DWORD expected, DWORD timeout, bool opening = false) {
        OVERLAPPED operation{};
        operation.hEvent = done.h;
        win(ResetEvent(done.h));
        DWORD bytes = 0;
        if (!begin(&operation, &bytes)) {
            const auto error = GetLastError();
            if (opening && error == ERROR_PIPE_CONNECTED) return;
            if (error != ERROR_IO_PENDING) throw HRESULT_FROM_WIN32(error);
            if (!GetOverlappedResultEx(h, &operation, &bytes, timeout, FALSE)) {
                const auto code = GetLastError();
                CancelIoEx(h, &operation);
                GetOverlappedResult(h, &operation, &bytes, TRUE);
                throw HRESULT_FROM_WIN32(code);
            }
        }
        if (!opening) require(bytes == expected);
    }
    static std::wstring name(PCWSTR key) { return std::wstring(LR"(\\.\pipe\AlongDeskRender-)") + key; }
    void serve(PCWSTR key) {
        auto path = name(key);
        // The S4U task uses the same account in Session 0. Only a high-integrity
        // client with that SID can open the duplex pipe for writing.
        SE_TOKEN_USER user{};
        DWORD bytes = 0;
        win(GetTokenInformation(GetCurrentProcessToken(), TokenUser, &user, sizeof(user), &bytes));
        LPWSTR sid = nullptr;
        win(ConvertSidToStringSidW(user.User.Sid, &sid));
        auto acl = std::wstring(L"D:P(A;;GA;;;") + sid + L")S:(ML;;NW;;;HI)";
        LocalFree(sid);
        PSECURITY_DESCRIPTOR descriptor = nullptr;
        win(ConvertStringSecurityDescriptorToSecurityDescriptorW(
            acl.c_str(), SDDL_REVISION_1, &descriptor, nullptr));
        SECURITY_ATTRIBUTES sa{sizeof(sa), descriptor, FALSE};
        h = CreateNamedPipeW(path.c_str(), PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE | FILE_FLAG_OVERLAPPED,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1, 8192, 8192, 0, &sa);
        DWORD error = GetLastError();
        LocalFree(descriptor);
        if (h == INVALID_HANDLE_VALUE) throw HRESULT_FROM_WIN32(error);
        puts("waiting for renderer"); fflush(stdout);
        transfer([&](OVERLAPPED* op, DWORD*) {return ConnectNamedPipe(h, op);}, 0, 45000, true);
        ULONG peer = MAXDWORD;
        win(GetNamedPipeClientSessionId(h, &peer));
        require(peer == 0);
    }
    void connect(PCWSTR key, DWORD pid) {
        auto path = name(key);
        h = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                        SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION | FILE_FLAG_OVERLAPPED, nullptr);
        win(h != INVALID_HANDLE_VALUE);
        ULONG session = 0, server = 0;
        win(GetNamedPipeServerSessionId(h, &session));
        win(GetNamedPipeServerProcessId(h, &server));
        require(server == pid && session && session != MAXDWORD && session == WTSGetActiveConsoleSessionId());
    }
    template<typename T> void write(const T& value) {
        transfer([&](OVERLAPPED* op, DWORD* n){return WriteFile(h,&value,sizeof(T),n,op);},sizeof(T),2500);
    }
    template<typename T> void read(T& value, unsigned timeout = 2500) {
        transfer([&](OVERLAPPED* op, DWORD* n){return ReadFile(h,&value,sizeof(T),n,op);},sizeof(T),timeout);
    }
};
struct Output {
    Handle next;
    ComPtr<IAudioClient> client;
    ComPtr<IAudioRenderClient> render;
    Status status;
    LARGE_INTEGER tick{}, frequency{};
    explicit Output(IMMDevice* device) {
        check(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, &client));
        GUID id{};
        check(CoCreateGuid(&id));
        WAVEFORMATEX format{WAVE_FORMAT_IEEE_FLOAT, 2, 48000, 384000, 8, 32, 0};
        next.h = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        win(next.h != nullptr);
        check(client->Initialize(AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_NOPERSIST | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
            0, 0, &format, &id));
        check(client->SetEventHandle(next.h));
        check(client->GetService(IID_PPV_ARGS(&render)));
        UINT capacity=0;
        check(client->GetBufferSize(&capacity));
        require(capacity>=frames);
        QueryPerformanceFrequency(&frequency);
    }
    void push(const Packet& packet) {
        require(packet.serial==status.accepted && packet.n && packet.n<=frames);
        for(float v:packet.data)require(std::isfinite(v) && std::abs(v)<=1.f);
        LARGE_INTEGER now;
        QueryPerformanceCounter(&now);
        if(tick.QuadPart && (now.QuadPart-tick.QuadPart)*100 >= frequency.QuadPart)
            ++status.underflows;
        BYTE* dst = nullptr;
        check(render->GetBuffer(frames, &dst));
        memcpy(dst, packet.data.data(), sizeof(Chunk));
        check(render->ReleaseBuffer(frames, 0));
        if(++status.accepted==1)check(client->Start());
        // Request the next block when the engine has taken this one.
        UINT queued;
        do {
            require(WaitForSingleObject(next.h,1200)==WAIT_OBJECT_0);
            check(client->GetCurrentPadding(&queued));
        } while(queued);
        QueryPerformanceCounter(&tick);
    }
    ~Output() { if(status.accepted)client->Stop(); }
};
void receive(PCWSTR key, DWORD sender) {
    require(login() == 0 && sender != 0);
    Pipe pipe;
    pipe.connect(key, sender);
    auto device = output();
    Output audio(device.Get());
    Hello hello;
    hello.fill(device.Get());
    pipe.write(hello);
    AudioScheduling scheduling;
    for (;;) {
        Packet packet;
        pipe.read(packet, audio.status.accepted ? 3000 : 16000);
        if (!packet.n) {
            require(packet.serial == audio.status.accepted);
            pipe.write(audio.status);
            DWORD done = 0;
            pipe.read(done);
            return;
        }
        audio.push(packet);
        pipe.write(audio.status);
    }
}
// The Audio service may block client calls while Windows switches the primary
// login. Only read the mixer once at attachment. No COM calls on the PCM path.
using Pair = std::array<float,2>;
struct LevelEvents final : IAudioSessionEvents {
    std::atomic<ULONG> refs{1};
    std::atomic<float> level{0};
    std::atomic<Pair> balance{Pair{}};
    std::atomic<bool> disconnected{false};
    std::atomic<unsigned> updates{};
    STDMETHODIMP QueryInterface(REFIID iid, void** object) override {
        if (!object) return E_POINTER;
        *object = nullptr;
        if (iid != IID_IUnknown && iid != __uuidof(IAudioSessionEvents)) return E_NOINTERFACE;
        *object = static_cast<IAudioSessionEvents*>(this);
        AddRef(); return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs; }
    STDMETHODIMP_(ULONG) Release() override { auto n = --refs; if (!n) delete this; return n; }
    STDMETHODIMP OnSimpleVolumeChanged(float v, BOOL muted, LPCGUID) override {
        level = !muted && v >= 0 && v <= 1 ? v : 0.f;
        ++updates;
        return S_OK;
    }
    STDMETHODIMP OnChannelVolumeChanged(DWORD count, float* values, DWORD, LPCGUID) override {
        balance.store(count == 2 && values ? Pair{values[0], values[1]} : Pair{});
        ++updates;
        return S_OK;
    }
    STDMETHODIMP OnDisplayNameChanged(LPCWSTR, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnIconPathChanged(LPCWSTR, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnGroupingParamChanged(LPCGUID, LPCGUID) override { return S_OK; }
    STDMETHODIMP OnStateChanged(AudioSessionState) override { return S_OK; }
    STDMETHODIMP OnSessionDisconnected(AudioSessionDisconnectReason) override {
        disconnected = true;
        return S_OK;
    }
};
struct Setting {
    ComPtr<IAudioSessionManager2> api;
    ComPtr<ISimpleAudioVolume> volume;
    ComPtr<IChannelAudioVolume> balance;
    ComPtr<IAudioSessionControl2> control;
    ComPtr<LevelEvents> events;
    ~Setting() {
        if (control && events) control->UnregisterAudioSessionNotification(events.Get());
    }
    explicit Setting(IMMDevice* d) {
        check(d->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr, &api));
    }
    bool identify(DWORD pid, DWORD session) {
        ComPtr<IAudioSessionEnumerator> list;
        check(api->GetSessionEnumerator(&list));
        int count = 0;
        check(list->GetCount(&count));
        ComPtr<IAudioSessionControl2> selected;
        for (int k = 0; k < count; ++k) {
            ComPtr<IAudioSessionControl> raw;
            ComPtr<IAudioSessionControl2> item;
            DWORD owner = 0;
            AudioSessionState state{};
            if (FAILED(list->GetSession(k, &raw)) || FAILED(raw.As(&item)) ||
                !matchesDesktop(item.Get(), session, &owner) || owner != pid ||
                FAILED(item->GetState(&state)) || state != AudioSessionStateActive) continue;
            if (selected) throw HRESULT_FROM_WIN32(ERROR_DUP_NAME);
            selected = item;
        }
        if (!selected) return false;
        check(selected.As(&volume));
        check(selected.As(&balance));
        events.Attach(new LevelEvents);
        check(selected->RegisterAudioSessionNotification(events.Get()));
        control = selected;
        for (int attempt = 0; attempt < 8; ++attempt) {
            const unsigned version = events->updates;
            BOOL muted = TRUE;
            float v = 0;
            Pair values{};
            check(volume->GetMute(&muted));
            check(volume->GetMasterVolume(&v));
            check(balance->GetAllVolumes(2, values.data()));
            events->level = !muted && v >= 0 && v <= 1 ? v : 0.f;
            events->balance.store(values);
            if (events->updates == version) return true;
        }
        throw HRESULT_FROM_WIN32(ERROR_RETRY);
    }
    Pair read() {
        if (events->disconnected) throw AUDCLNT_E_DEVICE_INVALIDATED;
        const float v = events->level;
        auto gains = events->balance.load();
        for (auto& g : gains) g = g >= 0 && g <= 1 ? v*g : 0.f;
        return gains;
    }
};
struct RingMap : Handle {
    SourceRing* ring = nullptr;
    explicit RingMap(PCWSTR key) {
        h = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(SourceRing), ringName(key).c_str());
        if (!h) throw HRESULT_FROM_WIN32(GetLastError());
        require(GetLastError() != ERROR_ALREADY_EXISTS);
        auto p = MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(SourceRing));
        if (!p) throw HRESULT_FROM_WIN32(GetLastError());
        ring = new (p) SourceRing;
        ring->heartbeat = GetTickCount64();
    }
    ~RingMap() { if (ring) { ring->detached = 1; UnmapViewOfFile(ring); } }
};
std::wstring quote(PCWSTR path) {
    require(path && !wcschr(path, L'"') && GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES);
    return std::wstring(L"\"") + path + L"\"";
}
struct Player : Handle {
    DWORD pid = 0;
    Player(PCWSTR key, PCWSTR exe, PCWSTR file) {
        wchar_t here[32768]{};
        const DWORD n = GetModuleFileNameW(nullptr, here, ARRAYSIZE(here));
        require(n && n < ARRAYSIZE(here));
        std::wstring cwd(here);
        cwd.resize(cwd.find_last_of(L'\\'));
        auto cmd = quote(exe) + L" -hide_banner -loglevel error -nodisp -autoexit -nostats "
            L"-af aformat=sample_rates=48000:sample_fmts=fltp:channel_layouts=stereo,"
            L"ladspa=file=./AlongDeskTap.dll:plugin=alongdesk -i " + quote(file);
        win(SetEnvironmentVariableW(L"ALONGDESK_AUDIO", key));
        win(SetEnvironmentVariableW(L"SDL_AUDIODRIVER", L"wasapi"));
        STARTUPINFOW info{sizeof(info)};
        PROCESS_INFORMATION proc{};
        auto environment = GetEnvironmentStringsW();
        win(environment != nullptr);
        DWORD result = startStandardApplication(exe, cmd.data(), cwd.c_str(), environment,
            CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT, info, proc);
        FreeEnvironmentStringsW(environment);
        check(HRESULT_FROM_WIN32(result));
        CloseHandle(proc.hThread);
        h = proc.hProcess;
        pid = proc.dwProcessId;
    }
    bool exited() const { return WaitForSingleObject(h, 0) == WAIT_OBJECT_0; }
    ~Player() { if (!exited()) TerminateProcess(h, 1); }
};
void send(PCWSTR key, PCWSTR exe, PCWSTR file) {
    auto session = login();
    require(session && session != MAXDWORD && session == WTSGetActiveConsoleSessionId());
    Pipe pipe;
    pipe.serve(key);
    auto device = output();
    Hello expected, peer;
    expected.fill(device.Get());
    pipe.read(peer, 10000);
    require(peer.protocol == expected.protocol && !wcsncmp(expected.endpoint, peer.endpoint, std::size(peer.endpoint)));
    Setting settings(device.Get());
    RingMap memory(key);
    auto& input = *memory.ring;
    Player player(key, exe, file);
    auto until = GetTickCount64()+9000;
    while (!input.available() || !settings.identify(player.pid, session)) {
        input.heartbeat = GetTickCount64();
        if (player.exited() || GetTickCount64() > until) throw HRESULT_FROM_WIN32(ERROR_NOT_READY);
        Sleep(5);
    }
    require(input.player == player.pid);
    printf("ready login=%lu pid=%lu receiver=0 rate=48000 sameDevice=1\n", session, player.pid);
    fflush(stdout);
    Status status;
    unsigned starved = 0;
    auto gains = settings.read();
    LARGE_INTEGER frequency{}, previous{};
    QueryPerformanceFrequency(&frequency);
    QueryPerformanceCounter(&previous);
    LONGLONG maxInterval = 0;
    unsigned tail = 0;
    AudioScheduling scheduling;
    while (true) {
        input.heartbeat = GetTickCount64();
        require(!input.detached && session == WTSGetActiveConsoleSessionId());
        const bool finished = player.exited();
        Packet packet;
        packet.serial = status.accepted;
        if (!finished) gains = settings.read();
        packet.n = input.pop(packet.data, finished);
        if (!packet.n && !finished) {
            ++tail;
            packet.n = frames;
        } else if (packet.n) {
            starved += tail;
            tail = 0;
        }
        for (unsigned i=0; i<packet.n*2; ++i) {
            float v = packet.data[i]*gains[i%2];
            packet.data[i] = std::isfinite(v) ? std::clamp(v,-1.f,1.f) : 0.f;
        }
        pipe.write(packet);
        pipe.read(status);
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        if (packet.n) maxInterval = std::max(maxInterval, now.QuadPart - previous.QuadPart);
        previous = now;
        if (!packet.n) { pipe.write(DWORD{1}); break; }
        require(status.accepted == packet.serial+1);
    }
    DWORD exitCode = 1;
    win(GetExitCodeProcess(player.h, &exitCode));
    printf("exit=%lu packets=%u starved=%u dropped=%u underflows=%u tailPadding=%u updates=%u longestMs=%.3f\n",
           exitCode,status.accepted,starved,input.dropped.load(),status.underflows,tail,
           settings.events->updates.load(),1000.*maxInterval/frequency.QuadPart);
    if (exitCode || input.dropped) throw E_FAIL;
}
}
int wmain(int argc, wchar_t** argv) {
    if (argc < 4 || !validKey(argv[2])) return 2;
    if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) return 3;
    timeBeginPeriod(1);
    int code = 0;
    try {
        if (argc == 4 && !wcscmp(argv[1], L"receive")) receive(argv[2], wcstoul(argv[3], nullptr, 10));
        else if (argc == 5 && !wcscmp(argv[1], L"play")) send(argv[2], argv[3], argv[4]);
        else code = 2;
    } catch(HRESULT h) { fprintf(stderr, "AudioRelay error 0x%08lx\n", h); code = 4; }
    catch (...) { code = 5; }
    timeEndPeriod(1);
    CoUninitialize();
    return code;
}
