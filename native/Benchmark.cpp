#include "FrameProbe.h"
#include <pdh.h>
#include <pdhmsg.h>
#include <map>
#include <string>
#pragma comment(lib,"pdh.lib")

namespace {
struct Counters {
    PDH_HQUERY query{};
    PDH_HCOUNTER values[5]{};
    explicit Counters(BOOL full) {
        if(PdhOpenQueryW(nullptr,0,&query)!=ERROR_SUCCESS) return;
        const wchar_t* paths[]={
            L"\\RemoteFX Graphics(*)\\Input Frames/Second",
            L"\\RemoteFX Graphics(*)\\Output Frames/Second",
            L"\\RemoteFX Graphics(*)\\Frames Skipped/Second - Insufficient Server Resources",
            L"\\Processor(_Total)\\% Processor Time",
            L"\\GPU Engine(*)\\Utilization Percentage"
        };
        for(int i=full?3:0;i<5;i++) PdhAddEnglishCounterW(query,paths[i],0,&values[i]);
        PdhCollectQueryData(query);
    }
    ~Counters() { if(query) PdhCloseQuery(query); }

    // Never combine separate RDP sessions. GPU usage is the busiest physical engine.
    static double get(PDH_HCOUNTER h, bool gpu) {
        DWORD n=0, count=0;
        if(!h || PdhGetFormattedCounterArrayW(h,PDH_FMT_DOUBLE,&n,&count,nullptr)!=PDH_MORE_DATA) return -1;
        std::vector<BYTE> data(n);
        auto items=reinterpret_cast<PDH_FMT_COUNTERVALUE_ITEM_W*>(data.data());
        if(PdhGetFormattedCounterArrayW(h,PDH_FMT_DOUBLE,&n,&count,items)!=ERROR_SUCCESS) return -1;
        std::map<std::wstring,double> engines;
        double result=-1;
        for(DWORD i=0;i<count;i++) {
            const auto& v=items[i].FmtValue;
            if(v.CStatus!=PDH_CSTATUS_VALID_DATA && v.CStatus!=PDH_CSTATUS_NEW_DATA) continue;
            if(!gpu) return count==1 ? v.doubleValue : -1;
            const auto key=wcsstr(items[i].szName,L"luid_");
            if(key) result=(std::max)(result,engines[key]+=v.doubleValue);
        }
        return (std::min)(result,100.0);
    }

    void finish(double* counters) {
        if(!query || PdhCollectQueryData(query)!=ERROR_SUCCESS) return;
        for(int i=0;i<5;i++) counters[i]=get(values[i],i==4);
    }
};
}

#define API extern "C" __declspec(dllexport) HRESULT __stdcall
API DrawBenchmark(int fps,frames::Stopped stop,frames::Frame report) try {
    return frames::draw({GetSystemMetrics(SM_CXSCREEN),GetSystemMetrics(SM_CYSCREEN)},fps,65,stop,report);
} catch(...) { return winrt::to_hresult(); }

API ReadBenchmark(HWND viewport,int w,int h,int seconds,frames::Stopped stop,frames::Frame report,
                  frames::Stats* stats,double* counters,const int* draw,BOOL full) try {
    Counters perf(full);
    HRESULT hr=frames::read(viewport,{w,h},seconds,stop,report,*stats,counters+5,draw);
    if(SUCCEEDED(hr)) perf.finish(counters);
    return hr;
} catch(...) { return winrt::to_hresult(); }
