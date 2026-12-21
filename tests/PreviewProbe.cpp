// Child: PreviewProbe draw SESSION FPS SECONDS output.csv
// Main:  PreviewProbe read HOST_PID SECONDS output.csv
// Sample only the complementary ID strip at 1:1, 1:2 or 1:4 in a PiP window.
#define ALONGDESK_FIXTURE
#include "../native/FrameProbe.h"
DWORD owner;
HWND window;
BOOL CALLBACK findViewer(HWND hwnd, LPARAM) {
    DWORD pid;
    GetWindowThreadProcessId(hwnd,&pid);
    if (pid == owner && IsWindowVisible(hwnd) && !GetWindow(hwnd,GW_OWNER)) {
        window = hwnd; return FALSE;
    }
    return TRUE;
}

std::vector<std::pair<double,int>> logFrames;
void __stdcall append(double time,int id) { logFrames.emplace_back(time,id); }
BOOL __stdcall keepRunning() { return FALSE; }
int wmain(int argc, wchar_t** argv) {
    if(argc!=5 && argc!=6) return 1;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    bool draw = !wcscmp(argv[1],L"draw") && argc==6;
    int seconds = _wtoi(argv[argc-2]);
    if(seconds<1 || seconds>90) return 2;
    FILE* out = _wfopen(argv[argc-1],L"wb");
    if(!out) return 3;
    frames::Pattern pattern{2560,1440,16,1600,220};
    HRESULT hr;
    if(draw) {
        DWORD session;
        if(!ProcessIdToSessionId(GetCurrentProcessId(),&session) || session!=DWORD(_wtoi(argv[2]))) return 4;
        hr=frames::draw(pattern,_wtoi(argv[3]),seconds,keepRunning,append);
    } else {
        if(wcscmp(argv[1],L"read")) return 5;
        owner=_wtoi(argv[2]); EnumWindows(findViewer,0);
        RECT r{}; GetClientRect(window,&r);
        fprintf(out,"# client=%ldx%ld\n",r.right,r.bottom);
        int W=pattern.W,H=pattern.H;
        int scale=r.right ? W/r.right : 0;
        if(!window || (scale!=1 && scale!=2 && scale!=4) || r.right*scale!=W || r.bottom*scale!=H) return 6;
        frames::Stats s;
        hr=frames::read(window,pattern,seconds,keepRunning,append,s);
        fprintf(out,"# samples=%d covered=%d invalid=%d viewerForeground=%d missed=%d colorErrors=%d\n",
            s.samples,s.covered,s.invalid,s.focus,s.missed,s.colorErrors);
    }
    if(FAILED(hr)) { fprintf(out,"# DXGI error=0x%08X\n",unsigned(hr)); return 7; }
    for(auto [time,id]:logFrames) fprintf(out,"%.4f,%d\n",time,id);
    fclose(out);
    return 0;
}
