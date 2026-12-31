#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <roapi.h>
#include <d3d11.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <memory>

using namespace winrt;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using SurfaceAccess = ::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;
#define API extern "C" __declspec(dllexport) HRESULT __stdcall

// One recording thread owns the WinRT apartment and the entire conversion pipeline.
struct Recording {
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    std::shared_ptr<std::atomic_bool> ended = std::make_shared<std::atomic_bool>(false);
    GraphicsCaptureItem::Closed_revoker closed;
    SizeInt32 source{}, output{};
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11VideoContext> video;
    com_ptr<ID3D11VideoProcessor> processor;
    com_ptr<ID3D11Texture2D> bgra, nv12, readback;
    com_ptr<ID3D11VideoProcessorInputView> inputView;
    com_ptr<ID3D11VideoProcessorOutputView> outputView;

    ~Recording() {
        closed.revoke();
        try { if (session) session.Close(); } catch (hresult_error const&) {}
        try { if (pool) pool.Close(); } catch (hresult_error const&) {}
    }

    void open(HWND target, int maxHeight, int fps, bool cursor) {
        auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        if (target) check_hresult(factory->CreateForWindow(target, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        else check_hresult(factory->CreateForMonitor(MonitorFromPoint({0,0}, MONITOR_DEFAULTTOPRIMARY),
            guid_of<GraphicsCaptureItem>(), put_abi(item)));
        source = item.Size();
        if (source.Width < 2 || source.Height < 2) throw hresult_invalid_argument();
        output.Height = (maxHeight ? std::min(maxHeight, source.Height) : source.Height) & ~1;
        output.Width = std::max(2, (int(std::round(0.5 * output.Height * source.Width / source.Height)) * 2));
        output.Width = std::min(output.Width, source.Width & ~1);

        com_ptr<ID3D11Device> device;
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
            nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
        auto videoDevice = device.as<ID3D11VideoDevice>();
        video = context.as<ID3D11VideoContext>();
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC content{};
        content.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        content.InputWidth = source.Width;
        content.InputHeight = source.Height;
        content.OutputWidth = output.Width;
        content.OutputHeight = output.Height;
        content.InputFrameRate = content.OutputFrameRate = {UINT(fps), 1};
        content.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        com_ptr<ID3D11VideoProcessorEnumerator> profiles;
        check_hresult(videoDevice->CreateVideoProcessorEnumerator(&content, profiles.put()));
        check_hresult(videoDevice->CreateVideoProcessor(profiles.get(), 0, processor.put()));

        D3D11_TEXTURE2D_DESC surface{};
        surface.MipLevels = surface.ArraySize = surface.SampleDesc.Count = 1;
        surface.Width = source.Width;
        surface.Height = source.Height;
        surface.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        surface.BindFlags = D3D11_BIND_RENDER_TARGET;
        check_hresult(device->CreateTexture2D(&surface, nullptr, bgra.put()));
        surface.Width = output.Width;
        surface.Height = output.Height;
        surface.Format = DXGI_FORMAT_NV12;
        check_hresult(device->CreateTexture2D(&surface, nullptr, nv12.put()));
        surface.BindFlags = 0;
        surface.Usage = D3D11_USAGE_STAGING;
        surface.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        check_hresult(device->CreateTexture2D(&surface, nullptr, readback.put()));

        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC in{};
        in.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        check_hresult(videoDevice->CreateVideoProcessorInputView(bgra.get(), profiles.get(), &in, inputView.put()));
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC out{};
        out.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        check_hresult(videoDevice->CreateVideoProcessorOutputView(nv12.get(), profiles.get(), &out, outputView.put()));
        video->VideoProcessorSetStreamAutoProcessingMode(processor.get(), 0, FALSE);
        video->VideoProcessorSetStreamFrameFormat(processor.get(), 0, content.InputFrameFormat);
        RECT inputRect{0, 0, source.Width, source.Height}, outputRect{0, 0, output.Width, output.Height};
        video->VideoProcessorSetStreamSourceRect(processor.get(), 0, TRUE, &inputRect);
        video->VideoProcessorSetStreamDestRect(processor.get(), 0, TRUE, &outputRect);
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE color{};
        color.YCbCr_Matrix = 1;
        color.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        video->VideoProcessorSetStreamColorSpace(processor.get(), 0, &color);
        color.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        video->VideoProcessorSetOutputColorSpace(processor.get(), &color);

        com_ptr<::IInspectable> dx;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(), dx.put()));
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(dx.as<Direct3D11::IDirect3DDevice>(),
            DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, source);
        session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled(cursor);
        try { session.MinUpdateInterval(std::chrono::milliseconds(0)); } catch (hresult_error const&) {}
        closed = item.Closed(auto_revoke, [ended = ended](auto const&, auto const&) { *ended = true; });
    }

    HRESULT read(BYTE* bytes, LONGLONG* qpcNs) {
        if (*ended) return 2;
        auto frame = pool.TryGetNextFrame();
        if (!frame) return S_FALSE;
        auto size = frame.ContentSize();
        if (size.Width == 0 || size.Height == 0) return S_FALSE;
        if (size.Width != source.Width || size.Height != source.Height) return 3;
        *qpcNs = frame.SystemRelativeTime().count() * 100;
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(frame.Surface().as<SurfaceAccess>()->GetInterface(__uuidof(ID3D11Texture2D), texture.put_void()));
        context->CopyResource(bgra.get(), texture.get());
        frame.Close();

        D3D11_VIDEO_PROCESSOR_STREAM stream{};
        stream.Enable = TRUE;
        stream.pInputSurface = inputView.get();
        check_hresult(video->VideoProcessorBlt(processor.get(), outputView.get(), 0, 1, &stream));
        context->CopyResource(readback.get(), nv12.get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check_hresult(context->Map(readback.get(), 0, D3D11_MAP_READ, 0, &mapped));
        const size_t width = output.Width, rows = output.Height * 3 / 2;
        if (width == mapped.RowPitch) memcpy(bytes, mapped.pData, width * rows);
        else for (size_t i = 0; i < rows; ++i)
            memcpy(bytes + i * width, static_cast<BYTE*>(mapped.pData) + i * mapped.RowPitch, width);
        context->Unmap(readback.get(), 0);
        return S_OK;
    }
};

API OpenRecording(HWND target, int maxHeight, int fps, BOOL cursor, Recording** handle, SizeInt32* source, SizeInt32* output) noexcept {
    HRESULT init = RoInitialize(RO_INIT_MULTITHREADED);
    if (FAILED(init)) return init;
    try {
        auto capture = std::make_unique<Recording>();
        capture->open(target, maxHeight, fps, !!cursor);
        *source = capture->source;
        *output = capture->output;
        *handle = capture.release();
        return S_OK;
    } catch (...) {
        auto hr = to_hresult();
        RoUninitialize();
        return hr;
    }
}

API StartRecording(Recording* capture) noexcept {
    try { capture->session.StartCapture(); return S_OK; }
    catch (...) { return to_hresult(); }
}

API ReadRecording(Recording* capture, BYTE* bytes, LONGLONG* qpcNs) noexcept {
    try { return capture->read(bytes, qpcNs); }
    catch (...) { return to_hresult(); }
}

API CloseRecording(Recording* capture) noexcept {
    delete capture;
    RoUninitialize();
    return S_OK;
}
