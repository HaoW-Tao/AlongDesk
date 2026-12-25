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
#include <algorithm>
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

// Only the child that owns the monitor resolves HMONITOR. LUID is the cross-session key.
API ProbePreview(LUID* cards, int capacity, int* count, LUID* output, int* mode) noexcept {
    try {
        auto primary = MonitorFromPoint({0,0}, MONITOR_DEFAULTTOPRIMARY);
        MONITORINFOEXW monitor{};
        monitor.cbSize = sizeof(monitor);
        check_bool(GetMonitorInfoW(primary, &monitor));
        DEVMODEW dm{};
        dm.dmSize = sizeof(dm);
        check_bool(EnumDisplaySettingsW(monitor.szDevice, ENUM_CURRENT_SETTINGS, &dm));
        *output = {};
        mode[4] = 0;
        mode[0] = dm.dmPelsWidth; mode[1] = dm.dmPelsHeight;
        mode[2] = dm.dmDisplayFrequency; mode[3] = dm.dmDisplayOrientation;
        *count = 0;
        com_ptr<IDXGIFactory1> factory;
        check_hresult(CreateDXGIFactory1(__uuidof(IDXGIFactory1), factory.put_void()));
        for (UINT i = 0;; ++i) {
            com_ptr<IDXGIAdapter1> card;
            HRESULT hr = factory->EnumAdapters1(i, card.put());
            if (hr == DXGI_ERROR_NOT_FOUND) break;
            check_hresult(hr);
            DXGI_ADAPTER_DESC1 desc{};
            if (FAILED(card->GetDesc1(&desc)) || desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) continue;
            if (*count >= capacity) return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
            cards[(*count)++] = desc.AdapterLuid;
            for (UINT j = 0;; ++j) {
                com_ptr<IDXGIOutput> out;
                if (FAILED(card->EnumOutputs(j, out.put()))) break;
                DXGI_OUTPUT_DESC d{};
                if (SUCCEEDED(out->GetDesc(&d)) && d.AttachedToDesktop && d.Monitor == primary) {
                    *output = desc.AdapterLuid;
                    mode[4] = 1;
                }
            }
        }
        return S_OK;
    } catch (...) { return to_hresult(); }
}

// One replaceable slot, only mapped on the Full WGC readback path.
// 0 free, 1 writing, 2 complete, 3 uploading. A slow reader never blocks capture.
struct CpuFrame {
    handle mapping;
    LONG* state{};
    explicit CpuFrame(HANDLE file, SIZE_T bytes) : mapping(file) {
        check_bool(bool(mapping));
        state = static_cast<LONG*>(MapViewOfFile(mapping.get(),FILE_MAP_WRITE,0,0,bytes));
        check_bool(state != nullptr);
    }
    ~CpuFrame() { UnmapViewOfFile(state); }
    BYTE* pixels() { return reinterpret_cast<BYTE*>(state+1); }
    static DWORD bytes(UINT width, UINT height) { return sizeof(LONG) + width*height*4; }
};

struct Device {
    com_ptr<IDXGIFactory2> factory;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> shared;
    com_ptr<IDXGIKeyedMutex> mutex;
    LUID adapter{};

    explicit Device(const LUID* match = nullptr) {
        check_hresult(CreateDXGIFactory1(__uuidof(IDXGIFactory2), factory.put_void()));
        if (match && match->HighPart == LONG_MIN && !match->LowPart) {
            check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
                device.put(), nullptr, context.put()));
            return;
        }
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
};

#include "Pointer.h"

struct Viewer : Device {
    handle resource;
    com_ptr<IDXGISwapChain1> chain;
    UINT sync = 0;
    D3D11_BOX crop{};
    UINT pitch{};
    std::unique_ptr<CpuFrame> cpu;

