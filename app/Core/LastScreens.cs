using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using MoonlightNative;
using Windows.Data.Json;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace Moonlight.Core
{
    // What was on the PC's screen when a stream ended.
    public sealed class LastScreen
    {
        public string PcKey = "", PcName = "", Name = "", File = "";
        public int AppId;
        public DateTimeOffset When;

        public Uri Picture { get { return new Uri("ms-appdata:///local/screens/" + File + ".jpg"); } }          // 16:9
        public Uri Square { get { return new Uri("ms-appdata:///local/screens/" + File + "-square.jpg"); } }
        public Uri Wide { get { return new Uri("ms-appdata:///local/screens/" + File + "-wide.jpg"); } }
    }

    // Keeps the last screen of each game, for the tiles in the app and on Start. They never leave the phone.
    public static class LastScreens
    {
        private const int Width = 640, Height = 360, Most = 30;
        private static readonly SemaphoreSlim gate = new SemaphoreSlim(1);
        private static List<LastScreen> all = new List<LastScreen>();
        private static Task loading;

        public static event Action Changed;     // can arrive on any thread

        // Newest first
        public static IReadOnlyList<LastScreen> All { get { return all; } }
        public static LastScreen For(Pc pc, int appId) { return all.FirstOrDefault(s => s.PcKey == pc.Key && s.AppId == appId); }
        public static LastScreen For(Pc pc) { return all.FirstOrDefault(s => s.PcKey == pc.Key); }

        public static Task LoadAsync() { return loading ?? (loading = LoadOnceAsync()); }

        private static async Task LoadOnceAsync()
        {
            var file = await ApplicationData.Current.LocalFolder.TryGetItemAsync("screens.json") as StorageFile;
            JsonArray saved;
            if (file == null || !JsonArray.TryParse(await FileIO.ReadTextAsync(file), out saved)) return;
            all = saved.Select(v => v.GetObject()).Select(o => new LastScreen
            {
                PcKey = o.GetNamedString("pc", ""), PcName = o.GetNamedString("pcName", ""), Name = o.GetNamedString("name", ""), File = o.GetNamedString("file", ""),
                AppId = (int)o.GetNamedNumber("app", 0), When = DateTimeOffset.FromUnixTimeSeconds((long)o.GetNamedNumber("when", 0))
            }).ToList();
        }

        private static async Task SaveIndexAsync()
        {
            var array = new JsonArray();
            foreach (var s in all)
            {
                var o = new JsonObject();
                o["pc"] = JsonValue.CreateStringValue(s.PcKey);
                o["pcName"] = JsonValue.CreateStringValue(s.PcName);
                o["name"] = JsonValue.CreateStringValue(s.Name);
                o["file"] = JsonValue.CreateStringValue(s.File);
                o["app"] = JsonValue.CreateNumberValue(s.AppId);
                o["when"] = JsonValue.CreateNumberValue(s.When.ToUnixTimeSeconds());
                array.Add(o);
            }
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("screens.json", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, array.Stringify());
        }

        // Turns a video frame into pictures. Losing one doesn't matter, so problems are ignored.
        public static async Task AddAsync(Pc pc, int appId, string name, byte[] frame, bool hevc, int width, int height)
        {
            if (!Settings.LastScreens || frame == null || frame.Length == 0) return;
            await gate.WaitAsync();
            try
            {
                await LoadAsync();
                byte[] pixels = await Task.Run(() => Snapshot.Decode(frame, hevc, width, height, Width, Height));
                if (pixels.Length == 0 || IsBlank(pixels)) return;

                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("screens", CreationCollisionOption.OpenIfExists);
                // A new name every time, because Start keeps showing its own copy of a picture whose name it knows.
                var now = DateTimeOffset.Now;
                var screen = new LastScreen { PcKey = pc.Key, PcName = pc.Name, AppId = appId, Name = name, When = now, File = appId + "-" + now.UtcTicks.ToString("x") };
                await WriteAsync(folder, screen.File + ".jpg", pixels, 0, 0, Width, Height, Width, Height);
                await WriteAsync(folder, screen.File + "-square.jpg", pixels, (Width - Height) / 2, 0, Height, Height, 300, 300);
                await WriteAsync(folder, screen.File + "-wide.jpg", pixels, 0, 25, 640, 310, 620, 300);

                var next = all.Where(s => !(s.PcKey == screen.PcKey && s.AppId == appId)).ToList();
                next.Insert(0, screen);
                var gone = all.Except(next).Concat(next.Skip(Most)).ToList();
                all = next.Take(Most).ToList();
                await SaveIndexAsync();
                await Tiles.UpdateAsync();
                Changed?.Invoke();
                foreach (var old in gone) await DeleteAsync(folder, old);
            }
#if MOCK
            catch (Exception ex) { MockHost.Note("SCREEN FAILED " + ex); }
#else
            catch (Exception) { }
#endif
            finally { gate.Release(); }
        }

        // A locked or sleeping screen gives a black picture, and the old one is better than that.
        private static bool IsBlank(byte[] pixels)
        {
            int bright = 0;
            for (int i = 0; i < pixels.Length; i += 4 * 97) if (pixels[i] > 24 || pixels[i + 1] > 24 || pixels[i + 2] > 24) bright++;
            return bright < 8;
        }

        private static async Task WriteAsync(StorageFolder folder, string name, byte[] pixels, int x, int y, int w, int h, int outW, int outH)
        {
            var file = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var part = new byte[w * h * 4];
                for (int row = 0; row < h; row++) Buffer.BlockCopy(pixels, ((y + row) * Width + x) * 4, part, row * w * 4, w * 4);
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, part);
                encoder.BitmapTransform.ScaledWidth = (uint)outW;
                encoder.BitmapTransform.ScaledHeight = (uint)outH;
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                await encoder.FlushAsync();
            }
        }

        private static async Task DeleteAsync(StorageFolder folder, LastScreen screen)
        {
            foreach (var end in new[] { ".jpg", "-square.jpg", "-wide.jpg" })
            {
                try { var file = await folder.TryGetItemAsync(screen.File + end); if (file != null) await file.DeleteAsync(); }
                catch (Exception) { /* Still being shown somewhere. It's small, so it can stay. */ }
            }
        }

        public static async Task ForgetAsync(Func<LastScreen, bool> which)
        {
            await gate.WaitAsync();
            try
            {
                await LoadAsync();
                var gone = all.Where(which).ToList();
                if (gone.Count == 0) return;
                all = all.Except(gone).ToList();
                await SaveIndexAsync();
                await Tiles.UpdateAsync();
                Changed?.Invoke();
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("screens", CreationCollisionOption.OpenIfExists);
                foreach (var screen in gone) await DeleteAsync(folder, screen);
            }
            finally { gate.Release(); }
        }
    }
}
