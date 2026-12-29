using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using MoonlightNative;

namespace Moonlight.Core
{
    public sealed class LaunchInfo
    {
        public byte[] Key, Iv;
        public string SessionUrl;
    }

    // Talks to Sunshine (or anything else that speaks GameStream) on one PC.
    public sealed class HostClient
    {
        // Every Moonlight client sends this same ID, which lets any of them resume or quit a game.
        private const string UniqueId = "0123456789ABCDEF";
        private readonly Pc pc;

        public HostClient(Pc pc) { this.pc = pc; }

        private static string Value(XDocument xml, string name, string fallback = "")
        {
            var element = xml.Descendants(name).FirstOrDefault();
            return element == null ? fallback : element.Value;
        }

        private static int Number(XDocument xml, string name, int fallback = 0)
        {
            int value;
            return int.TryParse(Value(xml, name), out value) ? value : fallback;
        }

        private async Task<byte[]> GetAsync(string command, string query, bool secure, int timeoutMs, string certificate, CancellationToken cancel)
        {
            string path = "/" + command + "?uniqueid=" + UniqueId + "&uuid=" + Guid.NewGuid().ToString("N") + query;
            var call = new HostCall();
            using (cancel.Register(call.Cancel))
            {
                var result = await Task.Run(() => call.Run(pc.Address, secure ? pc.HttpsPort : pc.HttpPort, secure, path, certificate ?? pc.Certificate, timeoutMs));
                cancel.ThrowIfCancellationRequested();
                if (result.Error.Length > 0) throw new MoonlightException(result.Error);
                return result.Body;
            }
        }

        private async Task<XDocument> AskAsync(string command, string query = "", bool secure = true, int timeoutMs = 8000, string certificate = null, CancellationToken cancel = default(CancellationToken))
        {
            var body = await GetAsync(command, query, secure, timeoutMs, certificate, cancel);
            XDocument xml;
            try { xml = XDocument.Parse(Encoding.UTF8.GetString(body, 0, body.Length).TrimStart('\uFEFF')); }
            catch (System.Xml.XmlException) { throw new MoonlightException("The PC gave an answer Moonlight doesn't understand."); }
            var status = xml.Root.Attribute("status_code");
            if (status != null && status.Value != "200")
            {
                var message = xml.Root.Attribute("status_message");
                throw new MoonlightException(message != null && message.Value.Length > 0 ? message.Value : "The PC said no (" + status.Value + ").");
            }
            return xml;
        }

        // Updates the PC's state. Never throws for a PC that's simply off.
        public async Task<bool> RefreshAsync(int timeoutMs = 3000)
        {
            XDocument info = null;
            if (pc.IsPaired)
            {
                try { info = await AskAsync("serverinfo", secure: true, timeoutMs: timeoutMs); }
                catch (MoonlightException) { }
            }
            if (info == null)
            {
                // Plain HTTP still answers when this phone was removed from the PC, or the HTTPS port moved.
                try { info = await AskAsync("serverinfo", secure: false, timeoutMs: timeoutMs); }
                catch (MoonlightException) { pc.State = PcState.Offline; return false; }
            }

            string id = Value(info, "uniqueid");
            if (pc.Id.Length > 0 && id.Length > 0 && id != pc.Id)
            {
                // The address now belongs to a different PC.
                pc.State = PcState.Offline;
                return false;
            }
            if (id.Length > 0) pc.Id = id;
            pc.Name = Value(info, "hostname", pc.Name.Length > 0 ? pc.Name : pc.Address);
            string mac = Value(info, "mac");
            if (mac.Length == 17 && mac != "00:00:00:00:00:00") pc.Mac = mac;
            pc.HttpsPort = Number(info, "HttpsPort", pc.HttpsPort);
            pc.AppVersion = Value(info, "appversion");
            pc.GfeVersion = Value(info, "GfeVersion");
            pc.Gpu = Value(info, "gputype");
            pc.CodecSupport = Number(info, "ServerCodecModeSupport", 1);
            pc.RunningAppId = Value(info, "state").EndsWith("_SERVER_BUSY") ? Number(info, "currentgame") : 0;
            pc.State = PcState.Online;
            return true;
        }

        public async Task<List<Game>> GamesAsync()
        {
            var xml = await AskAsync("applist");
            var games = new List<Game>();
            foreach (var app in xml.Descendants("App"))
            {
                int id;
                var idElement = app.Element("ID");
                var title = app.Element("AppTitle");
                if (idElement != null && int.TryParse(idElement.Value, out id)) games.Add(new Game { Id = id, Name = title == null ? "" : title.Value });
            }
            pc.Games = games;
            return games;
        }

        public Task<byte[]> ArtAsync(int appId)
        {
            return GetAsync("appasset", "&appid=" + appId + "&AssetType=2&AssetIdx=0", true, 15000, null, CancellationToken.None);
        }

        // ---- Pairing. The PIN proves to each side that the other one is genuine. ----