    Viewer(HWND window, LPCWSTR name, LPCWSTR sid, LUID id, const int* spec) : Device(&id) {
        UINT width = spec[0], height = spec[1];
        UINT x = spec[2], y = spec[3], w = spec[4], h = spec[5];
        bool mapped = spec[6] != 0, layered = spec[7] != 0;
        if (!width || !height || width>8192 || height>8192 || !w || !h ||
            x>=width || y>=height || w>width-x || h>height-y) throw_hresult(E_INVALIDARG);
        pitch = width*4;
        crop = {x,y,0,x+w,y+h,1};
        D3D11_TEXTURE2D_DESC d{};
        d.Width = width;
        d.Height = height;
        d.MipLevels = d.ArraySize = d.SampleDesc.Count = 1;
        d.Format = Format;
        d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        if (!mapped) d.MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
        check_hresult(device->CreateTexture2D(&d, nullptr, shared.put()));
        std::wstring sddl = L"D:P(A;;GA;;;" + std::wstring(sid) + L")S:(ML;;NW;;;ME)";
        SECURITY_ATTRIBUTES sa{sizeof(sa)};
        check_bool(ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1,
            &sa.lpSecurityDescriptor, nullptr));
        std::unique_ptr<void, decltype(&LocalFree)> acl(sa.lpSecurityDescriptor, LocalFree);
        if (mapped) {
            DWORD bytes = CpuFrame::bytes(width,height);
            HANDLE file = CreateFileMappingW(INVALID_HANDLE_VALUE,&sa,PAGE_READWRITE,0,bytes,name);
            if (file && GetLastError()==ERROR_ALREADY_EXISTS) { CloseHandle(file); throw_hresult(E_ACCESSDENIED); }
            cpu = std::make_unique<CpuFrame>(file,bytes);
        } else {
            mutex = shared.as<IDXGIKeyedMutex>();
            check_hresult(shared.as<IDXGIResource1>()->CreateSharedHandle(&sa, Access, name, resource.put()));
        }

        DXGI_SWAP_CHAIN_DESC1 swap{};
        swap.Width = w;
        swap.Height = h;
        swap.Format = Format;
        swap.SampleDesc.Count = 1;
        swap.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        swap.BufferCount = 3;
        // Layered top-level opacity uses the redirected blt surface, not independent flip.
        swap.SwapEffect = layered ? DXGI_SWAP_EFFECT_DISCARD : DXGI_SWAP_EFFECT_FLIP_DISCARD;
        swap.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        check_hresult(factory->CreateSwapChainForHwnd(device.get(), window, &swap, nullptr, nullptr, chain.put()));
        check_hresult(factory->MakeWindowAssociation(window, DXGI_MWA_NO_ALT_ENTER));
        check_hresult(device.as<IDXGIDevice1>()->SetMaximumFrameLatency(1));
    }
};

API OpenViewerOnAdapter(HWND window, LPCWSTR name, LPCWSTR sid, LUID adapter, const int* spec, Viewer** viewer) noexcept {
    try {
        auto result = std::make_unique<Viewer>(window, name, sid, adapter, spec);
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

// The viewer can move between monitors without recreating its swap chain.
// A default/unknown refresh (0 or 1) must not become a one-Hz target.
extern "C" __declspec(dllexport) int __stdcall ViewerRefreshHz(HWND window) noexcept {
    MONITORINFOEXW monitor{};
    monitor.cbSize = sizeof(monitor);
    DEVMODEW mode{};
    mode.dmSize = sizeof(mode);
    if (!GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), &monitor) ||
        !EnumDisplaySettingsW(monitor.szDevice, ENUM_CURRENT_SETTINGS, &mode) ||
        mode.dmDisplayFrequency <= 1) return 0;
    return static_cast<int>(mode.dmDisplayFrequency);
}

static HRESULT present(Viewer* view, UINT sync, LONGLONG* ready) noexcept {
    try {
        com_ptr<ID3D11Texture2D> back;
        check_hresult(view->chain->GetBuffer(0, __uuidof(ID3D11Texture2D), back.put_void()));
        if (view->cpu) {
            auto& frame = *view->cpu;
            if (InterlockedCompareExchange(frame.state,3,2)!=2) {
                check_hresult(view->device->GetDeviceRemovedReason());
                Sleep(4);
                return S_FALSE;
            }
            view->context->UpdateSubresource(view->shared.get(),0,nullptr,frame.pixels(),view->pitch,0);
            InterlockedExchange(frame.state,0);
        } else if (!view->acquire(1, 50)) {
            check_hresult(view->device->GetDeviceRemovedReason());
            return S_FALSE;
        }
        if (ready) {
            LARGE_INTEGER stamp{};
            QueryPerformanceCounter(&stamp);
            *ready = stamp.QuadPart;
        }
        view->context->CopySubresourceRegion(back.get(),0,0,0,0,view->shared.get(),0,&view->crop);
        if (!view->cpu) check_hresult(view->mutex->ReleaseSync(0));
        // With sync=0 newer frames may replace one another before composition.
        check_hresult(view->chain->Present(sync, 0));
        return S_OK;
    } catch (...) { return to_hresult(); }
}

