using System;
using Windows.Storage;

namespace Moonlight.Core
{
    public enum TouchMode { Controller, Touch, Trackpad }
    public enum GyroTarget { RightStick, Mouse }
    public enum GyroWhen { Always, WhileAiming }
    public enum PictureFit { Fit, Fill, Stretch }

    // Everything the user can change. Each value is saved as soon as it's set.
    public static class Settings
    {
        private static readonly ApplicationDataContainer store = ApplicationData.Current.LocalSettings;

        private static T Get<T>(string name, T fallback)
        {
            object value;
            return store.Values.TryGetValue(name, out value) && value is T ? (T)value : fallback;
        }
        private static void Set(string name, object value) { store.Values[name] = value; }

        public static int Height { get { return Get("height", 480); } set { Set("height", value); } }
        // Video encoders only accept even sizes, and 480p would come out as 853.
        public static int Width { get { return (Height * 16 / 9 + 1) / 2 * 2; } }
        public static int Fps { get { return Get("fps", 60); } set { Set("fps", value); } }
        public static int BitrateMbps { get { return Get("bitrate", 4); } set { Set("bitrate", value); } }
        public static int SmoothingMs { get { return Get("smoothing", 5); } set { Set("smoothing", value); } }
        public static int PlayerSetup { get { return Get("playerSetup", 0); } set { Set("playerSetup", value); } }     // the way of playing video that worked last
        public static bool Hevc { get { return Get("hevc", true); } set { Set("hevc", value); } }
        public static PictureFit Fit { get { return (PictureFit)Get("fit", 0); } set { Set("fit", (int)value); } }
        public static bool ShowStats { get { return Get("stats", false); } set { Set("stats", value); } }

        public static bool Muted { get { return Get("muted", false); } set { Set("muted", value); } }
        public static bool SoundOnPc { get { return Get("soundOnPc", false); } set { Set("soundOnPc", value); } }

        public static TouchMode Mode { get { return (TouchMode)Get("mode", 0); } set { Set("mode", (int)value); } }
        public static double PointerSpeed { get { return Get("pointerSpeed", 1.5); } set { Set("pointerSpeed", value); } }
        public static bool Haptics { get { return Get("haptics", true); } set { Set("haptics", value); } }
        public static bool Rumble { get { return Get("rumble", true); } set { Set("rumble", value); } }

        public static bool Gyro { get { return Get("gyro", false); } set { Set("gyro", value); } }
        public static GyroTarget GyroTarget { get { return (GyroTarget)Get("gyroTarget", 0); } set { Set("gyroTarget", (int)value); } }
        public static GyroWhen GyroWhen { get { return (GyroWhen)Get("gyroWhen", 0); } set { Set("gyroWhen", (int)value); } }
        public static double GyroSpeed { get { return Get("gyroSpeed", 1.0); } set { Set("gyroSpeed", value); } }

        public static string Accent { get { return Get("accent", ""); } set { Set("accent", value); } }
        public static bool Sky { get { return Get("sky", true); } set { Set("sky", value); } }

        public static bool LastScreens { get { return Get("lastScreens", true); } set { Set("lastScreens", value); } }

        // Which of the PC's monitors to show. 0 leaves it to Sunshine.
        public static int MonitorOf(Pc pc) { return Get("monitor/" + pc.Key, 0); }
        public static void SetMonitorOf(Pc pc, int monitor) { Set("monitor/" + pc.Key, monitor); }

        public static string LastPc { get { return Get("lastPc", ""); } set { Set("lastPc", value); } }

        // Per game: tile size and controller layout
        public static int TileSize(Pc pc, int app, int fallback) { return Get("tile/" + pc.Key + "/" + app, fallback); }
        public static void SetTileSize(Pc pc, int app, int size) { Set("tile/" + pc.Key + "/" + app, size); }
        public static string LayoutFor(string game) { return Get("layout/" + game, ""); }
        public static void SetLayoutFor(string game, string layout) { Set("layout/" + game, layout); }
        public static string DefaultLayout { get { return Get("layout", ""); } set { Set("layout", value); } }
    }
}
