#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include "Engine.h"
#include "Host.h"
#include "Audio.h"
#include "VideoClock.h"
#include <Limelight.h>
#include <windows.h>
#include <robuffer.h>
#include <wrl/client.h>
#include <atomic>
#include <condition_variable>
#include <cstdarg>
#include <deque>
#include <memory>
#include <mutex>
#include <string>

using namespace Platform;
using namespace MoonlightNative;
using namespace Windows::Foundation;
using namespace Windows::Foundation::Metadata;
using namespace Windows::Media::Core;
using namespace Windows::Media::MediaProperties;
using Windows::Storage::Streams::IBufferByteAccess;

#ifdef MOCK_HOST
void mockNote(const char* text);      // test/MockHost.cpp
#endif

namespace {
    std::string utf8(String^ text) {
        if (!text || text->IsEmpty()) return std::string();
        int size = WideCharToMultiByte(CP_UTF8, 0, text->Data(), text->Length(), nullptr, 0, nullptr, nullptr);
        std::string out(size, '\0');
        WideCharToMultiByte(CP_UTF8, 0, text->Data(), text->Length(), &out[0], size, nullptr, nullptr);
        return out;
    }
    String^ wide(const std::string& text) {
        if (text.empty()) return ref new String();
        int size = MultiByteToWideChar(CP_UTF8, 0, text.data(), (int)text.size(), nullptr, 0);
        std::wstring out(size, L'\0');
        MultiByteToWideChar(CP_UTF8, 0, text.data(), (int)text.size(), &out[0], size);
        return ref new String(out.data(), size);
    }
    ml::Bytes bytes(const Array<unsigned char>^ data) { return data ? ml::Bytes(data->begin(), data->end()) : ml::Bytes(); }
    Array<unsigned char>^ array(const ml::Bytes& data) {
        return data.empty() ? ref new Array<unsigned char>(0) : ref new Array<unsigned char>(const_cast<unsigned char*>(data.data()), (unsigned)data.size());
    }

    std::string identityCert, identityKey;

    long long now100ns() {
        static LARGE_INTEGER frequency = [] { LARGE_INTEGER f; QueryPerformanceFrequency(&f); return f; }();
        LARGE_INTEGER t;
        QueryPerformanceCounter(&t);
        return (long long)((double)t.QuadPart * 1e7 / (double)frequency.QuadPart);
    }

    VideoReadyHandler^ onVideoReady;

    // Holds compressed frames between the network and the system's decoder.
    //
    // A phone can take most of a second to get its decoder going. Until playback is really moving, frames are kept
    // rather than dropped, and they get their timestamps when they're handed over, so the first one is always at zero.
    struct VideoPipe {
        struct Frame { Windows::Storage::Streams::Buffer^ data; long long hostTime, arrived; bool key; };

        std::mutex lock;
        std::deque<Frame> frames;
        MediaStreamSourceSampleRequest^ request;
        MediaStreamSourceSampleRequestDeferral^ deferral;
        ml::VideoClock clock;
        bool closed = true, needKeyFrame = true, announced = false, pulled = false, everyFrameIsKey = false;
        int fps = 60, smoothingMs = 15, generation = 0;
        int handed = 0, requests = 0, keyFrames = 0;
        long long behindSince = 0;
        ml::Bytes lastKey;              // the newest full frame, for the picture on the tiles
        int keySerial = 0;
        std::condition_variable keyArrived;

        void open(int rate, int smoothing) {
            std::lock_guard<std::mutex> hold(lock);
            frames.clear();
            closed = announced = pulled = false;
            needKeyFrame = true;
            fps = rate; smoothingMs = smoothing;
            handed = requests = keyFrames = 0;
            lastKey.clear();
            clock.reset(rate, smoothing);
        }

