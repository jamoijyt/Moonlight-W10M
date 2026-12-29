using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moonlight.Controls;
using Moonlight.Core;
using Moonlight.Input;
using Moonlight.Stream;
using MoonlightNative;
using Windows.ApplicationModel.Core;
using Windows.Graphics.Display;
using Windows.System.Display;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace Moonlight.Pages
{
    public sealed partial class StreamPage : Page, IHandlesBack
    {
        private readonly DisplayRequest awake = new DisplayRequest();
        private readonly DispatcherTimer statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly VideoPlayer player;
        private readonly Keyboard keyboard;
        private readonly Gyro gyro = new Gyro();
        private readonly Dictionary<KeyMods, Button> stickyKeys = new Dictionary<KeyMods, Button>();
        private Session session;
        private BigScreen screen;
        private TouchMode mode;
        private bool isAwake, here, gyroHeld, away, padLast;
        private volatile bool aiming;
        private bool playing;
        private int lastFrames;
        private double lastMegabytes;
        private DateTime lastStats, waitingSince;

        public StreamPage()
        {
            InitializeComponent();
            player = new VideoPlayer(Video);
            player.Showing += OnPlaying;
            player.Trouble += OnVideoTrouble;
            keyboard = new Keyboard(Typing);
            keyboard.StickyChanged += () => { foreach (var k in stickyKeys) k.Value.Background = (keyboard.Sticky & k.Key) != 0 ? Look.Brush("AccentBrush") : keyBrush; };
            Picture.RenderTransform = Pointer.View;
            Pointer.KeyboardWanted += keyboard.Open;
            Pad.GyroHeld += held => gyroHeld = held;
            Editor.Done += () => { Editor.Visibility = Visibility.Collapsed; Dots.Visibility = Visibility.Visible; SetMode(TouchMode.Controller); };
            statsTimer.Tick += (s, e) => ShowStats();
            // The gyro asks from its own thread, so the answer is kept ready for it.
            Action update = () => aiming = (Settings.GyroWhen == GyroWhen.Always && Settings.Gyro) || (Settings.Gyro && Pad.IsAiming) || gyroHeld;
            Pad.AddHandler(PointerPressedEvent, new PointerEventHandler((s, e) => update()), true);
            Pad.AddHandler(PointerReleasedEvent, new PointerEventHandler((s, e) => update()), true);
            Pad.AddHandler(PointerCanceledEvent, new PointerEventHandler((s, e) => update()), true);
            gyro.ShouldAim = () => aiming;
            refreshAim = update;
            BuildKeys();
        }

        private static readonly Windows.UI.Xaml.Media.Brush black = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Black);
        private static readonly Windows.UI.Xaml.Media.Brush seeThrough = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x70, 0, 0, 0));
        private readonly Action refreshAim;
        private static readonly Windows.UI.Xaml.Media.Brush keyBrush = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x38, 0x38, 0x38));

        // ---- Coming and going ----

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            here = true;
            Phone.ShowStatusBar(false);
            Phone.FullScreen(true);
            awake.RequestActive();
            isAwake = true;
            var pane = InputPane.GetForCurrentView();
            pane.Showing += OnKeyboardShown;
            pane.Hiding += OnKeyboardHidden;
            Dispatcher.AcceleratorKeyActivated += keyboard.OnHardwareKey;
            App.Suspended += OnSuspended;
            Application.Current.Resuming += OnResuming;
            Gamepads.Changed += OnGamepads;
            ScreenButton.IsEnabled = ProjectionManager.ProjectionDisplayAvailable;
            ProjectionManager.ProjectionDisplayAvailableChanged += OnScreens;
            GyroButton.IsEnabled = Gyro.IsAvailable;
            DisplayInformation.GetForCurrentView().OrientationChanged += OnTurned;
            await Library.LoadAsync();
            await Layouts.LoadAsync();
            await StartAsync((Session)e.Parameter);
        }

        protected override async void OnNavigatedFrom(NavigationEventArgs e)
        {
            here = false;
            var pane = InputPane.GetForCurrentView();
            pane.Showing -= OnKeyboardShown;
            pane.Hiding -= OnKeyboardHidden;
            Dispatcher.AcceleratorKeyActivated -= keyboard.OnHardwareKey;
            App.Suspended -= OnSuspended;
            Application.Current.Resuming -= OnResuming;
            Gamepads.Changed -= OnGamepads;
            ProjectionManager.ProjectionDisplayAvailableChanged -= OnScreens;
            DisplayInformation.GetForCurrentView().OrientationChanged -= OnTurned;
            StopPlaying();
            if (isAwake) { awake.RequestRelease(); isAwake = false; }
            Phone.FullScreen(false);
            if (screen != null) await screen.CloseAsync();
            if (session != null) await session.StopAsync();
        }

        private async Task StartAsync(Session next)
        {
            session = next;
            playing = false;
            waitingSince = DateTime.UtcNow;
            CoverPc.Text = next.Pc.Name.ToUpper();
            CoverName.Text = next.Name;
            CoverStep.Text = "connecting";
            Cover.Background = black;
            CoverBusy.Visibility = Visibility.Visible;
            CoverButtons.Visibility = Visibility.Collapsed;
            Cover.Visibility = Visibility.Visible;
            Cover.Opacity = 1;
            Dots.Visibility = Visibility.Collapsed;
            HideMenu();
            SetMode(Settings.Mode, false);
            Turnstile.In(CoverSheet.Children.ToList());
            ShowCoverArt(next);

            next.Progress += step => On(next, () => CoverStep.Text = step);
            next.PoorConnection += poor => On(next, () => Weak.Visibility = poor ? Visibility.Visible : Visibility.Collapsed);
            next.Ended += reason => On(next, () => { if (reason == null) Leave(); else Fail(reason); });
            next.Connected += () => On(next, OnConnected);
            next.VideoReady += () => On(next, () => { Pointer.Aspect = next.Aspect; if (screen == null) player.Attach(); else screen.Attach(); });
            try { await next.ConnectAsync(); }
            catch (MoonlightException ex) { if (here && session == next) Fail(ex.Message); }
            catch (Exception ex) { if (here && session == next) Fail("Something went wrong while connecting: " + ex.Message); }
        }

        // No way of playing the video worked. Say so with the details, but leave the picture layer visible in case it's only slow.
        private void OnVideoTrouble(string details)
        {
            if (!here || session == null) return;
            if (session.IsHevc)
            {
                // Most phones can't play HEVC, and all of them can play H.264.
                Settings.Hevc = false;
                Settings.PlayerSetup = 0;
                SwitchToH264();
                return;
            }
            CoverStep.Text = "The PC is sending video, but this phone isn't showing it. " + "Try another resolution in settings, then try again.\n\n" + details;
            CoverBusy.Visibility = Visibility.Collapsed;
            CoverButtons.Visibility = Visibility.Visible;
            CoverArt.Source = null;
            Cover.Background = seeThrough;       // if it is playing after all, this lets it show
        }

        private async void SwitchToH264()
        {
            var old = session;
            StopPlaying();
            await old.StopAsync();
            if (!here || session != old) return;
            await ReconnectAsync();
        }

        private async void ShowCoverArt(Session s)
        {
            var art = await Art.GetAsync(s.Pc, s.AppId);
            CoverArt.Source = art == null ? null : new BitmapImage(art) { DecodePixelWidth = 640 };
        }

        // Runs something on this page's thread, if that stream is still the one being shown.
        private async void On(Session from, Action action)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { if (here && session == from) action(); });
        }

        private void OnConnected()
        {
            CoverStep.Text = "waiting for the picture";
            waitingSince = DateTime.UtcNow;
            Pad.Layout = Layouts.For(session.Key);
            Gamepads.Start();
            SetMode(Settings.Mode, false);
            lastFrames = 0; lastMegabytes = 0; lastStats = DateTime.UtcNow;
            StatsPanel.Visibility = Settings.ShowStats ? Visibility.Visible : Visibility.Collapsed;
            statsTimer.Start();
            if (screen != null || playing) OnPlaying();       // the picture can be quicker than the rest of the connection
#if MOCK
            SelfTest.RunIfAsked(Pad, Pointer, Editor, Typing, keyboard, m => SetMode(m, false));
#endif
        }

        private void OnPlaying()
        {
            if (!playing && session != null) { int monitor = Settings.MonitorOf(session.Pc); if (monitor > 0) session.ShowMonitor(monitor); }
            playing = true;
            if (Cover.Visibility == Visibility.Collapsed || session == null || !session.IsConnected) return;
            Dots.Visibility = Visibility.Visible;
            var fade = Motion.PlayAsync(Motion.To(Cover, "Opacity", 1, 0, 300));
            Hide(fade);
        }

        private async void Hide(Task fade) { await fade; if (session != null && session.IsConnected) Cover.Visibility = Visibility.Collapsed; }

        private void StopPlaying()
        {
            statsTimer.Stop();
            gyro.Stop();
            Pad.Release();
            Pointer.Release();
            keyboard.Release();
            keyboard.Close();
            Gamepads.Stop();
            player.Detach();
            Weak.Visibility = Visibility.Collapsed;
        }

        private async void Fail(string reason)
        {
            var ended = session;
            StopPlaying();
            HideMenu();
            if (Pad.Editing) Editor.Finish();
            Dots.Visibility = Visibility.Collapsed;
            Pad.Visibility = Pointer.Visibility = Visibility.Collapsed;
            CoverStep.Text = reason;
            CoverBusy.Visibility = Visibility.Collapsed;
            CoverButtons.Visibility = Visibility.Visible;
            Cover.Visibility = Visibility.Visible;
            Cover.Opacity = 1;
            await ended.StopAsync();
        }

        private void Leave() { if (Frame != null && Frame.CanGoBack) Frame.GoBack(); else if (Frame != null) Frame.Navigate(typeof(HomePage)); }
        private void OnLeave(object sender, RoutedEventArgs e) { Leave(); }
        private void OnDisconnect(object sender, RoutedEventArgs e) { Leave(); }
        private async void OnReconnect(object sender, RoutedEventArgs e) { await ReconnectAsync(); }
        private Task ReconnectAsync() { return StartAsync(new Session(session.Pc, session.AppId, session.Name)); }

        private void OnSuspended() { away = session != null && (session.IsConnected || Cover.Visibility == Visibility.Visible && CoverBusy.Visibility == Visibility.Visible); StopPlaying(); }
        private async void OnResuming(object sender, object e)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () => { if (here && away) { away = false; await ReconnectAsync(); } });
        }

        public bool GoBack()
        {
            if (Cover.Visibility == Visibility.Visible && Cover.Opacity == 1) return false;
            if (Pad.Editing) { Editor.Finish(); return true; }
            if (keyboard.IsOpen) { keyboard.Close(); return true; }
            if (Menu.Visibility == Visibility.Visible) HideMenu(); else ShowMenu();
            return true;
        }

        // ---- Controls ----

        private void SetMode(TouchMode next, bool save = true)
        {
            if (save) Settings.Mode = next;
            mode = next;
            bool live = session != null && session.IsConnected;
            // A real controller makes the on-screen one unnecessary.
            bool pad = next == TouchMode.Controller && !Gamepads.AnyConnected;
            padLast = Gamepads.AnyConnected;
            Pad.Release();
            Pointer.Release();
            Pad.Visibility = live && pad ? Visibility.Visible : Visibility.Collapsed;
            Pointer.Visibility = live && !pad ? Visibility.Visible : Visibility.Collapsed;
            Pointer.Mode = next == TouchMode.Controller ? TouchMode.Trackpad : next;
            if (next == TouchMode.Controller) { Pointer.ResetZoom(); if (live && pad) Mixer.SetTouch(new PadState()); }
            // A PC desktop is usable upright, with the keyboard underneath. Games aren't.
            DisplayInformation.AutoRotationPreferences = next == TouchMode.Controller
                ? DisplayOrientations.Landscape | DisplayOrientations.LandscapeFlipped
                : DisplayOrientations.Landscape | DisplayOrientations.LandscapeFlipped | DisplayOrientations.Portrait;
            refreshAim();
            gyro.Stop();
            if (live && Gyro.IsAvailable && next == TouchMode.Controller) gyro.Start();
            Mark(PadButton, next == TouchMode.Controller);
            Mark(TouchButton, next == TouchMode.Touch);
            Mark(TrackpadButton, next == TouchMode.Trackpad);
            Mark(GyroButton, Settings.Gyro);
            Mark(StatsButton, Settings.ShowStats);
            LayoutButton.IsEnabled = pad;
        }

        private static readonly Windows.UI.Xaml.Media.Brush clear = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent);
        private static void Mark(Button button, bool on) { button.Background = on ? Look.Brush("AccentBrush") : clear; }

        private void OnGamepads()
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { if (here && !Pad.Editing && padLast != Gamepads.AnyConnected) SetMode(mode, false); });
        }

        // The gyro's directions depend on which way round the phone is held.
        private void OnTurned(DisplayInformation sender, object e) { gyro.Turn(sender.CurrentOrientation); }

        private void OnDots(object sender, RoutedEventArgs e) { ShowMenu(); }
        private void OnShade(object sender, TappedRoutedEventArgs e) { HideMenu(); }

        private void ShowMenu()
        {
            Pad.Release();
            MenuShade.Visibility = Menu.Visibility = Visibility.Visible;
            Dots.Visibility = Visibility.Collapsed;
            Motion.Play(Motion.To(MenuAt, "Y", 90, 0, 240, 0, Motion.Out));
        }

        private void HideMenu()
        {
            if (Menu.Visibility == Visibility.Collapsed) return;
            MenuShade.Visibility = Menu.Visibility = Visibility.Collapsed;
            Dots.Visibility = Visibility.Visible;
        }

        private void OnPad(object s, RoutedEventArgs e) { SetMode(TouchMode.Controller); HideMenu(); }
        private void OnTouch(object s, RoutedEventArgs e) { SetMode(TouchMode.Touch); HideMenu(); }
        private void OnTrackpad(object s, RoutedEventArgs e) { SetMode(TouchMode.Trackpad); HideMenu(); }
        private void OnGyro(object s, RoutedEventArgs e) { Settings.Gyro = !Settings.Gyro; Mark(GyroButton, Settings.Gyro); refreshAim(); }
        private void OnKeyboard(object s, RoutedEventArgs e) { HideMenu(); keyboard.Open(); KeyRow.Visibility = Visibility.Visible; }

        private void OnMonitor(object s, RoutedEventArgs e)
        {
            var menu = new MenuFlyout();
            int now = Settings.MonitorOf(session.Pc);
            for (int i = 1; i <= 4; i++)
            {
                int number = i;
                var item = new ToggleMenuFlyoutItem { Text = "monitor " + number, IsChecked = now == number };
                item.Click += (o, a) => { session.ShowMonitor(number); HideMenu(); };
                menu.Items.Add(item);
            }
            menu.ShowAt((FrameworkElement)s);
        }

        private void OnStats(object s, RoutedEventArgs e)
        {
            Settings.ShowStats = !Settings.ShowStats;
            Mark(StatsButton, Settings.ShowStats);
            StatsPanel.Visibility = Settings.ShowStats ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnLayout(object s, RoutedEventArgs e)
        {
            HideMenu();
            Dots.Visibility = Visibility.Collapsed;
            Editor.Visibility = Visibility.Visible;
            Editor.Begin(Pad, Pad.Layout, session.Key);
        }

        private void ShowStats()
        {
            if (session == null || !session.IsConnected) return;
            var stats = StreamEngine.GetStats();
            if (!playing && screen == null && CoverBusy.Visibility == Visibility.Visible)
            {
                double waited = (DateTime.UtcNow - waitingSince).TotalSeconds;
                if (waited > 5) CoverStep.Text = stats.Frames == 0 ? "Connected, but the PC hasn't sent any video yet. Sunshine's log on the PC says why." : "waiting for the picture\n\n" + player.Describe();
            }
            if (!Settings.ShowStats) return;
            var now = DateTime.UtcNow;
            double seconds = Math.Max(0.1, (now - lastStats).TotalSeconds);
            double fps = (stats.Frames - lastFrames) / seconds, mbps = Math.Max(0, stats.ReceivedMegabytes - lastMegabytes) * 8.388608 / seconds;
            lastFrames = stats.Frames; lastMegabytes = stats.ReceivedMegabytes; lastStats = now;
            Stats.Text = string.Format("{0}p {1}  {2:0} fps  {3:0.0} Mbps\nnetwork {4} ms  PC {5:0.0} ms\nearly {6} ms  sound {7} ms\nskipped {8}  lost {9}",
                Settings.Height, stats.UsingHevc ? "HEVC" : "H.264", fps, mbps, stats.RoundTripMs, stats.HostLatencyMs, stats.VideoLeadMs, stats.AudioQueuedMs, stats.DroppedFrames, stats.LostPackets);
        }

        // ---- Keyboard ----

        private void BuildKeys()
        {
            Action<string, KeyMods> sticky = (name, mod) =>
            {
                var button = KeyButton(name);
                button.Click += (s, e) => keyboard.ToggleSticky(mod);
                stickyKeys[mod] = button;
            };
            Action<string, int, bool> key = (name, code, extended) => KeyButton(name).Click += (s, e) => keyboard.Tap(code, extended);
            key("esc", 0x1B, false); key("tab", 0x09, false);
            sticky("ctrl", KeyMods.Ctrl); sticky("alt", KeyMods.Alt); sticky("shift", KeyMods.Shift); sticky("win", KeyMods.Win);
            key("start", 0x5B, true);
            key("\uE76B", 0x25, true); key("\uE70E", 0x26, true); key("\uE70D", 0x28, true); key("\uE76C", 0x27, true);
            key("del", 0x2E, true); key("home", 0x24, true); key("end", 0x23, true); key("pg up", 0x21, true); key("pg dn", 0x22, true);
            for (int i = 1; i <= 12; i++) key("f" + i, 0x6F + i, false);
        }

        private Button KeyButton(string name)
        {
            var button = new Button
            {
                Content = name, MinWidth = 46, Height = 38, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(2, 0, 2, 0), Background = keyBrush, FontSize = 14,
                IsTabStop = false, AllowFocusOnInteraction = false        // tapping one must not close the keyboard
            };
            if (name[0] >= '\uE000') button.FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe MDL2 Assets");
            Keys.Children.Add(button);
            return button;
        }

        private void OnKeyboardShown(InputPane sender, InputPaneVisibilityEventArgs e)
        {
            e.EnsuredFocusedElementInView = true;       // the page makes its own room
            KeyRow.Visibility = Visibility.Visible;
            KeyRow.Margin = new Thickness(0, 0, 0, e.OccludedRect.Height);
            Stage.Margin = new Thickness(0, 0, 0, e.OccludedRect.Height + 46);
            Dots.Visibility = Visibility.Collapsed;
        }

        private void OnKeyboardHidden(InputPane sender, InputPaneVisibilityEventArgs e)
        {
            e.EnsuredFocusedElementInView = true;
            KeyRow.Visibility = Visibility.Collapsed;
            Stage.Margin = new Thickness();
            keyboard.Close();
            if (Cover.Visibility == Visibility.Collapsed) Dots.Visibility = Visibility.Visible;
        }

        // ---- Continuum and wireless displays ----

        private void OnScreens(object sender, object e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ScreenButton.IsEnabled = ProjectionManager.ProjectionDisplayAvailable || screen != null);
        }

        private async void OnScreen(object sender, RoutedEventArgs e)
        {
            HideMenu();
            if (screen != null) { await screen.CloseAsync(); return; }
            player.Detach();
            var big = new BigScreen();
            big.Closed += () =>
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (screen != big) return;
                    screen = null;
                    Elsewhere.Visibility = Visibility.Collapsed;
                    Mark(ScreenButton, false);
                    if (here && session != null && session.IsConnected) player.Attach();
                });
            };
            screen = big;
            Elsewhere.Visibility = Visibility.Visible;
            Mark(ScreenButton, true);
            try { await big.OpenAsync(); }
            catch (Exception)
            {
                await big.CloseAsync();
                await HomePage.TellAsync("Couldn't use that screen", "Connect the phone to it with Continuum or Cast first, then try again.");
            }
        }
    }
}
