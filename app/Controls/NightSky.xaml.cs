using System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Shapes;

namespace Moonlight.Controls
{
    // The background: a moon with a halo in the accent colour and two layers of drifting stars.
    public sealed partial class NightSky : UserControl
    {
        private Storyboard drift;
        private double wide, high;

        public NightSky()
        {
            InitializeComponent();
            SizeChanged += (s, e) =>
            {
                if (e.NewSize.Width <= wide && e.NewSize.Height <= high) return;
                wide = Math.Max(wide, e.NewSize.Width);
                high = Math.Max(high, e.NewSize.Height);
                Scatter();
            };
            Unloaded += (s, e) => drift?.Pause();
            Loaded += (s, e) => drift?.Resume();
        }

        private void Scatter()
        {
            var random = new Random(20);        // the same sky every time
            drift?.Stop();
            drift = new Storyboard();
            Fill(Far, random, 46, 1.6, 0.45);
            Fill(Near, random, 22, 2.6, 0.8);
            // Each layer is drawn twice, side by side, so sliding it by one width loops without a seam.
            Slide(FarAt, 160);
            Slide(NearAt, 80);
            var breathe = Motion.To(Halo, "Opacity", 0.55, 0.95, 5000, 0, new SineEase { EasingMode = EasingMode.EaseInOut });
            breathe.AutoReverse = true;
            breathe.RepeatBehavior = RepeatBehavior.Forever;
            drift.Children.Add(breathe);
            drift.Begin();
        }

        private void Fill(Canvas layer, Random random, int count, double size, double bright)
        {
            layer.Children.Clear();
            var brush = new SolidColorBrush(Colors.White);
            for (int i = 0; i < count; i++)
            {
                double x = random.NextDouble() * wide, y = random.NextDouble() * high, scale = 0.6 + random.NextDouble() * 0.8, light = bright * (0.4 + random.NextDouble() * 0.6);
                for (int copy = 0; copy < 2; copy++)
                {
                    var star = new Rectangle { Width = size * scale, Height = size * scale, Fill = brush, Opacity = light };
                    Canvas.SetLeft(star, x + copy * wide);
                    Canvas.SetTop(star, y);
                    layer.Children.Add(star);
                }
            }
        }

        private void Slide(TranslateTransform layer, int seconds)
        {
            var move = Motion.To(layer, "X", 0, -wide, seconds * 1000);
            move.RepeatBehavior = RepeatBehavior.Forever;
            drift.Children.Add(move);
        }

        // Moves with the page behind the tiles, but less, which makes it look far away.
        public void Follow(double page, double scroll)
        {
            MoonAt.X = -page * 24;
            MoonAt.Y = -Math.Min(scroll, 900) * 0.16;
            FarAt.Y = -Math.Min(scroll, 900) * 0.05;
            NearAt.Y = -Math.Min(scroll, 900) * 0.1;
        }
    }
}
