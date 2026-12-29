#pragma once
#include <algorithm>

namespace ml {
    // Windows shows a frame when its playback clock reaches the frame's timestamp. That clock starts
    // whenever the decoder happens to be ready, so plain host timestamps would keep the start-up delay
    // for the whole stream. This compares the two while playing and moves the timestamps until frames
    // arrive only just before they're due. All times are in 100 ns units.
    class VideoClock {
    public:
        void reset(int fps, int smoothingMs) {
            *this = VideoClock();
            window = std::max(15, fps / 2);
            target = smoothingMs * 10000LL;
        }

        // Tells the clock where playback is. A late report can only read low, so the highest
        // recent difference is the closest to the truth.
        void playing(long long position, long long now) {
            if (position <= lastPosition) return;
            lastPosition = position;
            offsets[offsetCount++ % OffsetSize] = position - now;
            int used = std::min(offsetCount, (int)OffsetSize);
            offset = *std::max_element(offsets, offsets + used);
        }

        long long stamp(long long hostTime, long long now) {
            if (!started) { started = true; shift = -hostTime; }
            long long time = hostTime + shift;
            if (offsetCount >= 3) {
                long long early = time - (now + offset);
                smallest = seen == 0 ? early : std::min(smallest, early);
                if (++seen >= window) {
                    currentLead = smallest;
                    long long error = smallest - target;
                    if (error > 30000 || error < -30000) { shift -= error; time -= error; }
                    seen = 0;
                }
            }
            last = std::max(last + 1000, time);     // timestamps must never go backwards
            return last;
        }

        long long lead() const { return currentLead; }
        bool running() const { return offsetCount >= 3; }      // playback has been seen to move

    private:
        enum { OffsetSize = 12 };
        long long offsets[OffsetSize] = {};
        long long offset = 0, shift = 0, last = -1000, lastPosition = -1, smallest = 0, currentLead = 0, target = 0;
        int offsetCount = 0, seen = 0, window = 30;
        bool started = false;
    };
}
