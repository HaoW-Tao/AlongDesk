#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <sddl.h>
#pragma comment(lib,"advapi32.lib")
#include <d3d11_1.h>
#include <dxgi1_3.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <memory>
#include <string>
#include <atomic>
#include <cstdio>
#include <algorithm>
#include "CapturePolicy.hpp"
using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;
using Access = ::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;
#define API extern "C" __declspec(dllexport) int __stdcall
#define CALL(expr) do {step=#expr;check_hresult(expr);} while(0)
constexpr UINT W=2560,H=1440;

constexpr DXGI_FORMAT BGRA=DXGI_FORMAT_B8G8R8A8_UNORM;
constexpr UINT RW=DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE;
static const char* step="init";
static FILE* logFile=nullptr;
template<class... T> void note(const char* fmt,T... args){
 if(logFile){fprintf(logFile,fmt,args...);fputc('\n',logFile);fflush(logFile);}
}
static int report() noexcept {
 auto hr=to_hresult();note("ERROR step=%s hr=%08X",step,(unsigned)hr.value);return hr.value;
}
struct Link {
 com_ptr<ID3D11Device> dev;
 com_ptr<ID3D11DeviceContext> ctx;
 com_ptr<IDXGIFactory2> factory;
 com_ptr<IDXGIAdapter1> gpu;
 com_ptr<ID3D11Texture2D> shared;
 com_ptr<IDXGIKeyedMutex> key;

 winrt::handle nt;
 void init(bool host,LPCWSTR name,LPCWSTR sid,LUID& adapter){
   DWORD sess=0; ProcessIdToSessionId(GetCurrentProcessId(),&sess);
   note("pid=%lu session=%lu %s",GetCurrentProcessId(),sess,host?"host":"child");
   CALL(CreateDXGIFactory1(__uuidof(IDXGIFactory2),factory.put_void()));
   for(UINT n=0;;++n){
     com_ptr<IDXGIAdapter1> a;HRESULT hr=factory->EnumAdapters1(n,a.put());
     if(hr==DXGI_ERROR_NOT_FOUND)break;
     CALL(hr); DXGI_ADAPTER_DESC1 d{};CALL(a->GetDesc1(&d));
     note("gpu=%u vid=%04X device=%04X LUID=%08X:%08X %s",n,d.VendorId,d.DeviceId,d.AdapterLuid.HighPart,d.AdapterLuid.LowPart,to_string(d.Description).c_str());
     if(d.Flags&DXGI_ADAPTER_FLAG_SOFTWARE)continue;
     if(host || (d.AdapterLuid.LowPart==adapter.LowPart && d.AdapterLuid.HighPart==adapter.HighPart)){
       gpu=a;adapter=d.AdapterLuid;break;
     }
   }
   step="matching D3D11 adapter";if(!gpu)throw_hresult(DXGI_ERROR_NOT_FOUND);
   CALL(D3D11CreateDevice(gpu.get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,dev.put(),nullptr,ctx.put()));
   exchange(host,name,sid);
 }
 com_ptr<ID3D11Texture2D> blank(UINT misc){
   D3D11_TEXTURE2D_DESC d{};d.Width=W;d.Height=H;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
   d.Format=BGRA;d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
   d.MiscFlags=misc;
   com_ptr<ID3D11Texture2D> tex;CALL(dev->CreateTexture2D(&d,nullptr,tex.put()));return tex;
 }
 void exchange(bool host,LPCWSTR name,LPCWSTR sid){

   step="per user lab security";
   SECURITY_ATTRIBUTES access{sizeof(SECURITY_ATTRIBUTES),nullptr,FALSE};
   struct Descriptor{PSECURITY_DESCRIPTOR value=nullptr; ~Descriptor(){if(value)LocalFree(value);}} acl;
   if(host){
      std::wstring text=L"D:P(A;;GA;;;"+std::wstring(sid)+L")S:(ML;;NW;;;ME)";
      if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(text.c_str(),SDDL_REVISION_1,&acl.value,nullptr))throw_last_error();
      access.lpSecurityDescriptor=acl.value;
   }
   if(host){
     shared=blank(D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX);
     CALL(shared.as<IDXGIResource1>()->CreateSharedHandle(&access,RW,name,nt.put()));
   }else{
     auto dst=dev.as<ID3D11Device1>();
     HRESULT result=dst->OpenSharedResourceByName(name,RW,__uuidof(ID3D11Texture2D),shared.put_void());
     note("OpenSharedResourceByName=%08X",(unsigned)result);
     CALL(result);
   }
   key=shared.as<IDXGIKeyedMutex>();
   note("transport=1 [1=named NT texture]");
 }
 bool lock(UINT keyval,UINT timeout){
   HRESULT hr=key->AcquireSync(keyval,timeout);if(hr==WAIT_TIMEOUT)return false;
   if(hr!=S_OK){step="AcquireSync";throw_hresult(hr==WAIT_ABANDONED?E_ABORT:hr);}return true;
 }
 void publish(){ CALL(key->ReleaseSync(1)); }
 com_ptr<IDXGISwapChain1> chain;
 UINT vsync=0;
 void setup(HWND hwnd,UINT sync){
   DXGI_SWAP_CHAIN_DESC1 d{};d.Width=W;d.Height=H;d.Format=BGRA;d.SampleDesc.Count=1;
   d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;d.BufferCount=sync>=2?3:2;d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;d.AlphaMode=DXGI_ALPHA_MODE_IGNORE;
   CALL(factory->CreateSwapChainForHwnd(dev.get(),hwnd,&d,nullptr,nullptr,chain.put()));
   CALL(factory->MakeWindowAssociation(hwnd,DXGI_MWA_NO_ALT_ENTER));
   vsync=sync==2?1:sync;
   if(sync==2){ CALL(dev.as<IDXGIDevice1>()->SetMaximumFrameLatency(2)); }
   note("desktop flip-discard %ux%u sync=%u",W,H,vsync);
 }
 int show(){
   if(!lock(1,15))return 0;

   com_ptr<ID3D11Texture2D> back;
   HRESULT hr=chain->GetBuffer(0,__uuidof(ID3D11Texture2D),back.put_void());
   if(FAILED(hr)){key->ReleaseSync(0);step="GetBuffer";throw_hresult(hr);}
   // Send the shared frame straight into the flip chain, then release the writer.
   ctx->CopyResource(back.get(),shared.get());
   CALL(key->ReleaseSync(0));

   CALL(chain->Present(vsync,0));return 1;
 }
 int copy(ID3D11Texture2D* tex){
   D3D11_TEXTURE2D_DESC d{};tex->GetDesc(&d);
   if(d.Width!=W||d.Height!=H||d.Format!=BGRA){note("Unexpected texture %ux%u fmt=%u",d.Width,d.Height,d.Format);throw_hresult(E_INVALIDARG);}
   if(!lock(0,4))return 0;
   ctx->CopyResource(shared.get(),tex);
   publish();

   return 1;
 }

};
static std::unique_ptr<Link> link;

