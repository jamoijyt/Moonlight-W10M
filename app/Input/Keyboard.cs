using System;
using System.Collections.Generic;
using MoonlightNative;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Moonlight.Input
{
    [Flags]
    public enum KeyMods { None = 0, Shift = 1, Ctrl = 2, Alt = 4, Win = 8 }

    // Sends the phone's on-screen keyboard and any real keyboard to the PC.
    public sealed class Keyboard
    {
        // The on-screen keyboard only tells us how a text box changed. Keeping some text in it means Backspace always has something to delete.
        private const string Filler = "................";
        private const int Extended = 0x10, BackKey = 0x08, EnterKey = 0x0D;

        private readonly TextBox box;
        private readonly HashSet<VirtualKey> held = new HashSet<VirtualKey>();
        private string known = Filler;
        private bool refilling;

        public KeyMods Sticky { get; private set; }     // Ctrl, Alt and so on, tapped on the key row, for the next key only
        public event Action StickyChanged;

        public Keyboard(TextBox box)
        {
            this.box = box;
            box.Text = Filler;
            box.TextChanged += OnText;
            box.KeyDown += OnBoxKey;
        }

        public bool IsOpen { get { return box.FocusState != FocusState.Unfocused; } }

        public void Open()
        {
            Refill();
            box.IsEnabled = true;
            box.Focus(FocusState.Programmatic);
            Windows.UI.ViewManagement.InputPane.GetForCurrentView().TryShow();
        }

        public void Close()
        {
            Windows.UI.ViewManagement.InputPane.GetForCurrentView().TryHide();
            box.IsEnabled = false;      // the only sure way to take focus from a text box
            SetSticky(KeyMods.None);
        }

        public void ToggleSticky(KeyMods key) { SetSticky(Sticky ^ key); }
        private void SetSticky(KeyMods keys) { Sticky = keys; StickyChanged?.Invoke(); }

        private static readonly Dictionary<KeyMods, int> modKeys = new Dictionary<KeyMods, int>
        {
            { KeyMods.Ctrl, 0xA2 }, { KeyMods.Alt, 0xA4 }, { KeyMods.Shift, 0xA0 }, { KeyMods.Win, 0x5B }
        };

        // Presses and releases one key, with whatever is held on the key row.
        public void Tap(int key, bool extended = false)
        {
            var mods = Sticky;
            Press(key, mods, extended);
            if (mods != KeyMods.None) SetSticky(KeyMods.None);
        }

        public static void Press(int key, KeyMods mods, bool extended = false)
        {
            int flags = (int)mods | (extended ? Extended : 0);
            foreach (var mod in modKeys) if ((mods & mod.Key) != 0) StreamEngine.Key(mod.Value, true, (int)mods);
            StreamEngine.Key(key, true, flags);
            StreamEngine.Key(key, false, flags);
            foreach (var mod in modKeys) if ((mods & mod.Key) != 0) StreamEngine.Key(mod.Value, false, 0);
        }

        private void OnBoxKey(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter) { Tap(EnterKey); e.Handled = true; }
        }

        private void OnText(object sender, TextChangedEventArgs e)
        {
            if (refilling) { refilling = false; return; }
            string now = box.Text;
            int same = 0;
            while (same < now.Length && same < known.Length && now[same] == known[same]) same++;
            for (int i = known.Length - same; i > 0; i--) Tap(BackKey);
            string typed = now.Substring(same);
            known = now;
            if (typed.Length > 0)
            {
                char c = char.ToUpperInvariant(typed[0]);
                if (Sticky != KeyMods.None && typed.Length == 1 && (c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == ' ')) Tap(c);      // a shortcut such as Ctrl+C
                else StreamEngine.Text(typed);
            }
            if (now.Length < 4 || now.Length > 200) Refill();
        }

        private void Refill()
        {
            known = Filler;
            if (box.Text == Filler) return;
            refilling = true;
            box.Text = Filler;
            box.SelectionStart = Filler.Length;
        }

        // ---- Real keyboards ----

        public void OnHardwareKey(CoreDispatcher sender, AcceleratorKeyEventArgs e)
        {
            if (IsOpen) return;
            var key = e.VirtualKey;
            // Phone and gamepad buttons also arrive as keys. Those are handled elsewhere.
            if (key == VirtualKey.GoBack || key == VirtualKey.None || ((int)key >= 195 && (int)key <= 218)) return;
            bool down = e.EventType == CoreAcceleratorKeyEventType.KeyDown || e.EventType == CoreAcceleratorKeyEventType.SystemKeyDown;
            bool up = e.EventType == CoreAcceleratorKeyEventType.KeyUp || e.EventType == CoreAcceleratorKeyEventType.SystemKeyUp;
            if (!down && !up) return;
            if (down) held.Add(key); else held.Remove(key);
            StreamEngine.Key((int)key, down, HeldMods() | (e.KeyStatus.IsExtendedKey ? Extended : 0));
            e.Handled = true;
        }

        private int HeldMods()
        {
            var mods = KeyMods.None;
            foreach (var key in held)
            {
                switch (key)
                {
                    case VirtualKey.Shift: case VirtualKey.LeftShift: case VirtualKey.RightShift: mods |= KeyMods.Shift; break;
                    case VirtualKey.Control: case VirtualKey.LeftControl: case VirtualKey.RightControl: mods |= KeyMods.Ctrl; break;
                    case VirtualKey.Menu: case VirtualKey.LeftMenu: case VirtualKey.RightMenu: mods |= KeyMods.Alt; break;
                    case VirtualKey.LeftWindows: case VirtualKey.RightWindows: mods |= KeyMods.Win; break;
                }
            }
            return (int)mods;
        }

        public void Release()
        {
            foreach (var key in held) StreamEngine.Key((int)key, false, 0);
            held.Clear();
        }
    }
}
