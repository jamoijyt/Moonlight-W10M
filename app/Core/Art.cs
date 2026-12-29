using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Moonlight.Core
{
    // Box art, downloaded once per game and then kept on the phone.
    public static class Art
    {
        private static readonly SemaphoreSlim downloads = new SemaphoreSlim(2);

        private static string FileName(Pc pc, int appId)
        {
            var safe = new System.Text.StringBuilder();
            foreach (char c in pc.Key) safe.Append(char.IsLetterOrDigit(c) ? c : '_');
            return safe + "-" + appId + ".png";
        }

        public static Uri LocalUri(Pc pc, int appId)
        {
            return new Uri("ms-appdata:///local/art/" + FileName(pc, appId));
        }

        // Returns where the picture is, or null if this game has none.
        public static async Task<Uri> GetAsync(Pc pc, int appId)
        {
            try
            {
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("art", CreationCollisionOption.OpenIfExists);
                string name = FileName(pc, appId);
                if (await folder.TryGetItemAsync(name) != null) return LocalUri(pc, appId);
                await downloads.WaitAsync();
                try
                {
                    byte[] data = await new HostClient(pc).ArtAsync(appId);
                    if (data.Length < 100) return null;
                    var file = await folder.CreateFileAsync(name + ".new", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteBytesAsync(file, data);
                    await file.RenameAsync(name, NameCollisionOption.ReplaceExisting);
                    return LocalUri(pc, appId);
                }
                finally { downloads.Release(); }
            }
            catch (Exception) { return null; }      // a tile without a picture is still a usable tile
        }

        public static async Task ClearAsync()
        {
            var folder = await ApplicationData.Current.LocalFolder.TryGetItemAsync("art") as StorageFolder;
            if (folder != null) await folder.DeleteAsync();
        }
    }
}
