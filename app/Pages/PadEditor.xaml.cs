using System;
using System.Linq;
using Moonlight.Core;
using Moonlight.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Moonlight.Pages
{
    // The panel for editing controller layouts. Works on any PadSurface, so it's the same in settings and mid-game.
    public sealed partial class PadEditor : UserControl
    {
        private readonly DispatcherTimer unfade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private PadSurface surface;
        private PadControl control;
        private string gameKey;
        private bool filling, wired;

        public event Action Done;

        public PadEditor()
        {
            InitializeComponent();
            unfade.Tick += (s, e) => { unfade.Stop(); Panel.Opacity = 1; Panel.IsHitTestVisible = true; };
        }

        public void Begin(PadSurface pad, PadLayout layout, string game)
        {
            surface = pad;
            gameKey = game;
            if (!wired)
            {
                wired = true;
                pad.Selected += c => { if (pad.Editing) { control = c; Fill(); } };
                pad.Moved += () => { BeforeChange(); Panel.Opacity = 0.12; Panel.IsHitTestVisible = false; unfade.Stop(); unfade.Start(); };
            }
            pad.Layout = layout;
            pad.Editing = true;
            Fill();
        }

        private PadLayout Current { get { return surface.Layout; } }

        // Built-in layouts stay as they are. Changing one makes a copy that belongs to the user.
        private void BeforeChange()
        {
            if (!Layouts.IsPreset(Current)) return;
            var changed = Current;
            var part = control?.Part;
            var copy = changed.Copy(Layouts.FreeName("my " + changed.Name));
            var original = Layouts.OriginalOf(changed.Name);
            for (int i = 0; i < changed.Controls.Count; i++)        // undo the drag on the built-in one
            {
                var from = original.Controls[i]; var to = changed.Controls[i];
                to.X = from.X; to.Y = from.Y; to.Size = from.Size; to.Hidden = from.Hidden;
            }
            Layouts.Custom.Add(copy);
            var next = part.HasValue ? copy[part.Value] : null;
            surface.Adopt(copy);
            control = next;
            Fill();
        }

        private void Fill()
        {
            filling = true;
            Names.Items.Clear();
            foreach (var layout in Layouts.All) Names.Items.Add(layout.Name);
            Names.SelectedItem = Current.Name;
            Hint.Text = control != null ? NameOf(control.Part) : "Drag a control to move it, or tap one to change it.";
            ControlPart.Visibility = control != null ? Visibility.Visible : Visibility.Collapsed;
            LayoutPart.Visibility = control != null ? Visibility.Collapsed : Visibility.Visible;
            if (control != null) { SizeSlider.Value = control.Size; ShowSwitch.IsOn = !control.Hidden; }
            OpacitySlider.Value = Current.Opacity;
            OpenChoice.SelectedIndex = (int)Current.OpenArea;
            FloatSwitch.IsOn = Current.FloatingSticks;
            AnalogSwitch.IsOn = Current.AnalogTriggers;
            RenameButton.Visibility = DeleteButton.Visibility = Layouts.IsPreset(Current) ? Visibility.Collapsed : Visibility.Visible;
            filling = false;
        }

        private static string NameOf(PadPart part)
        {
            switch (part)
            {
                case PadPart.LB: return "left bumper"; case PadPart.RB: return "right bumper";
                case PadPart.LT: return "left trigger"; case PadPart.RT: return "right trigger";
                case PadPart.L3: return "left stick click"; case PadPart.R3: return "right stick click";
                case PadPart.LeftStick: return "left stick"; case PadPart.RightStick: return "right stick";
                case PadPart.DPad: return "d-pad"; case PadPart.Guide: return "Xbox button";
                case PadPart.Start: return "menu button"; case PadPart.Back: return "view button";
                case PadPart.Gyro: return "hold to aim with the gyro";
                default: return part + " button";
            }
        }

        private void OnPick(object sender, SelectionChangedEventArgs e)
        {
            if (filling || Names.SelectedItem == null) return;
            var layout = Layouts.All.FirstOrDefault(l => l.Name == (string)Names.SelectedItem);
            if (layout == null) return;
            control = null;
            surface.Select(null);
            surface.Layout = layout;
            Fill();
        }

        private void Change(Action<PadLayout> change)
        {
            if (filling) return;
            BeforeChange();
            change(Current);
            surface.Refresh();
        }

        private void OnSize(object s, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) { double v = e.NewValue; if (control != null) Change(l => control.Size = v); }
        private void OnShow(object s, RoutedEventArgs e) { bool v = !ShowSwitch.IsOn; if (control != null) Change(l => control.Hidden = v); }
        private void OnOpacity(object s, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) { double v = e.NewValue; if (surface != null) Change(l => l.Opacity = v); }
        private void OnOpen(object s, SelectionChangedEventArgs e) { int v = OpenChoice.SelectedIndex; if (v >= 0 && surface != null) Change(l => l.OpenArea = (OpenArea)v); }
        private void OnFloat(object s, RoutedEventArgs e) { bool v = FloatSwitch.IsOn; Change(l => l.FloatingSticks = v); }
        private void OnAnalog(object s, RoutedEventArgs e) { bool v = AnalogSwitch.IsOn; Change(l => l.AnalogTriggers = v); }

        private async void OnRename(object sender, RoutedEventArgs e)
        {
            var box = new TextBox { Text = Current.Name };
            var dialog = new ContentDialog { Title = "rename layout", Content = box, PrimaryButtonText = "rename", SecondaryButtonText = "cancel" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            string name = box.Text.Trim();
            if (name.Length == 0 || name == Current.Name) return;
            string old = Current.Name;
            Current.Name = Layouts.FreeName(name);
            if (Settings.DefaultLayout == old) Settings.DefaultLayout = Current.Name;
            Fill();
        }

        private void OnDelete(object sender, RoutedEventArgs e)
        {
            Layouts.Custom.Remove(Current);
            control = null;
            surface.Select(null);
            surface.Layout = Layouts.Presets[0];
            Fill();
        }

        private void OnDone(object sender, RoutedEventArgs e) { Finish(); }

        public async void Finish()
        {
            if (surface == null || !surface.Editing) return;
            surface.Editing = false;
            control = null;
            if (gameKey == null) Settings.DefaultLayout = Current.Name; else Settings.SetLayoutFor(gameKey, Current.Name);
            Done?.Invoke();
            await Layouts.SaveAsync();
        }
    }
}
