using System;
using System.Collections.Generic;
using Moonlight.Core;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace Moonlight.Controls
{
    // The accent colour. Everything shares the same brushes, so changing it repaints the whole app at once.
    public static class Look
    {
        public sealed class Swatch
        {
            public string Name;
            public Color Color;
        }

        // The Windows Phone colours. An empty name means "whatever the phone uses".
        public static readonly List<Swatch> Swatches = new List<Swatch>
        {
            new Swatch { Name = "moonlight green", Color = Rgb(0x00, 0xB8, 0x4A) },
            new Swatch { Name = "lime", Color = Rgb(0x8C, 0xB4, 0x00) },
            new Swatch { Name = "emerald", Color = Rgb(0x00, 0x8A, 0x00) },
            new Swatch { Name = "teal", Color = Rgb(0x00, 0xA0, 0xA0) },
            new Swatch { Name = "cyan", Color = Rgb(0x1B, 0xA1, 0xE2) },
            new Swatch { Name = "violet", Color = Rgb(0xAA, 0x00, 0xFF) },
            new Swatch { Name = "pink", Color = Rgb(0xE6, 0x5F, 0xC0) },
            new Swatch { Name = "magenta", Color = Rgb(0xD8, 0x00, 0x73) },
            new Swatch { Name = "red", Color = Rgb(0xE5, 0x14, 0x00) },
            new Swatch { Name = "orange", Color = Rgb(0xFA, 0x68, 0x00) },
            new Swatch { Name = "amber", Color = Rgb(0xE0, 0x93, 0x00) }
        };

        private static readonly string[] systemBrushes =
        {
            "SystemControlBackgroundAccentBrush", "SystemControlForegroundAccentBrush", "SystemControlHighlightAccentBrush",
            "SystemControlHighlightAltAccentBrush", "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightListAccentMediumBrush",
            "SystemControlHighlightListAccentHighBrush", "SystemControlDisabledAccentBrush", "SystemControlHyperlinkTextBrush"
        };

        public static Color Accent { get; private set; }

        private static Color Rgb(byte r, byte g, byte b) { return Color.FromArgb(255, r, g, b); }

        public static Color PhoneAccent { get { return new UISettings().GetColorValue(UIColorType.Accent); } }

        public static void Apply()
        {
            Accent = PhoneAccent;
            foreach (var swatch in Swatches)
                if (swatch.Name == Settings.Accent) Accent = swatch.Color;

            var resources = Application.Current.Resources;
            resources["SystemAccentColor"] = Accent;
            SetBrush(resources, "AccentBrush", Accent);
            SetBrush(resources, "AccentDarkBrush", Shade(Accent, 0.55));
            SetBrush(resources, "AccentLightBrush", Shade(Accent, 1.35));
            foreach (var name in systemBrushes) SetBrush(resources, name, Accent);
        }

        private static void SetBrush(ResourceDictionary resources, string name, Color color)
        {
            object brush;
            if (resources.TryGetValue(name, out brush) && brush is SolidColorBrush) ((SolidColorBrush)brush).Color = color;
        }

        public static Color Shade(Color c, double amount)
        {
            Func<byte, byte> f = v => (byte)Math.Min(255, v * amount + (amount > 1 ? 18 * (amount - 1) : 0));
            return Color.FromArgb(c.A, f(c.R), f(c.G), f(c.B));
        }

        public static Brush Brush(string name) { return (Brush)Application.Current.Resources[name]; }
    }
}