        // Starts feeding a new video source. Returns its number, and whether it needs a fresh key frame.
        int attach(bool markAllAsKey, bool& needsKey) {
            MediaStreamSourceSampleRequestDeferral^ waiting;
            int mine;
            {
                std::lock_guard<std::mutex> hold(lock);
                if (request) request->Sample = nullptr;
                waiting = deferral;
                request = nullptr; deferral = nullptr;
                needsKey = pulled || frames.empty();
                if (needsKey) { frames.clear(); needKeyFrame = true; }
                pulled = false;
                everyFrameIsKey = markAllAsKey;
                handed = requests = 0;
                clock.reset(fps, smoothingMs);
                mine = ++generation;
            }
            if (waiting) waiting->Complete();
            return mine;
        }

        void close() {
            MediaStreamSourceSampleRequestDeferral^ waiting;
            {
                std::lock_guard<std::mutex> hold(lock);
                closed = true;
                frames.clear();
                waiting = deferral;
                if (request) request->Sample = nullptr;
                request = nullptr; deferral = nullptr;
            }
            if (waiting) waiting->Complete();
        }

        MediaStreamSample^ next() {
            Frame frame = frames.front();
            frames.pop_front();
            TimeSpan time, duration;
            time.Duration = clock.stamp(frame.hostTime, frame.arrived);
            duration.Duration = 10000000 / fps;
            auto sample = MediaStreamSample::CreateFromBuffer(frame.data, time);
            sample->Duration = duration;
            sample->KeyFrame = frame.key || everyFrameIsKey;
            pulled = true;
            handed++;
            return sample;
        }

        // The picture can move to another screen mid-stream. The old source must not take the new one's frames.
        void requested(MediaStreamSourceSampleRequest^ r, int from) {
            std::lock_guard<std::mutex> hold(lock);
            if (from != generation || closed) { r->Sample = nullptr; return; }
            requests++;
            if (!frames.empty() && !stalledForTest()) r->Sample = next();
            else { request = r; deferral = r->GetDeferral(); }
        }

        bool submit(PDECODE_UNIT unit) {
            bool key = unit->frameType == FRAME_TYPE_IDR, first = false;
            auto buffer = ref new Windows::Storage::Streams::Buffer(unit->fullLength);
            Microsoft::WRL::ComPtr<IBufferByteAccess> access;
            byte* to = nullptr;
            if (FAILED(reinterpret_cast<IInspectable*>(buffer)->QueryInterface(IID_PPV_ARGS(&access))) || FAILED(access->Buffer(&to))) return false;
            for (PLENTRY part = unit->bufferList; part; part = part->next) { memcpy(to, part->data, part->length); to += part->length; }
            buffer->Length = unit->fullLength;

            MediaStreamSourceSampleRequestDeferral^ waiting;
            {
                std::lock_guard<std::mutex> hold(lock);
                if (closed) return true;
                if (needKeyFrame && !key) return false;
                // Nothing has been taken yet, so an older picture is no use to anyone.
                if (key && !pulled) frames.clear();
                // While the decoder starts, allow it two seconds. Once it runs, being a quarter of a second behind for
                // half a second means it can't keep up, and then a fresh picture beats an ever later one.
                long long now = now100ns();
                if (!clock.running() || (int)frames.size() < fps / 4) behindSince = now;
                if (clock.running() ? now - behindSince > 5000000 : (int)frames.size() >= fps * 2) {
                    behindSince = now;
                    frames.clear();
                    needKeyFrame = true;
                    if (!key) return false;
                }
                needKeyFrame = false;
                if (key) {
                    keyFrames++;
                    lastKey.assign(to - unit->fullLength, to);
                    keySerial++;
                    keyArrived.notify_all();
                }
                frames.push_back({ buffer, (long long)unit->presentationTimeUs * 10, now, key });
                first = !announced;
                announced = true;
                if (request && !stalledForTest()) {
                    request->Sample = next();
                    waiting = deferral;
                    request = nullptr; deferral = nullptr;
                }
            }
            // Outside the lock, because both can come straight back for more.
            if (waiting) waiting->Complete();
            if (first && onVideoReady) onVideoReady();
            return true;
        }

