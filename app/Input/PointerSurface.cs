using System;
using System.Collections.Generic;
using System.Linq;
using Moonlight.Core;
using MoonlightNative;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Moonlight.Input
{
    // Controls the PC's desktop: real touch, a trackpad, or a mouse plugged into the phone.
    // Trackpad: tap = click, two-finger tap = right click, three-finger tap = keyboard,
    // tap then drag = drag, two fingers = scroll, pinch = zoom.
    public sealed class PointerSurface : Grid
    {
        private enum Two { Undecided, Scroll, Zoom }

        private sealed class Finger { public Point Start, Last; }

        private readonly Dictionary<uint, Finger> fingers = new Dictionary<uint, Finger>();
        private readonly HashSet<uint> hostTouches = new HashSet<uint>();
        private DateTime began, lastTap;
        private int most;               // most fingers down at once during this gesture
        private bool moved, dragging, absoluteDown;
        private Two two;
        private double gap, restX, restY, scrollX, scrollY;
        private Point middle, cursor;   // cursor is in video coordinates, 0 to 1
        private int mouseButtons;

        public event Action KeyboardWanted;

        public TouchMode Mode { get; set; }
        public double Aspect = 16.0 / 9;
        public CompositeTransform View { get; } = new CompositeTransform();     // apply this to the picture

        public PointerSurface()
        {
            Background = new SolidColorBrush(Colors.Transparent);
            ManipulationMode = ManipulationModes.None;
            PointerPressed += OnDown;
            PointerMoved += OnMove;
            PointerReleased += OnUp;
            PointerCanceled += OnUp;
            PointerCaptureLost += OnUp;
            PointerWheelChanged += (s, e) =>
            {
                var p = e.GetCurrentPoint(this).Properties;
                if (p.IsHorizontalMouseWheel) StreamEngine.ScrollSideways(p.MouseWheelDelta); else StreamEngine.Scroll(p.MouseWheelDelta);
                e.Handled = true;
            };
            SizeChanged += (s, e) => KeepInside();
        }

        // Where the picture is, before zooming.
        private Rect Picture
        {
            get
            {
                double w = ActualWidth, h = ActualHeight;
                if (w <= 0 || h <= 0) return new Rect(0, 0, 1, 1);
                if (Settings.Fit == PictureFit.Stretch) return new Rect(0, 0, w, h);
                bool byWidth = (w / h < Aspect) == (Settings.Fit == PictureFit.Fit);
                double pw = byWidth ? w : h * Aspect, ph = byWidth ? w / Aspect : h;
                return new Rect((w - pw) / 2, (h - ph) / 2, pw, ph);
            }
        }

        private Point ToVideo(Point at)
        {
            var picture = Picture;
            double x = ((at.X - View.TranslateX) / View.ScaleX - picture.X) / picture.Width;
            double y = ((at.Y - View.TranslateY) / View.ScaleY - picture.Y) / picture.Height;
            return new Point(Math.Max(0, Math.Min(1, x)), Math.Max(0, Math.Min(1, y)));
        }

        private static void PointAt(Point video) { StreamEngine.MousePosition((int)(video.X * 16000), (int)(video.Y * 16000), 16000, 16000); }

        private void OnDown(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            e.Handled = true;
            CapturePointer(e.Pointer);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) Mouse(point);
            else FingerDown(e.Pointer.PointerId, point.Position, Pressure(point));
        }

        private void OnMove(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            e.Handled = true;
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) Mouse(point);
            else FingerMove(e.Pointer.PointerId, point.Position, Pressure(point));
        }

        private void OnUp(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) Mouse(point);
            else FingerUp(e.Pointer.PointerId, point.Position);
        }

        // The rest works on plain finger numbers and positions, which lets the self-test play fingers too.
        internal void FingerDown(uint id, Point at, float pressure)
        {
            if (Mode == TouchMode.Touch) { TouchDown(id, at, pressure); return; }
            if (fingers.Count == 0)
            {
                began = DateTime.UtcNow;
                most = 0; moved = false; two = Two.Undecided;
                if ((began - lastTap).TotalMilliseconds < 260) { dragging = true; StreamEngine.MouseButton(1, true); }
            }
            fingers[id] = new Finger { Start = at, Last = at };
            most = Math.Max(most, fingers.Count);
            if (fingers.Count == 2) { gap = Gap(); middle = Middle(); }
        }

        internal void FingerMove(uint id, Point at, float pressure)
        {
            if (Mode == TouchMode.Touch) { TouchMove(id, at, pressure); return; }
            Finger finger;
            if (!fingers.TryGetValue(id, out finger)) return;
            double dx = at.X - finger.Last.X, dy = at.Y - finger.Last.Y;
            if (!moved && Distance(at, finger.Start) < 8) return;
            finger.Last = at;
            if (!moved) { moved = true; if (fingers.Count == 2) { gap = Gap(); middle = Middle(); } return; }
            if (fingers.Count == 1 && most == 1) MoveCursor(dx, dy);
            else if (fingers.Count == 2) TwoFingers();
        }

        internal void FingerUp(uint id, Point at)
        {
            if (TouchUp(id, at)) return;
            if (!fingers.Remove(id) || fingers.Count > 0) return;
            bool quick = (DateTime.UtcNow - began).TotalMilliseconds < 300 && !moved;
            if (dragging)
            {
                dragging = false;
                StreamEngine.MouseButton(1, false);      // without movement, this was the second half of a double-click
                lastTap = default(DateTime);
            }
            else if (quick && most == 1) { Click(1); lastTap = DateTime.UtcNow; }
            else if (quick && most == 2) Click(3);
            else if (quick && most == 3) KeyboardWanted?.Invoke();
        }

        private static void Click(int button)
        {
            Phone.Tick();
            StreamEngine.MouseButton(button, true);
            StreamEngine.MouseButton(button, false);
        }

        // ---- Trackpad ----

        private void MoveCursor(double dx, double dy)
        {
            double speed = Settings.PointerSpeed;
            // Slow movements stay precise and fast ones cover the whole screen.
            double boost = Math.Min(2.6, 0.7 + Math.Sqrt(dx * dx + dy * dy) * 0.09);
            dx *= speed * boost; dy *= speed * boost;
            if (View.ScaleX > 1.01)
            {
                // Zoomed in, the picture has to follow the pointer, so this keeps track of where it is.
                var picture = Picture;
                cursor.X = Math.Max(0, Math.Min(1, cursor.X + dx / picture.Width / View.ScaleX));
                cursor.Y = Math.Max(0, Math.Min(1, cursor.Y + dy / picture.Height / View.ScaleY));
                PointAt(cursor);
                double x = (picture.X + cursor.X * picture.Width) * View.ScaleX + View.TranslateX, y = (picture.Y + cursor.Y * picture.Height) * View.ScaleY + View.TranslateY;
                double edgeX = ActualWidth * 0.22, edgeY = ActualHeight * 0.22;
                if (x < edgeX) View.TranslateX += edgeX - x; else if (x > ActualWidth - edgeX) View.TranslateX -= x - (ActualWidth - edgeX);
                if (y < edgeY) View.TranslateY += edgeY - y; else if (y > ActualHeight - edgeY) View.TranslateY -= y - (ActualHeight - edgeY);
                KeepInside();
                return;
            }
            restX += dx; restY += dy;
            int sendX = (int)restX, sendY = (int)restY;
            restX -= sendX; restY -= sendY;
            if (sendX != 0 || sendY != 0) StreamEngine.MouseMove(sendX, sendY);
        }

        private void TwoFingers()
        {
            double newGap = Gap();
            var newMiddle = Middle();
            if (two == Two.Undecided)
            {
                if (Math.Abs(newGap - gap) > 26) { two = Two.Zoom; gap = newGap; middle = newMiddle; }
                else if (Distance(newMiddle, middle) > 12) two = Two.Scroll;
                else return;
            }
            if (two == Two.Zoom) ZoomBy(newGap / Math.Max(1, gap), newMiddle);
            else
            {
                scrollY += (newMiddle.Y - middle.Y) * 5;
                scrollX -= (newMiddle.X - middle.X) * 5;
                int y = (int)(scrollY / 10) * 10, x = (int)(scrollX / 10) * 10;
                if (y != 0) { StreamEngine.Scroll(y); scrollY -= y; }
                if (x != 0) { StreamEngine.ScrollSideways(x); scrollX -= x; }
            }
            gap = newGap;
            middle = newMiddle;
        }

        private void ZoomBy(double amount, Point around)
        {
            double old = View.ScaleX, scale = Math.Max(1, Math.Min(5, old * amount));
            View.TranslateX = around.X - (around.X - View.TranslateX) * scale / old + (around.X - middle.X);
            View.TranslateY = around.Y - (around.Y - View.TranslateY) * scale / old + (around.Y - middle.Y);
            View.ScaleX = View.ScaleY = scale;
            KeepInside();
            cursor = ToVideo(new Point(ActualWidth / 2, ActualHeight / 2));
        }

        public void ResetZoom()
        {
            View.ScaleX = View.ScaleY = 1;
            View.TranslateX = View.TranslateY = 0;
        }

        private void KeepInside()
        {
            double w = ActualWidth, h = ActualHeight, s = View.ScaleX;
            View.TranslateX = Math.Max(w - w * s, Math.Min(0, View.TranslateX));
            View.TranslateY = Math.Max(h - h * s, Math.Min(0, View.TranslateY));
        }

        // ---- Touch: passed straight through if the PC understands it, otherwise as a mouse that jumps to your finger ----

        private void TouchDown(uint id, Point where, float pressure)
        {
            var at = ToVideo(where);
            if (StreamEngine.SupportsTouch()) { hostTouches.Add(id); StreamEngine.Touch(1, id, (float)at.X, (float)at.Y, pressure); return; }
            if (absoluteDown) return;
            absoluteDown = true;
            hostTouches.Add(id);
            PointAt(at);
            StreamEngine.MouseButton(1, true);
        }

        private void TouchMove(uint id, Point where, float pressure)
        {
            if (!hostTouches.Contains(id)) return;
            var at = ToVideo(where);
            if (absoluteDown) PointAt(at); else StreamEngine.Touch(3, id, (float)at.X, (float)at.Y, pressure);
        }

        private bool TouchUp(uint id, Point where)
        {
            if (!hostTouches.Remove(id)) return false;
            var at = ToVideo(where);
            if (absoluteDown) { absoluteDown = false; PointAt(at); StreamEngine.MouseButton(1, false); }
            else StreamEngine.Touch(2, id, (float)at.X, (float)at.Y, 0);
            return true;
        }

        private static float Pressure(PointerPoint point) { return point.Properties.Pressure > 0 ? point.Properties.Pressure : 0.5f; }

        // ---- A real mouse ----

        private void Mouse(PointerPoint point)
        {
            PointAt(ToVideo(point.Position));
            var p = point.Properties;
            int now = (p.IsLeftButtonPressed ? 1 : 0) | (p.IsMiddleButtonPressed ? 2 : 0) | (p.IsRightButtonPressed ? 4 : 0) | (p.IsXButton1Pressed ? 8 : 0) | (p.IsXButton2Pressed ? 16 : 0);
            for (int i = 0; i < 5; i++)
                if (((now ^ mouseButtons) & (1 << i)) != 0) StreamEngine.MouseButton(i + 1, (now & (1 << i)) != 0);
            mouseButtons = now;
        }

        // Lets go of everything, for when the mode changes or the stream ends.
        public void Release()
        {
            if (dragging || absoluteDown) StreamEngine.MouseButton(1, false);
            foreach (var id in hostTouches.ToList()) if (!absoluteDown) StreamEngine.Touch(2, id, 0, 0, 0);
            dragging = absoluteDown = false;
            hostTouches.Clear();
            fingers.Clear();
            ReleasePointerCaptures();
        }

        private static double Distance(Point a, Point b) { return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)); }

        private double Gap()
        {
            var all = fingers.Values.ToArray();
            return all.Length < 2 ? 0 : Distance(all[0].Last, all[1].Last);
        }

        private Point Middle()
        {
            var all = fingers.Values.ToArray();
            return all.Length == 0 ? new Point() : new Point(all.Average(f => f.Last.X), all.Average(f => f.Last.Y));
        }
    }
}
