#include "Effect.h"
#include <wrl/client.h>
#include <cstdio>
#include "Control.h"
using namespace sa;
int wmain(int argc, wchar_t** argv) {
    if (argc == 3 && !wcscmp(argv[1], L"size")) {
        auto slots = wcstoul(argv[2], nullptr, 10);
        if (!slots || slots > LONG_MAX)
            return 2;
        printf("%llu\n", sizeof(Header) + sizeof(Slot) * slots);
        return 0;
    }
    if (argc != 2)
        return 2;
    if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED)))
        return 3;
    HRESULT hr = E_INVALIDARG;
    if (!wcscmp(argv[1], L"endpoint") || !wcscmp(argv[1], L"device")) {
        Microsoft::WRL::ComPtr<IMMDeviceEnumerator> devices;
        Microsoft::WRL::ComPtr<IMMDevice> output;
        LPWSTR id = nullptr;
        hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&devices));
        if (SUCCEEDED(hr))
            hr = devices->GetDefaultAudioEndpoint(eRender, eConsole, &output);
        if (SUCCEEDED(hr))
            hr = output->GetId(&id);
        if (SUCCEEDED(hr) && id && wcsrchr(id, L'{'))
            wprintf(L"%s\n", !wcscmp(argv[1], L"device") ? id : wcsrchr(id, L'{'));
        else
            hr = E_FAIL;
        CoTaskMemFree(id);
        output.Reset();
        devices.Reset();
        CoUninitialize();
        return FAILED(hr) ? 1 : 0;
    } else if (!wcscmp(argv[1], L"register")) {
        Microsoft::WRL::ComPtr<IAudioProcessingObject> apo;
        hr = CoCreateInstance(effectClass, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&apo));
        APO_REG_PROPERTIES* p = nullptr;
        if (SUCCEEDED(hr))
            hr = apo->GetRegistrationProperties(&p);
        if (SUCCEEDED(hr))
            hr = p && p->clsid == effectClass ? RegisterAPO(p) : E_FAIL;
        CoTaskMemFree(p);
    } else if (!wcscmp(argv[1], L"unregister-legacy"))
        hr = UnregisterAPO({0xe01a69b2, 0x26a2, 0x4c4d, {0xa6,0x4d,0x6b,0xb1,0x95,0x68,0x8a,0xad}});
    else if (!wcscmp(argv[1], L"unregister"))
        hr = UnregisterAPO(effectClass);
    printf("APO registration hr=0x%08lx\n", hr);
    CoUninitialize();
    return FAILED(hr) ? 1 : 0;
}
