#pragma once
#include <collection.h>

namespace MoonlightNative {
    typedef Platform::Array<unsigned char> ByteArray;

    public ref class HttpResult sealed {
    public:
        property int Status;
        property Platform::String^ Error;
        property Platform::Array<unsigned char>^ Body;
    };

    // One request to a PC. Run() blocks, so call it from a worker thread.
    public ref class HostCall sealed {
    public:
        HostCall();
        HttpResult^ Run(Platform::String^ host, int port, bool secure, Platform::String^ path, Platform::String^ hostCertificate, int timeoutMs);
        void Cancel();
    private:
        ~HostCall();
        void* call;
    };

    // This phone's pairing key. Load it once at startup.
    public ref class Identity sealed {
    public:
        static bool Load(Platform::String^ certificate, Platform::String^ privateKey);
        static bool Create();
        static property Platform::String^ Certificate { Platform::String^ get(); }
        static property Platform::String^ PrivateKey { Platform::String^ get(); }
        static Platform::Array<unsigned char>^ Sign(const Platform::Array<unsigned char>^ data);
        static bool Verify(Platform::String^ certificate, const Platform::Array<unsigned char>^ data, const Platform::Array<unsigned char>^ signature);
        static Platform::Array<unsigned char>^ CertificateSignature(Platform::String^ certificate);
    };

    public ref class StreamOptions sealed {
    public:
        property Platform::String^ Address;
        property Platform::String^ AppVersion;
        property Platform::String^ GfeVersion;
        property Platform::String^ SessionUrl;
        property int CodecSupport;
        property int Width;
        property int Height;
        property int Fps;
        property int BitrateKbps;
        property bool Hevc;
        property bool Muted;
        // How far ahead of the screen frames should arrive. Higher is smoother, lower is quicker.
        property int SmoothingMs;
        property Platform::Array<unsigned char>^ Key;
        property Platform::Array<unsigned char>^ Iv;
    };

    public ref class StreamStats sealed {
    public:
        property int Frames;
        property int DroppedFrames;
        property int LostPackets;
        property int TotalPackets;
        property int RoundTripMs;
        property int VideoLeadMs;
        property int FramesHanded;      // given to the system's decoder
        property int FrameRequests;     // asked for by it
        property int FramesWaiting;
        property int KeyFrames;
        property int AudioQueuedMs;
        property int AudioGaps;
        property int AudioPlayed;
        property double HostLatencyMs;
        property double ReceivedMegabytes;
        property bool UsingHevc;
    };

    public delegate void StageHandler(Platform::String^ name);
    public delegate void EndedHandler(bool whileConnecting, Platform::String^ stage, int code);
    public delegate void ConnectionQualityHandler(bool poor);
    public delegate void VideoReadyHandler();
    public delegate void RumbleHandler(int controller, int low, int high);

    // Decodes a single full frame to pixels (BGRA). Blocks for up to a few seconds.
    public ref class Snapshot sealed {
    public:
        static property bool IsSupported { bool get(); }
        static Platform::Array<unsigned char>^ Decode(const Platform::Array<unsigned char>^ frame, bool hevc, int width, int height, int outWidth, int outHeight);
    };

    // Ways to hand the video to Windows. Phones differ in what their player will start with.
    public enum class VideoSetup { Normal, EveryFrameIsKey, WithSilentSound };

    // moonlight-common-c only supports one stream at a time, so this is all static.
    public ref class StreamEngine sealed {
    public:
        static void SetHandlers(StageHandler^ stage, EndedHandler^ ended, ConnectionQualityHandler^ quality, RumbleHandler^ rumble, VideoReadyHandler^ videoReady);
        static Windows::Media::Core::MediaStreamSource^ CreateVideoSource(StreamOptions^ options, VideoSetup setup);
        static int Start(StreamOptions^ options);       // blocks until connected or failed
        static void Interrupt();                        // makes a blocked Start() give up
        static void Stop();                             // blocks until everything has shut down
        static void SetPlaybackPosition(Windows::Foundation::TimeSpan position);
        static void RequestKeyFrame();
        static void SetMuted(bool muted);
        // The newest full frame. Asks the PC for a fresh one first, and waits that long for it.
        static Platform::Array<unsigned char>^ GrabFrame(int timeoutMs);
        static StreamStats^ GetStats();
        static Platform::String^ LaunchParameters();

        static bool SupportsTouch();
        static void MouseMove(int dx, int dy);
        static void MousePosition(int x, int y, int width, int height);
        static void MouseButton(int button, bool down);
        static void Scroll(int amount);
        static void ScrollSideways(int amount);
        static void Key(int virtualKey, bool down, int modifiers);
        static void Text(Platform::String^ text);
        static void Touch(int type, unsigned int id, float x, float y, float pressure);
        static void ControllerArrived(int index, int activeMask, bool rumble);
        static void Controller(int index, int activeMask, int buttons, int leftTrigger, int rightTrigger, int lx, int ly, int rx, int ry);
    };
}
