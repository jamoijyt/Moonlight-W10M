using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.Networking;
using Windows.Networking.Sockets;

namespace Moonlight.Core
{
    // Finds PCs on the Wi-Fi network. Sunshine announces itself over mDNS as _nvstream._tcp.
    public static class Discovery
    {
        private const string Service = "_nvstream._tcp.local";

        public static async Task<List<Pc>> FindAsync(int seconds = 3)
        {
            var found = new Dictionary<string, Pc>();
            try
            {
                using (var socket = new DatagramSocket())
                {
                    socket.MessageReceived += (sender, args) =>
                    {
                        try
                        {
                            byte[] packet;
                            using (var reader = args.GetDataReader())
                            {
                                packet = new byte[reader.UnconsumedBufferLength];
                                reader.ReadBytes(packet);
                            }
                            foreach (var pc in Parse(packet, args.RemoteAddress.CanonicalName))
                                lock (found) found[pc.Address + ":" + pc.HttpPort] = pc;
                        }
                        catch (Exception) { /* Other devices' replies can be anything. Ignore the ones that don't parse. */ }
                    };
                    // Asking from an ordinary port makes hosts reply straight to it, so the system's own mDNS isn't disturbed.
                    await socket.BindServiceNameAsync("");
                    var question = Question();
                    for (int i = 0; i < seconds; i++)
                    {
                        var output = await socket.GetOutputStreamAsync(new HostName("224.0.0.251"), "5353");
                        await output.WriteAsync(question.AsBuffer());
                        await Task.Delay(1000);
                    }
                }
            }
            catch (Exception) { /* No Wi-Fi. The PC list simply stays as it was. */ }
            lock (found) return new List<Pc>(found.Values);
        }

        private static byte[] Question()
        {
            var data = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in Service.Split('.'))
            {
                data.Add((byte)label.Length);
                data.AddRange(Encoding.UTF8.GetBytes(label));
            }
            data.AddRange(new byte[] { 0, 0, 12, 0x80, 1 });     // end of name, PTR, "reply to me directly" + IN
            return data.ToArray();
        }

        private static List<Pc> Parse(byte[] data, string sender)
        {
            var result = new List<Pc>();
            if (data.Length < 12 || (data[2] & 0x80) == 0) return result;
            int at = 12;
            int questions = Read16(data, 4), records = Read16(data, 6) + Read16(data, 8) + Read16(data, 10);
            for (int i = 0; i < questions; i++) { ReadName(data, ref at); at += 4; }

            var addresses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var services = new List<Tuple<string, string, int>>();
            for (int i = 0; i < records && at < data.Length; i++)
            {
                string name = ReadName(data, ref at);
                int type = Read16(data, at), size = Read16(data, at + 8);
                at += 10;
                int next = at + size;
                if (next > data.Length) break;
                if (type == 1 && size == 4) addresses[name] = data[at] + "." + data[at + 1] + "." + data[at + 2] + "." + data[at + 3];
                else if (type == 33 && name.EndsWith(Service, StringComparison.OrdinalIgnoreCase))
                {
                    int target = at + 6;
                    services.Add(Tuple.Create(name.Substring(0, name.Length - Service.Length).TrimEnd('.'), ReadName(data, ref target), Read16(data, at + 4)));
                }
                at = next;
            }
            foreach (var service in services)
            {
                string address;
                if (!addresses.TryGetValue(service.Item2, out address)) address = sender;
                result.Add(new Pc { Name = service.Item1, Address = address, HttpPort = service.Item3, HttpsPort = service.Item3 - 5 });
            }
            return result;
        }

        private static int Read16(byte[] data, int at)
        {
            if (at + 2 > data.Length) throw new InvalidDataException();
            return (data[at] << 8) | data[at + 1];
        }

        private static string ReadName(byte[] data, ref int at)
        {
            var name = new StringBuilder();
            int cursor = at, end = -1;
            for (int hops = 0; hops < 64; hops++)
            {
                if (cursor >= data.Length) throw new InvalidDataException();
                int size = data[cursor++];
                if (size == 0) { at = end < 0 ? cursor : end; return name.ToString(); }
                if ((size & 0xC0) == 0xC0)
                {
                    // Points back to a name earlier in the packet.
                    if (cursor >= data.Length) throw new InvalidDataException();
                    if (end < 0) end = cursor + 1;
                    cursor = ((size & 0x3F) << 8) | data[cursor];
                    continue;
                }
                if (cursor + size > data.Length) throw new InvalidDataException();
                if (name.Length > 0) name.Append('.');
                name.Append(Encoding.UTF8.GetString(data, cursor, size));
                cursor += size;
            }
            throw new InvalidDataException();
        }
    }
}
