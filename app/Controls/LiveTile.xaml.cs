using System;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;

namespace Moonlight.Controls
{
    // A Start-screen tile: tilts where you press it, and turns over now and then to show its other side.
    public sealed partial class LiveTile : UserControl
    {
        private bool turning;
        private DateTime rested = DateTime.UtcNow.AddSeconds(5);     // no turning before this
        private Storyboard drift;

        public event EventHandler Clicked;
        public event EventHandler<Point> Held;

        public LiveTile()
        {
            InitializeComponent();
            SizeChanged += (s, e) =>
            {
                Plate.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
                bool small = e.NewSize.Width < 110;
                Caption.Visibility = Eyebrow.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
                Scrim.Visibility = small || Picture.Source == null ? Visibility.Collapsed : Visibility.Visible;
                Icon.FontSize = small ? 28 : 44;
                Letter.FontSize = small ? 34 : 64;
            };
            Tapped += (s, e) => { e.Handled = true; Clicked?.Invoke(this, EventArgs.Empty); };
            Holding += (s, e) => { if (e.HoldingState == HoldingState.Started) { e.Handled = true; Held?.Invoke(this, e.GetPosition(this)); } };
            RightTapped += (s, e) => { if (e.PointerDeviceType != Windows.Devices.Input.PointerDeviceType.Touch) { e.Handled = true; Held?.Invoke(this, e.GetPosition(this)); } };
            KeyDown += (s, e) =>
            {
                if (e.Key == VirtualKey.Enter || e.Key == VirtualKey.Space || e.Key == VirtualKey.GamepadA) { e.Handled = true; Clicked?.Invoke(this, EventArgs.Empty); }
                else if (e.Key == VirtualKey.Application || e.Key == VirtualKey.GamepadMenu) { e.Handled = true; Held?.Invoke(this, new Point(ActualWidth / 2, ActualHeight / 2)); }
            };
            PointerPressed += (s, e) => Shine(e, 0.55);
            PointerMoved += (s, e) => Shine(e, e.Pointer.IsInContact ? 0.55 : 0.28);
            PointerEventHandler dark = (s, e) => Motion.Play(Motion.To(Glow, "Opacity", null, 0, 300));
            AddHandler(PointerReleasedEvent, dark, true);
            PointerExited += dark;
            PointerCanceled += dark;
            PointerCaptureLost += dark;
        }

        protected override Windows.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        internal void Invoke() { Clicked?.Invoke(this, EventArgs.Empty); }

        // Lets Narrator and other accessibility tools read a tile and press it like a button.
        private sealed class Peer : Windows.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer, Windows.UI.Xaml.Automation.Provider.IInvokeProvider
        {
            private readonly LiveTile tile;
            public Peer(LiveTile tile) : base(tile) { this.tile = tile; }
            protected override Windows.UI.Xaml.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() { return Windows.UI.Xaml.Automation.Peers.AutomationControlType.Button; }
            protected override string GetClassNameCore() { return "LiveTile"; }
            protected override object GetPatternCore(Windows.UI.Xaml.Automation.Peers.PatternInterface pattern)
            {
                return pattern == Windows.UI.Xaml.Automation.Peers.PatternInterface.Invoke ? this : base.GetPatternCore(pattern);
            }
            public void Invoke() { var ignored = tile.Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, tile.Invoke); }
        }

        public TileSize Size { get { return StartPanel.GetSize(this); } set { StartPanel.SetSize(this, value); } }
        public string Title { get { return Caption.Text; } set { Caption.Text = value; Windows.UI.Xaml.Automation.AutomationProperties.SetName(this, value); } }
        public string Heading { get { return Eyebrow.Text; } set { Eyebrow.Text = value; } }
        public string Glyph { get { return Icon.Glyph; } set { Icon.Glyph = value; } }
        public string Initial { get { return Letter.Text; } set { Letter.Text = value; } }
        public string BackTitle { get { return BackCaption.Text; } set { BackCaption.Text = value; } }
        public string BackBody { get { return BackText.Text; } set { BackText.Text = value; } }
        public Brush Face { get { return Front.Background; } set { Front.Background = value; } }
        public Color? Light
        {
            set
            {
                Dot.Visibility = value.HasValue ? Visibility.Visible : Visibility.Collapsed;
                if (value.HasValue) Dot.Fill = new SolidColorBrush(value.Value);
            }
        }

        // A slow zoom and pan across the picture, like the Photos tile on Start.
        public bool Drifts { get; set; }

        private void Drift()
        {
            drift?.Stop();
            if (!Drifts) return;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            drift = new Storyboard();
            foreach (var part in new[] { Motion.To(PictureAt, "ScaleX", 1.02, 1.16, 9000, 0, ease), Motion.To(PictureAt, "ScaleY", 1.02, 1.16, 9000, 0, ease),
                Motion.To(PictureAt, "TranslateX", -ActualWidth * 0.008, ActualWidth * 0.06, 9000, 0, ease), Motion.To(PictureAt, "TranslateY", 0, -ActualHeight * 0.05, 9000, 0, ease) })
            {
                part.AutoReverse = true;
                part.RepeatBehavior = RepeatBehavior.Forever;
                drift.Children.Add(part);
            }
            drift.Begin();
        }

        private Uri art;

        public Uri Art
        {
            get { return art; }
            set
            {
                if (art == value) return;
                art = value;
                if (value == null) { Picture.Source = null; Picture.Opacity = 0; Scrim.Visibility = Visibility.Collapsed; return; }
                // Box art is far bigger than a tile. Decoding it small keeps a long game list light on a phone.
                var bitmap = new BitmapImage { DecodePixelWidth = 420 };
                bitmap.ImageOpened += (s, e) =>
                {
                    if (ActualWidth >= 110) Scrim.Visibility = Visibility.Visible;
                    Motion.Play(Motion.To(Picture, "Opacity", null, 1, 350));
                    Drift();
                };
                Picture.Source = bitmap;
                bitmap.UriSource = value;
            }
        }

        private void Shine(PointerRoutedEventArgs e, double strength)
        {
            var at = e.GetCurrentPoint(Plate).Position;
            GlowAt.X = at.X - Glow.Width / 2;
            GlowAt.Y = at.Y - Glow.Height / 2;
            if (Math.Abs(Glow.Opacity - strength) > 0.05) Motion.Play(Motion.To(Glow, "Opacity", null, strength, 120));
        }

        // Shows the back for a few seconds, then returns to the picture.
        public async void Flip()
        {
            if (turning || BackText.Text.Length == 0 || ActualWidth < 110 || DateTime.UtcNow < rested) return;
            turning = true;
            await TurnOver(true);
            await Task.Delay(3500);
            await TurnOver(false);
            turning = false;
            rested = DateTime.UtcNow.AddSeconds(14);
        }

        private async Task TurnOver(bool toBack)
        {
            await Motion.PlayAsync(Motion.To(Turn, "RotationX", 0, 90, 220, 0, new CubicEase { EasingMode = EasingMode.EaseIn }));
            Back.Visibility = toBack ? Visibility.Visible : Visibility.Collapsed;
            Front.Visibility = toBack ? Visibility.Collapsed : Visibility.Visible;
            await Motion.PlayAsync(Motion.To(Turn, "RotationX", -90, 0, 420, 0, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }));
        }
    }
}
