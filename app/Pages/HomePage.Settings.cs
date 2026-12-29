using System;
using System.Linq;
using Moonlight.Controls;
using Moonlight.Core;
using Moonlight.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Moonlight.Pages
{
    // The settings list. Every control writes straight to Settings.
    public sealed partial class HomePage
    {
        private void BuildSettings()
        {
            var list = SettingsList.Children;
            list.Clear();

            Section("picture");
            Choice("resolution", new[] { 480, 720, 1080, 1440 }, h => h == 1440 ? "1440p" : h + "p", Settings.Height, v => Settings.Height = v);
            Choice("frame rate", new[] { 30, 60 }, f => f + " fps", Settings.Fps, v => Settings.Fps = v);
            Slide("bitrate", 1, 60, 1, Settings.BitrateMbps, v => v + " Mbps", v => Settings.BitrateMbps = (int)v);
            Note("Lower this if the picture breaks up. 4 Mbps suits 480p, 10 suits 720p, and 20 suits 1080p.");
            Choice("timing", new[] { 5, 15, 40 }, v => v == 5 ? "quickest response" : v == 15 ? "balanced" : "smoothest motion", Settings.SmoothingMs, v => Settings.SmoothingMs = v);
            Choice("picture shape", new[] { PictureFit.Fit, PictureFit.Fill, PictureFit.Stretch }, v => v == PictureFit.Fit ? "show everything" : v == PictureFit.Fill ? "fill the screen, crop the edges" : "stretch to the screen", Settings.Fit, v => Settings.Fit = v);
            Switch("HEVC video", Settings.Hevc, v => Settings.Hevc = v);
            Note("Looks better at low bitrates. If this phone can't play it, Moonlight switches to H.264 by itself.");
            Switch("show stream details", Settings.ShowStats, v => Settings.ShowStats = v);

            Section("sound");
            Switch("play sound on this phone", !Settings.Muted, v => Settings.Muted = !v);
            Switch("keep playing it on the PC too", Settings.SoundOnPc, v => Settings.SoundOnPc = v);

            Section("controls");
            Choice("start in", new[] { TouchMode.Controller, TouchMode.Touch, TouchMode.Trackpad }, v => v == TouchMode.Controller ? "controller" : v == TouchMode.Touch ? "touch" : "trackpad", Settings.Mode, v => Settings.Mode = v);
            Slide("pointer speed", 0.5, 4, 0.1, Settings.PointerSpeed, v => v.ToString("0.0") + "x", v => Settings.PointerSpeed = v);
            if (Phone.HasVibration) Switch("tap feedback", Settings.Haptics, v => Settings.Haptics = v);
            Switch("game rumble", Settings.Rumble, v => Settings.Rumble = v);
            Choice("controller layout", Layouts.All.Select(l => l.Name).ToArray(), n => n, Layouts.For("").Name, v => Settings.DefaultLayout = v);
            var edit = new Button { Content = "edit controller layouts", Margin = new Thickness(0, 14, 0, 0) };
            edit.Click += (s, e) => Frame.Navigate(typeof(EditorPage));
            list.Add(edit);

            Section("gyro aiming");
            if (!Gyro.IsAvailable) Note("This device has no gyroscope.");
            else
            {
                Switch("aim by moving the phone", Settings.Gyro, v => Settings.Gyro = v);
                Choice("moves the", new[] { GyroTarget.RightStick, GyroTarget.Mouse }, v => v == GyroTarget.RightStick ? "right stick" : "mouse", Settings.GyroTarget, v => Settings.GyroTarget = v);
                Choice("works", new[] { GyroWhen.Always, GyroWhen.WhileAiming }, v => v == GyroWhen.Always ? "all the time" : "while the left trigger is held", Settings.GyroWhen, v => Settings.GyroWhen = v);
                Slide("gyro speed", 0.2, 4, 0.1, Settings.GyroSpeed, v => v.ToString("0.0") + "x", v => Settings.GyroSpeed = v);
            }

            Section("look");
            Swatches();
            Switch("night sky background", Settings.Sky, v => { Settings.Sky = v; Sky.Visibility = v ? Visibility.Visible : Visibility.Collapsed; });

            Switch("show the last screen on tiles", Settings.LastScreens, async v =>
            {
                Settings.LastScreens = v;
                if (!v) await LastScreens.ForgetAsync(s => true);
            });
            Note("When a stream ends, its last picture goes on the tiles here and on Start. Turn this off if your PC's screen might show something private. It also deletes the pictures.");

            Section("about");
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            list.Add(new TextBlock { Style = Text("Body"), Text = "Moonlight for Windows 10 Mobile " + version.Major + "." + version.Minor + "." + version.Build });
            Note("Built on moonlight-common-c by the Moonlight team, with Opus, ENet, nanors and Mbed TLS. Free software under the GNU GPL, version 3.");
        }

        private static Style Text(string name) { return (Style)Application.Current.Resources[name]; }
        private void Section(string name) { SettingsList.Children.Add(new TextBlock { Text = name, Style = Text("Section") }); }
        private void Note(string text) { SettingsList.Children.Add(new TextBlock { Text = text, Style = Text("Note"), Margin = new Thickness(0, 2, 0, 6) }); }

        private void Switch(string name, bool on, Action<bool> set)
        {
            var toggle = new ToggleSwitch { Header = name, IsOn = on, OnContent = "on", OffContent = "off", Margin = new Thickness(0, 8, 0, 4) };
            toggle.Toggled += (s, e) => set(toggle.IsOn);
            SettingsList.Children.Add(toggle);
        }

        private void Choice<T>(string name, T[] options, Func<T, string> label, T now, Action<T> set)
        {
            var combo = new ComboBox { Header = name, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 4) };
            foreach (var option in options) combo.Items.Add(label(option));
            combo.SelectedIndex = Math.Max(0, Array.IndexOf(options, now));
            combo.SelectionChanged += (s, e) => { if (combo.SelectedIndex >= 0) set(options[combo.SelectedIndex]); };
            SettingsList.Children.Add(combo);
        }

        private void Slide(string name, double min, double max, double step, double now, Func<double, string> label, Action<double> set)
        {
            Func<double, string> header = v => name + "   " + label(v);
            var slider = new Slider { Header = header(now), Minimum = min, Maximum = max, StepFrequency = step, Value = now, IsThumbToolTipEnabled = false, Margin = new Thickness(0, 8, 0, 0) };
            slider.ValueChanged += (s, e) => { slider.Header = header(e.NewValue); set(e.NewValue); };
            SettingsList.Children.Add(slider);
        }

        private void Swatches()
        {
            SettingsList.Children.Add(new TextBlock { Text = "accent colour", FontSize = 15, Margin = new Thickness(0, 4, 0, 8) });
            var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 56, ItemHeight = 56 };
            Action<string, Windows.UI.Color, string> add = (name, colour, glyph) =>
            {
                var tile = new LiveTile { Width = 50, Height = 50, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Title = name.Length == 0 ? "phone colour" : name, Face = new SolidColorBrush(colour) };
                tile.Glyph = Settings.Accent == name ? "\uE73E" : glyph;
                tile.Clicked += (s, e) =>
                {
                    Settings.Accent = name;
                    Look.Apply();
                    double at = SettingsScroll.VerticalOffset;
                    BuildSettings();
                    SettingsScroll.UpdateLayout();
                    SettingsScroll.ChangeView(null, at, null, true);
                };
                grid.Children.Add(tile);
            };
            add("", Look.PhoneAccent, "\uE8EA");
            foreach (var swatch in Look.Swatches) add(swatch.Name, swatch.Color, "");
            SettingsList.Children.Add(grid);
            Note(Settings.Accent.Length == 0 ? "Using the phone's own accent colour." : "Using " + Settings.Accent + ".");
        }
    }
}