        // Test builds behave like a slow phone: after its first frame, the decoder takes nothing for 0.7 seconds.
        bool stalledForTest() {
#ifdef MOCK_HOST
            static long long firstAt; static int stalledGeneration = -1;
            if (handed == 0) return false;
            if (stalledGeneration != generation) { stalledGeneration = generation; firstAt = now100ns(); }
            return now100ns() - firstAt < 7000000;
#else
            return false;
#endif
        }
    };

    VideoPipe video;
    std::mutex controlLock;
    bool running;
    std::atomic<bool> live{ false }, hevc{ false };
    std::atomic<int> frameCount{ 0 }, droppedCount{ 0 }, latencySum{ 0 }, latencyCount{ 0 };

    StageHandler^ onStage;
    EndedHandler^ onEnded;
    ConnectionQualityHandler^ onQuality;
    RumbleHandler^ onRumble;

    int videoSetup(int format, int, int, int, void*, int) {
        hevc = (format & VIDEO_FORMAT_MASK_H265) != 0;
        return format & (VIDEO_FORMAT_H264 | VIDEO_FORMAT_H265) ? 0 : -1;
    }
    int videoSubmit(PDECODE_UNIT unit) {
        try {
            if (unit->frameHostProcessingLatency) { latencySum += unit->frameHostProcessingLatency; latencyCount++; }
            if (!video.submit(unit)) { droppedCount++; return DR_NEED_IDR; }
            frameCount++;
            return DR_OK;
        }
        catch (Exception^) { return DR_NEED_IDR; }
    }
    void stageStarting(int stage) { if (onStage) onStage(wide(LiGetStageName(stage))); }
    void stageFailed(int stage, int code) { if (onEnded) onEnded(true, wide(LiGetStageName(stage)), code); }
    void terminated(int code) { live = false; if (onEnded) onEnded(false, ref new String(), code); }
    void quality(int status) { if (onQuality) onQuality(status == CONN_STATUS_POOR); }
    void rumble(unsigned short controller, unsigned short low, unsigned short high) { if (onRumble) onRumble(controller, low, high); }
    void logLine(const char* format, ...) {
#if defined(_DEBUG) || defined(MOCK_HOST)
        char text[1024];
        va_list args;
        va_start(args, format);
        vsnprintf(text, sizeof(text), format, args);
        va_end(args);
        OutputDebugStringA(text);
#ifdef MOCK_HOST
        mockNote(text);
#endif
#else
        (void)format;
#endif
    }
    short clampShort(int value) { return (short)(value < -32768 ? -32768 : value > 32767 ? 32767 : value); }
}

HostCall::HostCall() : call(new ml::HttpCall()) {}
HostCall::~HostCall() { delete (ml::HttpCall*)call; call = nullptr; }
void HostCall::Cancel() { ((ml::HttpCall*)call)->cancel(); }
HttpResult^ HostCall::Run(String^ host, int port, bool secure, String^ path, String^ hostCertificate, int timeoutMs) {
    ml::HttpRequest request;
    request.host = utf8(host);
    request.port = port;
    request.path = utf8(path);
    request.tls = secure;
    request.timeoutMs = timeoutMs;
    request.pinnedCert = utf8(hostCertificate);
    request.clientCert = identityCert;
    request.clientKey = identityKey;
    ml::HttpReply reply = ((ml::HttpCall*)call)->run(request);
    auto result = ref new HttpResult();
    result->Status = reply.status;
    result->Error = wide(reply.error);
    result->Body = array(reply.body);
    return result;
}

bool Identity::Load(String^ certificate, String^ privateKey) {
    std::string cert = utf8(certificate), key = utf8(privateKey);
    ml::Bytes probe(16, 7), signature;
    if (!ml::sign(key, probe, signature) || !ml::verify(cert, probe, signature)) return false;
    identityCert = cert;
    identityKey = key;
    return true;
}
bool Identity::Create() {
    std::string cert, key, error;
    if (!ml::createIdentity(cert, key, error)) return false;
    identityCert = cert;
    identityKey = key;
    return true;
}
String^ Identity::Certificate::get() { return wide(identityCert); }
String^ Identity::PrivateKey::get() { return wide(identityKey); }
Array<unsigned char>^ Identity::Sign(const Array<unsigned char>^ data) {
    ml::Bytes signature;
    ml::sign(identityKey, bytes(data), signature);
    return array(signature);
}
bool Identity::Verify(String^ certificate, const Array<unsigned char>^ data, const Array<unsigned char>^ signature) {
    return ml::verify(utf8(certificate), bytes(data), bytes(signature));
}
Array<unsigned char>^ Identity::CertificateSignature(String^ certificate) {
    ml::Bytes signature;
    ml::certSignature(utf8(certificate), signature);
    return array(signature);
}

