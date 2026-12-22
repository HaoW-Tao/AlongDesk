#include "Device.h"
#include <evntrace.h>
#include <tdh.h>
#include <mutex>
#include <map>
#include <set>
using namespace sa;
namespace {
constexpr GUID service{0x3d2b6366, 0x47a4, 0x5e10, {0x69, 0x74, 0xe5, 0xf7, 0xde, 0x0d, 0x3f, 0x28}};
constexpr wchar_t logger[] = L"WindowsSessionAudio";

// AudioSrv reports the same stream GUID as the activity in the stream APO's
// Initialize call. A session instance can own several streams.
struct Event {
    EVENT_RECORD* record;
    template <class T> bool read(PCWSTR name, T& dest) const {
        PROPERTY_DATA_DESCRIPTOR prop{reinterpret_cast<ULONGLONG>(name), ULONG_MAX, 0};
        return !TdhGetProperty(record, 0, nullptr, 1, &prop, sizeof(dest), reinterpret_cast<PBYTE>(&dest));
    }
    std::wstring instance() const {
        PROPERTY_DATA_DESCRIPTOR prop{reinterpret_cast<ULONGLONG>(L"sessionInstanceId"), ULONG_MAX, 0};
        ULONG n = 0;
        if (TdhGetPropertySize(record, 0, nullptr, 1, &prop, &n) || !n || n % sizeof(wchar_t))
            return {};
        std::wstring value(n / 2 + 1, 0);
        if (TdhGetProperty(record, 0, nullptr, 1, &prop, n, reinterpret_cast<PBYTE>(value.data())))
            return {};
        value.resize(wcslen(value.c_str()));
        return value;
    }
};

struct Stream {
    GUID key;
    DWORD login, pid;
    std::wstring instance;
    size_t slot = SIZE_MAX;
    bool mapped = false;
    bool overflow = false;
};
struct GuidLess {
    bool operator()(const GUID& a, const GUID& b) const { return memcmp(&a, &b, sizeof(a)) < 0; }
};
using Gains = decltype(Route::gains);
using Levels = std::map<std::wstring, Gains>;
Levels mixer(const std::wstring& id, bool refresh) {
    Levels levels;
    auto device = endpoint(id.c_str());
    ComPtr<IAudioSessionManager2> manager;
    ComPtr<IAudioSessionEnumerator> list;
    check(device->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr, &manager));
    check(manager->GetSessionEnumerator(&list));
    int count = 0;
    check(list->GetCount(&count));
    for (int i = 0; i < count; ++i) {
        ComPtr<IAudioSessionControl> raw;
        ComPtr<IAudioSessionControl2> control;
        ComPtr<ISimpleAudioVolume> volume;
        if (FAILED(list->GetSession(i, &raw)) || FAILED(raw.As(&control)) || FAILED(raw.As(&volume)))
            continue;
        float level = 0;
        BOOL muted = TRUE;
        if (FAILED(volume->GetMasterVolume(&level)) || FAILED(volume->GetMute(&muted)))
            continue;
        // Ask AudioSrv to repeat StreamVolumeChange for streams predating this trace.
        if (refresh) {
            AudioSessionState state;
            if (SUCCEEDED(control->GetState(&state)) && state == AudioSessionStateActive)
                volume->SetMasterVolume(level, nullptr);
        }
        LPWSTR instance = nullptr;
        if (FAILED(control->GetSessionInstanceIdentifier(&instance)) || !instance)
            continue;
        std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> name(instance, CoTaskMemFree);
        Gains g;
        g.fill(1);
        ComPtr<IChannelAudioVolume> channels;
        UINT n = 0;
        if (SUCCEEDED(raw.As(&channels)) && SUCCEEDED(channels->GetChannelCount(&n)) && n && n <= g.size()) {
            if (FAILED(channels->GetAllVolumes(n, g.data())))
                continue;
            if (n == 1)
                g.fill(g[0]);
        }
        for (auto& v : g)
            v = muted || !validVolume(level) || !validVolume(v) ? 0.f : v * level;
        levels.emplace(instance, g);
    }
    return levels;
}
} // namespace
struct SA_Router {
    View view;
    Handle single, stop{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    TRACEHANDLE trace{}, reader = INVALID_PROCESSTRACE_HANDLE;
    struct Properties {
        EVENT_TRACE_PROPERTIES p{};
        WCHAR name[128]{};
    } props;
    std::thread consumer, pump;
    std::wstring id;
    DWORD console = self();
    std::mutex lock;
    std::map<DWORD, float> buses{{console, 1.f}};
    std::map<GUID, Stream, GuidLess> streams;
    std::set<GUID, GuidLess> effects;
    std::vector<BYTE> metadata;
    std::vector<size_t> free;
    GUID sink{};
    size_t next = 0;
    DWORD overflows = 0;
    std::atomic<DWORD> lost{}, eventsLost{};
    bool owns = false;
    Levels levels;
    bool dirty = true;

    void updateMute() {
        view.header->muteNew = std::any_of(buses.begin(), buses.end(), [this](const auto& item) {
            return item.first != console && item.second == 0;
        });
    }

    void release(Stream& s) {
        if (s.slot != SIZE_MAX) {
            view.slots[s.slot].store({});
            free.push_back(s.slot);
            s.slot = SIZE_MAX;
        }
        s.mapped = false;
        s.overflow = false;
    }
    void apply(Stream& s) {
        auto bus = buses.find(s.login);
        if (bus == buses.end()) {
            release(s);
            return;
        }
        Route route = scaled(s.key, Action::scale, bus->second);
        if (s.login == console) {
            auto it = levels.find(s.instance);
            if (it == levels.end()) {
                release(s);
                return;
            }
            route.action = Action::relay;
            for (unsigned c = 0; c < maxSpeakers; ++c)
                route.gains[c] *= it->second[c];
        }
        if (s.slot == SIZE_MAX) {
            if (!free.empty()) {
                s.slot = free.back();
                free.pop_back();
            } else if (next < view.slots.size())
                s.slot = next++;
            else {
                if (!s.overflow)
                    ++overflows;
                s.overflow = true;
                return;
            }
        }
        Route previous;
        auto& slot = view.slots[s.slot];
        if (!slot.load(s.key, previous) || previous.action != route.action || previous.gains != route.gains)
            slot.store(route);
        view.header->highWater = LONG(next);
        s.mapped = true;
        s.overflow = false;
    }
    void update() {
        auto snapshot = mixer(id, false);
        std::lock_guard guard(lock);
        levels.swap(snapshot);
        for (auto& [k, s] : streams)
            if (buses.contains(s.login))
                apply(s);
    }
    void track(const GUID& key, DWORD login, DWORD pid, std::wstring instance) {
        std::lock_guard guard(lock);
        auto [it, inserted] = streams.try_emplace(key, Stream{key, login, pid, std::move(instance)});
        auto& s = it->second;
        if (buses.contains(login)) {
            if (inserted || !s.mapped)
                apply(s);
            if (login == console)
                dirty = true;
        }
    }
    void event(Event ev) {
        auto& h = ev.record->EventHeader;
        auto map = view.header;
        if (h.ProviderId == provider) {
            if (!map->broker || map->ready || h.ActivityId == GUID_NULL)
                return;
            effects.insert(h.ActivityId);
        } else {
            ULONG bytes = ULONG(metadata.size());
            auto info = [&] { return reinterpret_cast<TRACE_EVENT_INFO*>(metadata.data()); };
            ULONG rc = TdhGetEventInformation(ev.record, 0, nullptr, info(), &bytes);
            if (rc == ERROR_INSUFFICIENT_BUFFER) {
                metadata.resize(bytes);
                rc = TdhGetEventInformation(ev.record, 0, nullptr, info(), &bytes);
            }
            if (rc || !info()->EventNameOffset)
                return;
            auto name = reinterpret_cast<PCWSTR>(metadata.data() + info()->EventNameOffset);
            if (!wcscmp(name, L"StreamDestroy")) {
                effects.erase(h.ActivityId);
                if (sink == h.ActivityId) {
                    sink = {};
                    map->ready = 0;
                    map->receiver.store({});
                }
                std::lock_guard guard(lock);
                auto it = streams.find(h.ActivityId);
                if (it != streams.end()) {
                    release(it->second);
                    streams.erase(it);
                    dirty = true;
                }
                return;
            }
            if (wcscmp(name, L"StreamVolumeChange"))
                return;
            DWORD pid = 0, login = 0;
            GUID key{};
            if (!ev.read(L"processId", pid) || !pid || !ev.read(L"StreamGUID", key) || key == GUID_NULL)
                return;
            auto instance = ev.instance();
            if (!instance.starts_with(id))
                return;
            if (pid == map->broker) {
                if (map->ready)
                    return;
                sink = key;
            } else {
                if (!ProcessIdToSessionId(pid, &login) || !login)
                    return;
                track(key, login, pid, std::move(instance));
                return;
            }
        }
        if (!map->ready && sink != GUID_NULL && effects.contains(sink)) {
            map->receiver.store(scaled(sink, Action::receive, 1));
            map->ready = 1;
            effects.clear();
        }
    }

    HRESULT start(PCWSTR device) {
        if (!console || !stop)
            return E_ACCESSDENIED;
        id = deviceId(device);
        single.h = CreateMutexW(nullptr, FALSE, L"Global\\WindowsSessionAudio.Router");
        if (!single.h)
            return HRESULT_FROM_WIN32(GetLastError());
        if (GetLastError() == ERROR_ALREADY_EXISTS)
            return HRESULT_FROM_WIN32(ERROR_BUSY);
        if (!view.open(true))
            return HRESULT_FROM_WIN32(ERROR_NOT_READY);
        auto map = view.header;
        owns = true;
        map->abi = 0;
        map->broker = 0;
        map->ready = 0;
        map->muteNew = 0;
        map->highWater = 0;
        map->receiver.store({});
        free.reserve(view.slots.size());
        for (auto& s : view.slots)
            s.store({});
        map->heartbeat = GetTickCount64();
        map->abi = version;
        auto& p = props.p;
        p.Wnode.BufferSize = sizeof(props);
        p.Wnode.Flags = WNODE_FLAG_TRACED_GUID;
        p.Wnode.ClientContext = 1;
        p.LogFileMode = EVENT_TRACE_REAL_TIME_MODE;
        p.LoggerNameOffset = offsetof(Properties, name);
        auto rc = StartTraceW(&trace, logger, &p);
        if (rc == ERROR_ALREADY_EXISTS) {
            Properties old = props;
            ControlTraceW(0, logger, &old.p, EVENT_TRACE_CONTROL_STOP);
            rc = StartTraceW(&trace, logger, &p);
        }
        if (rc) {
            trace = 0;
            return HRESULT_FROM_WIN32(rc);
        }
        EVENT_TRACE_LOGFILEW file{};
        file.LoggerName = const_cast<LPWSTR>(logger);
        file.Context = this;
        file.ProcessTraceMode = PROCESS_TRACE_MODE_EVENT_RECORD | PROCESS_TRACE_MODE_REAL_TIME;
        file.EventRecordCallback = [](EVENT_RECORD* item) {
            auto owner = static_cast<SA_Router*>(item->UserContext);
            try {
                owner->event({item});
            } catch (...) {
                ++owner->lost;
            }
        };
        reader = OpenTraceW(&file);
        if (reader == INVALID_PROCESSTRACE_HANDLE)
            return HRESULT_FROM_WIN32(GetLastError());
        for (auto guid : {service, provider}) {
            rc = EnableTraceEx2(trace, &guid, EVENT_CONTROL_CODE_ENABLE_PROVIDER, TRACE_LEVEL_VERBOSE, ~0ULL,
                                0, 0, nullptr);
            if (rc)
                return HRESULT_FROM_WIN32(rc);
        }
        levels = mixer(id, true);
        consumer = std::thread([this] { ProcessTrace(&reader, 1, nullptr, nullptr); });
        pump = std::thread([this] {
            if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED)))
                return;
            ULONGLONG retry = 0;
            do {
                auto tick = GetTickCount64();
                view.header->heartbeat = tick;
                ControlTraceW(trace, nullptr, &props.p, EVENT_TRACE_CONTROL_FLUSH);
                eventsLost = props.p.EventsLost;
                bool refresh = false;
                {
                    std::lock_guard guard(lock);
                    refresh = dirty || tick >= retry;
                    dirty = false;
                }
                if (refresh) {
                    try {
                        update();
                    } catch (...) {
                        ++lost;
                    }
                    retry = tick + 500;
                }
            } while (WaitForSingleObject(stop, 10) == WAIT_TIMEOUT);
            CoUninitialize();
        });
        return S_OK;
    }
    ~SA_Router() {
        if (stop)
            SetEvent(stop);
        if (pump.joinable())
            pump.join();
        if (reader != INVALID_PROCESSTRACE_HANDLE)
            CloseTrace(reader);
        if (trace)
            ControlTraceW(trace, nullptr, &props.p, EVENT_TRACE_CONTROL_STOP);
        if (consumer.joinable())
            consumer.join();
        if (owns) {
            view.header->abi = 0;
            view.header->broker = 0;
            view.header->ready = 0;
            view.header->muteNew = 0;
            view.header->heartbeat = 0;
            view.header->highWater = 0;
            view.header->receiver.store({});
            for (auto& slot : view.slots)
                slot.store({});
        }
    }
};

