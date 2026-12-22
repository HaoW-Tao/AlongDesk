// Exercise the actual routing table without activating a device or requiring admin.
#include "Router.cpp"
#include <cstdio>
#include <cstdlib>
#define EXPECT(x)                                                                                            \
    do {                                                                                                     \
        if (!(x)) {                                                                                          \
            fprintf(stderr, "Failed at %d: %s\n", __LINE__, #x);                                             \
            std::exit(1);                                                                                    \
        }                                                                                                    \
    } while (false)

static void WINAPI visit(void* context, DWORD, DWORD, const GUID*, LPCWSTR, BOOL) {
    auto* r = static_cast<SA_Router*>(context);
    SA_Status status{};
    EXPECT(SA_GetStatus(r, &status) == S_OK); // visitor is called outside the lock
}
int main() {
    Header header{};
    std::vector<Slot> slots(300);
    SA_Router r;
    r.view.header = &header;
    r.view.slots = slots;
    auto console = r.console;
    DWORD other = console + 1, third = console + 2;
    EXPECT(SA_Attach(&r, 0) == E_INVALIDARG && SA_Attach(&r, console) == E_INVALIDARG);
    EXPECT(FAILED(SA_SetVolume(&r, third, 1, FALSE)));
    EXPECT(SA_SetVolume(&r, console, NAN, FALSE) == E_INVALIDARG);
    EXPECT(SA_SetVolume(&r, console, -1, FALSE) == E_INVALIDARG);
    auto status = [&]() {
        SA_Status s{};
        EXPECT(SA_GetStatus(&r, &s) == S_OK);
        return s;
    };
    auto gain = [&](unsigned n) {
        GUID k{n};
        Route rule;
        auto& stream = r.streams.at(k);
        EXPECT(stream.slot < slots.size() && slots[stream.slot].load(k, rule));
        return rule;
    };
    // Two processes share one mixer instance. One process owns multiple streams.
    r.levels[L"shared"].fill(0.5f);
    r.levels[L"system"].fill(0.7f);
    r.track(GUID{1}, console, 100, L"shared");
    r.track(GUID{2}, console, 200, L"shared");
    r.track(GUID{3}, console, 100, L"system");
    r.track(GUID{4}, console, 300, L"waiting");
    EXPECT(status().consoleStreams == 3 && status().pendingStreams == 1);
    EXPECT(gain(1).gains[0] == 0.5f && gain(2).gains[0] == 0.5f && gain(3).gains[0] == 0.7f);
    r.levels[L"waiting"].fill(1);
    EXPECT(SA_SetVolume(&r, console, 0.5f, FALSE) == S_OK);
    EXPECT(gain(1).gains[0] == 0.25f && gain(4).gains[0] == 0.5f);
    r.track(GUID{5}, other, 400, L"shared");
    EXPECT(status().secondaryStreams == 0);
    EXPECT(SA_Attach(&r, other) == S_OK && gain(5).gains[0] == 0);
    EXPECT(header.muteNew);
    EXPECT(SA_SetVolume(&r, other, 0.8f, FALSE) == S_OK);
    EXPECT(!header.muteNew);
    EXPECT(SA_Attach(&r, other) == S_FALSE);
    for (unsigned i = 6; i <= 299; ++i)
        r.track(GUID{i}, other, 400 + i, L"new");
    EXPECT(status().secondaryStreams == 295);
    EXPECT(gain(299).action == Action::scale && gain(299).gains[0] == 0.8f);
    EXPECT(SA_Attach(&r, third) == S_OK);
    r.track(GUID{300}, third, 600, L"system");
    r.track(GUID{301}, third, 700, L"late");
    EXPECT(status().overflows == 1 && status().pendingStreams == 1);
    EXPECT(SA_VisitStreams(&r, visit, &r) == S_OK);
    EXPECT(SA_Detach(&r, other) == S_OK);
    EXPECT(SA_SetVolume(&r, third, 0.7f, FALSE) == S_OK && gain(301).gains[0] == 0.7f);
    EXPECT(!header.muteNew);
    EXPECT(status().pendingStreams == 0);
    EXPECT(SA_Attach(&r, other) == S_OK && gain(5).gains[0] == 0);
    r.view.header = nullptr;
    puts("Shared sessions, late matches, 3 logins, volume, capacity and slot reuse OK");
}
