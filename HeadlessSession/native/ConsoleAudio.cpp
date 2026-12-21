#define NOMINMAX
#include <windows.h>
#include <wtsapi32.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audiopolicy.h>
#include <endpointvolume.h>
#include <ks.h>
#include <ksmedia.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <memory>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;
using namespace std;

#include "ConsoleAudioPolicy.hpp"
using namespace audio;

static void check(HRESULT hr) {
    if(FAILED(hr))throw hr;
}

static bool onConsole() {
    DWORD id=0;
    return ProcessIdToSessionId(GetCurrentProcessId(),&id) && id && id==WTSGetActiveConsoleSessionId();
}

// While the headless station exists, a restarted Audiosrv can immediately
// choose it again. A detached viewer still owns a live Windows session.
static DWORD headlessSession(bool required) {
    PWTS_SESSION_INFOW sessions=nullptr;
    DWORD count=0;
    if(!WTSEnumerateSessionsW(WTS_CURRENT_SERVER_HANDLE,0,1,&sessions,&count)) {
        if(required)throw HRESULT_FROM_WIN32(GetLastError());
        return 0;
    }
    unique_ptr<WTS_SESSION_INFOW,decltype(&WTSFreeMemory)> release(sessions,WTSFreeMemory);
    const auto console=WTSGetActiveConsoleSessionId();
    for(DWORD i=0;i<count;++i) {
        const auto& s=sessions[i];
        if(s.SessionId && s.SessionId!=console && s.State!=WTSListen &&
           s.pWinStationName && headless(s.pWinStationName))return s.SessionId;
    }
    return 0;
}

static wstring deviceId(IMMDevice* device) {
    LPWSTR id=nullptr;
    check(device->GetId(&id));
    unique_ptr<WCHAR,decltype(&CoTaskMemFree)> freeId(id,CoTaskMemFree);
    return id;
}

// One short shared stream. Read only this session's meter and the default render meter.
// No capture, endpoint changes, persisted volume or microphone access.
static Sample measure() {
    if(!onConsole())throw E_ACCESSDENIED;
    Sample s;
    ComPtr<IMMDeviceEnumerator> devices;
    check(CoCreateInstance(__uuidof(MMDeviceEnumerator),nullptr,CLSCTX_ALL,IID_PPV_ARGS(&devices)));
    ComPtr<IMMDevice> device;
    check(devices->GetDefaultAudioEndpoint(eRender,eConsole,&device));
    s.endpoint=deviceId(device.Get());
    ComPtr<IAudioEndpointVolume> volume;
    check(device->Activate(__uuidof(IAudioEndpointVolume),CLSCTX_ALL,nullptr,&volume));
    auto readVolume=[&] {
        BOOL muted;
        check(volume->GetMute(&muted));
        check(volume->GetMasterVolumeLevelScalar(&s.volume));
        s.muted=muted || s.volume<=0;
    };
    readVolume();
    if(s.muted)return s;
    ComPtr<IAudioMeterInformation> meter,app;
    check(device->Activate(__uuidof(IAudioMeterInformation),CLSCTX_ALL,nullptr,&meter));
    ComPtr<IAudioClient> client;
    check(device->Activate(__uuidof(IAudioClient),CLSCTX_ALL,nullptr,&client));
    WAVEFORMATEX* f=nullptr;
    check(client->GetMixFormat(&f));
    unique_ptr<WAVEFORMATEX,decltype(&CoTaskMemFree)> freeFormat(f,CoTaskMemFree);
    bool floating=f->wFormatTag==WAVE_FORMAT_IEEE_FLOAT ||
        (f->wFormatTag==WAVE_FORMAT_EXTENSIBLE && f->cbSize>=22 &&
         IsEqualGUID(reinterpret_cast<WAVEFORMATEXTENSIBLE*>(f)->SubFormat,KSDATAFORMAT_SUBTYPE_IEEE_FLOAT));
    if(!floating || f->wBitsPerSample!=32 || !f->nChannels || !f->nSamplesPerSec ||
       f->nBlockAlign!=sizeof(float)*f->nChannels)throw AUDCLNT_E_UNSUPPORTED_FORMAT;
    GUID session;
    check(CoCreateGuid(&session));
    check(client->Initialize(AUDCLNT_SHAREMODE_SHARED,AUDCLNT_STREAMFLAGS_NOPERSIST,
        6000000,0,f,&session));
    ComPtr<IAudioSessionControl> control;
    check(client->GetService(IID_PPV_ARGS(&control)));
    check(control.As(&app));
    ComPtr<ISimpleAudioVolume> simple;
    check(client->GetService(IID_PPV_ARGS(&simple)));
    ComPtr<IAudioRenderClient> render;
    check(client->GetService(IID_PPV_ARGS(&render)));
    UINT32 frames;
    check(client->GetBufferSize(&frames));
    frames=min<UINT32>(frames,f->nSamplesPerSec/2);
    if(frames<f->nSamplesPerSec/5)throw E_UNEXPECTED;
    BYTE* data;
    check(render->GetBuffer(frames,&data));
    auto samples=reinterpret_cast<float*>(data);
    for(UINT32 i=0;i<frames;++i) {
        double fade=min(1.,min(i,frames-1-i)*40./f->nSamplesPerSec);
        float sample=static_cast<float>(.00128*fade*sin(6.283185307179586*494*i/f->nSamplesPerSec));
        for(WORD c=0;c<f->nChannels;++c)*samples++=c<2?sample:0.f;
    }
    check(render->ReleaseBuffer(frames,0));
    check(client->Start());
    auto start=GetTickCount64();
    while(GetTickCount64()-start<600) {
        Sleep(12);
        float a,b;
        check(app->GetPeakValue(&a));
        check(meter->GetPeakValue(&b));
        s.appPeak=max(a,s.appPeak);
        s.outputPeak=max(b,s.outputPeak);
    }
    check(client->Stop());
    readVolume();
    BOOL muted;
    float gain;
    check(simple->GetMute(&muted));
    check(simple->GetMasterVolume(&gain));
    s.muted=s.muted || muted || gain<=0;
    ComPtr<IMMDevice> current;
    check(devices->GetDefaultAudioEndpoint(eRender,eConsole,&current));
    if(!onConsole() || deviceId(current.Get())!=s.endpoint)throw AUDCLNT_E_DEVICE_INVALIDATED;
    return s;
}

