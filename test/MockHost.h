#pragma once
#include <collection.h>
// Test builds only (WithMock=true). A pretend Sunshine inside the app, for testing without a PC: it pairs, lists made-up games
// and streams a test video. It runs in the app's own process because Windows blocks apps from reaching other
// programs on the same machine.
namespace MoonlightNative {
    public ref class MockHost sealed {
    public:
        static void Start(Platform::String^ assetFolder, Platform::String^ logFile);
        static void OfferHevc(bool yes);
        static void SetPin(Platform::String^ pin);
        static void Note(Platform::String^ text);
    };
}
