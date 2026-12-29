using System;
using Windows.Foundation.Metadata;

namespace Moonlight.Core
{
    // Things only a phone has. Every call is safe on a PC too, where it does nothing.
    // The phone types stay in methods of their own: just running a method that mentions one fails on a PC.
    public static class Phone
    {
        private static readonly bool canVibrate = ApiInformation.IsTypePresent("Windows.Phone.Devices.Notification.VibrationDevice");
        private static readonly bool hasStatusBar = ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar");

        public static bool HasVibration { get { return canVibrate; } }

        public static void Vibrate(int ms)
        {
            if (!canVibrate) return;
            try { Buzz(ms); }
            catch (Exception) { /* Vibration can be switched off in the phone's settings. */ }
        }

        public static void StopVibrating()
        {
            if (!canVibrate) return;
            try { Buzz(0); }
            catch (Exception) { }
        }

        public static void Tick() { if (Settings.Haptics) Vibrate(12); }

        public static void ShowStatusBar(bool show) { if (hasStatusBar) SetStatusBar(show); }

        public static void FullScreen(bool on)
        {
#if !MOCK      // tests stay in a window
            var view = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView();
            if (on) view.TryEnterFullScreenMode(); else view.ExitFullScreenMode();
#endif
        }

        private static void Buzz(int ms)
        {
            var device = Windows.Phone.Devices.Notification.VibrationDevice.GetDefault();
            if (device == null) return;
            if (ms > 0) device.Vibrate(TimeSpan.FromMilliseconds(ms)); else device.Cancel();
        }

        private static void SetStatusBar(bool show)
        {
            var bar = Windows.UI.ViewManagement.StatusBar.GetForCurrentView();
            bar.ForegroundColor = Windows.UI.Colors.White;
            var ignored = show ? bar.ShowAsync() : bar.HideAsync();
        }
    }
}
