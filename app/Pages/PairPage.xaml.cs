using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moonlight.Controls;
using Moonlight.Core;
using Windows.Security.Cryptography;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Moonlight.Pages
{
    public sealed partial class PairPage : Page
    {
        private Pc pc;
        private CancellationTokenSource cancel;

        public PairPage() { InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            pc = (Pc)e.Parameter;
            Sky.Visibility = Settings.Sky ? Visibility.Visible : Visibility.Collapsed;
            PcName.Text = pc.Name.ToUpper();
            Where.Text = "Sunshine's PIN page is at https://localhost:" + (pc.HttpPort + 1) + "/pin on that PC.";
            await Task.Yield();
            Turnstile.In(Sheet.Children.ToList());
            await PairAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e) { cancel?.Cancel(); }

        private async void OnAgain(object sender, RoutedEventArgs e) { await PairAsync(); }

        private async Task PairAsync()
        {
            string pin = (CryptographicBuffer.GenerateRandomNumber() % 10000).ToString("0000");
#if MOCK
            MoonlightNative.MockHost.SetPin(pin);
#endif
            Digits.Children.Clear();
            foreach (char digit in pin)
                Digits.Children.Add(new LiveTile { Width = 68, Height = 84, Margin = new Thickness(0, 0, 6, 0), Initial = digit.ToString(), IsTabStop = false });
            Again.Visibility = Visibility.Collapsed;
            Waiting.Visibility = Visibility.Visible;
            Status.Text = "waiting for your PC";
            var source = cancel = new CancellationTokenSource();
            try
            {
                await new HostClient(pc).PairAsync(pin, source.Token);
                Library.Merge(pc);
                Settings.LastPc = pc.Key;
                Status.Text = "paired";
                Waiting.Visibility = Visibility.Collapsed;
                Phone.Tick();
                await Task.Delay(700);
                if (Frame != null && Frame.Content == this) Frame.GoBack();
            }
            catch (OperationCanceledException) { }
            catch (MoonlightException ex)
            {
                if (source.IsCancellationRequested) return;
                Status.Text = ex.Message;
                Waiting.Visibility = Visibility.Collapsed;
                Again.Visibility = Visibility.Visible;
            }
        }
    }
}
