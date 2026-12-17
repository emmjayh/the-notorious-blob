#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dcomp.h>
#include <wrl/client.h>
#include <new>
using Microsoft::WRL::ComPtr;

struct DesktopComposition {
    ComPtr<ID3D11Device> graphics;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain1> swap;
    ComPtr<ID3D11Texture2D> buffer;
    ComPtr<IDCompositionDevice> engine;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual> visual;
    DesktopComposition() noexcept = default;
    ~DesktopComposition(){
        if(target) target->SetRoot(nullptr);
        if(engine) engine->Commit();
    }
};
#define EXPORT extern "C" __declspec(dllexport)
#define CHECK(expression) do { hr=(expression); if(FAILED(hr)){delete p;return hr;} } while(false)
EXPORT HRESULT LLCreateComposition(HWND window, UINT sourceW, UINT sourceH, UINT windowW, UINT windowH, DesktopComposition** out) {
    if (!window||!sourceW||!sourceH||!windowW||!windowH||!out) return E_INVALIDARG;
    *out=nullptr;
    auto p=new(std::nothrow) DesktopComposition();
    if(!p) return E_OUTOFMEMORY;
    HRESULT hr;
    CHECK(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,
              D3D11_SDK_VERSION,&p->graphics,nullptr,&p->context));
    ComPtr<IDXGIDevice> dx;
    CHECK(p->graphics.As(&dx));
    ComPtr<IDXGIAdapter> adapter;
    CHECK(dx->GetAdapter(&adapter));
    ComPtr<IDXGIFactory2> factory;
    CHECK(adapter->GetParent(IID_PPV_ARGS(&factory)));
    DXGI_SWAP_CHAIN_DESC1 d={};
    d.Width=sourceW; d.Height=sourceH; d.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    d.SampleDesc.Count=1; d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; d.BufferCount=2;
    d.Scaling=DXGI_SCALING_STRETCH; d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL; d.AlphaMode=DXGI_ALPHA_MODE_PREMULTIPLIED;
    CHECK(factory->CreateSwapChainForComposition(p->graphics.Get(),&d,nullptr,&p->swap));
    CHECK(p->swap->GetBuffer(0,IID_PPV_ARGS(&p->buffer)));
    CHECK(DCompositionCreateDevice(dx.Get(),IID_PPV_ARGS(&p->engine)));
    CHECK(p->engine->CreateTargetForHwnd(window,TRUE,&p->target));
    CHECK(p->engine->CreateVisual(&p->visual));
    CHECK(p->visual->SetContent(p->swap.Get()));
    D2D_MATRIX_3X2_F stretch={};
    stretch._11=(float)windowW/sourceW; stretch._22=(float)windowH/sourceH;
    CHECK(p->visual->SetTransform(stretch));
    CHECK(p->target->SetRoot(p->visual.Get()));
    CHECK(p->engine->Commit());
    *out=p;
    return S_OK;
}
EXPORT HRESULT LLPresentComposition(DesktopComposition* p,const void* pixels,UINT rowBytes) {
    if(!p||!pixels) return E_INVALIDARG;
    p->context->UpdateSubresource(p->buffer.Get(),0,nullptr,pixels,rowBytes,0);
    const HRESULT hr=p->swap->Present(0,0);
    if(FAILED(hr))return hr;
    return p->graphics->GetDeviceRemovedReason();
}
EXPORT void LLFreeComposition(DesktopComposition* p) { delete p; }
