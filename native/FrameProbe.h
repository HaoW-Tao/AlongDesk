#pragma once
// A synthetic scroll and a complementary frame code sampled after desktop composition.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cstdio>
#include <cmath>
#include <vector>
#include <utility>
#include <mmsystem.h>
#include <winrt/base.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "windowsapp.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "winmm.lib")


#include <algorithm>
namespace frames {
using Stopped = BOOL (__stdcall*)();
using Frame = void (__stdcall*)(double,int);
constexpr int N=20;
struct Stats { int samples{}, covered{}, invalid{}, focus{}, missed{}, colorErrors{}; };
struct Pattern {
    int W, H;
    int S=std::clamp(W/128, 8, 64);
    int X=(W-(N+4)*S)/2, Y=H/5;
};
// Neutral / red / green / blue control patches beside the moving frame ID.
constexpr DWORD colors[] = {0x808080, 0xA05050, 0x50A050, 0x5050A0};
inline double now() {
    LARGE_INTEGER t, f;
    QueryPerformanceCounter(&t); QueryPerformanceFrequency(&f);
    return t.QuadPart * 1000.0 / f.QuadPart;
}
struct Image {
    HDC dc;
    DWORD* pixels;
    HBITMAP bitmap;
    HGDIOBJ old;
    Image(int w, int h) {
        BITMAPINFO b{};
        b.bmiHeader = {sizeof(BITMAPINFOHEADER), w, -h, 1, 32, BI_RGB};
        dc = CreateCompatibleDC(nullptr);
        bitmap = CreateDIBSection(dc,&b,DIB_RGB_COLORS,(void**)&pixels,nullptr,0);
        old = SelectObject(dc,bitmap);
    }
    bool valid() const { return dc && pixels && bitmap && old; }
    ~Image() { SelectObject(dc,old); DeleteObject(bitmap); DeleteDC(dc); }
};

inline LRESULT CALLBACK probe(HWND hwnd, UINT msg, WPARAM w, LPARAM l) {
#ifdef ALONGDESK_FIXTURE
    if(msg==WM_KEYDOWN && w==VK_F8) SetWindowTextW(hwnd,L"PreviewProbe F8");
    if(msg==WM_LBUTTONUP) SetWindowTextW(hwnd,L"PreviewProbe Click");
#endif
    return DefWindowProcW(hwnd,msg,w,l);
}
struct Timer {
    Timer() { timeBeginPeriod(1); }
    ~Timer() { timeEndPeriod(1); }
};
inline HRESULT draw(Pattern pattern, int rate, int seconds, Stopped stop, Frame report) {
    auto [W,H,S,X,Y]=pattern;
    DWORD session;
    if (!ProcessIdToSessionId(GetCurrentProcessId(),&session) || session==WTSGetActiveConsoleSessionId() ||
        GetSystemMetrics(SM_CXSCREEN)!=W || GetSystemMetrics(SM_CYSCREEN)!=H ||
        W<320 || H<200 || rate<1 || rate>400) return E_INVALIDARG;
    Timer timer;
    WNDCLASSW wc{};
    wc.lpfnWndProc=probe; wc.hInstance=GetModuleHandleW(nullptr); wc.lpszClassName=L"AlongDeskPreviewProbe";
    RegisterClassW(&wc);
    DWORD style=WS_EX_TOPMOST;
#ifndef ALONGDESK_FIXTURE
    style|=WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW;
#endif
    HWND window=CreateWindowExW(style,wc.lpszClassName,
        L"PreviewProbe",WS_POPUP,0,0,W,H,nullptr,nullptr,wc.hInstance,nullptr);
    if(!window) return HRESULT_FROM_WIN32(GetLastError());
    ShowWindow(window,style==WS_EX_TOPMOST ? SW_SHOW : SW_SHOWNOACTIVATE);
    Image scene(W*2,H), frame(W,H);
    if(!scene.valid() || !frame.valid()) { DestroyWindow(window); return E_OUTOFMEMORY; }
    for(int y=0;y<H;y++) for(int x=0;x<W*2;x++) {
        int v=35+((x%W+y/2)%160)/4+((y/90+x/90)%2)*12;
        scene.pixels[2*W*y+x]=RGB(v+38,v+15,v);
    }
    HDC dst=GetDC(window);
    if(!dst) { DestroyWindow(window); return E_FAIL; }
    double start=now();
    for(int id=1; id<=seconds*rate; ++id) {
        MSG msg;
        while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)) {
            TranslateMessage(&msg); DispatchMessageW(&msg);
        }
        if(stop() || !IsWindow(window) || now()>start+seconds*1000) break;
        double due=start+(id-1)*1000.0/rate;
        while(now()<due) { if(due-now()>1.5) Sleep(1); else YieldProcessor(); }
        BitBlt(frame.dc,0,0,W,H,scene.dc,(id*4)%W,0,SRCCOPY);
        GdiFlush();
        for(int y=0;y<2*S;y++) for(int x=0;x<(N+4)*S;x++) {
            if (x>=N*S) {
                frame.pixels[(Y+y)*W+X+x]=colors[x/S-N];
                continue;
            }
            bool light=((0xA0000|id)>>(x/S)&1) ^ (y>=S);
            frame.pixels[(Y+y)*W+X+x]=light?0x8495A8:0x142538;
        }
        double submit=now();
        BitBlt(dst,0,0,W,H,frame.dc,0,0,SRCCOPY);
        GdiFlush();
        report(submit,id);
    }
    ReleaseDC(window,dst);
    if(IsWindow(window)) DestroyWindow(window);
    return S_OK;
}