        public async Task PairAsync(string pin, CancellationToken cancel)
        {
            if (!await RefreshAsync()) throw new MoonlightException("The PC isn't answering. Check that Sunshine is running.");
            if (pc.RunningAppId != 0) throw new MoonlightException("Close the game that's streaming from this PC, then pair.");

            byte[] salt = Bits.Random(16);
            byte[] key = Bits.Slice(Bits.Sha256(Bits.Join(salt, Encoding.UTF8.GetBytes(pin))), 0, 16);
            const string common = "&devicename=Windows10Mobile&updateState=1";
            bool finished = false;
            try
            {
                // This one only answers once the PIN has been typed in on the PC.
                var step = await AskPairAsync(common + "&phrase=getservercert&salt=" + Bits.Hex(salt) + "&clientcert=" + Bits.Hex(Encoding.UTF8.GetBytes(Identity.Certificate)), 300000, cancel);
                string certHex = Value(step, "plaincert");
                if (certHex.Length == 0) throw new MoonlightException("The PC is already pairing with something else. Try again in a minute.");
                byte[] certBytes = Bits.Unhex(certHex);
                string hostCert = Encoding.UTF8.GetString(certBytes, 0, certBytes.Length);

                byte[] challenge = Bits.Random(16);
                step = await AskPairAsync(common + "&clientchallenge=" + Bits.Hex(Bits.AesEncrypt(challenge, key)), 10000, cancel);
                byte[] answer = Bits.AesDecrypt(Bits.Unhex(Value(step, "challengeresponse")), key);
                if (answer.Length < 48) throw new MoonlightException("The PC gave an answer Moonlight doesn't understand.");
                byte[] hostHash = Bits.Slice(answer, 0, 32), hostChallenge = Bits.Slice(answer, 32, 16);

                byte[] secret = Bits.Random(16);
                byte[] proof = Bits.Sha256(Bits.Join(hostChallenge, Identity.CertificateSignature(Identity.Certificate), secret));
                step = await AskPairAsync(common + "&serverchallengeresp=" + Bits.Hex(Bits.AesEncrypt(proof, key)), 10000, cancel);

                byte[] hostSecret = Bits.Unhex(Value(step, "pairingsecret"));
                if (hostSecret.Length <= 16) throw new MoonlightException("The PC gave an answer Moonlight doesn't understand.");
                byte[] hostSecretData = Bits.Slice(hostSecret, 0, 16), hostSignature = Bits.Slice(hostSecret, 16, hostSecret.Length - 16);
                if (!Identity.Verify(hostCert, hostSecretData, hostSignature)) throw new MoonlightException("The PC couldn't prove who it is, so pairing was stopped.");
                if (!Bits.Same(hostHash, Bits.Sha256(Bits.Join(challenge, Identity.CertificateSignature(hostCert), hostSecretData))))
                    throw new MoonlightException("That PIN didn't match. Try again.");

                await AskPairAsync(common + "&clientpairingsecret=" + Bits.Hex(Bits.Join(secret, Identity.Sign(secret))), 10000, cancel);

                var last = await AskAsync("pair", common + "&phrase=pairchallenge", true, 10000, hostCert, cancel);
                if (Value(last, "paired") != "1") throw new MoonlightException("The PC didn't accept the pairing.");
                pc.Certificate = hostCert;
                finished = true;
                await Library.SaveAsync();
            }
            finally
            {
                if (!finished)
                {
                    try { await AskAsync("unpair", secure: false, timeoutMs: 3000); }
                    catch (MoonlightException) { /* The PC forgets a half-finished pairing by itself. */ }
                }
            }
        }

        private async Task<XDocument> AskPairAsync(string query, int timeoutMs, CancellationToken cancel)
        {
            var xml = await AskAsync("pair", query, false, timeoutMs, null, cancel);
            if (Value(xml, "paired") != "1") throw new MoonlightException("That PIN didn't match. Try again.");
            return xml;
        }

        // ---- Starting and stopping ----

        public async Task<LaunchInfo> LaunchAsync(int appId, int width, int height, int fps, bool soundOnPc)
        {
            bool resume = pc.RunningAppId != 0;
            byte[] key = Bits.Random(16), iv = new byte[16];
            Array.Copy(Bits.Random(4), iv, 4);
            int keyId = (iv[0] << 24) | (iv[1] << 16) | (iv[2] << 8) | iv[3];
            string query = "&appid=" + appId + "&mode=" + width + "x" + height + "x" + fps +
                "&additionalStates=1&sops=0&rikey=" + Bits.Hex(key) + "&rikeyid=" + keyId +
                "&localAudioPlayMode=" + (soundOnPc ? 1 : 0) + "&surroundAudioInfo=196610" +
                "&remoteControllersBitmap=1&gcmap=1&gcpersist=0" + StreamEngine.LaunchParameters();
            // Starting a game can take a while on a PC that was asleep.
            var xml = await AskAsync(resume ? "resume" : "launch", query, true, 60000);
            if (Value(xml, resume ? "resume" : "gamesession", "0") == "0") throw new MoonlightException("The PC couldn't start that.");
            return new LaunchInfo { Key = key, Iv = iv, SessionUrl = Value(xml, "sessionUrl0") };
        }

        public async Task QuitAsync()
        {
            await AskAsync("cancel", timeoutMs: 30000);
            await RefreshAsync();
            if (pc.RunningAppId != 0) throw new MoonlightException("The PC kept it running. It may have been started from another device.");
        }
    }
}
