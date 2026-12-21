#pragma once
#include <algorithm>
#include <vector>
#include "bin/PointerVS.h"
#include "bin/PointerPS.h"

// DXGI can report a separate pointer even on a remote display. Upload only
// shape changes and use the reported top left (the hotspot is already applied).
struct DesktopPointer {
    DXGI_OUTDUPL_POINTER_POSITION position{};
    DXGI_OUTDUPL_POINTER_SHAPE_INFO previous{};
    std::vector<BYTE> lastShape, raw;
    UINT width{}, height{};
    com_ptr<ID3D11VertexShader> vertex;
    com_ptr<ID3D11PixelShader> pixel;
    com_ptr<ID3D11RenderTargetView> target;
    com_ptr<ID3D11ShaderResourceView> shape, patch;
    com_ptr<ID3D11Texture2D> background;

    bool update(Device& gpu, IDXGIOutputDuplication* dup, const DXGI_OUTDUPL_FRAME_INFO& frame) {
        const auto old = position;
        if (frame.LastMouseUpdateTime.QuadPart) position = frame.PointerPosition;
        bool changed = old.Visible != position.Visible || (position.Visible &&
            (position.Position.x != old.Position.x || position.Position.y != old.Position.y));
        UINT bytes = frame.PointerShapeBufferSize;
        if (!bytes) return changed;
        DXGI_OUTDUPL_POINTER_SHAPE_INFO info{};
        raw.resize(bytes);
        check_hresult(dup->GetFramePointerShape(bytes, raw.data(), &bytes, &info));
        // RDP may repeat a stationary pointer at the native stream cadence.
        if (previous.Type == info.Type && previous.Width == info.Width && previous.Height == info.Height &&
            previous.Pitch == info.Pitch && lastShape == raw) return changed;
        previous = info;
        const bool mono = info.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME;
        width = info.Width;
        height = mono ? info.Height / 2 : info.Height;
        if (!width || !height || uint64_t(info.Pitch) * info.Height > raw.size() ||
            (mono ? uint64_t(width) > uint64_t(info.Pitch) * 8 : uint64_t(width) * 4 > info.Pitch))
            throw_hresult(DXGI_ERROR_UNSUPPORTED);
        struct Texel { UINT color, invert; };
        std::vector<Texel> texels(size_t(width) * height);
        for (UINT y = 0; y < height; ++y) {
            auto row = raw.data() + y * info.Pitch;
            for (UINT x = 0; x < width; ++x) {
                auto& p = texels[y * width + x];
                if (mono) {
                    BYTE bit = 0x80 >> (x % 8);
                    p.invert = !!(row[x / 8] & bit);
                    p.color = (row[height * info.Pitch + x / 8] & bit) ? 0xffffffff : 0xff000000;
                } else {
                    memcpy(&p.color, row + x * 4, 4);
                    if (info.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR) {
                        p.invert = p.color >> 24;
                        p.color |= 0xff000000;
                    }
                }
            }
        }
        if (!vertex) {
            check_hresult(gpu.device->CreateVertexShader(PointerVS, sizeof(PointerVS), nullptr, vertex.put()));
            check_hresult(gpu.device->CreatePixelShader(PointerPS, sizeof(PointerPS), nullptr, pixel.put()));
            check_hresult(gpu.device->CreateRenderTargetView(gpu.shared.get(), nullptr, target.put()));
        }
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = width; desc.Height = height;
        desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        desc.Format = DXGI_FORMAT_R32G32_UINT;
        D3D11_SUBRESOURCE_DATA data{texels.data(), width * UINT(sizeof(Texel)), 0};
        com_ptr<ID3D11Texture2D> bitmap;
        check_hresult(gpu.device->CreateTexture2D(&desc, &data, bitmap.put()));
        shape = nullptr; patch = nullptr; background = nullptr;
        check_hresult(gpu.device->CreateShaderResourceView(bitmap.get(), nullptr, shape.put()));
        desc.Format = Format;
        check_hresult(gpu.device->CreateTexture2D(&desc, nullptr, background.put()));
        check_hresult(gpu.device->CreateShaderResourceView(background.get(), nullptr, patch.put()));
        lastShape.swap(raw);
        return changed || position.Visible;
    }

    void draw(Device& gpu, ID3D11Texture2D* image, const D3D11_TEXTURE2D_DESC& size) {
        if (!position.Visible) return;
        if (!shape) throw_hresult(DXGI_ERROR_UNSUPPORTED);
        auto [x,y] = position.Position;
        const LONG l = std::max(0L,x), t = std::max(0L,y);
        const LONG r = std::min(LONG(size.Width), x + LONG(width));
        const LONG b = std::min(LONG(size.Height), y + LONG(height));
        if (r <= l || b <= t) return;
        auto ctx = gpu.context.get();
        D3D11_BOX area{UINT(l), UINT(t), 0, UINT(r), UINT(b), 1};
        ctx->CopySubresourceRegion(background.get(), 0, l-x, t-y, 0, image, 0, &area);
        D3D11_VIEWPORT viewport{float(x),float(y),float(width),float(height),0,1};
        auto rt = target.get();
        ID3D11ShaderResourceView* srv[]{shape.get(), patch.get()};
        ctx->OMSetRenderTargets(1, &rt, nullptr);
        ctx->RSSetViewports(1, &viewport);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vertex.get(), nullptr, 0);
        ctx->PSSetShader(pixel.get(), nullptr, 0);
        ctx->PSSetShaderResources(0, 2, srv);
        ctx->Draw(3, 0);
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
        srv[0] = srv[1] = nullptr;
        ctx->PSSetShaderResources(0, 2, srv);
    }
};