HRESULT WINAPI SA_Refresh(LPCWSTR id) {
    try {
        mixer(deviceId(id), true);
        return S_OK;
    } catch (...) {
        return failure();
    }
}
HRESULT WINAPI SA_StartRouter(LPCWSTR id, SA_Router** result) {
    if (!result)
        return E_POINTER;
    *result = nullptr;
    try {
        auto r = std::make_unique<SA_Router>();
        check(r->start(id));
        *result = r.release();
        return S_OK;
    } catch (...) {
        return failure();
    }
}
void WINAPI SA_StopRouter(SA_Router* r) {
    delete r;
}

HRESULT WINAPI SA_Attach(SA_Router* r, DWORD sid) {
    if (!r)
        return E_POINTER;
    if (!sid || sid == MAXDWORD || sid == r->console)
        return E_INVALIDARG;
    try {
        std::lock_guard guard(r->lock);
        if (!r->buses.emplace(sid, 0.f).second)
            return S_FALSE;
        r->updateMute();
        for (auto& [k, s] : r->streams)
            if (s.login == sid)
                r->apply(s);
        return S_OK;
    } catch (...) {
        return failure();
    }
}
HRESULT WINAPI SA_Detach(SA_Router* r, DWORD sid) {
    if (!r)
        return E_POINTER;
    if (sid == r->console)
        return E_INVALIDARG;
    std::lock_guard guard(r->lock);
    if (!r->buses.erase(sid))
        return S_FALSE;
    r->updateMute();
    for (auto& [k, s] : r->streams)
        if (s.login == sid)
            r->release(s);
    return S_OK;
}
HRESULT WINAPI SA_SetVolume(SA_Router* r, DWORD sid, float level, BOOL mute) {
    if (!r)
        return E_POINTER;
    if (!validVolume(level))
        return E_INVALIDARG;
    std::lock_guard guard(r->lock);
    auto it = r->buses.find(sid);
    if (it == r->buses.end())
        return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    it->second = mute ? 0.f : level;
    r->updateMute();
    for (auto& [k, s] : r->streams)
        if (s.login == sid)
            r->apply(s);
    return S_OK;
}
HRESULT WINAPI SA_GetStatus(SA_Router* r, SA_Status* status) {
    if (!r || !status)
        return E_POINTER;
    std::lock_guard guard(r->lock);
    *status = {};
    status->capacity = DWORD(r->view.slots.size());
    status->overflows = r->overflows;
    status->lostEvents = r->lost.load() + r->eventsLost.load();
    status->receiverReady = r->view.header->ready != 0;
    for (auto& [k, s] : r->streams)
        if (r->buses.contains(s.login)) {
            if (!s.mapped)
                ++status->pendingStreams;
            else if (s.login == r->console)
                ++status->consoleStreams;
            else
                ++status->secondaryStreams;
        }
    return S_OK;
}
HRESULT WINAPI SA_VisitStreams(SA_Router* r, SA_Visitor visit, void* context) {
    if (!r || !visit)
        return E_POINTER;
    try {
        std::vector<Stream> copy;
        {
            std::lock_guard guard(r->lock);
            for (auto& [k, s] : r->streams)
                if (r->buses.contains(s.login))
                    copy.push_back(s);
        }
        for (auto& s : copy)
            visit(context, s.login, s.pid, &s.key, s.instance.c_str(), s.mapped);
        return S_OK;
    } catch (...) {
        return failure();
    }
}