using Handle=unique_ptr<remove_pointer_t<SC_HANDLE>,decltype(&CloseServiceHandle)>;

static void require(BOOL ok) {
    if(!ok)throw HRESULT_FROM_WIN32(GetLastError());
}

static Handle openService(SC_HANDLE manager,LPCWSTR name,DWORD access) {
    Handle service(OpenServiceW(manager,name,access),CloseServiceHandle);
    if(!service)throw HRESULT_FROM_WIN32(GetLastError());
    return service;
}

static vector<wstring> dependents(SC_HANDLE manager) {
    auto audioService=openService(manager,L"Audiosrv",SERVICE_ENUMERATE_DEPENDENTS);
    DWORD bytes=0,count=0;
    if(EnumDependentServicesW(audioService.get(),SERVICE_ACTIVE,nullptr,0,&bytes,&count))return {};
    if(GetLastError()!=ERROR_MORE_DATA)throw HRESULT_FROM_WIN32(GetLastError());
    vector<BYTE> storage(bytes);
    auto services=reinterpret_cast<ENUM_SERVICE_STATUSW*>(storage.data());
    require(EnumDependentServicesW(audioService.get(),SERVICE_ACTIVE,services,bytes,&bytes,&count));
    vector<wstring> names;
    for(DWORD i=0;i<count;++i)names.emplace_back(services[i].lpServiceName);
    return names;
}

struct Service {
    Handle h;
    wstring name;
    HRESULT recovery=S_OK;
    Service(SC_HANDLE manager,const wstring& id)
        :h(openService(manager,id.c_str(),SERVICE_QUERY_STATUS|SERVICE_QUERY_CONFIG|SERVICE_START|SERVICE_STOP)),name(id) {
        DWORD bytes=0;
        QueryServiceConfigW(h.get(),nullptr,0,&bytes);
        if(!bytes)throw HRESULT_FROM_WIN32(GetLastError());
        vector<BYTE> storage(bytes);
        auto config=reinterpret_cast<QUERY_SERVICE_CONFIGW*>(storage.data());
        require(QueryServiceConfigW(h.get(),config,bytes,&bytes));
        if(config->dwStartType==SERVICE_DISABLED)throw HRESULT_FROM_WIN32(ERROR_SERVICE_DISABLED);
        auto s=status();
        if(s.dwCurrentState!=SERVICE_RUNNING || !(s.dwControlsAccepted&SERVICE_ACCEPT_STOP))
            throw HRESULT_FROM_WIN32(ERROR_SERVICE_CANNOT_ACCEPT_CTRL);
    }
    SERVICE_STATUS status() {
        SERVICE_STATUS s{};
        require(QueryServiceStatus(h.get(),&s));
        return s;
    }
    void waitFor(DWORD wanted,DWORD pending) {
        auto start=GetTickCount64();
        for(;;) {
            auto s=status();
            if(s.dwCurrentState==wanted)return;
            if(s.dwCurrentState!=pending)throw HRESULT_FROM_WIN32(ERROR_SERVICE_CANNOT_ACCEPT_CTRL);
            if(GetTickCount64()-start>=30000)throw HRESULT_FROM_WIN32(ERROR_TIMEOUT);
            Sleep(120);
        }
    }
    void stop() {
        SERVICE_STATUS s{};
        require(ControlService(h.get(),SERVICE_CONTROL_STOP,&s));
    }
    void awaitStop() { waitFor(SERVICE_STOPPED,SERVICE_STOP_PENDING); }
    void restore() noexcept {
        try {
            auto state=status().dwCurrentState;
            if(state==SERVICE_STOP_PENDING)awaitStop();
            if(status().dwCurrentState==SERVICE_STOPPED && !StartServiceW(h.get(),0,nullptr)
                && GetLastError()!=ERROR_SERVICE_ALREADY_RUNNING)throw HRESULT_FROM_WIN32(GetLastError());
            waitFor(SERVICE_RUNNING,SERVICE_START_PENDING);
        } catch(HRESULT error) { recovery=error; }
    }
};

