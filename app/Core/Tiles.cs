using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using Windows.UI.StartScreen;

namespace Moonlight.Core
{
    // What a pinned tile opens.
    public sealed class TileTarget
    {
        public string PcKey;
        public int AppId;       // 0 opens the PC's games
        public string Name;

        public string ToArguments()
        {
            return "pc=" + Uri.EscapeDataString(PcKey) + "&app=" + AppId + "&name=" + Uri.EscapeDataString(Name);
        }

        public static TileTarget Parse(string arguments)
        {
            if (string.IsNullOrEmpty(arguments) || !arguments.StartsWith("pc=")) return null;
            var target = new TileTarget { PcKey = "", Name = "" };
            foreach (var part in new WwwFormUrlDecoder(arguments))
            {
                if (part.Name == "pc") target.PcKey = part.Value;
                else if (part.Name == "name") target.Name = part.Value;
                else if (part.Name == "app") int.TryParse(part.Value, out target.AppId);
            }
            return target;
        }
    }

    // Tiles on the phone's Start screen.
    public static class Tiles
    {
        private static string IdOf(string pcKey, int appId)
        {
            var id = new System.Text.StringBuilder("pin.");
            foreach (char c in pcKey) id.Append(char.IsLetterOrDigit(c) ? c : '_');
            return id + "." + appId;
        }

        public static bool IsPinned(Pc pc, int appId) { return SecondaryTile.Exists(IdOf(pc.Key, appId)); }

        public static async Task PinAsync(Pc pc, int appId, string name)
        {
            var target = new TileTarget { PcKey = pc.Key, AppId = appId, Name = name };
            var plain = new Uri("ms-appx:///Assets/Square150.png");
            Uri square = null, wide = null;
            if (appId != 0 && await Art.GetAsync(pc, appId) != null)
            {
                square = await CropAsync(pc, appId, 300, 300);
                wide = await CropAsync(pc, appId, 620, 300);
            }
            var tile = new SecondaryTile(IdOf(pc.Key, appId), name, target.ToArguments(), square ?? plain, TileSize.Square150x150);
            tile.VisualElements.Wide310x150Logo = wide ?? new Uri("ms-appx:///Assets/Wide310.png");
            tile.VisualElements.ShowNameOnSquare150x150Logo = true;
            tile.VisualElements.ShowNameOnWide310x150Logo = true;
            tile.VisualElements.ForegroundText = ForegroundText.Light;
            if (await tile.RequestCreateAsync()) await UpdateAsync();
        }

        public static async Task UnpinAsync(Pc pc, int appId)
        {
            await new SecondaryTile(IdOf(pc.Key, appId)).RequestDeleteAsync();
        }

        // ---- What the tiles show. Start does the moving: it drifts across a set of pictures, then slides to one with text. ----

        private static readonly string[] scenes = { "ms-appx:///Assets/scene1.jpg", "ms-appx:///Assets/scene2.jpg", "ms-appx:///Assets/scene3.jpg", "ms-appx:///Assets/scene4.jpg" };

        public static async Task UpdateAsync()
        {
            try
            {
                await LastScreens.LoadAsync();
                var recent = LastScreens.All;
                Show(TileUpdateManager.CreateTileUpdaterForApplication(), recent.Take(5).ToList(), "Moonlight", null, null);

                foreach (var tile in await SecondaryTile.FindAllAsync())
                {
                    var target = TileTarget.Parse(tile.Arguments);
                    if (target == null) continue;
                    var screens = recent.Where(s => s.PcKey == target.PcKey && (target.AppId == 0 || s.AppId == target.AppId)).Take(5).ToList();
                    string crop = target.AppId == 0 ? null : tile.VisualElements.Square150x150Logo.OriginalString;
                    string cropWide = target.AppId == 0 ? null : tile.VisualElements.Wide310x150Logo.OriginalString;
                    bool art = crop != null && crop.StartsWith("ms-appdata:");
                    Show(TileUpdateManager.CreateTileUpdaterForSecondaryTile(tile.TileId), screens, target.Name, art ? crop : null, art ? cropWide : null);
                }
            }
#if MOCK
            catch (Exception ex) { MoonlightNative.MockHost.Note("TILES FAILED " + ex.Message); }
#else
            catch (Exception) { /* Live tiles can be switched off by the phone. The plain ones still work. */ }
#endif
        }

