#pragma once
#include <windows.h>
#ifdef SA_BUILD
#define SA_API __declspec(dllexport)
#else
#define SA_API __declspec(dllimport)
#endif
#ifdef __cplusplus
extern "C" {
#endif

typedef struct SA_Router SA_Router;
typedef struct SA_Receiver SA_Receiver;
typedef struct SA_Mixer SA_Mixer;

typedef struct SA_Status {
    DWORD capacity, consoleStreams, secondaryStreams, pendingStreams;
    DWORD overflows, lostEvents;
    BOOL receiverReady;
} SA_Status;

// All start/stop calls belong to the owning process. Initialize COM (MTA) first.
// Pass the same IMMDevice ID to both sides. NULL selects the current default.
SA_API HRESULT WINAPI SA_StartRouter(LPCWSTR deviceId, SA_Router** router);
SA_API HRESULT WINAPI SA_StartReceiver(LPCWSTR deviceId, DWORD timeoutMs, SA_Receiver** receiver);
SA_API void WINAPI SA_StopReceiver(SA_Receiver* receiver);
SA_API void WINAPI SA_StopRouter(SA_Router* router);

// Call after creating a secondary login. Each new attachment starts muted.
SA_API HRESULT WINAPI SA_Attach(SA_Router* router, DWORD secondarySessionId);
SA_API HRESULT WINAPI SA_Detach(SA_Router* router, DWORD secondarySessionId);
SA_API HRESULT WINAPI SA_SetVolume(SA_Router* router, DWORD sessionId, float scalar, BOOL mute);
SA_API HRESULT WINAPI SA_GetStatus(SA_Router* router, SA_Status* status);
// The strings passed to the visitor are valid for this callback only.
typedef void(WINAPI* SA_Visitor)(void* context, DWORD login, DWORD pid, const GUID* stream,
                                 LPCWSTR instanceId, BOOL mapped);
SA_API HRESULT WINAPI SA_VisitStreams(SA_Router* router, SA_Visitor visitor, void* context);

// Run in an already logged-in participant to rediscover its pre-trace streams.
SA_API HRESULT WINAPI SA_Refresh(LPCWSTR deviceId);

// Optional, run in a participating desktop. Read the local Windows mixer strip
// and forward changes to SA_SetVolume using the host's authenticated IPC.
SA_API HRESULT WINAPI SA_StartMixer(LPCWSTR deviceId, LPCWSTR label, BOOL muted, SA_Mixer** mixer);
SA_API HRESULT WINAPI SA_ReadMixer(SA_Mixer* mixer, float* scalar, BOOL* muted);
SA_API void WINAPI SA_StopMixer(SA_Mixer* mixer);
#ifdef __cplusplus
}
#endif
