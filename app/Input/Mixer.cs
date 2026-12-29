using System;
using MoonlightNative;

namespace Moonlight.Input
{
    [Flags]
    public enum PadButtons
    {
        None = 0, Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008, Start = 0x0010, Back = 0x0020, L3 = 0x0040, R3 = 0x0080,
        LB = 0x0100, RB = 0x0200, Guide = 0x0400, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000
    }

    public struct PadState
    {
        public PadButtons Buttons;
        public double LT, RT;           // 0 to 1
        public double LX, LY, RX, RY;   // -1 to 1, up is positive

        public bool Same(PadState o)
        {
            return Buttons == o.Buttons && LT == o.LT && RT == o.RT && LX == o.LX && LY == o.LY && RX == o.RX && RY == o.RY;
        }
    }

    // Combines the on-screen controller, gyro and real gamepads, and tells the PC whenever the result changes.
    // The on-screen controller and the first gamepad are the same player.
    public static class Mixer
    {
        private const int Slots = 4;
        private static readonly object gate = new object();
        private static readonly PadState[] pads = new PadState[Slots], sent = new PadState[Slots];
        private static PadState touch;
        private static double gyroX, gyroY;
        private static int mask;

        public static void Reset()
        {
            lock (gate)
            {
                Array.Clear(pads, 0, Slots);
                Array.Clear(sent, 0, Slots);
                touch = new PadState();
                gyroX = gyroY = 0;
                mask = 0;
            }
        }

        public static void SetTouch(PadState state) { lock (gate) { touch = state; Connect(0, true); Send(0); } }
        public static void SetGyro(double x, double y) { lock (gate) { gyroX = x; gyroY = y; if ((mask & 1) != 0) Send(0); } }
        public static void SetPad(int slot, PadState state) { lock (gate) { pads[slot] = state; Connect(slot, true); Send(slot); } }

        public static void RemovePad(int slot)
        {
            lock (gate)
            {
                pads[slot] = new PadState();
                if (slot == 0) { Send(0); return; }     // the on-screen controller may still be using it
                if ((mask & (1 << slot)) == 0) return;
                mask &= ~(1 << slot);
                sent[slot] = new PadState();
                StreamEngine.Controller(slot, mask, 0, 0, 0, 0, 0, 0, 0);
            }
        }

        private static void Connect(int slot, bool rumble)
        {
            if ((mask & (1 << slot)) != 0) return;
            mask |= 1 << slot;
            StreamEngine.ControllerArrived(slot, mask, rumble);
        }

        private static void Send(int slot)
        {
            var state = pads[slot];
            if (slot == 0)
            {
                state.Buttons |= touch.Buttons;
                state.LT = Math.Max(state.LT, touch.LT);
                state.RT = Math.Max(state.RT, touch.RT);
                state.LX = Limit(state.LX + touch.LX);
                state.LY = Limit(state.LY + touch.LY);
                state.RX = Limit(state.RX + touch.RX + gyroX);
                state.RY = Limit(state.RY + touch.RY + gyroY);
            }
            if (state.Same(sent[slot])) return;
            sent[slot] = state;
            StreamEngine.Controller(slot, mask, (int)state.Buttons, (int)(state.LT * 255), (int)(state.RT * 255),
                (int)(state.LX * 32767), (int)(state.LY * 32767), (int)(state.RX * 32767), (int)(state.RY * 32767));
        }

        private static double Limit(double v) { return Math.Max(-1, Math.Min(1, v)); }
    }
}
