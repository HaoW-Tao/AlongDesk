#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <sddl.h>
#include <d3d11_1.h>
#include <dxgi1_3.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <atomic>
#include <memory>
#include <string>

using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using SurfaceAccess = ::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;
#define API extern "C" __declspec(dllexport) HRESULT __stdcall
constexpr auto Format = DXGI_FORMAT_B8G8R8A8_UNORM;
constexpr DWORD Access = DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE;

struct Device {
    com_ptr<IDXGIFactory2> factory;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> shared;
    com_ptr<IDXGIKeyedMutex> mutex;
    LUID adapter{};

    explicit Device(const LUID* match = nullptr) {
        check_hresult(CreateDXGIFactory1(__uuidof(IDXGIFactory2), factory.put_void()));
        for (UINT i = 0;; i++) {
            com_ptr<IDXGIAdapter1> gpu;
            check_hresult(factory->EnumAdapters1(i, gpu.put()));
            DXGI_ADAPTER_DESC1 desc{};
            check_hresult(gpu->GetDesc1(&desc));
            if (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) continue;
            adapter = desc.AdapterLuid;
            if (match && (adapter.LowPart != match->LowPart || adapter.HighPart != match->HighPart)) continue;
            check_hresult(D3D11CreateDevice(gpu.get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
                device.put(), nullptr, context.put()));
            break;
        }
    }

    bool acquire(UINT key, UINT timeout) {
        HRESULT hr = mutex->AcquireSync(key, timeout);
        if (hr == WAIT_TIMEOUT) return false;
        if (hr != S_OK) throw_hresult(FAILED(hr) ? hr : E_ABORT);
        return true;
    }

    D3D11_TEXTURE2D_DESC openTexture(LPCWSTR name) {
        check_hresult(device.as<ID3D11Device1>()->OpenSharedResourceByName(name, Access,
            __uuidof(ID3D11Texture2D), shared.put_void()));
        mutex = shared.as<IDXGIKeyedMutex>();
        D3D11_TEXTURE2D_DESC desc{};
        shared->GetDesc(&desc);
        return desc;
    }

    void publish(ID3D11Texture2D* frame) {
        if (!acquire(0, 8)) return;
        context->CopyResource(shared.get(), frame);
        check_hresult(mutex->ReleaseSync(1));
    }
};

#include "Pointer.h"

struct Viewer : Device {
    handle resource;
    com_ptr<IDXGISwapChain1> chain;
    UINT sync = 0;

    Viewer(HWND window, LPCWSTR name, LPCWSTR sid, UINT width, UINT height) {
        D3D11_TEXTURE2D_DESC d{};
        d.Width = width;
        d.Height = height;
        d.MipLevels = d.ArraySize = d.SampleDesc.Count = 1;
        d.Format = Format;
        d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        d.MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
        check_hresult(device->CreateTexture2D(&d, nullptr, shared.put()));
        mutex = shared.as<IDXGIKeyedMutex>();
        std::wstring sddl = L"D:P(A;;GA;;;" + std::wstring(sid) + L")S:(ML;;NW;;;ME)";
        SECURITY_ATTRIBUTES sa{sizeof(sa)};
        check_bool(ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1,
            &sa.lpSecurityDescriptor, nullptr));
        std::unique_ptr<void, decltype(&LocalFree)> acl(sa.lpSecurityDescriptor, LocalFree);
        check_hresult(shared.as<IDXGIResource1>()->CreateSharedHandle(&sa, Access, name, resource.put()));

        DXGI_SWAP_CHAIN_DESC1 swap{};
        swap.Width = width;
        swap.Height = height;
        swap.Format = Format;
        swap.SampleDesc.Count = 1;
        swap.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        swap.BufferCount = 3;
        swap.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        swap.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        check_hresult(factory->CreateSwapChainForHwnd(device.get(), window, &swap, nullptr, nullptr, chain.put()));
        check_hresult(factory->MakeWindowAssociation(window, DXGI_MWA_NO_ALT_ENTER));
        check_hresult(device.as<IDXGIDevice1>()->SetMaximumFrameLatency(1));
    }
};

API OpenViewer(HWND window, LPCWSTR name, LPCWSTR sid, UINT w, UINT h, LUID* adapter, Viewer** viewer) noexcept {
    try {
        auto result = std::make_unique<Viewer>(window, name, sid, w, h);
        *adapter = result->adapter;
        *viewer = result.release();
        return S_OK;
    } catch (...) { return to_hresult(); }
}

API SyncViewer(Viewer* view) noexcept {
    try {
        check_hresult(view->device.as<IDXGIDevice1>()->SetMaximumFrameLatency(2));
        view->sync = 1;
        return S_OK;
    } catch (...) { return to_hresult(); }
}

API PresentNext(Viewer* view) noexcept {
    try {
        com_ptr<ID3D11Texture2D> back;
        check_hresult(view->chain->GetBuffer(0, __uuidof(ID3D11Texture2D), back.put_void()));
        if (!view->acquire(1, 50)) {
            check_hresult(view->device->GetDeviceRemovedReason());
            return S_FALSE;
        }
        view->context->CopyResource(back.get(), view->shared.get());
        check_hresult(view->mutex->ReleaseSync(0));
        // With sync=0 newer frames may replace one another before composition.
        check_hresult(view->chain->Present(view->sync, 0));
        return S_OK;
    } catch (...) { return to_hresult(); }
}

API CloseViewer(Viewer* view) noexcept { delete view; return S_OK; }