static void quote(const wstring& value) {
    putchar('"');
    for(auto c:value) {
        if(c<32 || c>126 || c=='"' || c=='\\')printf("\\u%04x",static_cast<unsigned>(c));
        else putchar(c);
    }
    putchar('"');
}

static int run(bool repair,const vector<wstring>& allowed) {
    Sample sample;
    vector<wstring> deps;
    vector<Service> services;
    bool restarted=false;
    HRESULT error=S_OK;
    State state=State::Unknown;
    bool needsApproval=false;
    DWORD activeFull=0;
    try {
        state=inspect(measure,sample);
        activeFull=headlessSession(repair);
        if(state==State::Silent) {
            Handle manager(OpenSCManagerW(nullptr,nullptr,SC_MANAGER_CONNECT),CloseServiceHandle);
            if(!manager)throw HRESULT_FROM_WIN32(GetLastError());
            deps=dependents(manager.get());
            needsApproval=repair && !activeFull && !approved(deps,allowed);
            if(repair && !activeFull && !needsApproval) {
                for(auto& name:deps)services.emplace_back(manager.get(),name);
                services.emplace_back(manager.get(),L"Audiosrv");
                if(!onConsole() || dependents(manager.get())!=deps || headlessSession(true))
                    throw HRESULT_FROM_WIN32(ERROR_RETRY);
                // A dependent starting after the final check causes SCM to reject STOP.
                // No recursive/forced stop, changes to dependencies, or service config.
                SetConsoleCtrlHandler(nullptr,TRUE);
                audio::restart(services);
                restarted=SUCCEEDED(services.back().recovery);
                state=State::Unknown;
                auto original=sample.endpoint;
                sample={};
                for(auto& service:services)check(service.recovery);
                for(int attempt=0;attempt<6;++attempt) {
                    Sleep(500);
                    try {
                        state=inspect(measure,sample);
                        if(sample.endpoint!=original)state=State::Unknown;
                        break;
                    } catch(HRESULT) { if(attempt==5)throw; }
                }
            }
        }
    } catch(HRESULT hr) { error=hr; }

    bool deferred=repair && activeFull && state==State::Silent;
    const char* label=FAILED(error)?"error":deferred?"deferred":needsApproval?"approvalRequired":
        state==State::Output?"output":state==State::Silent?"silent":state==State::Muted?"muted":"unknown";
    printf("{\"status\":\"%s\",\"appPeak\":%.8f,\"outputPeak\":%.8f,\"volume\":%.5f,"
        "\"restarted\":%s,\"error\":\"0x%08lx\",\"headlessSessionId\":%lu,\"dependents\":[",
        label,sample.appPeak,sample.outputPeak,sample.volume,restarted?"true":"false",error,activeFull);
    bool comma=false;
    for(auto& dep:deps) {
        if(comma)putchar(',');
        quote(dep);
        comma=true;
    }
    printf("],\"restoreFailed\":[");
    comma=false;
    for(auto& service:services)if(FAILED(service.recovery)) {
        if(comma)putchar(',');
        quote(service.name);
        comma=true;
    }
    puts("]}");
    return FAILED(error)?5:deferred?6:needsApproval?4:state==State::Output?0:state==State::Silent?1:state==State::Muted?2:3;
}

int wmain(int argc,wchar_t** argv) {
    bool repair=argc>=2 && wcscmp(argv[1],L"repair")==0;
    if(!repair && !(argc==2 && wcscmp(argv[1],L"check")==0))return 64;
    vector<wstring> allowed;
    for(int i=2;i<argc;i+=2) {
        if(wcscmp(argv[i],L"--allow-dependent")!=0 || i+1>=argc || !argv[i+1][0])return 64;
        allowed.emplace_back(argv[i+1]);
    }
    HRESULT hr=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    if(FAILED(hr)) {
        printf("{\"status\":\"error\",\"error\":\"0x%08lx\",\"dependents\":[],\"restoreFailed\":[]}\n",hr);
        return 5;
    }
    int result=run(repair,allowed);
    CoUninitialize();
    return result;
}
