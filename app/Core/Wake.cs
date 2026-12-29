using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Networking;
using Windows.Networking.Sockets;

namespace Moonlight.Core
{
    // Wake-on-LAN: a packet with the PC's network card address repeated sixteen times.
    public static class Wake
    {
        public static bool CanWake(Pc pc) { return pc.Mac.Length == 17; }

        public static async Task SendAsync(Pc pc)
        {
            var parts = pc.Mac.Split(':', '-');
            if (parts.Length != 6) return;
            var packet = new List<byte>();
            for (int i = 0; i < 6; i++) packet.Add(0xFF);
            for (int i = 0; i < 16; i++)
                foreach (var part in parts) packet.Add(byte.Parse(part, NumberStyles.HexNumber));
            var data = packet.ToArray();

            var targets = new List<string> { "255.255.255.255", pc.Address };
            int dot = pc.Address.LastIndexOf('.');
            if (dot > 0) targets.Add(pc.Address.Substring(0, dot) + ".255");
            foreach (var target in targets)
            {
                foreach (var port in new[] { "9", "47009" })
                {
                    try
                    {
                        using (var socket = new DatagramSocket())
                        {
                            var output = await socket.GetOutputStreamAsync(new HostName(target), port);
                            await output.WriteAsync(data.AsBuffer());
                        }
                    }
                    catch (Exception) { /* Some networks refuse broadcasts. One of the others usually gets through. */ }
                }
            }
        }
    }
}
