using System;
using System.Threading.Tasks;
using Moonlight.Stream;
using Windows.ApplicationModel.Core;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Moonlight.Pages
{
    // Shows the picture on a second display while the phone stays the controller. The second window has its own thread.
    public sealed class BigScreen
    {
        private CoreApplicationView view;
        private VideoPlayer player;
        private int viewId, phoneId;
        private bool open;

        public event Action Closed;     // raised on the second window's thread

        public async Task OpenAsync()
        {
            phoneId = ApplicationView.GetForCurrentView().Id;
            view = CoreApplication.CreateNewView();
            await view.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                var video = new MediaElement { AreTransportControlsEnabled = false };
                player = new VideoPlayer(video);
                var page = new Grid { Background = new SolidColorBrush(Colors.Black) };
                page.Children.Add(video);
                Window.Current.Content = page;
                Window.Current.Activate();
                var self = ApplicationView.GetForCurrentView();
                viewId = self.Id;
                self.Consolidated += (s, e) => Finish();
            });
            open = true;
            await ProjectionManager.StartProjectingAsync(viewId, phoneId);
            Attach();
        }

        public void Attach()
        {
            if (!open) return;
            var ignored = view.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => player.Attach());
        }

        public async Task CloseAsync()
        {
            if (!open) { Closed?.Invoke(); return; }
            try { await ProjectionManager.StopProjectingAsync(viewId, phoneId); }
            catch (Exception) { /* The display was unplugged, so there's nothing left to stop. */ }
            await view.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, Finish);
        }

        private void Finish()
        {
            if (!open) return;
            open = false;
            player.Detach();
            Closed?.Invoke();
            Window.Current.Close();
        }
    }
}