inline HRESULT read(HWND window, Pattern pattern, int seconds, Stopped stop, Frame report, Stats& stats, double* begin=nullptr, const int* draw=nullptr) {
    auto [W,H,S,X,Y]=pattern;
    RECT r{};
    if(!GetClientRect(window,&r) || r.right<=0 || r.bottom<=0 || W<=0 || H<=0) return E_INVALIDARG;
    auto sx=[&](int x){ return draw ? draw[0]+MulDiv(x,draw[2],W) : MulDiv(x,r.right,W); };
    auto sy=[&](int y){ return draw ? draw[1]+MulDiv(y,draw[3],H) : MulDiv(y,r.bottom,H); };
    int left=sx(X), top=sy(Y), width=sx(X+(N+4)*S)-left, height=sy(Y+2*S)-top;
    if(width<3*(N+4) || height<6) return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
    HWND root=GetAncestor(window,GA_ROOT);
    Timer timer;
    using namespace winrt;
    try {
        com_ptr<IDXGIFactory1> factory;
        check_hresult(CreateDXGIFactory1(__uuidof(IDXGIFactory1),factory.put_void()));
        com_ptr<IDXGIOutput1> monitor;
        com_ptr<IDXGIAdapter1> adapter;
        DXGI_OUTPUT_DESC desc{};
        HMONITOR target=MonitorFromWindow(window,MONITOR_DEFAULTTONEAREST);
        for (UINT a=0; !monitor; ++a) {
            adapter=nullptr;
            check_hresult(factory->EnumAdapters1(a,adapter.put()));
            for (UINT i=0;; ++i) {
                com_ptr<IDXGIOutput> output;
                HRESULT hr=adapter->EnumOutputs(i,output.put());
                if (hr==DXGI_ERROR_NOT_FOUND) break;
                check_hresult(hr);
                check_hresult(output->GetDesc(&desc));
                if (desc.Monitor==target) { monitor=output.as<IDXGIOutput1>(); break; }
            }
        }
        com_ptr<ID3D11Device> device;
        com_ptr<ID3D11DeviceContext> context;
        check_hresult(D3D11CreateDevice(adapter.get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,
            D3D11_SDK_VERSION,device.put(),nullptr,context.put()));
        com_ptr<IDXGIOutputDuplication> desktop;
        check_hresult(monitor->DuplicateOutput(device.get(),desktop.put()));
        D3D11_TEXTURE2D_DESC shape{};
        shape.Width=width; shape.Height=height;
        shape.MipLevels=shape.ArraySize=shape.SampleDesc.Count=1;
        shape.Usage=D3D11_USAGE_STAGING;
        shape.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        shape.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        com_ptr<ID3D11Texture2D> strip;
        check_hresult(device->CreateTexture2D(&shape,nullptr,strip.put()));
        LARGE_INTEGER frequency;
        QueryPerformanceFrequency(&frequency);
        auto& [samples,covered,invalid,focus,missed,colorErrors]=stats;
        double start=now(), end=start+seconds*1000;
        if(begin) *begin=start;
        int last=-1;
        if(desc.Rotation!=DXGI_MODE_ROTATION_IDENTITY) return DXGI_ERROR_UNSUPPORTED;
        while(now()<end && !stop() && IsWindowVisible(window)) {
            DXGI_OUTDUPL_FRAME_INFO info{};
            com_ptr<IDXGIResource> image;
            HRESULT hr=desktop->AcquireNextFrame(20,&info,image.put());
            if (hr==DXGI_ERROR_WAIT_TIMEOUT) continue;
            check_hresult(hr);
            if (!info.LastPresentTime.QuadPart) { desktop->ReleaseFrame(); continue; }
            ++samples;
            if(info.AccumulatedFrames>1) missed+=info.AccumulatedFrames-1;
            if (GetForegroundWindow()==root) ++focus;
            RECT current{};
            if(!GetClientRect(window,&current) || !EqualRect(&current,&r)) return E_ABORT;
            POINT origin{left,top};
            auto area=desc.DesktopCoordinates;
            if (!ClientToScreen(window,&origin) || !PtInRect(&area,origin) ||
                origin.x+int(shape.Width)>area.right || origin.y+height>area.bottom ||
                GetAncestor(WindowFromPoint(origin),GA_ROOT)!=root) {
                ++covered; desktop->ReleaseFrame(); continue;
            }
            UINT x=origin.x-area.left,y=origin.y-area.top;
            D3D11_BOX box{x,y,0,x+shape.Width,y+shape.Height,1};
            context->CopySubresourceRegion(strip.get(),0,0,0,0,image.as<ID3D11Texture2D>().get(),0,&box);
            check_hresult(desktop->ReleaseFrame());
            D3D11_MAPPED_SUBRESOURCE data{};
            check_hresult(context->Map(strip.get(),0,D3D11_MAP_READ,0,&data));
            double at=info.LastPresentTime.QuadPart*1000.0/frequency.QuadPart;
            if(begin && (at<start || at>=end)) { context->Unmap(strip.get(),0); continue; }
            int code=0;
            auto pixel=[&](int i,int row){
                auto x=sx(X+i*S+S/2)-left;
                auto y=sy(Y+row*S+S/2)-top;
                return (BYTE*)data.pData+y*data.RowPitch+x*4;
            };
            for(int i=0;i<N;i++) {
                int d=int(pixel(i,0)[1])-int(pixel(i,1)[1]);
                if(abs(d)<35) {code=0;break;}
                if(d>0) code|=1<<i;
            }
            int bad=0;
            for(int i=0;i<4;i++) {
                BYTE* px=pixel(N+i,0);
                for(int c=0;c<3;c++)
                    if(abs(int(px[c])-int((colors[i]>>(c*8))&255))>48) { ++bad; break; }
            }
            if(bad>=2) ++colorErrors;
            context->Unmap(strip.get(),0);
            int id=(code>>16)==10 ? code&65535 : -1;
            if (id<0) ++invalid;
            if(id!=last) report(at,id);
            last=id;
        }
        return stop() || !IsWindowVisible(window) ? E_ABORT : S_OK;
    } catch (winrt::hresult_error const& error) { return error.code(); }
}
}
