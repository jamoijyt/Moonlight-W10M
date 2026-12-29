using System;
using Moonlight.Core;
using MoonlightNative;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Moonlight.Stream
{
    // Connects a video element to the stream, makes sure it really plays, and keeps the engine told where playback is.
    //
    // Whether it plays is judged by the playback position moving, because the element's own state can't be relied on
    // for a live source. If nothing moves, the next way of handing over the video is tried.
    public sealed class VideoPlayer
    {
        private const int Setups = 3;
        private const double Patience = 4;      // seconds to give each setup
        private readonly MediaElement element;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        private int setup, tried;
        private bool shown;
        private DateTime attached, moved;
        private TimeSpan last;
        private string error = "";

#if MOCK
        public static int BrokenSetups;
#endif
        public event Action Showing;            // the picture is moving
        public event Action<string> Trouble;    // every setup was tried; the text says what happened

        public VideoPlayer(MediaElement element)
        {
            this.element = element;
            element.AutoPlay = true;
            element.IsMuted = true;             // sound takes its own, faster route
#if MOCK
            element.CurrentStateChanged += (s, e) => MockHost.Note("-- player " + element.CurrentState + " at " + element.Position.TotalMilliseconds);
#endif
            element.MediaFailed += (s, e) => { error = e.ErrorMessage; if (Session.Current != null && timer.IsEnabled) NextSetup(); };
            timer.Tick += (s, e) => Check();
        }

        public void Attach()
        {
            setup = Settings.PlayerSetup % Setups;
            tried = 0;
            error = "";
            Open();
        }

        private void Open()
        {
            var session = Session.Current;
            if (session == null) return;
            shown = false;
            last = TimeSpan.Zero;
            attached = moved = DateTime.UtcNow;
            element.Stretch = Settings.Fit == PictureFit.Fit ? Stretch.Uniform : Settings.Fit == PictureFit.Fill ? Stretch.UniformToFill : Stretch.Fill;
            element.RealTimePlayback = setup != (int)VideoSetup.EveryFrameIsKey;
#if MOCK
            MockHost.Note("-- trying setup " + (setup + 1));
            if (setup < BrokenSetups) { timer.Start(); return; }        // pretend this one never starts
#endif
            element.SetMediaStreamSource(session.NewSource((VideoSetup)setup));
            timer.Start();
        }

        private void Check()
        {
            var now = DateTime.UtcNow;
            var position = element.Position;
            if (position > last)
            {
                last = position;
                moved = now;
                StreamEngine.SetPlaybackPosition(position);
                if (!shown && position.TotalMilliseconds > 200 && StreamEngine.GetStats().FramesHanded > 5)
                {
                    shown = true;
                    Settings.PlayerSetup = setup;
                    Showing?.Invoke();
                }
            }
            else if (element.CurrentState == MediaElementState.Paused || element.CurrentState == MediaElementState.Stopped) element.Play();

            if (!shown && (now - attached).TotalSeconds > Patience) NextSetup();
            else if (shown && (now - moved).TotalSeconds > Patience) { tried = 0; Open(); }     // froze, so start the player again
        }

        private void NextSetup()
        {
            if (++tried < Setups) { setup = (setup + 1) % Setups; Open(); return; }
            string report = Describe();
            timer.Stop();
            timer.Start();
            attached = DateTime.UtcNow.AddDays(1);      // leave the last one running, in case it's only slow
            Trouble?.Invoke(report);
        }

        // Everything needed to work out a problem from a screenshot.
        public string Describe()
        {
            var stats = StreamEngine.GetStats();
            return "player " + (setup + 1) + "/" + Setups + " " + element.CurrentState.ToString().ToLower() + " at " + (int)element.Position.TotalMilliseconds + " ms, " + element.NaturalVideoWidth + "x" + element.NaturalVideoHeight +
                "\nframes: " + stats.Frames + " arrived (" + stats.KeyFrames + " key), " + stats.FrameRequests + " asked for, " + stats.FramesHanded + " handed over, " + stats.FramesWaiting + " waiting, " + stats.DroppedFrames + " skipped" +
                (error.Length > 0 ? "\nerror: " + error : "");
        }

        public void Detach()
        {
            timer.Stop();
            element.Stop();
            element.Source = null;
        }
    }
}
