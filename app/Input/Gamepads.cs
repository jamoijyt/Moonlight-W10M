using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Moonlight.Core;
using Windows.Gaming.Input;

namespace Moonlight.Input
{
    // Real controllers, over Bluetooth or USB. Also decides what rumble does.
    public static class Gamepads
    {
        private const double Dead = 0.1;
        private static readonly Gamepad[] slots = new Gamepad[4];
        private static readonly object gate = new object();
        private static CancellationTokenSource polling;
        private static Timer buzz;

        public static event Action Changed;     // raised on any thread

#if MOCK
        public static bool AnyConnected { get { return false; } }      // whatever is plugged into the PC mustn't affect the tests
#else
        public static bool AnyConnected { get { return Gamepad.Gamepads.Count > 0; } }
#endif

        static Gamepads()
        {
            Gamepad.GamepadAdded += (s, pad) => { if (!AnyConnected) return; lock (gate) Add(pad); Changed?.Invoke(); };
            Gamepad.GamepadRemoved += (s, pad) =>
            {
                lock (gate)
                    for (int i = 0; i < slots.Length; i++)
                        if (slots[i] == pad) { slots[i] = null; if (polling != null) Mixer.RemovePad(i); }
                Changed?.Invoke();
            };
        }

        private static void Add(Gamepad pad)
        {
            if (Array.IndexOf(slots, pad) >= 0) return;
            int free = Array.IndexOf(slots, null);
            if (free >= 0) slots[free] = pad;
        }

        public static void Start()
        {
            Stop();
            if (AnyConnected) lock (gate) foreach (var pad in Gamepad.Gamepads) Add(pad);
            var cancel = polling = new CancellationTokenSource();
            Task.Factory.StartNew(() => Poll(cancel.Token), cancel.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public static void Stop()
        {
            polling?.Cancel();
            polling = null;
            Rumble(0, 0, 0);
        }

        private static void Poll(CancellationToken cancel)
        {
            while (!cancel.IsCancellationRequested)
            {
                bool any = false;
                lock (gate)
                    for (int i = 0; i < slots.Length; i++)
                        if (slots[i] != null) { any = true; Mixer.SetPad(i, Read(slots[i])); }
                cancel.WaitHandle.WaitOne(any ? 6 : 250);
            }
        }

        private static PadState Read(Gamepad pad)
        {
            var r = pad.GetCurrentReading();
            var state = new PadState { LT = r.LeftTrigger, RT = r.RightTrigger };
            Stick(r.LeftThumbstickX, r.LeftThumbstickY, out state.LX, out state.LY);
            Stick(r.RightThumbstickX, r.RightThumbstickY, out state.RX, out state.RY);
            Action<GamepadButtons, PadButtons> map = (from, to) => { if ((r.Buttons & from) != 0) state.Buttons |= to; };
            map(GamepadButtons.A, PadButtons.A); map(GamepadButtons.B, PadButtons.B); map(GamepadButtons.X, PadButtons.X); map(GamepadButtons.Y, PadButtons.Y);
            map(GamepadButtons.DPadUp, PadButtons.Up); map(GamepadButtons.DPadDown, PadButtons.Down); map(GamepadButtons.DPadLeft, PadButtons.Left); map(GamepadButtons.DPadRight, PadButtons.Right);
            map(GamepadButtons.LeftShoulder, PadButtons.LB); map(GamepadButtons.RightShoulder, PadButtons.RB);
            map(GamepadButtons.LeftThumbstick, PadButtons.L3); map(GamepadButtons.RightThumbstick, PadButtons.R3);
            map(GamepadButtons.Menu, PadButtons.Start); map(GamepadButtons.View, PadButtons.Back);
            return state;
        }

        private static void Stick(double x, double y, out double outX, out double outY)
        {
            double size = Math.Sqrt(x * x + y * y);
            double scale = size < Dead ? 0 : Math.Min(1, (size - Dead) / (1 - Dead)) / size;
            outX = x * scale; outY = y * scale;
        }

        // Rumble goes to the controller if there is one, otherwise the phone itself buzzes.
        public static void Rumble(int slot, int low, int high)
        {
            Gamepad pad;
            lock (gate) pad = slot >= 0 && slot < slots.Length ? slots[slot] : null;
            if (pad != null)
            {
                pad.Vibration = Settings.Rumble ? new GamepadVibration { LeftMotor = low / 65535.0, RightMotor = high / 65535.0 } : new GamepadVibration();
                return;
            }
            if (slot != 0) return;
            buzz?.Dispose();
            buzz = null;
            // A phone's motor is only on or off, so faint rumble is left out rather than buzzing constantly.
            if (!Settings.Rumble || Math.Max(low, high) < 14000) { Phone.StopVibrating(); return; }
            buzz = new Timer(_ => Phone.Vibrate(400), null, 0, 350);
        }
    }
}
