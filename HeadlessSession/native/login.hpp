#pragma once
#include <sddl.h>
#include <wincrypt.h>
#include <dpapi.h>
#include <objbase.h>

// One SSPI identity for one local sign-in. The service clears the shared page on receipt.
namespace console_login {
constexpr DWORD maxBytes=32768;
struct Page { DWORD size; BYTE protectedData[maxBytes]; };
struct Identity {
    PSEC_WINNT_AUTH_IDENTITY_OPAQUE handle=nullptr;
    Identity()=default;
    Identity(const Identity&)=delete;
    ~Identity(){if(handle)SspiFreeAuthIdentity(handle);}
};
struct Packed {
    char* data=nullptr;
    ULONG count=0;
    void reset(){
        if(data){SecureZeroMemory(data,count);SspiLocalFree(data);}
        data=nullptr;count=0;
    }
    ~Packed(){reset();}
};
struct Channel {
    HANDLE section=nullptr;
    Page* view=nullptr;
    bool owner=false;
    bool open(PCWSTR nonce,bool create) {
        GUID guid{};
        if(!nonce || wcslen(nonce)!=38 || FAILED(CLSIDFromString(nonce,&guid)))return false;
        WCHAR canonical[40]{};
        if(!StringFromGUID2(guid,canonical,_countof(canonical))||wcscmp(canonical,nonce))return false;
        auto name=wstring(L"Global\\AlongDesk-FullLogin-")+canonical;
        if(create) {
            PSECURITY_DESCRIPTOR acl=nullptr;
            if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:P(A;;GA;;;SY)(A;;GA;;;BA)",SDDL_REVISION_1,&acl,nullptr))return false;
            SECURITY_ATTRIBUTES attr{sizeof(attr),acl,FALSE};
            SetLastError(0);
            section=CreateFileMappingW(INVALID_HANDLE_VALUE,&attr,PAGE_READWRITE,0,sizeof(Page),name.c_str());
            auto error=GetLastError();
            LocalFree(acl);
            if(!section || error==ERROR_ALREADY_EXISTS)return false;
            owner=true;
        } else section=OpenFileMappingW(FILE_MAP_READ|FILE_MAP_WRITE,FALSE,name.c_str());
        if(!section)return false;
        view=static_cast<Page*>(MapViewOfFile(section,FILE_MAP_READ|FILE_MAP_WRITE,0,0,sizeof(Page)));
        return view!=nullptr;
    }
    ~Channel(){
        if(view){if(owner)SecureZeroMemory(view,sizeof(Page));UnmapViewOfFile(view);}
        if(section)CloseHandle(section);
    }
};
static bool matchAccount(PSEC_WINNT_AUTH_IDENTITY_OPAQUE a,PSEC_WINNT_AUTH_IDENTITY_OPAQUE b) {
    BOOLEAN same=FALSE, identical=FALSE;
    return SspiCompareAuthIdentities(a,b,&same,&identical)==SEC_E_OK && same;
}
struct Request {
    alignas(16) BYTE storage[maxBytes]{};
    ULONG size=0;
    bool read(PCWSTR name,DWORD console) {
        Channel ch;
        if(!ch.open(name,false))return false;
        size=ch.view->size;
        if(size<sizeof(DWORD)||size>maxBytes)return false;
        memcpy(storage,ch.view->protectedData,maxBytes);
        SecureZeroMemory(ch.view,sizeof(Page));
        if(!CryptUnprotectMemory(storage,maxBytes,CRYPTPROTECTMEMORY_CROSS_PROCESS))return false;
        Identity actual;
        if(SspiUnmarshalAuthIdentity(size,reinterpret_cast<char*>(storage),&actual.handle)!=SEC_E_OK)return false;
        DefaultIdentity current;
        full::Params info{};
        if(!current.prepare(info,console))return false;
        return matchAccount(actual.handle,reinterpret_cast<PSEC_WINNT_AUTH_IDENTITY_OPAQUE>(info.pAuthIdentity));
    }
    void reset(){SecureZeroMemory(storage,sizeof(storage));size=0;}
    ~Request(){reset();}
};
inline bool write(Channel& ch,PSEC_WINNT_AUTH_IDENTITY_OPAQUE chosen){
    Packed packed;
    if(SspiMarshalAuthIdentity(chosen,&packed.count,&packed.data)!=SEC_E_OK ||
       packed.count<sizeof(DWORD)||packed.count>maxBytes)return false;
    Request privateCopy;
    privateCopy.size=packed.count;
    memcpy(privateCopy.storage,packed.data,packed.count);
    packed.reset();
    if(!CryptProtectMemory(privateCopy.storage,maxBytes,CRYPTPROTECTMEMORY_CROSS_PROCESS))return false;
    ch.view->size=privateCopy.size;
    memcpy(ch.view->protectedData,privateCopy.storage,maxBytes);
    return true;
}
}
