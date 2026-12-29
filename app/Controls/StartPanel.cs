using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Moonlight.Controls
{
    public enum TileSize { Small, Medium, Wide, Large }

    // Packs tiles the way the Start screen does: each one drops into the first gap it fits.
    public sealed class StartPanel : Panel
    {
        private const double Gap = 5, LargestUnit = 92;
        private readonly Dictionary<UIElement, Rect> places = new Dictionary<UIElement, Rect>();

        public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached("Size", typeof(TileSize), typeof(StartPanel), new PropertyMetadata(TileSize.Medium, SizeChanged_));
        public static TileSize GetSize(DependencyObject o) { return (TileSize)o.GetValue(SizeProperty); }
        public static void SetSize(DependencyObject o, TileSize value) { o.SetValue(SizeProperty, value); }

        private static void SizeChanged_(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            var element = o as FrameworkElement;
            var panel = element == null ? null : element.Parent as StartPanel;
            if (panel != null) panel.InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size available)
        {
            double width = double.IsInfinity(available.Width) ? 360 : available.Width;
            int columns = 4;
            while ((width + Gap) / columns - Gap > LargestUnit) columns += 2;
            double unit = (width + Gap) / columns - Gap;

            places.Clear();
            var taken = new List<bool[]>();
            foreach (var child in Children)
            {
                int across, down;
                switch (GetSize(child))
                {
                    case TileSize.Small: across = down = 1; break;
                    case TileSize.Wide: across = 4; down = 2; break;
                    case TileSize.Large: across = down = 4; break;
                    default: across = down = 2; break;
                }
                int row = 0, column = 0;
                while (!Fits(taken, row, column, across, down, columns))
                    if (++column + across > columns) { column = 0; row++; }
                for (int r = row; r < row + down; r++)
                    for (int c = column; c < column + across; c++) taken[r][c] = true;

                var place = new Rect(column * (unit + Gap), row * (unit + Gap), across * (unit + Gap) - Gap, down * (unit + Gap) - Gap);
                places[child] = place;
                child.Measure(new Size(place.Width, place.Height));
            }
            return new Size(width, Math.Max(0, taken.Count * (unit + Gap) - Gap));
        }

        private static bool Fits(List<bool[]> taken, int row, int column, int across, int down, int columns)
        {
            while (taken.Count < row + down) taken.Add(new bool[columns]);
            for (int r = row; r < row + down; r++)
                for (int c = column; c < column + across; c++)
                    if (taken[r][c]) return false;
            return true;
        }

        protected override Size ArrangeOverride(Size size)
        {
            foreach (var child in Children)
            {
                Rect place;
                if (places.TryGetValue(child, out place)) child.Arrange(place);
            }
            return size;
        }
    }
}
