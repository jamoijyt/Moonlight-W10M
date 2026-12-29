using System;
using System.Threading;
using System.Threading.Tasks;
using Moonlight.Core;
using Moonlight.Input;
using MoonlightNative;
using Windows.Media.Core;

namespace Moonlight.Stream
{
    // One stream from start to finish. Its events can arrive on any thread.
    public sealed class Session
    {
        private static readonly SemaphoreSlim engine = new SemaphoreSlim(1);
        private StreamOptions options;
        private bool stopping, worked;

        public readonly Pc Pc;
        public readonly int AppId;
        public readonly string Name;

        public static Session Current { get; private set; }
        public bool IsConnected { get; private set; }
        public int Fps { get { return options == null ? 60 : options.Fps; } }
        public double Aspect { get { return options == null ? 16.0 / 9 : (double)options.Width / options.Height; } }
        public string Key { get { return Pc.Key + "/" + AppId; } }

        public event Action<string> Progress;
        public event Action VideoReady;             // the first full picture is here: time to attach a video element
        public event Action Connected;
        public event Action<string> Ended;          // the reason, or null when the PC closed the game normally
        public event Action<bool> PoorConnection;

        public Session(Pc pc, int appId, string name) { Pc = pc; AppId = appId; Name = name; }

        public async Task ConnectAsync()
        {
            await engine.WaitAsync();       // the last stream may still be shutting down
            try
            {
                if (stopping) return;
                Current = this;
                var client = new HostClient(Pc);
                Progress?.Invoke("finding " + (Pc.Name.Length > 0 ? Pc.Name : Pc.Address));
                if (!await client.RefreshAsync(6000)) throw new MoonlightException("The PC isn't answering. Check that it's on and that Sunshine is running.");
                if (!Pc.IsPaired) throw new MoonlightException("Pair with this PC first.");
                if (Pc.RunningAppId != 0 && Pc.RunningAppId != AppId)
                {
                    Progress?.Invoke("closing the other game");
                    await client.QuitAsync();
                }
                Progress?.Invoke("starting " + Name);
                int width = Settings.Width, height = Settings.Height, fps = Settings.Fps;
                var launch = await client.LaunchAsync(AppId, width, height, fps, Settings.SoundOnPc);
                if (stopping) return;

                const int scmHevc = 0x100;
                options = new StreamOptions
                {
                    Address = Pc.Address, AppVersion = Pc.AppVersion, GfeVersion = Pc.GfeVersion, SessionUrl = launch.SessionUrl,
                    CodecSupport = Pc.CodecSupport, Width = width, Height = height, Fps = fps, BitrateKbps = Settings.BitrateMbps * 1000,
                    Hevc = Settings.Hevc && (Pc.CodecSupport & scmHevc) != 0, Muted = Settings.Muted, SmoothingMs = Settings.SmoothingMs,
                    Key = launch.Key, Iv = launch.Iv
                };
                Mixer.Reset();
                StreamEngine.SetHandlers(
                    stage => Progress?.Invoke(stage),
                    OnEnded,
                    poor => PoorConnection?.Invoke(poor),
                    Gamepads.Rumble,
                    () => VideoReady?.Invoke());
                int result = await Task.Run(() => StreamEngine.Start(options));
                if (stopping) return;
                if (result != 0) throw new MoonlightException(failure ?? "Couldn't connect to the stream (error " + result + ").");
                IsConnected = worked = true;
                Settings.LastPc = Pc.Key;
                Connected?.Invoke();
            }
            finally { engine.Release(); }
        }

        private string failure;

        private void OnEnded(bool whileConnecting, string stage, int code)
        {
            if (whileConnecting) { failure = "Couldn't connect at \"" + stage + "\" (error " + code + "). A firewall on the PC may be blocking Sunshine."; return; }
            IsConnected = false;
            if (stopping) return;
            string reason;
            switch (code)
            {
                case 0: reason = null; break;
                case -100: reason = "No picture arrived from the PC. Its firewall may be blocking UDP port 47998."; break;
                case -101: reason = "The connection was too weak for this quality. Try a lower bitrate or resolution."; break;
                case -102: reason = "The PC stopped the stream straight away. Check that its screen is on, then look at Sunshine's log."; break;
                case -103: reason = "The PC is showing protected video, which can't be streamed."; break;
                default: reason = "The connection to the PC was lost (error " + code + ")."; break;
            }
            Ended?.Invoke(reason);
        }

        // Sunshine switches monitors with Ctrl+Alt+Shift+F1, F2 and so on. Asking for one that isn't there gives the last one.
        public void ShowMonitor(int number)
        {
            Settings.SetMonitorOf(Pc, number);
            if (IsConnected && number > 0) Keyboard.Press(0x6F + number, KeyMods.Ctrl | KeyMods.Alt | KeyMods.Shift);
        }

        public bool IsHevc { get { return options != null && options.Hevc; } }

        // Makes a fresh video source. Only the newest one gets frames, which is how the picture moves between screens.
        public MediaStreamSource NewSource(VideoSetup setup) { return StreamEngine.CreateVideoSource(options, setup); }

        public async Task StopAsync()
        {
            if (stopping) return;
            stopping = true;
            IsConnected = false;
            if (!worked) StreamEngine.Interrupt();
            byte[] frame = null;
            await engine.WaitAsync();
            try
            {
                if (Current == this)
                {
                    bool keep = worked && Settings.LastScreens && Snapshot.IsSupported;
                    await Task.Run(() =>
                    {
                        if (keep) frame = StreamEngine.GrabFrame(500);
                        StreamEngine.Stop();
                    });
                    Current = null;
                }
            }
            finally { engine.Release(); }
            if (frame != null) await LastScreens.AddAsync(Pc, AppId, Name, frame, StreamEngine.GetStats().UsingHevc, options.Width, options.Height);
        }
    }
}