void StreamEngine::SetHandlers(StageHandler^ stage, EndedHandler^ ended, ConnectionQualityHandler^ connection, RumbleHandler^ rumbled, VideoReadyHandler^ ready) {
    onVideoReady = ready;
    onStage = stage; onEnded = ended; onQuality = connection; onRumble = rumbled;
}

MediaStreamSource^ StreamEngine::CreateVideoSource(StreamOptions^ options, VideoSetup setup) {
    bool needsKey = false;
    int generation = video.attach(setup != VideoSetup::Normal, needsKey);
    if (needsKey) RequestKeyFrame();
    auto format = options->Hevc ? VideoEncodingProperties::CreateHevc() : VideoEncodingProperties::CreateH264();
    format->Width = options->Width;
    format->Height = options->Height;
    format->FrameRate->Numerator = options->Fps;
    format->FrameRate->Denominator = 1;
    auto picture = ref new VideoStreamDescriptor(format);
    // Some players only start properly when there's sound as well, so that setup gets a silent track.
    auto source = setup == VideoSetup::WithSilentSound
        ? ref new MediaStreamSource(picture, ref new AudioStreamDescriptor(AudioEncodingProperties::CreatePcm(48000, 2, 16)))
        : ref new MediaStreamSource(picture);
    TimeSpan zero = {};
    source->BufferTime = zero;
    source->CanSeek = false;
    if (ApiInformation::IsPropertyPresent(L"Windows.Media.Core.MediaStreamSource", L"IsLive")) source->IsLive = true;
    source->Starting += ref new TypedEventHandler<MediaStreamSource^, MediaStreamSourceStartingEventArgs^>(
        [](MediaStreamSource^, MediaStreamSourceStartingEventArgs^ e) { TimeSpan start = {}; e->Request->SetActualStartPosition(start); });
    auto silence = std::make_shared<long long>(0);
    source->SampleRequested += ref new TypedEventHandler<MediaStreamSource^, MediaStreamSourceSampleRequestedEventArgs^>(
        [generation, silence](MediaStreamSource^, MediaStreamSourceSampleRequestedEventArgs^ e) {
            if (dynamic_cast<AudioStreamDescriptor^>(e->Request->StreamDescriptor) == nullptr) { video.requested(e->Request, generation); return; }
            const int bytes = 48000 / 50 * 4;       // 20 ms
            auto buffer = ref new Windows::Storage::Streams::Buffer(bytes);
            Microsoft::WRL::ComPtr<IBufferByteAccess> access;
            byte* to = nullptr;
            if (SUCCEEDED(reinterpret_cast<IInspectable*>(buffer)->QueryInterface(IID_PPV_ARGS(&access))) && SUCCEEDED(access->Buffer(&to))) memset(to, 0, bytes);
            buffer->Length = bytes;
            TimeSpan time, duration;
            time.Duration = *silence;
            duration.Duration = 200000;
            *silence += duration.Duration;
            auto sample = MediaStreamSample::CreateFromBuffer(buffer, time);
            sample->Duration = duration;
            sample->KeyFrame = true;
            e->Request->Sample = sample;
        });
    return source;
}

