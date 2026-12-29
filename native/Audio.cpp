#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include "Audio.h"
#include <windows.h>
#include <xaudio2.h>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <opus_multistream.h>

#ifdef MOCK_HOST
void mockNote(const char* text);
#define LiLogAudio(hr) { char t[64]; sprintf_s(t, "no sound: %08x", (unsigned)(hr)); mockNote(t); }
#else
#define LiLogAudio(hr)
#endif

namespace {
    const int SlotCount = 32;               // must be more than MaxQueued
    const int MaxFrame = 5760;              // longest Opus frame at 48 kHz
    const int MaxQueuedMs = 60;             // beyond this, drop a packet instead of falling behind

    OpusMSDecoder* decoder;
    IXAudio2* engine;
    IXAudio2MasteringVoice* master;
    IXAudio2SourceVoice* voice;
    short* slots;
    int slot, channels, frameMs, frameSamples;
    std::atomic<bool> muted{ false };
    std::atomic<int> queuedMs{ 0 }, gaps{ 0 }, played{ 0 };

    void cleanup() {
        if (voice) { voice->Stop(); voice->DestroyVoice(); voice = nullptr; }
        if (master) { master->DestroyVoice(); master = nullptr; }
        if (engine) { engine->Release(); engine = nullptr; }
        if (decoder) { opus_multistream_decoder_destroy(decoder); decoder = nullptr; }
        delete[] slots; slots = nullptr;
        queuedMs = 0;
    }

    int init(int, const POPUS_MULTISTREAM_CONFIGURATION config, void*, int) {
        int error = 0;
        channels = config->channelCount;
        if (channels != 2) return -1;
        frameSamples = config->samplesPerFrame;
        frameMs = frameSamples * 1000 / config->sampleRate;
        if (frameMs < 1) frameMs = 1;
        decoder = opus_multistream_decoder_create(config->sampleRate, channels, config->streams, config->coupledStreams, config->mapping, &error);
        if (!decoder) return -1;
        slots = new short[SlotCount * MaxFrame * channels];
        slot = 0; gaps = 0; played = 0;

        WAVEFORMATEX format = {};
        format.wFormatTag = WAVE_FORMAT_PCM;
        format.nChannels = (WORD)channels;
        format.nSamplesPerSec = config->sampleRate;
        format.wBitsPerSample = 16;
        format.nBlockAlign = (WORD)(channels * 2);
        format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;
        HRESULT hr = XAudio2Create(&engine, 0, XAUDIO2_DEFAULT_PROCESSOR);
        if (SUCCEEDED(hr)) hr = engine->CreateMasteringVoice(&master, XAUDIO2_DEFAULT_CHANNELS, XAUDIO2_DEFAULT_SAMPLERATE, 0, nullptr, nullptr, AudioCategory_GameMedia);
        if (SUCCEEDED(hr)) hr = engine->CreateSourceVoice(&voice, &format, XAUDIO2_VOICE_NOPITCH | XAUDIO2_VOICE_NOSRC);
        if (FAILED(hr)) {
            // The output may not run at 48 kHz, and then the voice needs its resampler.
            if (master) hr = engine->CreateSourceVoice(&voice, &format, XAUDIO2_VOICE_NOPITCH);
        }
        // No speakers shouldn't stop the picture, so carry on silently.
        if (FAILED(hr) || !voice) { LiLogAudio(hr); voice = nullptr; }
        return 0;
    }

    void start() { if (voice) voice->Start(); }
    void stop() { if (voice) voice->Stop(); }

    void submit(int samples) {
        XAUDIO2_BUFFER buffer = {};
        buffer.AudioBytes = samples * channels * sizeof(short);
        buffer.pAudioData = (const BYTE*)(slots + slot * MaxFrame * channels);
        voice->SubmitSourceBuffer(&buffer);
        slot = (slot + 1) % SlotCount;
    }

    void play(char* data, int size) {
        if (!voice) return;
        XAUDIO2_VOICE_STATE state;
        voice->GetState(&state, XAUDIO2_VOICE_NOSAMPLESPLAYED);
        queuedMs = (int)state.BuffersQueued * frameMs;
        short* pcm = slots + slot * MaxFrame * channels;
        bool behind = queuedMs >= MaxQueuedMs || state.BuffersQueued >= SlotCount - 2;
        // Always decode, even if the result is thrown away. Opus needs every packet to stay in step.
        int samples = opus_multistream_decode(decoder, (const unsigned char*)data, size, pcm, MaxFrame, 0);
        if (samples <= 0 || behind) return;
        if (muted) memset(pcm, 0, samples * channels * sizeof(short));
        played++;
        if (state.BuffersQueued == 0) {
            gaps++;
            // Ran dry. Lead with a moment of silence so the next network hiccup doesn't crackle.
            int next = (slot + 1) % SlotCount;
            short* later = slots + next * MaxFrame * channels;
            memcpy(later, pcm, samples * channels * sizeof(short));
            int quiet = frameSamples * 2 < MaxFrame ? frameSamples * 2 : MaxFrame;
            memset(pcm, 0, quiet * channels * sizeof(short));
            submit(quiet);
        }
        submit(samples);
    }
}

namespace ml {
    void fillAudioCallbacks(AUDIO_RENDERER_CALLBACKS* callbacks) {
        LiInitializeAudioCallbacks(callbacks);
        callbacks->init = init;
        callbacks->start = start;
        callbacks->stop = stop;
        callbacks->cleanup = cleanup;
        callbacks->decodeAndPlaySample = play;
        callbacks->capabilities = CAPABILITY_SUPPORTS_ARBITRARY_AUDIO_DURATION;
    }
    void setAudioMuted(bool value) { muted = value; }
    int audioQueuedMs() { return queuedMs; }
    int audioGaps() { return gaps; }
    int audioPlayed() { return played; }
}