        private static void Show(TileUpdater updater, List<LastScreen> screens, string title, string art, string artWide)
        {
            updater.EnableNotificationQueue(true);
            updater.Clear();

            var square = screens.Select(s => s.Square.OriginalString).ToList();
            var wide = screens.Select(s => s.Wide.OriginalString).ToList();
            if (art != null) { square.Add(art); wide.Add(artWide); }
            // One picture can only drift. A few make a slide show, so the night sky fills the gaps.
            for (int i = 0; square.Count < 3; i++) { square.Add(scenes[i]); wide.Add(scenes[i]); }

            Func<string, List<string>, string> photos = (size, pictures) =>
                "<binding template='" + size + "' hint-presentation='photos'>" + string.Concat(pictures.Select(p => "<image src='" + Safe(p) + "'/>")) + "</binding>";
            Send(updater, "photos", title, "<binding template='TileSmall'><image placement='background' src='" + Safe(square[0]) + "'/></binding>" + photos("TileMedium", square) + photos("TileWide", wide));

            var last = screens.FirstOrDefault();
            string first = last == null ? "ready to play" : last.Name == title ? "on " + last.PcName : last.Name;
            string second = last == null ? "" : "last played " + last.When.LocalDateTime.ToString("d MMMM");
            Func<string, string, string> peek = (size, picture) =>
                "<binding template='" + size + "'><image placement='peek' src='" + Safe(picture) + "'/><text hint-style='base' hint-wrap='true' hint-maxLines='2'>" + Safe(first) +
                "</text><text hint-style='captionSubtle' hint-wrap='true'>" + Safe(second) + "</text></binding>";
            Send(updater, "peek", title, peek("TileMedium", square[0]) + peek("TileWide", wide[0]));
        }

        private static void Send(TileUpdater updater, string tag, string title, string bindings)
        {
            var xml = new XmlDocument();
            xml.LoadXml("<tile><visual branding='name' displayName='" + Safe(title) + "'>" + bindings + "</visual></tile>");
            updater.Update(new TileNotification(xml) { Tag = tag });
        }

        private static string Safe(string text) { return WebUtility.HtmlEncode(text).Replace("'", "&#39;"); }

        // Start refuses pictures over 200 KB, so tiles get their own small copy of the art.
        private static async Task<Uri> CropAsync(Pc pc, int appId, uint width, uint height)
        {
            try
            {
                var source = await StorageFile.GetFileFromApplicationUriAsync(Art.LocalUri(pc, appId));
                string name = IdOf(pc.Key, appId) + "-" + width + "x" + height + ".jpg";
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("tiles", CreationCollisionOption.OpenIfExists);
                var file = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
                using (IRandomAccessStream input = await source.OpenReadAsync(), output = await file.OpenAsync(FileAccessMode.ReadWrite))
                {
                    var decoder = await BitmapDecoder.CreateAsync(input);
                    double scale = Math.Max((double)width / decoder.PixelWidth, (double)height / decoder.PixelHeight);
                    uint w = (uint)Math.Ceiling(decoder.PixelWidth * scale), h = (uint)Math.Ceiling(decoder.PixelHeight * scale);
                    var transform = new BitmapTransform
                    {
                        ScaledWidth = w, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant,
                        Bounds = new BitmapBounds { X = (w - width) / 2, Y = (h - height) / 3, Width = width, Height = height }
                    };
                    var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels.DetachPixelData());
                    await encoder.FlushAsync();
                }
                return new Uri("ms-appdata:///local/tiles/" + name);
            }
            catch (Exception) { return null; }      // pin with the Moonlight logo instead
        }
    }
}
