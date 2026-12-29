using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Moonlight.Core;
using Moonlight.Input;
using MoonlightNative;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI.Xaml.Controls;

namespace Moonlight
{
    // Test builds only. Plays fingers on the touch controls during a stream from the mock PC, then checks what the
    // PC received. Runs when a file called "selftest" is in the app's local folder.
    internal static class SelfTest
    {
        private static readonly string folder = ApplicationData.Current.LocalFolder.Path;
        private static int passed, failed;

        public static async void RunIfAsked(PadSurface pad, PointerSurface pointer, Pages.PadEditor editor, TextBox box, Keyboard keyboard, Action<TouchMode> mode)
        {
            string flag = Path.Combine(folder, "selftest");
            if (!File.Exists(flag)) return;
            File.Delete(flag);
            passed = failed = 0;
            await Task.Delay(2500);
            var first = StreamEngine.GetStats();
            await Task.Delay(4000);
            var stats = StreamEngine.GetStats();
            double fps = (stats.Frames - first.Frames) / 4.0;
            Result("video arrives at 60 fps (" + fps.ToString("0.0") + ")", fps > 57 && fps < 63);
            Result("no frames skipped (" + stats.DroppedFrames + ") or lost (" + stats.LostPackets + ")", stats.DroppedFrames <= 1 && stats.LostPackets == 0);
            Result("frames arrive just in time (" + stats.VideoLeadMs + " ms early)", Math.Abs(stats.VideoLeadMs - Settings.SmoothingMs) <= 8);
            int packets = stats.AudioPlayed - first.AudioPlayed, gaps = stats.AudioGaps - first.AudioGaps;
            Result("sound plays without gaps (" + packets + " packets, " + gaps + " gaps, " + stats.AudioQueuedMs + " ms behind)", packets > 750 && gaps <= 1 && stats.AudioQueuedMs <= 60);

            pad.Layout = Layouts.Presets[0].Copy("test");
            mode(TouchMode.Controller);
            await Task.Delay(200);
            Func<PadPart, Point> on = part => new Point(pad.Layout[part].X * pad.ActualWidth, pad.Layout[part].Y * pad.ActualHeight);
            Func<Point, double, double, Point> by = (p, x, y) => new Point(p.X + x, p.Y + y);

            await Expect("A presses and lets go", () => { pad.FingerDown(1, on(PadPart.A)); pad.FingerUp(1); }, "buttons 1000", "buttons 0000");
            await Expect("rolling from A to B", () => { pad.FingerDown(1, on(PadPart.A)); pad.FingerMove(1, on(PadPart.B)); pad.FingerUp(1); }, "buttons 1000", "buttons 2000", "buttons 0000");
            await Expect("three fingers at once", () =>
            {
                pad.FingerDown(1, on(PadPart.LB)); pad.FingerDown(2, on(PadPart.X)); pad.FingerDown(3, on(PadPart.RT));
                pad.FingerUp(1); pad.FingerUp(2); pad.FingerUp(3);
            }, "buttons 0100", "buttons 4100 lt 0 rt 255", "buttons 0000 lt 0 rt 0");
            var stick = on(PadPart.LeftStick);
            await Expect("left stick pushed right", () => { pad.FingerDown(1, stick); pad.FingerMove(1, by(stick, 200, 0)); }, "left 32767,0");
            await Expect("then up", () => pad.FingerMove(1, by(stick, 0, -200)), "left 0,32767");
            await Expect("and let go", () => pad.FingerUp(1), "left 0,0");
            await Expect("d-pad diagonal", () => { pad.FingerDown(1, by(on(PadPart.DPad), 30, -30)); pad.FingerUp(1); }, "buttons 0009", "buttons 0000");
            var open = new Point(pad.ActualWidth * 0.5, pad.ActualHeight * 0.45);
            await Expect("dragging the open area looks around", () => { pad.FingerDown(1, open); pad.FingerMove(1, by(open, 500, 0)); }, "right 32767,0");
            await Expect("and stops", () => pad.FingerUp(1), "right 0,0");
            pad.Layout.AnalogTriggers = true;
            await Expect("trigger squeezed part way", () => pad.FingerDown(1, on(PadPart.LT)), "lt 159");
            await Expect("and let go of", () => pad.FingerUp(1), "lt 0");
            pad.Layout.AnalogTriggers = false;

            // Editing a built-in layout has to leave it alone and save the change as the user's own.
            var preset = Layouts.Presets[1];
            double before = preset[PadPart.A].X;
            int own = Layouts.Custom.Count;
            editor.Begin(pad, preset, "selftest");
            pad.UpdateLayout();
            var a = on(PadPart.A);
            pad.FingerDown(1, a); pad.FingerMove(1, by(a, -61, -43)); pad.FingerUp(1);
            var mine = pad.Layout;
            Result("editing copies a built-in layout", Layouts.Custom.Count == own + 1 && mine != preset && preset[PadPart.A].X == before && Math.Abs(mine[PadPart.A].X - (a.X - 61) / pad.ActualWidth) < 0.02);
            editor.Finish();
            Result("the game remembers its layout", Layouts.For("selftest") == mine);
            var again = PadLayout.FromJson(Windows.Data.Json.JsonObject.Parse(mine.ToJson().Stringify()));
            Result("layouts survive saving", again.Name == mine.Name && again[PadPart.A].X == mine[PadPart.A].X && again[PadPart.RightStick].Hidden && again.Opacity == mine.Opacity);
            Layouts.Custom.Remove(mine);
            Settings.SetLayoutFor("selftest", "");

            mode(TouchMode.Trackpad);
            await Task.Delay(200);
            var m = new Point(pointer.ActualWidth / 2, pointer.ActualHeight / 2);
            await Expect("trackpad tap clicks", () => { pointer.FingerDown(1, m, 0.5f); pointer.FingerUp(1, m); }, "button 1 down", "button 1 up");
            await Task.Delay(400);
            await Expect("two-finger tap right-clicks", () =>
            {
                pointer.FingerDown(1, m, 0.5f); pointer.FingerDown(2, by(m, 80, 0), 0.5f); pointer.FingerUp(1, m); pointer.FingerUp(2, by(m, 80, 0));
            }, "button 3 down", "button 3 up");
            await Expect("trackpad moves the mouse", () =>
            {
                pointer.FingerDown(1, m, 0.5f);
                for (int i = 1; i <= 6; i++) pointer.FingerMove(1, by(m, i * 10, 0), 0.5f);
                pointer.FingerUp(1, by(m, 60, 0));
            }, "mouse by ");
            await Expect("two fingers scroll", () =>
            {
                var n = by(m, 80, 0);
                pointer.FingerDown(1, m, 0.5f); pointer.FingerDown(2, n, 0.5f);
                for (int i = 1; i <= 6; i++) { pointer.FingerMove(1, by(m, 0, i * 12), 0.5f); pointer.FingerMove(2, by(n, 0, i * 12), 0.5f); }
                pointer.FingerUp(1, m); pointer.FingerUp(2, n);
            }, "scroll ");
            await Expect("tap then drag holds the button", () =>
            {
                pointer.FingerDown(1, m, 0.5f); pointer.FingerUp(1, m);
                pointer.FingerDown(1, m, 0.5f); pointer.FingerMove(1, by(m, 20, 0), 0.5f); pointer.FingerMove(1, by(m, 60, 0), 0.5f); pointer.FingerUp(1, m);
            }, "button 1 down", "button 1 up", "button 1 down", "mouse by ", "button 1 up");
            {
                var n = by(m, 60, 0);
                pointer.FingerDown(1, m, 0.5f); pointer.FingerDown(2, n, 0.5f);
                for (int i = 1; i <= 10; i++) { pointer.FingerMove(1, by(m, -i * 8, 0), 0.5f); pointer.FingerMove(2, by(n, i * 8, 0), 0.5f); }
                pointer.FingerUp(1, m); pointer.FingerUp(2, n);
                Result("pinch zooms in (" + pointer.View.ScaleX.ToString("0.0") + "x)", pointer.View.ScaleX > 1.8);
                await Expect("zoomed in, the pointer is placed exactly", () => { pointer.FingerDown(1, m, 0.5f); pointer.FingerMove(1, by(m, 20, 0), 0.5f); pointer.FingerMove(1, by(m, 60, 0), 0.5f); pointer.FingerUp(1, m); }, "mouse at ");
                pointer.ResetZoom();
            }

            mode(TouchMode.Touch);
            await Task.Delay(200);
            await Expect("touch goes straight to the PC", () => { pointer.FingerDown(1, m, 0.5f); pointer.FingerUp(1, m); }, "input 55000002", "input 55000002");

            keyboard.Open();
            await Task.Delay(300);
            await Expect("typing", () => box.Text += "hi", "text hi");
            await Expect("backspace", () => box.Text = box.Text.Substring(0, box.Text.Length - 1), "key down 08", "key up 08");
            keyboard.ToggleSticky(KeyMods.Ctrl);
            await Expect("ctrl then c", () => box.Text += "c", "key down a2 mods 2", "key down 43 mods 2", "key up 43 mods 2", "key up a2");
            keyboard.Close();

            await Expect("switching to monitor 2", () => Stream.Session.Current.ShowMonitor(2), "key down a2", "key down a4", "key down a0", "key down 71 mods 7", "key up 71", "key up a0 mods 0");
            Result("the monitor is remembered", Settings.MonitorOf(Stream.Session.Current.Pc) == 2);
            Settings.SetMonitorOf(Stream.Session.Current.Pc, 0);

            int serial = StreamEngine.GetStats().KeyFrames;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            byte[] frame = await Task.Run(() => StreamEngine.GrabFrame(500));
            Result("the PC sends a fresh frame to keep (" + frame.Length / 1024 + " KB in " + watch.ElapsedMilliseconds + " ms)", frame.Length > 1000 && StreamEngine.GetStats().KeyFrames > serial);
            bool hevc = StreamEngine.GetStats().UsingHevc;
            watch.Restart();
            byte[] pixels = await Task.Run(() => Snapshot.Decode(frame, hevc, Settings.Width, Settings.Height, 640, 360));
            // The test video's colour bars: red on the left, yellow, then blue, then cyan on the right.
            // Shapes move across them, so each bar's colour is the one most of its points have.
            Func<int, string> bar = x => pixels.Length == 0 ? "none" : Enumerable.Range(0, 17).Select(n => ((n * 20 + 10) * 640 + x) * 4)
                .Select(i => (pixels[i + 2] > 128 ? "R" : "-") + (pixels[i + 1] > 128 ? "G" : "-") + (pixels[i] > 128 ? "B" : "-")).GroupBy(c => c).OrderByDescending(g => g.Count()).First().Key;
            string bars = bar(50) + " " + bar(260) + " " + bar(375) + " " + bar(620);
            Result("and it turns into the right picture (" + (hevc ? "HEVC" : "H.264") + ", " + bars + ", " + watch.ElapsedMilliseconds + " ms)", bars == "R-- RG- --B -GB");

            stats = StreamEngine.GetStats();
            Result("still in time at the end (" + stats.VideoLeadMs + " ms early, " + stats.DroppedFrames + " skipped)", Math.Abs(stats.VideoLeadMs - Settings.SmoothingMs) <= 8 && stats.DroppedFrames <= 1);
            mode(TouchMode.Controller);
            Write(failed == 0 ? "ALL " + passed + " PASSED" : failed + " FAILED, " + passed + " passed");
        }

        // Does something, then checks that these lines reached the PC in this order.
        private static async Task Expect(string name, Action action, params string[] lines)
        {
            string mark = "-- " + name;
            MockHost.Note(mark);
            // One step at a time, because the core merges input that arrives faster than it can send.
            action();
            await Task.Delay(350);
            var log = File.ReadAllLines(Path.Combine(folder, "mock.log")).ToList();
            var got = log.Skip(log.LastIndexOf(mark) + 1).ToList();
            int at = 0;
            foreach (var line in got) if (at < lines.Length && line.Contains(lines[at])) at++;
            Result(name + (at == lines.Length ? "" : "   wanted [" + string.Join(" | ", lines) + "] got [" + string.Join(" | ", got) + "]"), at == lines.Length);
        }

        private static void Result(string name, bool ok) { if (ok) passed++; else failed++; Write((ok ? "ok    " : "FAIL  ") + name); }
        private static void Write(string line) { File.AppendAllText(Path.Combine(folder, "selftest.log"), line + "\r\n"); }
    }
}