API PresentNext(Viewer* view) noexcept {
    return present(view, view->sync, nullptr);
}

// Keep maximum frame latency at one. SyncViewer is the explicit two-frame DXGI mode.
API PresentWgc(Viewer* view, BOOL synchronized, LONGLONG* ready) noexcept {
    *ready = 0;
    return present(view, synchronized ? 1 : 0, ready);
}

API CloseViewer(Viewer* view) noexcept {
    view->chain = nullptr;
    view->context->ClearState();
    view->context->Flush();
    delete view;
    return S_OK;
}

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

// Resize and capture errors can now occur while we own key 0. Do not signal
// a new frame to the viewer unless the texture copy was actually submitted.
struct PendingWrite {
    IDXGIKeyedMutex* held{};
    ~PendingWrite() { if (held) held->ReleaseSync(0); }
    void publish() {
        check_hresult(held->ReleaseSync(1));
        held = nullptr;
    }
};

API CaptureDesktop(LPCWSTR name, LUID adapter, BOOL mapped, UINT width, UINT height, BOOL (__stdcall *stopped)()) noexcept {
    try {
        init_apartment(apartment_type::multi_threaded);
        Device gpu(&adapter);
        std::unique_ptr<CpuFrame> cpu;
        com_ptr<ID3D11Texture2D> staging;
        D3D11_TEXTURE2D_DESC desc{};
        ULONGLONG next = 0;
        if (mapped) {
            cpu = std::make_unique<CpuFrame>(OpenFileMappingW(FILE_MAP_WRITE,FALSE,name), CpuFrame::bytes(width,height));
            desc.Width=width; desc.Height=height;
            desc.Format=Format;
            desc.MipLevels=desc.ArraySize=desc.SampleDesc.Count=1;
            desc.Usage=D3D11_USAGE_STAGING;
            desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
            check_hresult(gpu.device->CreateTexture2D(&desc,nullptr,staging.put()));
        } else desc = gpu.openTexture(name);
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
            if (cpu) {
                auto now = GetTickCount64();
                if (now < next) Sleep(static_cast<DWORD>(next-now));
            }
            auto frame = pool.TryGetNextFrame();
            if (!frame) continue;
            // Wait for the single shared slot BEFORE selecting the newest image.
            // A slow viewer can coalesce updates without losing the last change
            // on an idle desktop. A closed peer interrupts the wait.
            PendingWrite write;
            if (!cpu) {
                while (!gpu.acquire(0, 8)) {
                    if (stopped()) return S_OK;
                    if (*closed) return RO_E_CLOSED;
                    check_hresult(gpu.device->GetDeviceRemovedReason());
                }
                write.held = gpu.mutex.get();
            }
            // FrameArrived notifications may coalesce while the viewer is busy.
            // Prefer the newest of the three buffered frames, even if motion stops.
            for (int i = 1; i < 3; ++i) {
                auto newer = pool.TryGetNextFrame();
                if (!newer) break;
                frame.Close();
                frame = std::move(newer);
            }
            auto current = frame.ContentSize();
            if (current.Width != size.Width || current.Height != size.Height) return DXGI_ERROR_ACCESS_LOST;
            com_ptr<ID3D11Texture2D> tex;
            check_hresult(frame.Surface().as<SurfaceAccess>()->GetInterface(__uuidof(ID3D11Texture2D), tex.put_void()));
            if (!cpu) {
                gpu.context->CopyResource(gpu.shared.get(),tex.get());
                write.publish();
            } else {
                next = GetTickCount64()+34;
                gpu.context->CopyResource(staging.get(),tex.get());
                D3D11_MAPPED_SUBRESOURCE data{};
                check_hresult(gpu.context->Map(staging.get(),0,D3D11_MAP_READ,0,&data));
                if (InterlockedCompareExchange(cpu->state,1,0)==0 ||
                    InterlockedCompareExchange(cpu->state,1,2)==2) {
                    for (UINT y=0;y<height;++y)
                        memcpy(cpu->pixels()+y*width*4, static_cast<BYTE*>(data.pData)+y*data.RowPitch,width*4);
                    InterlockedExchange(cpu->state,2);
                }
                gpu.context->Unmap(staging.get(),0);
            }
            frame.Close();
        }
        revoker.revoke();
        session.Close();
        pool.Close();
        return S_OK;
    } catch (...) { return to_hresult(); }
}
