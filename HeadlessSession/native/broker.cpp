// Full session owner. Only the one session returned by this service can be stopped.
#define SECURITY_WIN32
#include <windows.h>
#include <sspi.h>
#include <secext.h>
#include <userenv.h>
#include <wtsapi32.h>
#include <cstddef>
#include <memory>
#include <new>
#include <string>
#include <vector>
#include <algorithm>
#include <cstdio>
#include <shlobj.h>
#include <aclapi.h>
#include <cwchar>
using namespace std;

// Keep the managed WTSINFOEXW prefix in ChildSessionNative in sync with the SDK.
static_assert(offsetof(WTSINFOEXW, Data) + offsetof(WTSINFOEX_LEVEL1_W, LogonTime) == 168);

// Local x64 binding to the experimental V1 layout in SDK 10.0.28000.3231.
// Keep system WTS declarations. No import-library dependency on experimental exports.
namespace full {
    enum KindValue : ULONG { WTSHeadlessSessionKindFull=1 };
    struct Params {
        ULONG Size;
        KindValue Kind;
        ULONG LogonTimeoutMs,cbAuthIdentity;
        SEC_WINNT_AUTH_IDENTITY_EX2* pAuthIdentity;
        LPWSTR pszInitialProgram;
        ULONG ParentSessionId;
    };
    constexpr ULONG v1=offsetof(Params,ParentSessionId)+sizeof(ULONG);
    static_assert(sizeof(void*)==8 && v1==36);
    using Create=BOOL(WINAPI*)(Params*,LONG*);
    using Stop=BOOL(WINAPI*)(LONG);
    struct Api {
        HMODULE dll=LoadLibraryExW(L"wtsapi32.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        Create create=dll?reinterpret_cast<Create>(GetProcAddress(dll,"EXPERIMENTAL_WTSCreateHeadlessSession")):nullptr;
        Stop stop=dll?reinterpret_cast<Stop>(GetProcAddress(dll,"EXPERIMENTAL_WTSStopHeadlessSession")):nullptr;
        ~Api(){if(dll)FreeLibrary(dll);}
        int status() const {return !create?30:!stop?31:0;}
    };
}
static DWORD selfSession(){
    DWORD id=MAXDWORD;ProcessIdToSessionId(GetCurrentProcessId(),&id);return id;
}
static wstring directory(){
    WCHAR path[MAX_PATH]{};
    DWORD n=GetModuleFileNameW(nullptr,path,MAX_PATH);
    if(!n||n>=MAX_PATH)return {};
    wstring exe(path);
    return exe.substr(0,exe.find_last_of(L'\\')+1);
}
static WCHAR brokerName[]=L"AlongDeskLabFullSession";
struct DefaultIdentity {
    char* bytes=nullptr;
    ULONG count=0;
    ~DefaultIdentity() { if(bytes){SecureZeroMemory(bytes,count); LocalFree(bytes);} }
    bool prepare(full::Params& args,DWORD console) {
        WCHAR sam[512]{};
        LPWSTR info=nullptr; DWORD bytesReturned=0;
        if(!WTSQuerySessionInformationW(nullptr,console,WTSSessionInfo,&info,&bytesReturned))return false;
        auto w=reinterpret_cast<WTSINFOW*>(info);
        bool active=bytesReturned>=sizeof(*w) && w->State==WTSActive && w->UserName[0] && w->Domain[0];
        if(active)swprintf_s(sam,L"%s\\%s",w->Domain,w->UserName);
        WTSFreeMemory(info);
        if(!active)return false;
        auto user=wcschr(sam,L'\\');
        if(!user || !user[1])return false;
        *user++=0;
        // Explicit EX2 layout. SspiMarshalAuthIdentity may emit the legacy 0x200 layout.
        auto userBytes=static_cast<USHORT>(user?sizeof(WCHAR)*wcslen(user):0);
        auto domainBytes=static_cast<USHORT>(sizeof(WCHAR)*wcslen(sam));
        count=sizeof(SEC_WINNT_AUTH_IDENTITY_EX2)+userBytes+domainBytes;
        bytes=static_cast<char*>(LocalAlloc(LPTR,count));
        if(!bytes)return false;
        auto data=reinterpret_cast<SEC_WINNT_AUTH_IDENTITY_EX2*>(bytes);
        data->Version=SEC_WINNT_AUTH_IDENTITY_VERSION_2;
        data->cbHeaderLength=sizeof(*data); data->cbStructureLength=count;
        data->Flags=SEC_WINNT_AUTH_IDENTITY_UNICODE|SEC_WINNT_AUTH_IDENTITY_MARSHALLED;
        {
            data->UserOffset=sizeof(*data); data->UserLength=userBytes;
            data->DomainOffset=sizeof(*data)+userBytes; data->DomainLength=domainBytes;
            memcpy(bytes+data->UserOffset,user,userBytes);
            memcpy(bytes+data->DomainOffset,sam,domainBytes);
        }
        auto valid=SspiValidateAuthIdentity(reinterpret_cast<PSEC_WINNT_AUTH_IDENTITY_OPAQUE>(bytes));
        printf("nameOnlyTemplate version=0x%lx validate=0x%08lx noPassword=%d\n",data->Version,valid,data->PackedCredentialsLength==0);
        if(valid!=SEC_E_OK || data->PackedCredentialsLength) return false;
        args.cbAuthIdentity=count; args.pAuthIdentity=data;
        return true;
    }
};

#include "login.hpp"

#ifdef FULL_HOST
#include "../Audio/FullMute.hpp"
#include <audioenginebaseapo.h>
// The opt-out mode has no system effect. Only that mode uses per-app muting.
extern "C" __declspec(dllexport) along_audio::FullMute* WINAPI StartFullMute(DWORD login) {
    try {
        auto monitor = std::make_unique<along_audio::FullMute>(login);
        if (monitor->start()) return monitor.release();
    } catch (...) {}
    return nullptr;
}
extern "C" __declspec(dllexport) UINT WINAPI StopFullMute(along_audio::FullMute* monitor) {
    if (!monitor) return 0;
    auto count = monitor->changed.load();
    delete monitor;
    return count;
}
#define API extern "C" __declspec(dllexport) int WINAPI
// UnregisterAPO is linked from the Windows SDK static library. Old AlongDeskAudio
// installations need this even when no SessionSetup.exe was ever installed.
API UnregisterLegacyAudio(REFCLSID cls) {
    return UnregisterAPO(cls);
}

// WinPcmFork is session agnostic. Include disconnected stations and fail closed
// if the old login still exists or the station list cannot be verified.
API CanRecoverConsoleAudio(DWORD previous) {
    DWORD console=WTSGetActiveConsoleSessionId();
    if(!previous || !console || selfSession()!=console)return 0;
    WTS_SESSION_INFOW* all=nullptr;
    DWORD count=0;
    if(!WTSEnumerateSessionsW(nullptr,0,1,&all,&count))return 0;
    unique_ptr<WTS_SESSION_INFOW,decltype(&WTSFreeMemory)> release(all,WTSFreeMemory);
    for(DWORD i=0;i<count;++i) {
        auto& s=all[i];
        if(s.SessionId==previous)return 0;
        if(!s.SessionId || s.SessionId==console || s.State==WTSListen)continue;
        auto name=s.pWinStationName;
        if(!name || (!_wcsnicmp(name,L"headless",8) && (!name[8] || name[8]==L'#')))return 0;
    }
    return 1;
}
API CheckFullSupport(){
    if(!selfSession()||selfSession()!=WTSGetActiveConsoleSessionId())return 60;
    return full::Api{}.status();
}
struct DisplayMode { DWORD width,height,hz; LONG x,y; DWORD orientation; };
static int displayMode(DWORD session,DWORD width,DWORD height,DWORD hz,DisplayMode* mode,bool wait){
    if(!mode||!session||selfSession()!=session||session==WTSGetActiveConsoleSessionId())return 132;
    if(width<640||width>8192||height<480||height>8192||!hz)return 133;
    for(int i=0;i<(wait?150:1);++i){
        auto desk=OpenInputDesktop(0,FALSE,DESKTOP_READOBJECTS);
        WCHAR name[64]{};DWORD need=0;
        if(desk){GetUserObjectInformationW(desk,UOI_NAME,name,sizeof(name),&need);CloseDesktop(desk);}
        DEVMODEW dm{};dm.dmSize=sizeof(dm);
        if(!_wcsicmp(name,L"Default") && EnumDisplaySettingsW(nullptr,ENUM_CURRENT_SETTINGS,&dm)){
            if(dm.dmPelsWidth!=width||dm.dmPelsHeight!=height||dm.dmDisplayFrequency!=hz){
                DEVMODEW want{};want.dmSize=sizeof(want);
                want.dmFields=DM_PELSWIDTH|DM_PELSHEIGHT|DM_DISPLAYFREQUENCY;
                want.dmPelsWidth=width;want.dmPelsHeight=height;want.dmDisplayFrequency=hz;
                if(ChangeDisplaySettingsExW(nullptr,&want,nullptr,CDS_TEST,nullptr)==DISP_CHANGE_SUCCESSFUL)
                    ChangeDisplaySettingsExW(nullptr,&want,nullptr,CDS_FULLSCREEN,nullptr);
                if(!EnumDisplaySettingsW(nullptr,ENUM_CURRENT_SETTINGS,&dm))return 131;
            }
            *mode={dm.dmPelsWidth,dm.dmPelsHeight,dm.dmDisplayFrequency,
                   dm.dmPosition.x,dm.dmPosition.y,dm.dmDisplayOrientation};
            return 0;
        }
        if(wait)Sleep(200);
    }
    return 131;
}
API WaitForDisplayMode(DWORD session,DWORD w,DWORD h,DWORD hz,DisplayMode* mode){
    return displayMode(session,w,h,hz,mode,true);
}
API ApplyDisplayMode(DWORD session,DWORD w,DWORD h,DWORD hz,DisplayMode* mode){
    return displayMode(session,w,h,hz,mode,false);
}
struct PendingLogin {
    WCHAR nonce[40]{};
    console_login::Channel channel;
};
API PrepareLogin(PCWSTR input,PendingLogin** output){
    if(!output)return 60;
    *output=nullptr;
    if(int rc=CheckFullSupport())return rc;
    if(!input||!*input)return 60;
    auto login=unique_ptr<PendingLogin>(new(nothrow) PendingLogin());
    if(!login)return 61;
    GUID g{};
    if(FAILED(CoCreateGuid(&g))||!StringFromGUID2(g,login->nonce,_countof(login->nonce)))return 61;
    if(!login->channel.open(login->nonce,true))return 62;
    {
        WCHAR sam[512]{};ULONG count=_countof(sam);
        if(!GetUserNameExW(NameSamCompatible,sam,&count))return 63;
        auto user=wcschr(sam,L'\\'); if(!user||!user[1])return 63;
        *user++=0;
        SEC_WINNT_AUTH_IDENTITY_W data{};
        data.Domain=reinterpret_cast<unsigned short*>(sam);data.DomainLength=static_cast<ULONG>(wcslen(sam));
        data.User=reinterpret_cast<unsigned short*>(user);data.UserLength=static_cast<ULONG>(wcslen(user));
        data.Password=reinterpret_cast<unsigned short*>(const_cast<PWSTR>(input));
        data.PasswordLength=static_cast<ULONG>(wcslen(input));data.Flags=SEC_WINNT_AUTH_IDENTITY_UNICODE;
        if(!console_login::write(login->channel,reinterpret_cast<PSEC_WINNT_AUTH_IDENTITY_OPAQUE>(&data)))return 66;
    }

    *output=login.release();
    return 0;
}
// Preparation precedes temporary system changes. Release the page if setup is cancelled.
API DiscardLogin(PendingLogin* prepared){
    delete prepared;
    return 0;
}
static bool protectedPath(const wstring& path){
    DWORD flags=GetFileAttributesW(path.c_str());
    if(flags==INVALID_FILE_ATTRIBUTES || (flags&FILE_ATTRIBUTE_REPARSE_POINT))return false;
    PSECURITY_DESCRIPTOR sd=nullptr; PSID owner=nullptr; PACL acl=nullptr;
    if(GetNamedSecurityInfoW(path.c_str(),SE_FILE_OBJECT,OWNER_SECURITY_INFORMATION|DACL_SECURITY_INFORMATION,
        &owner,nullptr,&acl,nullptr,&sd)!=ERROR_SUCCESS)return false;
    auto trusted=[](PSID sid){return IsWellKnownSid(sid,WinBuiltinAdministratorsSid)||IsWellKnownSid(sid,WinLocalSystemSid);};
    bool ok=acl&&owner&&trusted(owner);
    for(DWORD i=0;ok&&i<acl->AceCount;i++){
        void* raw=nullptr;
        if(!GetAce(acl,i,&raw)){ok=false;break;}
        auto ace=static_cast<ACCESS_ALLOWED_ACE*>(raw);
        ok=ace->Header.AceType==ACCESS_ALLOWED_ACE_TYPE &&
            (trusted(&ace->SidStart)||!(ace->Mask & ~(FILE_GENERIC_READ|FILE_GENERIC_EXECUTE)));
    }
    LocalFree(sd);
    return ok;
}
static bool validRun(PCWSTR dir){
    PWSTR common=nullptr;
    if(!dir||FAILED(SHGetKnownFolderPath(FOLDERID_ProgramData,0,nullptr,&common)))return false;
    wstring root=wstring(common)+L"\\AlongDesk";CoTaskMemFree(common);
    auto runs=root+L"\\FullRuns",prefix=runs+L"\\Full-";
    if(wcslen(dir)!=prefix.size()+32||_wcsnicmp(dir,prefix.c_str(),prefix.size())||
       wcsspn(dir+prefix.size(),L"0123456789abcdef")!=32)return false;
    return protectedPath(root)&&protectedPath(runs)&&protectedPath(dir)&&protectedPath(wstring(dir)+L"\\FullBroker.exe");
}
API RunDesktopInDirectoryEx(PendingLogin* prepared,PCWSTR runDirectory,DWORD* serviceError){
    *serviceError=0;
    unique_ptr<PendingLogin> login(prepared);
    if(!login||selfSession()!=WTSGetActiveConsoleSessionId())return 60;
    if(!validRun(runDirectory))return 70;
    auto dir=wstring(runDirectory)+L"\\";
    auto image=dir+L"FullBroker.exe";
    if(GetFileAttributesW(image.c_str())==INVALID_FILE_ATTRIBUTES)return 70;
    auto scm=OpenSCManagerW(nullptr,nullptr,SC_MANAGER_CREATE_SERVICE);
    if(!scm){*serviceError=GetLastError();return 69;}
    auto svc=CreateServiceW(scm,brokerName,brokerName,SERVICE_START|SERVICE_QUERY_STATUS|DELETE,
        SERVICE_WIN32_OWN_PROCESS,SERVICE_DEMAND_START,SERVICE_ERROR_NORMAL,
        (L"\""+image+L"\" --broker").c_str(),nullptr,nullptr,nullptr,nullptr,nullptr);
    if(!svc)*serviceError=GetLastError();
    CloseServiceHandle(scm);
    if(!svc)return 69;
    PCWSTR args[]={login->nonce};
    BOOL started=StartServiceW(svc,1,args);
    if(!started)*serviceError=GetLastError();
    BOOL marked=DeleteService(svc);
    HANDLE serviceProcess=nullptr;
    int rc=started?117:116;
    while(started){
        SERVICE_STATUS_PROCESS state{};DWORD bytes=0;
        if(!QueryServiceStatusEx(svc,SC_STATUS_PROCESS_INFO,reinterpret_cast<BYTE*>(&state),sizeof(state),&bytes)){*serviceError=GetLastError();break;}
        if(!serviceProcess && state.dwProcessId)serviceProcess=OpenProcess(SYNCHRONIZE,FALSE,state.dwProcessId);
        if(state.dwCurrentState==SERVICE_STOPPED){
            if(state.dwWin32ExitCode!=ERROR_SERVICE_SPECIFIC_ERROR)*serviceError=state.dwWin32ExitCode;
            rc=state.dwWin32ExitCode==ERROR_SERVICE_SPECIFIC_ERROR?static_cast<int>(state.dwServiceSpecificExitCode):
                state.dwWin32ExitCode==ERROR_SUCCESS?0:118;
            break;
        }
        Sleep(200);
    }
    if(!marked&&!DeleteService(svc)&&!rc){*serviceError=GetLastError();rc=119;}
    if(serviceProcess){WaitForSingleObject(serviceProcess,INFINITE);CloseHandle(serviceProcess);}
    CloseServiceHandle(svc);
    return rc;
}
API RunDesktopInDirectory(PendingLogin* prepared,PCWSTR runDirectory){
    DWORD ignored=0;
    return RunDesktopInDirectoryEx(prepared,runDirectory,&ignored);
}
#else
#include "../../third_party/WinPcmFork/include/winpcmfork.h"
#include <fstream>
static bool snapshot(const char* stage, vector<DWORD>& ids) {
    WTS_SESSION_INFOW *all=nullptr; DWORD n=0;
    if(!WTSEnumerateSessionsW(nullptr,0,1,&all,&n)) {printf("enumError=%lu\n",GetLastError()); return false;}
    printf("%s console=%lu sessions=",stage,WTSGetActiveConsoleSessionId());
    ids.clear();
    for (DWORD i=0;i<n;i++) {
        ids.push_back(all[i].SessionId);
        printf("%s%lu(state=%d)",i?",":"",all[i].SessionId,static_cast<int>(all[i].State));
    }
    WTSFreeMemory(all);
    printf("\n");
    return true;
}

static bool contains(const vector<DWORD>& ids,DWORD id){return find(ids.begin(),ids.end(),id)!=ids.end();}

// A numeric session ID can be reused. Compare logon times when one was reported.
static LONGLONG logonTime(DWORD id){
    LPWSTR buffer=nullptr;DWORD bytes=0;
    if(!WTSQuerySessionInformationW(nullptr,id,WTSSessionInfo,&buffer,&bytes))return 0;
    auto info=reinterpret_cast<WTSINFOW*>(buffer);
    auto time=bytes>=sizeof(WTSINFOW)?info->LogonTime.QuadPart:0;
    WTSFreeMemory(buffer);
    return time;
}
static struct Result {
    bool created=false,signedOut=false;
    DWORD id=0,error=0;
    LONGLONG time=0;
    const char* stage=nullptr;
    HRESULT hr=S_OK;
    int seat=-1;
    int fail(int code,const char* where,HRESULT detail=S_OK){
        if(!stage){stage=where;hr=detail;}
        return code;
    }
    void publish(int code) const {
        auto file=directory()+L"broker.json";
        auto tmp=file+L".tmp";
        ofstream out(tmp.c_str());
        out<<boolalpha<<"{\"created\":"<<created<<",\"sessionId\":"<<id<<",\"logonTime\":"<<time
            <<",\"win32Error\":"<<error<<",\"signedOut\":"<<signedOut<<",\"exitCode\":"<<code;
        if(stage)out<<",\"stage\":\""<<stage<<"\"";
        if(FAILED(hr))out<<",\"hResult\":"<<hr;
        if(seat>=0)out<<",\"seatExitCode\":"<<seat;
        out<<"}";
        out.close();
        if(out)MoveFileExW(tmp.c_str(),file.c_str(),MOVEFILE_REPLACE_EXISTING|MOVEFILE_WRITE_THROUGH);
    }
} outcome;
static int launchSeat(DWORD id){
    auto dir=directory();
    wstring exe;
    // UTF-16LE without BOM, written by the elevated host.
    ifstream input((dir+L"worker.path").c_str(),ios::binary|ios::ate);
    auto length=static_cast<streamoff>(input.tellg());
    if(length<8||length>65534||length%2)return 91;
    exe.resize(static_cast<size_t>(length)/2);
    if(!input.seekg(0).read(reinterpret_cast<char*>(exe.data()),length)||exe[1]!=L':'||exe[2]!=L'\\'||
        exe.find(L'"')!=wstring::npos||exe.find(L'\0')!=wstring::npos||
        !exe.ends_with(L"\\alongdesk-worker.exe"))return 91;
    auto command=L"\""+exe+L"\" --full-seat "+to_wstring(id)+L" \""+dir.substr(0,dir.size()-1)+L"\"";
    HANDLE token=nullptr;
    if(!WTSQueryUserToken(id,&token)){outcome.error=GetLastError();return 92;}
    DWORD check=0,bytes=0;
    // The input seat must be able to send to elevated windows in this login.
    // Use only the linked token of the same user, then verify its session below.
    TOKEN_ELEVATION_TYPE elevation{};
    if(!GetTokenInformation(token,TokenElevationType,&elevation,sizeof(elevation),&bytes)){
        outcome.error=GetLastError();CloseHandle(token);return 93;
    }
    if(elevation==TokenElevationTypeLimited){
        TOKEN_LINKED_TOKEN linked{};
        if(!GetTokenInformation(token,TokenLinkedToken,&linked,sizeof(linked),&bytes)){
            outcome.error=GetLastError();CloseHandle(token);return 93;
        }
        CloseHandle(token);
        token=linked.LinkedToken;
    }
    LPVOID env=nullptr;
    BOOL queried=GetTokenInformation(token,TokenSessionId,&check,sizeof(check),&bytes);
    if(!queried||check!=id||!CreateEnvironmentBlock(&env,token,FALSE)){
        outcome.error=queried&&check!=id?ERROR_INVALID_DATA:GetLastError();
        CloseHandle(token);
        return 93;
    }
    WCHAR desktop[]=L"WinSta0\\Default";
    STARTUPINFOW startup{};startup.cb=sizeof(startup);startup.lpDesktop=desktop;
    PROCESS_INFORMATION proc{};
    BOOL ok=CreateProcessAsUserW(token,exe.c_str(),command.data(),nullptr,nullptr,FALSE,
        CREATE_UNICODE_ENVIRONMENT|CREATE_NO_WINDOW|CREATE_SUSPENDED,env,dir.c_str(),&startup,&proc);
    DWORD error=ok?0:GetLastError();
    DestroyEnvironmentBlock(env);CloseHandle(token);
    if(!ok){outcome.error=error;printf("seatLaunchError=%lu\n",error);return 94;}
    // Bind the pipe handshake to this specific user process, even if other sessions exist.
    FILE* peer=nullptr;
    bool recorded=false;
    if(!_wfopen_s(&peer,(dir+L"seat.id").c_str(),L"wx")){
        int count=fprintf(peer,"%lu %lu",id,proc.dwProcessId);
        recorded=fclose(peer)==0 && count>0;
    }
    if(!recorded||ResumeThread(proc.hThread)==MAXDWORD){
        outcome.error=recorded?GetLastError():ERROR_WRITE_FAULT;
        printf("seatMetadataFailed=1\n");
        TerminateProcess(proc.hProcess,95);
    }
    CloseHandle(proc.hThread);
    DWORD result=95;
    if(WaitForSingleObject(proc.hProcess,INFINITE)!=WAIT_OBJECT_0 || !GetExitCodeProcess(proc.hProcess,&result)){
        if(!outcome.error)outcome.error=GetLastError();
        result=95;
    }
    CloseHandle(proc.hProcess);
    printf("inputWorkerResult=%lu\n",result);
    return result<=255?static_cast<int>(result):95;
}

static int run(PCWSTR nonce){
    full::Api api;
    if(int rc=api.status())return outcome.fail(rc,"preflight");
    const auto console=WTSGetActiveConsoleSessionId();
    vector<DWORD> before,now;
    if(!console||console==MAXDWORD||!snapshot("before",before)||!contains(before,console))return outcome.fail(44,"broker");
    unique_ptr<WPF_Receiver,decltype(&WPF_StopReceiver)> receiver(nullptr,WPF_StopReceiver);
    auto dir=directory();
    if(GetFileAttributesW((dir+L"desktop-audio").c_str())!=INVALID_FILE_ATTRIBUTES){
        wstring device;
        if(!getline(wifstream((dir+L"desktop-audio").c_str()),device) || device.empty())return outcome.fail(130,"audioDescriptor");
        WPF_Receiver* stream=nullptr;
        auto hr=WPF_StartReceiver(device.c_str(),5000,&stream);
        printf("audioReceiver=0x%08lx\n",hr);
        if(FAILED(hr))return outcome.fail(130,"audioReceiver",hr);
        receiver.reset(stream);
    }
    console_login::Request request;
    if(!request.read(nonce,console))return outcome.fail(39,"broker");
    full::Params p{};
    p.Size=full::v1;
    p.Kind=full::WTSHeadlessSessionKindFull;
    p.ParentSessionId=console;
    p.LogonTimeoutMs=30000;
    p.cbAuthIdentity=request.size;
    p.pAuthIdentity=reinterpret_cast<SEC_WINNT_AUTH_IDENTITY_EX2*>(request.storage);
    if(console!=WTSGetActiveConsoleSessionId())return outcome.fail(38,"sessionCreate");
    LONG sid=-1;
    SetLastError(0);
    BOOL ok=api.create(&p,&sid);
    DWORD error=ok?0:GetLastError();
    request.reset();
    printf("create=%d error=%lu id=%ld\n",ok,error,sid);
    outcome.error=error;
    if(!ok)return outcome.fail(32,"sessionCreate");
    outcome.created=true;
    const auto id=static_cast<DWORD>(sid);
    if(sid<=0||id==console||contains(before,id)||id==WTSGetActiveConsoleSessionId())return outcome.fail(33,"sessionCreate");
    // Publish only the verified new login, before waiting for the display and seat.
    if(receiver)ofstream((dir+L"full.id").c_str())<<id;
    outcome.id=id;
    for(int i=0;i<100 && !(outcome.time=logonTime(id));++i)Sleep(100);
    const auto createdAt=outcome.time;
    if(!createdAt)return outcome.fail(34,"sessionIdentity");
    outcome.publish(-1);
    int worker=96;
    if(snapshot("created",now)&&contains(now,id)&&console==WTSGetActiveConsoleSessionId()&&logonTime(id)==createdAt)
        worker=launchSeat(id);
    outcome.seat=worker;
    if(worker)outcome.fail(worker,worker>=131&&worker<=133?"display":worker>=91&&worker<=96?"seatLaunch":"seat");
    if(!snapshot("exit",now))return outcome.fail(35,"cleanup");
    if(!contains(now,id)){outcome.signedOut=true;printf("signedOut=1\n");return worker;}
    if(id==WTSGetActiveConsoleSessionId())return outcome.fail(34,"sessionIdentity");
    if(logonTime(id)!=createdAt){
        printf("logonTimeMismatch=1\n");
        return outcome.fail(34,"sessionIdentity");
    }
    BOOL closed=api.stop(sid);
    if(!closed && !outcome.stage)outcome.error=GetLastError();
    printf("stop=%d error=%lu\n",closed,closed?0:GetLastError());
    for(int i=0;i<40;i++){
        Sleep(500);
        if(!snapshot("cleanup",now))return outcome.fail(35,"cleanup");
        if(!contains(now,id)){outcome.signedOut=true;printf("signedOut=1\n");return worker;}
    }
    return outcome.fail(36,"logoff");
}
static DWORD WINAPI brokerControl(DWORD control,DWORD,LPVOID,LPVOID) {
    return control==SERVICE_CONTROL_INTERROGATE?NO_ERROR:ERROR_CALL_NOT_IMPLEMENTED;
}
static DWORD tryServiceCall(PCWSTR nonce){
    if(selfSession()!=0||directory().empty())return 41;
    FILE* log=nullptr;
    if(_wfreopen_s(&log,(directory()+L"broker.log").c_str(),L"wx",stdout)||!log)return 43;
    setvbuf(stdout,nullptr,_IONBF,0);
    auto com=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    int result=FAILED(com)?outcome.fail(130,"comInitialize",com):run(nonce);
    outcome.publish(result);
    if(SUCCEEDED(com))CoUninitialize();
    printf("serviceResult=%d\n",result);
    fclose(log);
    return result;
}
static void WINAPI brokerMain(DWORD argc,LPWSTR* argv){
    auto handle=RegisterServiceCtrlHandlerExW(brokerName,brokerControl,nullptr);
    if(!handle)return;
    SERVICE_STATUS state{}; state.dwServiceType=SERVICE_WIN32_OWN_PROCESS;
    state.dwCurrentState=SERVICE_RUNNING;
    if(!SetServiceStatus(handle,&state))return;
    DWORD result=argc==2?tryServiceCall(argv[1]):46;
    state.dwCurrentState=SERVICE_STOPPED;
    if(result!=0){
        state.dwWin32ExitCode=ERROR_SERVICE_SPECIFIC_ERROR;
        state.dwServiceSpecificExitCode=result;
    }
    SetServiceStatus(handle,&state);
}

int wmain(int argc,wchar_t** argv){
    if(argc!=2||wcscmp(argv[1],L"--broker"))return 40;
    SERVICE_TABLE_ENTRYW table[]={{brokerName,brokerMain},{nullptr,nullptr}};
    return StartServiceCtrlDispatcherW(table)?0:40;
}
#endif
