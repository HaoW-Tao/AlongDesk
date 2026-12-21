#pragma once
#include <algorithm>
#include <string>
#include <string_view>
#include <cwchar>
#include <vector>

namespace audio {
struct Sample {
    float appPeak=0, outputPeak=0, volume=0;
    bool muted=false;
    std::wstring endpoint;
};

enum class State { Output, Silent, Muted, Unknown };

constexpr State classify(float app,float output,bool muted) {
    if(muted)return State::Muted;
    if(!(app>0.0001f))return State::Unknown;
    // The render meter can retain a nonzero residue below the published 8-decimal
    // precision even with an ETW-confirmed zero policy gain. Never count it as sound.
    return output>=0.000000005f ? State::Output : State::Silent;
}

inline bool headless(std::wstring_view station) {
    constexpr std::wstring_view name=L"headless";
    return station.size()>=name.size() &&
        _wcsnicmp(station.data(),name.data(),name.size())==0 &&
        (station.size()==name.size() || station[name.size()]==L'#');
}

template<class Probe>
State inspect(Probe probe,Sample& s) {
    s=probe();
    auto result=classify(s.appPeak,s.outputPeak,s.muted);
    if(result!=State::Silent)return result;
    auto previous=s.endpoint;
    s=probe();
    return previous==s.endpoint ? classify(s.appPeak,s.outputPeak,s.muted) : State::Unknown;
}

inline bool approved(const std::vector<std::wstring>& running,const std::vector<std::wstring>& allowed) {
    return std::all_of(running.begin(),running.end(),[&](const auto& name){
        return std::find(allowed.begin(),allowed.end(),name)!=allowed.end();
    });
}

// SCM lists dependents in reverse startup order. Pre-open all handles before
// changing anything. Restore every acknowledged stop, including timeout paths.
template<class Services>
void restart(Services& services) {
    size_t stopped=0;
    try {
        for(auto& service:services) {
            service.stop();
            ++stopped;
            service.awaitStop();
        }
    } catch(...) {
        while(stopped)services[--stopped].restore();
        throw;
    }
    while(stopped)services[--stopped].restore();
}
}
