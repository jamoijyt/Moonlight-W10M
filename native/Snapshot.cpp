#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
// Turns one full video frame into a picture. Windows won't let an app read back what a video element shows, so the
// frame goes through a second, hidden player that draws into a texture instead. Needs Windows 10 build 15063.
#include "Engine.h"
#include <windows.h>
#include <d3d11.h>
#include <d3d10.h>
#include <dxgi1_2.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <robuffer.h>
#include <wrl/client.h>
#include <atomic>
#include <memory>

using namespace Platform;
using namespace MoonlightNative;
using namespace Windows::Foundation;
using namespace Windows::Foundation::Metadata;
using namespace Windows::Graphics::DirectX::Direct3D11;
using namespace Windows::Media::Core;
using namespace Windows::Media::MediaProperties;
using namespace Windows::Media::Playback;
using Microsoft::WRL::ComPtr;

bool Snapshot::IsSupported::get() {
    return ApiInformation::IsPropertyPresent(L"Windows.Media.Playback.MediaPlayer", L"IsVideoFrameServerEnabled");
}

ByteArray^ Snapshot::Decode(const ByteArray^ frame, bool hevc, int width, int height, int outWidth, int outHeight) {
    auto nothing = ref new ByteArray(0);
    if (!IsSupported || !frame || frame->Length == 0) return nothing;

    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
    if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context)) &&
        FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, flags, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context))) return nothing;
    ComPtr<ID3D10Multithread> threads;
    if (SUCCEEDED(device.As(&threads))) threads->SetMultithreadProtected(TRUE);

    D3D11_TEXTURE2D_DESC desc = {};
    desc.Width = outWidth; desc.Height = outHeight;
    desc.MipLevels = desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    ComPtr<ID3D11Texture2D> target, readable;
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &target))) return nothing;
    desc.Usage = D3D11_USAGE_STAGING; desc.BindFlags = 0; desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &readable))) return nothing;
    ComPtr<IDXGISurface> dxgi;
    ComPtr<IInspectable> inspectable;
    if (FAILED(target.As(&dxgi)) || FAILED(CreateDirect3D11SurfaceFromDXGISurface(dxgi.Get(), &inspectable))) return nothing;
    auto surface = safe_cast<IDirect3DSurface^>(reinterpret_cast<Object^>(inspectable.Get()));

    // The same frame over and over. Some decoders hold the first one back until they've seen a few more.
    auto buffer = ref new Windows::Storage::Streams::Buffer(frame->Length);
    ComPtr<Windows::Storage::Streams::IBufferByteAccess> access;
    byte* to = nullptr;
    if (FAILED(reinterpret_cast<IInspectable*>(buffer)->QueryInterface(IID_PPV_ARGS(&access))) || FAILED(access->Buffer(&to))) return nothing;
    memcpy(to, frame->Data, frame->Length);
    buffer->Length = frame->Length;
    auto format = hevc ? VideoEncodingProperties::CreateHevc() : VideoEncodingProperties::CreateH264();
    format->Width = width; format->Height = height;
    format->FrameRate->Numerator = 30; format->FrameRate->Denominator = 1;
    auto source = ref new MediaStreamSource(ref new VideoStreamDescriptor(format));
    TimeSpan zero = {};
    source->BufferTime = zero;
    source->CanSeek = false;
    source->Starting += ref new TypedEventHandler<MediaStreamSource^, MediaStreamSourceStartingEventArgs^>(
        [](MediaStreamSource^, MediaStreamSourceStartingEventArgs^ e) { TimeSpan start = {}; e->Request->SetActualStartPosition(start); });
    auto count = std::make_shared<std::atomic<int>>(0);
    source->SampleRequested += ref new TypedEventHandler<MediaStreamSource^, MediaStreamSourceSampleRequestedEventArgs^>(
        [buffer, count](MediaStreamSource^, MediaStreamSourceSampleRequestedEventArgs^ e) {
            int n = (*count)++;
            if (n >= 90) return;        // an empty request ends the video
            TimeSpan time, duration;
            time.Duration = n * 333333LL;
            duration.Duration = 333333;
            auto sample = MediaStreamSample::CreateFromBuffer(buffer, time);
            sample->Duration = duration;
            sample->KeyFrame = true;
            e->Request->Sample = sample;
        });

    // Shared, because a callback can still be running when this function returns.
    std::shared_ptr<void> done(CreateEventEx(nullptr, nullptr, CREATE_EVENT_MANUAL_RESET, EVENT_ALL_ACCESS), CloseHandle);
    auto drawn = std::make_shared<std::atomic<int>>(0);
    auto player = ref new MediaPlayer();
    player->IsVideoFrameServerEnabled = true;
    player->IsMuted = true;
    player->CommandManager->IsEnabled = false;      // keep it out of the phone's volume controls
    auto available = player->VideoFrameAvailable += ref new TypedEventHandler<MediaPlayer^, Object^>([surface, drawn, done](MediaPlayer^ p, Object^) {
        if (*drawn >= 2) return;
        try { p->CopyFrameToVideoSurface(surface); }
        catch (Exception^) { return; }
        if (++*drawn == 2) SetEvent(done.get());          // the first copy may still be on its way to the texture
    });
    auto failed = player->MediaFailed += ref new TypedEventHandler<MediaPlayer^, MediaPlayerFailedEventArgs^>([done](MediaPlayer^, MediaPlayerFailedEventArgs^) { SetEvent(done.get()); });
    player->Source = MediaSource::CreateFromMediaStreamSource(source);
    player->Play();
    WaitForSingleObjectEx(done.get(), 3500, FALSE);
    player->VideoFrameAvailable -= available;
    player->MediaFailed -= failed;
    player->Pause();
    player->Source = nullptr;
    delete player;
    if (*drawn == 0) return nothing;

    context->CopyResource(readable.Get(), target.Get());
    D3D11_MAPPED_SUBRESOURCE map;
    if (FAILED(context->Map(readable.Get(), 0, D3D11_MAP_READ, 0, &map))) return nothing;
    auto pixels = ref new ByteArray(outWidth * outHeight * 4);
    for (int y = 0; y < outHeight; y++) memcpy(pixels->Data + y * outWidth * 4, (byte*)map.pData + y * map.RowPitch, outWidth * 4);
    context->Unmap(readable.Get(), 0);
    return pixels;
}
