#pragma once
#include <Limelight.h>
namespace ml {
    // Opus to XAudio2. Kept apart from the video element so sound never has to wait for it.
    void fillAudioCallbacks(AUDIO_RENDERER_CALLBACKS* callbacks);
    void setAudioMuted(bool muted);
    int audioQueuedMs();
    int audioGaps();        // times the sound ran dry
    int audioPlayed();      // packets played
}