int StreamEngine::Start(StreamOptions^ options) {
    std::lock_guard<std::mutex> hold(controlLock);
    if (running) return -1;
    if (!options->Key || !options->Iv || options->Key->Length != 16 || options->Iv->Length != 16) return -1;
    ml::cryptoInit();
    ml::setAudioMuted(options->Muted);
    video.open(options->Fps, options->SmoothingMs);
    frameCount = 0; droppedCount = 0; latencySum = 0; latencyCount = 0;

    std::string address = utf8(options->Address), appVersion = utf8(options->AppVersion);
    std::string gfeVersion = utf8(options->GfeVersion), session = utf8(options->SessionUrl);
    SERVER_INFORMATION server;
    LiInitializeServerInformation(&server);
    server.address = address.c_str();
    server.serverInfoAppVersion = appVersion.c_str();
    server.serverInfoGfeVersion = gfeVersion.empty() ? nullptr : gfeVersion.c_str();
    server.rtspSessionUrl = session.empty() ? nullptr : session.c_str();
    server.serverCodecModeSupport = options->CodecSupport;

    STREAM_CONFIGURATION config;
    LiInitializeStreamConfiguration(&config);
    config.width = options->Width;
    config.height = options->Height;
    config.fps = options->Fps;
    config.bitrate = options->BitrateKbps;
    config.packetSize = 1392;
    config.streamingRemotely = STREAM_CFG_AUTO;
    config.audioConfiguration = AUDIO_CONFIGURATION_STEREO;
    config.supportedVideoFormats = options->Hevc ? VIDEO_FORMAT_H265 : VIDEO_FORMAT_H264;
    config.colorSpace = COLORSPACE_REC_709;
    config.colorRange = COLOR_RANGE_LIMITED;
    // Input is always encrypted. Decrypting video too would cost a 32-bit phone frames, so leave that to PCs that insist.
    config.encryptionFlags = ENCFLG_AUDIO;
    memcpy(config.remoteInputAesKey, options->Key->Data, 16);
    memcpy(config.remoteInputAesIv, options->Iv->Data, 16);

    CONNECTION_LISTENER_CALLBACKS listener;
    LiInitializeConnectionCallbacks(&listener);
    listener.stageStarting = stageStarting;
    listener.stageFailed = stageFailed;
    listener.connectionTerminated = terminated;
    listener.connectionStatusUpdate = quality;
    listener.rumble = rumble;
    LiSetLoggingCallback(logLine);

    DECODER_RENDERER_CALLBACKS renderer;
    LiInitializeVideoCallbacks(&renderer);
    renderer.setup = videoSetup;
    renderer.submitDecodeUnit = videoSubmit;

    AUDIO_RENDERER_CALLBACKS audio;
    ml::fillAudioCallbacks(&audio);

    live = true;
    int result = LiStartConnection(&server, &config, &listener, &renderer, &audio, nullptr, 0, nullptr, 0);
    running = result == 0;
    if (!running) live = false;
    return result;
}

void StreamEngine::Interrupt() { LiInterruptConnection(); }

void StreamEngine::Stop() {
    live = false;
    std::lock_guard<std::mutex> hold(controlLock);
    if (running) LiStopConnection();
    running = false;
    video.close();
}

void StreamEngine::SetPlaybackPosition(TimeSpan position) {
    std::lock_guard<std::mutex> hold(video.lock);
    video.clock.playing(position.Duration, now100ns());
}
void StreamEngine::RequestKeyFrame() { if (live) LiRequestIdrFrame(); }
ByteArray^ StreamEngine::GrabFrame(int timeoutMs) {
    std::unique_lock<std::mutex> hold(video.lock);
    int before = video.keySerial;
    if (live) {
        hold.unlock();
        LiRequestIdrFrame();
        hold.lock();
        video.keyArrived.wait_for(hold, std::chrono::milliseconds(timeoutMs), [before] { return video.keySerial != before; });
    }
    return array(video.lastKey);
}
void StreamEngine::SetMuted(bool muted) { ml::setAudioMuted(muted); }

