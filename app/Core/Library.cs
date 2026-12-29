using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MoonlightNative;
using Windows.Data.Json;
using Windows.Storage;

namespace Moonlight.Core
{
    // The saved PCs and this phone's pairing key.
    public static class Library
    {
        private static readonly SemaphoreSlim saving = new SemaphoreSlim(1);
        private static Task loading;

        public static readonly List<Pc> Pcs = new List<Pc>();

        public static Task LoadAsync()
        {
            return loading ?? (loading = LoadOnceAsync());
        }

        private static async Task LoadOnceAsync()
        {
            var folder = ApplicationData.Current.LocalFolder;
            var file = await folder.TryGetItemAsync("pcs.json") as StorageFile;
            if (file != null)
            {
                JsonArray saved;
                if (JsonArray.TryParse(await FileIO.ReadTextAsync(file), out saved))
                    foreach (var item in saved) Pcs.Add(Pc.FromJson(item.GetObject()));
            }

            var cert = await folder.TryGetItemAsync("client.crt") as StorageFile;
            var key = await folder.TryGetItemAsync("client.key") as StorageFile;
            if (cert != null && key != null)
            {
                string certText = await FileIO.ReadTextAsync(cert), keyText = await FileIO.ReadTextAsync(key);
                if (await Task.Run(() => Identity.Load(certText, keyText))) return;
            }

            // First run, or the key was damaged. A new key means every PC has to be paired again.
            if (!await Task.Run(() => Identity.Create())) throw new MoonlightException("Couldn't make a pairing key for this phone.");
            await FileIO.WriteTextAsync(await folder.CreateFileAsync("client.crt", CreationCollisionOption.ReplaceExisting), Identity.Certificate);
            await FileIO.WriteTextAsync(await folder.CreateFileAsync("client.key", CreationCollisionOption.ReplaceExisting), Identity.PrivateKey);
            foreach (var pc in Pcs) pc.Certificate = "";
        }

        public static async Task SaveAsync()
        {
            var array = new JsonArray();
            foreach (var pc in Pcs) array.Add(pc.ToJson());
            string text = array.Stringify();
            await saving.WaitAsync();
            try
            {
                // Write beside the real file and swap, so a crash can't leave half a list.
                var folder = ApplicationData.Current.LocalFolder;
                var file = await folder.CreateFileAsync("pcs.new", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, text);
                await file.RenameAsync("pcs.json", NameCollisionOption.ReplaceExisting);
            }
            finally { saving.Release(); }
        }

        public static Pc Find(string key)
        {
            return Pcs.FirstOrDefault(p => p.Key == key);
        }

        // Adds a PC that was discovered or typed in, or updates the one we already know. Returns the saved one.
        public static Pc Merge(Pc found)
        {
            var known = Pcs.FirstOrDefault(p => found.Id.Length > 0 && p.Id == found.Id)
                ?? Pcs.FirstOrDefault(p => p.Address == found.Address && p.HttpPort == found.HttpPort && (p.Id.Length == 0 || found.Id.Length == 0));
            if (known == null) { Pcs.Add(found); return found; }
            known.Address = found.Address;
            known.HttpPort = found.HttpPort;
            if (known.Name.Length == 0) known.Name = found.Name;
            return known;
        }
    }
}
