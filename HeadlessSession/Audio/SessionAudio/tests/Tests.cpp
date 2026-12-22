#include "StreamHost.h"
#include "Graph.h"
#include <array>
#include <vector>
#include "session_audio.h"
#include <cstdio>
using namespace sa;
static void expect(bool value) {
    if (!value)
        throw E_FAIL;
}
static void testAggregation(IClassFactory* factory) {
    // Use a distinct controlling unknown, as AudioDG does for system effects.
    ComPtr<IUnknown> outer, inner, identity;
    check(factory->QueryInterface(IID_PPV_ARGS(&outer)));
    ComPtr<IAudioProcessingObject> apo;
    expect(factory->CreateInstance(outer.Get(), IID_PPV_ARGS(&apo)) == CLASS_E_NOAGGREGATION);
    check(factory->CreateInstance(outer.Get(), IID_PPV_ARGS(&inner)));
    check(inner.As(&apo));
    check(apo.As(&identity));
    expect(identity.Get() == outer.Get() && inner.Get() != outer.Get());
}
static void testRelay() {
    using namespace sa;
    Header header{};
    std::vector<Slot> slots(300);
    View view;
    struct Reset {
        View& v;
        ~Reset() { v.header = nullptr; }
    } reset{view};
    view.header = &header;
    view.slots = slots;
    header.highWater = LONG(slots.size());
    header.abi = version;
    header.broker = 12;
    header.ready = 1;
    header.heartbeat = GetTickCount64();
    Graph receiver;
    receiver.id.Data1 = 500;
    expect(receiver.lane.attach(receiver.id, 44100, 2, 8192));
    header.receiver.store(scaled(receiver.id, Action::receive, 1));
    auto render = [&](Graph& graph, float* samples, APO_BUFFER_FLAGS flags = BUFFER_VALID,
                      unsigned frames = 1) {
        APO_CONNECTION_PROPERTY p{reinterpret_cast<UINT_PTR>(samples), frames, flags,
                                  APO_CONNECTION_PROPERTY_SIGNATURE};
        graph.process(frames, p, view);
        return p.u32BufferFlags;
    };
    float out[4]{};
    expect(render(receiver, out, BUFFER_SILENT) == BUFFER_SILENT);
    Graph pending;
    pending.id.Data1 = 501;
    expect(pending.lane.attach(pending.id, 44100, 2, 8));
    header.muteNew = 1;
    expect(render(pending, out) == BUFFER_VALID); // pre-existing stream
    pending.pendingUntil = GetTickCount64() + 100;
    expect(render(pending, out) == BUFFER_SILENT);
    header.muteNew = 0;
    expect(render(pending, out) == BUFFER_VALID);
    header.muteNew = 1;
    pending.pendingUntil = GetTickCount64();
    expect(render(pending, out) == BUFFER_VALID);
    pending.pendingUntil = GetTickCount64() + 100;
    slots[0].store(scaled(pending.id, Action::scale, 1));
    expect(render(pending, out) == BUFFER_VALID && !pending.pendingUntil);
    header.muteNew = 0;
    auto sources = std::make_unique<Graph[]>(slots.size());
    for (unsigned i = 0; i < slots.size(); i++) {
        auto& s = sources[i];
        s.id.Data1 = i + 1;
        expect(s.lane.attach(s.id, 44100, i % 2 ? 1 : 2, 8));
        slots[i].store(scaled(s.id, Action::relay, 0.5f));
    }
    for (int pass = 0; pass < 3; pass++) {
        render(receiver, out, BUFFER_SILENT);
        for (unsigned i = 0; i < slots.size(); i++) {
            float input[2]{0.002f, 0.002f};
            expect(render(sources[i], input) == BUFFER_SILENT);
        }
        expect(render(receiver, out, BUFFER_SILENT) == BUFFER_VALID);
        expect(std::abs(out[0] - 0.3f) < 0.0001f && out[0] == out[1]);
    }
    Graph& main = sources[0];
    Graph& full = sources[1];
    float data[4]{0.5f, 0.25f, 0.75f, 0.5f};
    slots[0].store(scaled(main.id, Action::relay, 1));
    expect(render(main, data, BUFFER_VALID, 2) == BUFFER_SILENT);
    expect(render(receiver, out, BUFFER_SILENT) == BUFFER_VALID && out[1] == 0.25f);
    expect(render(receiver, out, BUFFER_SILENT) == BUFFER_VALID && out[0] == 0.75f);
    slots[1].store(scaled(full.id, Action::scale, 0));
    expect(render(full, data) == BUFFER_SILENT);
    slots[1].store(scaled(full.id, Action::scale, 0.5f));
    expect(render(full, data) == BUFFER_VALID && data[0] == 0.25f);
    // Slot reuse and receiver restart must not leak the preceding stream's audio.
    expect(render(main, data) == BUFFER_SILENT);
    slots[0].store({});
    expect(render(receiver, out, BUFFER_SILENT) == BUFFER_SILENT);
    expect(render(main, data) == BUFFER_VALID);
    slots[0].store(scaled(main.id, Action::relay, 1));
    expect(render(main, data) == BUFFER_SILENT);
    header.broker = 55;
    expect(render(receiver, out, BUFFER_SILENT) == BUFFER_SILENT);
    header.broker = 0;
    header.ready = 0;
    slots[1].store(scaled(full.id, Action::scale, 0));
    expect(render(full, data) == BUFFER_SILENT);
    expect(render(main, data) == BUFFER_VALID);
    header.heartbeat -= 3000;
    expect(render(full, data) == BUFFER_VALID);
    expect(render(main, data) == BUFFER_VALID);
    expect(!validVolume(NAN) && !validVolume(-0.1f) && !validVolume(1.1f));
    expect(SA_Attach(nullptr, 2) == E_POINTER);
    SA_Receiver* bad = nullptr;
    DWORD sid = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &sid);
    if (sid)
        expect(SA_StartReceiver(nullptr, 1, &bad) == E_ACCESSDENIED && !bad);
    puts("300 streams, mixed widths, slot reuse, stale routes and independent gain OK");
}
static void test() {
    testRelay();
    wchar_t exe[MAX_PATH]{};
    expect(GetModuleFileNameW(nullptr, exe, MAX_PATH) > 0);
    std::wstring file(exe);
    file.resize(file.find_last_of(L'\\') + 1);
    Module dll;
    dll.load((file + L"SessionEffect.dll").c_str());
    testAggregation(dll.factory.Get());
    Stream stream;
    stream.create(dll);
    // Windows proposes mono input and stereo output for a WinMM mono WAV.
    constexpr UINT rate = 44100;
    WAVEFORMATEX one{WAVE_FORMAT_IEEE_FLOAT, 1, rate, rate * 4, 4, 32, 0};
    WAVEFORMATEX two{WAVE_FORMAT_IEEE_FLOAT, 2, rate, rate * 8, 8, 32, 0};
    ComPtr<IAudioMediaType> mono, stereo, suggested;
    check(CreateAudioMediaType(&one, sizeof(one), &mono));
    check(CreateAudioMediaType(&two, sizeof(two), &stereo));
    expect(stream.apo->IsInputFormatSupported(stereo.Get(), mono.Get(), &suggested) == S_FALSE);
    expect(suggested.Get() == stereo.Get());
    ComPtr<IAudioSystemEffects2> fx;
    check(stream.apo.As(&fx));
    APO_REG_PROPERTIES* p = nullptr;
    check(stream.apo->GetRegistrationProperties(&p));
    expect(p && p->clsid == effectClass);
    CoTaskMemFree(p);
    expect(FAILED(stream.config->LockForProcess(0, nullptr, 0, nullptr)));
    stream.start(480);
    std::array<float, 960> in{}, out{};
    for (unsigned i = 0; i < in.size(); i++)
        in[i] = float(i) / 1000;
    expect(stream.process(in.data(), out.data(), 480) == BUFFER_VALID && in == out);
    expect(stream.process(in.data(), in.data(), 480) == BUFFER_VALID && in == out);
    expect(stream.process(nullptr, out.data(), 480, BUFFER_SILENT) == BUFFER_SILENT);
    expect(stream.process(in.data(), out.data(), 481) == BUFFER_INVALID);
    expect(stream.rt->CalcInputFrames(480) == 480 && stream.rt->CalcOutputFrames(480) == 480);
    check(stream.config->UnlockForProcess());
    stream.locked = false;
    check(stream.apo->Reset());
    for (auto hz : {32000U, 44100U, 48000U, 96000U, 192000U}) {
        for (auto width : {1, 2, 6, 8}) {
            stream.start(8192, hz, WORD(width));
            std::vector<float> data(size_t(width) * 8192, 0.25f);
            expect(stream.process(data.data(), data.data(), 8192) == BUFFER_VALID);
            check(stream.config->UnlockForProcess());
            stream.locked = false;
        }
    }
    puts("SessionEffect COM, format, bypass, in-place, silence, bounds and lifetime OK.");
}
int main() {
    try {
        check(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
        test();
        CoUninitialize();
        return 0;
    } catch (HRESULT hr) {
        printf("SFX test failed: 0x%08lx\n", hr);
        return 1;
    }
}
