using System;
using Moonlight.Controls;
using Moonlight.Core;
using Moonlight.Pages;
using Moonlight.Stream;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Moonlight
{
    // Pages that need the Back button for something before leaving.
    public interface IHandlesBack { bool GoBack(); }

    public sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            RequiresPointerMode = ApplicationRequiresPointerMode.Auto;
            Suspending += OnSuspending;
#if MOCK
            UnhandledException += (s, e) => System.IO.File.AppendAllText(Windows.Storage.ApplicationData.Current.LocalFolder.Path + "\\crash.log", e.Message + "\r\n" + e.Exception + "\r\n");
#endif
        }

        public static Frame Frame { get { return Window.Current.Content as Frame; } }

        // The page that started the stream reconnects it when the app comes back.
        public static event Action Suspended;

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            var target = TileTarget.Parse(e.Arguments);
            var frame = Frame;
            if (frame == null)
            {
#if MOCK
                // A pretend PC inside the app: add "127.0.0.1:57989" as a PC to use it.
                MoonlightNative.MockHost.Start(Package.Current.InstalledLocation.Path + "\\Mock", Windows.Storage.ApplicationData.Current.LocalFolder.Path + "\\mock.log");
                Settings.PlayerSetup = 0;
                Settings.Height = 720;
                Settings.Hevc = true;
                Settings.SmoothingMs = 15;
                VideoPlayer.BrokenSetups = 0;
                string options = Windows.Storage.ApplicationData.Current.LocalFolder.Path + "\\test.txt";      // "height setups-that-fail [hevc]"
                if (System.IO.File.Exists(options))
                {
                    var parts = System.IO.File.ReadAllText(options).Trim().Split(' ');
                    System.IO.File.Delete(options);
                    Settings.Height = int.Parse(parts[0]);
                    VideoPlayer.BrokenSetups = int.Parse(parts[1]);
                    MoonlightNative.MockHost.OfferHevc(parts.Length > 2 && parts[2] == "hevc");
                }
#endif
                Look.Apply();
                frame = new Frame { Background = new Windows.UI.Xaml.Media.SolidColorBrush(Colors.Black), ContentTransitions = null };
                Window.Current.Content = frame;
                SystemNavigationManager.GetForCurrentView().BackRequested += OnBack;
                frame.Navigated += (s, a) => SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility =
                    frame.CanGoBack ? AppViewBackButtonVisibility.Visible : AppViewBackButtonVisibility.Collapsed;
                var bar = ApplicationView.GetForCurrentView().TitleBar;
                bar.BackgroundColor = bar.InactiveBackgroundColor = bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Colors.Black;
                bar.ForegroundColor = bar.ButtonForegroundColor = Colors.White;
                ApplicationView.GetForCurrentView().SetPreferredMinSize(new Windows.Foundation.Size(320, 320));
                Phone.ShowStatusBar(true);
            }
            if (e.PrelaunchActivated) return;
            if (frame.Content == null) frame.Navigate(typeof(HomePage), target);
            else if (target != null)
            {
                while (frame.CanGoBack) frame.GoBack();
                (frame.Content as HomePage)?.Open(target);
            }
            Window.Current.Activate();
        }

        private static void OnBack(object sender, BackRequestedEventArgs e)
        {
            var frame = Frame;
            var page = frame.Content as IHandlesBack;
            if (page != null && page.GoBack()) { e.Handled = true; return; }
            if (!frame.CanGoBack) return;
            e.Handled = true;
            frame.GoBack();
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            // The phone freezes apps in the background, so end the stream properly while there's still time.
            var deferral = e.SuspendingOperation.GetDeferral();
            Suspended?.Invoke();
            var session = Session.Current;
            if (session != null) await session.StopAsync();
            deferral.Complete();
        }
    }
}