static std::atomic<bool> quit{false};
API StartLink(LPCWSTR path,LPCWSTR name,DWORD child,LPCWSTR sid,LUID* adapter){
 if(link||!adapter)return E_INVALIDARG;
 quit=false;
 if(_wfopen_s(&logFile,path,L"wb")!=0)return E_FAIL;
 try{link=std::make_unique<Link>();link->init(child!=0,name,sid,*adapter);return 0;}
 catch(...){return report();}
}
API SetPreview(HWND hwnd,UINT sync){try{link->setup(hwnd,sync);return 0;}catch(...){return report();}}
API ShowNext(){try{return link->show();}catch(...){return report();}}
API EndLink(){
 link.reset();
 if(logFile){fclose(logFile);logFile=nullptr;}
 return 0;
}
API StopCapture(){quit=true;return 0;}

// Signal an engine only after publishing a frame. Zero means the previous image is stale.
using Status=void(WINAPI*)(int engine,HRESULT lastError);
struct Attempt {
  Status status;
  int mode;
  bool published=false;
  ULONGLONG start=GetTickCount64();
  void write(ID3D11Texture2D* image){
    if(link->copy(image)&&!published){
      published=true;
      note("effective=%s",mode==1?"DXGI":"WGC");
      status(mode,S_OK);
    }
  }
  void checkStartup() const {
    if(!published && GetTickCount64()-start>5000){
      step="first frame timeout";throw_hresult(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
    }
  }
};
static void wgc(Attempt& attempt){
  step="WGC support";
  if(!GraphicsCaptureSession::IsSupported())throw_hresult(E_NOTIMPL);
  step="WinRT capture setup";
  auto inspect=winrt::com_ptr<::IInspectable>{};
  CALL(CreateDirect3D11DeviceFromDXGIDevice(link->dev.as<IDXGIDevice>().get(),inspect.put()));
  auto device=inspect.as<IDirect3DDevice>();
  auto f=get_activation_factory<GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
  GraphicsCaptureItem item{nullptr};
  HMONITOR out=MonitorFromPoint(POINT{0,0},MONITOR_DEFAULTTOPRIMARY);
  CALL(f->CreateForMonitor(out,guid_of<GraphicsCaptureItem>(),put_abi(item)));
  auto size=item.Size(); note("WGC monitor %dx%d",size.Width,size.Height);
  if(size.Width!=W||size.Height!=H)throw_hresult(E_INVALIDARG);
  step="CreateFreeThreaded";
  auto pool=Direct3D11CaptureFramePool::CreateFreeThreaded(device,DirectXPixelFormat::B8G8R8A8UIntNormalized,3,size);
  auto ready=std::make_shared<winrt::handle>(CreateEventW(nullptr,FALSE,FALSE,nullptr));
  if(!*ready)throw_last_error();
  auto closed=std::make_shared<std::atomic<bool>>(false);
  auto onClose=item.Closed(auto_revoke,[closed](auto const&,auto const&){*closed=true;});
  auto rev=pool.FrameArrived(auto_revoke,[ready](auto const&,auto const&){SetEvent(ready->get());});
  step="StartCapture";
  auto session=pool.CreateCaptureSession(item);
  if(auto cursor=session.try_as<winrt::Windows::Graphics::Capture::IGraphicsCaptureSession2>()){
    try{cursor.IsCursorCaptureEnabled(false);}
    catch(const winrt::hresult_error& e){note("cursor setting unavailable hr=%08X",(unsigned)e.code().value);}
  }
  if(auto opt=session.try_as<winrt::Windows::Graphics::Capture::IGraphicsCaptureSession5>()){
    try{
      opt.MinUpdateInterval(winrt::Windows::Foundation::TimeSpan{0});
      note("MinUpdateInterval100ns=%lld",opt.MinUpdateInterval().count());
    }catch(const winrt::hresult_error& e){note("MinUpdateInterval unsupported hr=%08X",(unsigned)e.code().value);}
  }else note("MinUpdateInterval unavailable, using system default");
  session.StartCapture();
  while(!quit){
    WaitForSingleObject(ready->get(),16);
    if(*closed){step="WGC target closed";throw_hresult(E_ABORT);}
    attempt.checkStartup();
    for(int i=0;i<4&&!quit;i++){
      step="TryGetNextFrame";
      auto frame=pool.TryGetNextFrame();if(!frame)break;
      auto sizeNow=frame.ContentSize();
      if(sizeNow.Width!=W||sizeNow.Height!=H)throw_hresult(E_INVALIDARG);
      auto surface=frame.Surface().as<Access>();
      com_ptr<ID3D11Texture2D> tex;
      CALL(surface->GetInterface(__uuidof(ID3D11Texture2D),tex.put_void()));
      attempt.write(tex.get());
      frame.Close();
    }
  }
  rev.revoke();session.Close();pool.Close();
}
static void duplicatePrimary(Attempt& attempt){
  com_ptr<IDXGIOutput> out;
  DXGI_OUTPUT_DESC desc{};
  auto primary=MonitorFromPoint({0,0},MONITOR_DEFAULTTOPRIMARY);
  for(UINT i=0;;++i){
    out=nullptr;
    CALL(link->gpu->EnumOutputs(i,out.put()));
    CALL(out->GetDesc(&desc));
    if(desc.AttachedToDesktop&&desc.Monitor==primary)break;
  }
  com_ptr<IDXGIOutputDuplication> dup;
  CALL(out.as<IDXGIOutput1>()->DuplicateOutput(link->dev.get(),dup.put()));
  note("Desktop Duplication ready %ux%u",W,H);
  while(!quit){
    attempt.checkStartup();
    DXGI_OUTDUPL_FRAME_INFO frame{};
    com_ptr<IDXGIResource> image;
    HRESULT hr=dup->AcquireNextFrame(32,&frame,image.put());
    if(hr==DXGI_ERROR_WAIT_TIMEOUT)continue;
    CALL(hr);
    if(frame.LastPresentTime.QuadPart)attempt.write(image.as<ID3D11Texture2D>().get());
    CALL(dup->ReleaseFrame());
  }
}

static void capture(int requested,Status status){
  note("requested=%s",requested==0?"Auto":requested==1?"DXGI":"WGC");
  DuplicationPolicy policy;
  while(!quit && requested!=2){
    Attempt attempt{status,1};
    try{duplicatePrimary(attempt);return;}
    catch(const winrt::hresult_error& e){
      if(quit)return;
      auto next=policy.failure(requested,attempt.published,SUCCEEDED(link->dev->GetDeviceRemovedReason()));
      note("DXGI failure=%d step=%s hr=%08X",policy.failures,step,(unsigned)e.code().value);
      status(0,e.code().value);
      if(next==AfterFailure::Stop)throw;
      if(next==AfterFailure::TryWgc){
        note("fallback=DXGI->WGC");break;
      }
      Sleep(150);
    }
  }
  if(!quit){
    Attempt attempt{status,2};
    wgc(attempt);
  }
}
API Capture(int requested,Status status){
 if(!status||requested<0||requested>2)return E_INVALIDARG;
 try{
   winrt::init_apartment(apartment_type::multi_threaded);
   try{capture(requested,status);}
   catch(...){winrt::uninit_apartment();throw;}
   winrt::uninit_apartment();return 0;
 }catch(...){return report();}
}
