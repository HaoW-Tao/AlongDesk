#include "../native/ConsoleAudioPolicy.hpp"
#include <cassert>
#include <cstdio>

using namespace audio;
using namespace std;

static_assert(classify(.00128f,.00128f,false)==State::Output);
static_assert(classify(.00128f,0,false)==State::Silent);
static_assert(classify(.00128f,1.e-12f,false)==State::Silent);
static_assert(classify(.00128f,1.e-8f,false)==State::Output);
static_assert(classify(.00128f,0,true)==State::Muted);
static_assert(classify(0,0,false)==State::Unknown);
static_assert(classify(0,.06f,false)==State::Unknown);

struct Fake {
    int id;
    vector<int>& events;
    int fail;
    void stop() { if(fail==id)throw id; events.push_back(id); }
    void awaitStop() { if(fail==id+10)throw id; }
    void restore() noexcept { events.push_back(-id); }
};

static vector<int> cycle(int fail) {
    vector<int> events;
    vector<Fake> services{{1,events,fail},{2,events,fail},{3,events,fail}};
    try { audio::restart(services); }
    catch(int) {assert(fail!=0);}
    return events;
}

int main() {
    assert(headless(L"headless") && headless(L"Headless#2"));
    assert(!headless(L"console") && !headless(L"RDP-Tcp#2") && !headless(L"headlessOther"));
    Sample quiet{.00128f,0,.39f,false,L"a"};
    Sample other{.00128f,0,.39f,false,L"b"};
    Sample working{.00128f,.00128f,.39f,false,L"a"};
    Sample sample;
    int call=0;
    assert(inspect([&]{++call;return working;},sample)==State::Output && call==1);
    call=0;
    assert(inspect([&]{++call;return quiet;},sample)==State::Silent && call==2);
    call=0;
    assert(inspect([&]{return call++?working:quiet;},sample)==State::Output);
    call=0;
    assert(inspect([&]{return call++?other:quiet;},sample)==State::Unknown);
    assert(approved({},{}));
    assert(!approved({L"LightingService"},{}));
    assert(approved({L"LightingService"},{L"LightingService"}));
    assert(!approved({L"LightingService",L"New"},{L"LightingService"}));
    assert(!approved({L"LightingService"},{L"*"}));
    assert(cycle(0)==vector<int>({1,2,3,-3,-2,-1}));
    assert(cycle(1).empty());
    assert(cycle(3)==vector<int>({1,2,-2,-1}));
    assert(cycle(12)==vector<int>({1,2,-2,-1}));
    assert(cycle(13)==vector<int>({1,2,3,-3,-2,-1}));
    puts("Console audio policy checks passed. No device or service access.");
}