StreamStats^ StreamEngine::GetStats() {
    auto stats = ref new StreamStats();
    stats->Frames = frameCount;
    stats->DroppedFrames = droppedCount;
    stats->UsingHevc = hevc;
    stats->AudioQueuedMs = ml::audioQueuedMs();
    stats->AudioGaps = ml::audioGaps();
    stats->AudioPlayed = ml::audioPlayed();
    int count = latencyCount;
    stats->HostLatencyMs = count ? latencySum / 10.0 / count : 0;
    {
        std::lock_guard<std::mutex> hold(video.lock);
        stats->VideoLeadMs = (int)(video.clock.lead() / 10000);
        stats->FramesHanded = video.handed;
        stats->FrameRequests = video.requests;
        stats->KeyFrames = video.keyFrames;
        stats->FramesWaiting = (int)video.frames.size();
    }
    std::unique_lock<std::mutex> hold(controlLock, std::try_to_lock);
    if (hold.owns_lock() && running && live) {
        uint32_t rtt = 0, variance = 0;
        if (LiGetEstimatedRttInfo(&rtt, &variance)) stats->RoundTripMs = rtt;
        RTP_VIDEO_STATS packets = {};
        LiGetRTPVideoStats(&packets);
        stats->TotalPackets = packets.packetCountVideo;
        stats->LostPackets = packets.packetCountFecFailed;
        stats->ReceivedMegabytes = packets.byteCountReceived / 1048576.0;
    }
    return stats;
}
String^ StreamEngine::LaunchParameters() { return wide(LiGetLaunchUrlQueryParameters()); }

bool StreamEngine::SupportsTouch() { return live && (LiGetHostFeatureFlags() & LI_FF_PEN_TOUCH_EVENTS) != 0; }
void StreamEngine::MouseMove(int dx, int dy) { if (live) LiSendMouseMoveEvent(clampShort(dx), clampShort(dy)); }
void StreamEngine::MousePosition(int x, int y, int width, int height) { if (live) LiSendMousePositionEvent(clampShort(x), clampShort(y), clampShort(width), clampShort(height)); }
void StreamEngine::MouseButton(int button, bool down) { if (live) LiSendMouseButtonEvent(down ? BUTTON_ACTION_PRESS : BUTTON_ACTION_RELEASE, button); }
void StreamEngine::Scroll(int amount) { if (live) LiSendHighResScrollEvent(clampShort(amount)); }
void StreamEngine::ScrollSideways(int amount) { if (live) LiSendHighResHScrollEvent(clampShort(amount)); }
void StreamEngine::Key(int virtualKey, bool down, int modifiers) { if (live) LiSendKeyboardEvent((short)(0x8000 | virtualKey), down ? KEY_ACTION_DOWN : KEY_ACTION_UP, (char)modifiers); }
void StreamEngine::Text(String^ text) { if (live) { std::string t = utf8(text); if (!t.empty()) LiSendUtf8TextEvent(t.c_str(), (unsigned)t.size()); } }
void StreamEngine::Touch(int type, unsigned int id, float x, float y, float pressure) { if (live) LiSendTouchEvent((uint8_t)type, id, x, y, pressure, 0, 0, LI_ROT_UNKNOWN); }
void StreamEngine::ControllerArrived(int index, int mask, bool canRumble) {
    if (!live) return;
    unsigned buttons = A_FLAG | B_FLAG | X_FLAG | Y_FLAG | UP_FLAG | DOWN_FLAG | LEFT_FLAG | RIGHT_FLAG | LB_FLAG | RB_FLAG | PLAY_FLAG | BACK_FLAG | LS_CLK_FLAG | RS_CLK_FLAG | SPECIAL_FLAG;
    LiSendControllerArrivalEvent((uint8_t)index, (uint16_t)mask, LI_CTYPE_XBOX, buttons, (uint16_t)(LI_CCAP_ANALOG_TRIGGERS | (canRumble ? LI_CCAP_RUMBLE : 0)));
}
void StreamEngine::Controller(int index, int mask, int buttons, int lt, int rt, int lx, int ly, int rx, int ry) {
    if (live) LiSendMultiControllerEvent((uint8_t)index, (uint16_t)mask, buttons, (unsigned char)lt, (unsigned char)rt, clampShort(lx), clampShort(ly), clampShort(rx), clampShort(ry));
}