// The capture thread owns all WinRT/D3D objects. The pipe closes when the Host
// retires this preview, including on abrupt exit or while the desktop is idle.
API CaptureDxgi(LPCWSTR name, LUID adapter, BOOL (__stdcall *stopped)()) noexcept {
    try {
        Device gpu(&adapter);
        auto size = gpu.openTexture(name);
        auto display = gpu.device.as<IDXGIDevice>();
        com_ptr<IDXGIAdapter> card;
        check_hresult(display->GetAdapter(card.put()));
        const auto primary = MonitorFromPoint({0,0}, MONITOR_DEFAULTTOPRIMARY);
        com_ptr<IDXGIOutputDuplication> dup;
        for (UINT i = 0; !dup; ++i) {
            com_ptr<IDXGIOutput> out;
            check_hresult(card->EnumOutputs(i, out.put()));
            DXGI_OUTPUT_DESC d{};
            check_hresult(out->GetDesc(&d));
            if (!d.AttachedToDesktop || d.Monitor != primary) continue;
            check_hresult(out.as<IDXGIOutput1>()->DuplicateOutput(gpu.device.get(), dup.put()));
        }
        DXGI_OUTDUPL_DESC desc{};
        dup->GetDesc(&desc);
        if (desc.ModeDesc.Width != size.Width || desc.ModeDesc.Height != size.Height ||
            desc.ModeDesc.Format != size.Format || desc.Rotation != DXGI_MODE_ROTATION_IDENTITY)
            return DXGI_ERROR_UNSUPPORTED;
        DesktopPointer cursor;
        bool haveDesktop = false, pending = false;
        while (!stopped()) {
            DXGI_OUTDUPL_FRAME_INFO frame{};
            com_ptr<IDXGIResource> image;
            HRESULT hr = dup->AcquireNextFrame(16, &frame, image.put());
            if (hr == DXGI_ERROR_WAIT_TIMEOUT) continue;
            check_hresult(hr);
            pending |= cursor.update(gpu, dup.get(), frame);
            haveDesktop |= frame.LastPresentTime.QuadPart != 0;
            pending |= frame.LastPresentTime.QuadPart != 0;
            if (haveDesktop && pending && gpu.acquire(0, 8)) {
                auto tex = image.as<ID3D11Texture2D>();
                gpu.context->CopyResource(gpu.shared.get(), tex.get());
                cursor.draw(gpu, tex.get(), size);
                check_hresult(gpu.mutex->ReleaseSync(1));
                pending = false;
            }
            check_hresult(dup->ReleaseFrame());
        }
        return S_OK;
    } catch (...) { return to_hresult(); }
}

API CaptureDesktop(LPCWSTR name, LUID adapter, BOOL (__stdcall *stopped)()) noexcept {
    try {
        init_apartment(apartment_type::multi_threaded);
        Device gpu(&adapter);
        auto desc = gpu.openTexture(name);
        auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        GraphicsCaptureItem item{nullptr};
        check_hresult(factory->CreateForMonitor(MonitorFromPoint({0,0}, MONITOR_DEFAULTTOPRIMARY),
            guid_of<GraphicsCaptureItem>(), put_abi(item)));
        auto size = item.Size();
        if (size.Width != int(desc.Width) || size.Height != int(desc.Height)) return E_INVALIDARG;
        com_ptr<::IInspectable> inspect;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(gpu.device.as<IDXGIDevice>().get(), inspect.put()));
        auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(
            inspect.as<Direct3D11::IDirect3DDevice>(), DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, size);
        auto signal = std::make_shared<handle>(CreateEventW(nullptr, FALSE, FALSE, nullptr));
        check_bool(bool(*signal));
        auto revoker = pool.FrameArrived(auto_revoke, [signal](auto const&, auto const&) { SetEvent(signal->get()); });
        auto closed = std::make_shared<std::atomic_bool>(false);
        auto onClosed = item.Closed(auto_revoke, [closed, signal](auto const&, auto const&) {
            *closed = true;
            SetEvent(signal->get());
        });
        auto session = pool.CreateCaptureSession(item);
        try { session.MinUpdateInterval(std::chrono::milliseconds(0)); } catch (hresult_error const&) {}
        session.StartCapture();
        while (!stopped()) {
            DWORD wait = WaitForSingleObject(signal->get(), 100);
            if (*closed) return RO_E_CLOSED;
            if (wait == WAIT_FAILED) throw_last_error();
            if (wait == WAIT_TIMEOUT) {
                check_hresult(gpu.device->GetDeviceRemovedReason());
                continue;
            }
            auto frame = pool.TryGetNextFrame();
            if (!frame) continue;
            // FrameArrived notifications may coalesce while the viewer is busy.
            // Prefer the newest of the three buffered frames, even if motion stops.
            for (int i = 1; i < 3; ++i) {
                auto newer = pool.TryGetNextFrame();
                if (!newer) break;
                frame.Close();
                frame = std::move(newer);
            }
            auto current = frame.ContentSize();
            if (current.Width != size.Width || current.Height != size.Height) return E_INVALIDARG;
            com_ptr<ID3D11Texture2D> tex;
            check_hresult(frame.Surface().as<SurfaceAccess>()->GetInterface(__uuidof(ID3D11Texture2D), tex.put_void()));
            gpu.publish(tex.get());
            frame.Close();
        }
        revoker.revoke();
        session.Close();
        pool.Close();
        return S_OK;
    } catch (...) { return to_hresult(); }
}
