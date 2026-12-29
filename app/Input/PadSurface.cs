using System;
using System.Collections.Generic;
using System.Linq;
using Moonlight.Controls;
using Moonlight.Core;
using MoonlightNative;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace Moonlight.Input
{
    // The on-screen controller. One surface takes every touch and works out which control each finger is on,
    // so any number of buttons can be held while thumbs slide between them.
    public sealed class PadSurface : Canvas
    {
        private sealed class Piece
        {
            public PadControl Control;
            public Grid View;
            public Shape Face;
            public FrameworkElement Knob;       // the moving part of a stick
            public Shape Fill;                  // how far an analog trigger is squeezed
            public Shape[] Arms;                // D-pad directions
            public double Width, Height;        // on screen, in pixels
            public ScaleTransform Scale = new ScaleTransform();
            public Point Centre;                // where a floating stick is centred right now
            public bool Down;
            public DateTime LastTap;
        }

        private sealed class Finger
        {
            public Piece Piece;                 // null means the open area between the controls
            public Point Start, Last;
        }

        private static readonly PadPart[] faceButtons = { PadPart.A, PadPart.B, PadPart.X, PadPart.Y };
        private readonly List<Piece> pieces = new List<Piece>();
        private readonly Dictionary<uint, Finger> fingers = new Dictionary<uint, Finger>();
        private PadLayout layout;
        private PadState state;
        private Piece selected;
        private Point grab;
        private Rectangle outline;
        private bool editing;
        private double mouseX, mouseY;

        public event Action<PadControl> Selected;       // editing: a control was picked, or null
        public event Action Moved;                      // editing: something changed place
        public event Action<bool> GyroHeld;             // the gyro button was pressed or let go

        public PadSurface()
        {
            Background = new SolidColorBrush(Colors.Transparent);
            ManipulationMode = ManipulationModes.None;
            SizeChanged += (s, e) => Place();
            PointerPressed += OnDown;
            PointerMoved += OnMove;
            PointerReleased += OnUp;
            PointerCanceled += OnUp;
            PointerCaptureLost += OnUp;
        }

        public bool IsAiming { get; private set; }      // left trigger held, for "gyro while aiming"

        public PadLayout Layout
        {
            get { return layout; }
            set { layout = value; Build(); }
        }

        // Switches to an identical copy of the current layout without interrupting a drag.
        public void Adopt(PadLayout copy)
        {
            layout = copy;
            foreach (var piece in pieces) piece.Control = copy[piece.Control.Part];
            Place();
        }

        public bool Editing
        {
            get { return editing; }
            set { editing = value; Release(); Select(null); Build(); }
        }

        // ---- Drawing ----

        private static Size SizeOf(PadPart part)
        {
            switch (part)
            {
                case PadPart.LeftStick: case PadPart.RightStick: return new Size(124, 124);
                case PadPart.DPad: return new Size(128, 128);
                case PadPart.LT: case PadPart.RT: return new Size(72, 58);
                case PadPart.LB: case PadPart.RB: return new Size(76, 42);
                case PadPart.Start: case PadPart.Back: case PadPart.Guide: return new Size(38, 38);
                case PadPart.L3: case PadPart.R3: case PadPart.Gyro: return new Size(46, 46);
                default: return new Size(58, 58);
            }
        }

        private static Color? ColourOf(PadPart part)
        {
            switch (part)
            {
                case PadPart.A: return Color.FromArgb(255, 0x8A, 0xE6, 0x5C);
                case PadPart.B: return Color.FromArgb(255, 0xFF, 0x6B, 0x62);
                case PadPart.X: return Color.FromArgb(255, 0x62, 0xBE, 0xFF);
                case PadPart.Y: return Color.FromArgb(255, 0xFF, 0xD2, 0x4A);
                default: return null;
            }
        }

        private static string LabelOf(PadPart part)
        {
            switch (part)
            {
                case PadPart.Start: return "\uE700";
                case PadPart.Back: return "\uE7C4";
                case PadPart.Guide: return "\uE7FC";
                case PadPart.Gyro: return "\uE7AD";
                default: return part.ToString();
            }
        }

        private void Build()
        {
            Children.Clear();
            pieces.Clear();
            outline = null;
            if (layout == null) return;
            foreach (var control in layout.Controls)
            {
                if (control.Hidden && !editing) continue;
                var piece = new Piece { Control = control };
                piece.View = new Grid { IsHitTestVisible = false, RenderTransform = piece.Scale, RenderTransformOrigin = new Point(0.5, 0.5) };
                Draw(piece);
                pieces.Add(piece);
                Children.Add(piece.View);
            }
            Place();
        }

        private void Draw(Piece piece)
        {
            var part = piece.Control.Part;
            var white = new SolidColorBrush(Colors.White);
            var rim = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255));
            // Dark glass, lit from the top, so controls stay visible over both bright and dark games.
            Func<Brush> glass = () => new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xE0, 0x50, 0x50, 0x50), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xE8, 0x18, 0x18, 0x18), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(0xF0, 0x06, 0x06, 0x06), Offset = 1 }
                }
            };
            var view = piece.View;

            if (part == PadPart.LeftStick || part == PadPart.RightStick)
            {
                view.Children.Add(piece.Face = new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0x58, 0, 0, 0)), Stroke = rim, StrokeThickness = 2 });
                var knob = new Grid { Width = 62, Height = 62, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform() };
                knob.Children.Add(new Ellipse { Fill = glass(), Stroke = white, StrokeThickness = 2 });
                knob.Children.Add(new Ellipse { Margin = new Thickness(11), Stroke = new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)), StrokeThickness = 1.5 });
                view.Children.Add(piece.Knob = knob);
                return;
            }

            if (part == PadPart.DPad)
            {
                view.Children.Add(piece.Face = new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0x48, 0, 0, 0)), Stroke = new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)), StrokeThickness = 1.5 });
                piece.Arms = new Shape[4];      // up, down, left, right
                for (int i = 0; i < 4; i++)
                {
                    bool upright = i < 2;
                    var arm = new Rectangle
                    {
                        Width = upright ? 38 : 48, Height = upright ? 48 : 38, RadiusX = 5, RadiusY = 5, Fill = glass(), Stroke = rim, StrokeThickness = 1.5,
                        HorizontalAlignment = i == 2 ? HorizontalAlignment.Left : i == 3 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                        VerticalAlignment = i == 0 ? VerticalAlignment.Top : i == 1 ? VerticalAlignment.Bottom : VerticalAlignment.Center,
                        Margin = new Thickness(9)
                    };
                    view.Children.Add(piece.Arms[i] = arm);
                    view.Children.Add(new FontIcon
                    {
                        Glyph = new[] { "\uE70E", "\uE70D", "\uE76B", "\uE76C" }[i], FontSize = 14, Foreground = white,
                        HorizontalAlignment = arm.HorizontalAlignment, VerticalAlignment = arm.VerticalAlignment, Margin = new Thickness(23)
                    });
                }
                return;
            }

            var tint = ColourOf(part);
            bool bumper = part == PadPart.LB || part == PadPart.RB || part == PadPart.LT || part == PadPart.RT;
            var line = tint.HasValue ? new SolidColorBrush(tint.Value) : rim;
            if (bumper) piece.Face = new Rectangle { RadiusX = 9, RadiusY = 9, Fill = glass(), Stroke = line, StrokeThickness = 2 };
            else piece.Face = new Ellipse { Fill = glass(), Stroke = line, StrokeThickness = 2.5 };
            view.Children.Add(piece.Face);
            if (part == PadPart.LT || part == PadPart.RT)
            {
                piece.Fill = new Rectangle { RadiusX = 7, RadiusY = 7, Fill = Look.Brush("AccentBrush"), VerticalAlignment = VerticalAlignment.Bottom, Height = 0, Margin = new Thickness(3) };
                view.Children.Add(piece.Fill);
            }
            string label = LabelOf(part);
            bool symbol = label[0] >= '\uE000' && label[0] < '\uF900';
            view.Children.Add(new TextBlock
            {
                Text = label,
                FontFamily = new FontFamily(symbol ? "Segoe MDL2 Assets" : "Segoe UI"),
                FontSize = symbol ? 16 : tint.HasValue ? 25 : 16,
                FontWeight = symbol ? FontWeights.Normal : FontWeights.SemiBold,
                Foreground = tint.HasValue ? line : white,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
        }

        // Sized from the screen's height, so a layout looks the same on every phone and on a big monitor.
        private double Unit { get { return Math.Max(0.5, ActualHeight / 360); } }

        private void Place()
        {
            if (ActualWidth == 0 || ActualHeight == 0) return;
            foreach (var piece in pieces)
            {
                var natural = SizeOf(piece.Control.Part);
                double zoom = Unit * piece.Control.Size;
                piece.View.Width = natural.Width;
                piece.View.Height = natural.Height;
                piece.Scale.ScaleX = piece.Scale.ScaleY = zoom;
                piece.Width = natural.Width * zoom;
                piece.Height = natural.Height * zoom;
                piece.Centre = new Point(piece.Control.X * ActualWidth, piece.Control.Y * ActualHeight);
                SetLeft(piece.View, piece.Centre.X - natural.Width / 2);
                SetTop(piece.View, piece.Centre.Y - natural.Height / 2);
                piece.View.Opacity = editing ? (piece.Control.Hidden ? 0.22 : Math.Max(0.35, layout.Opacity)) : layout.Opacity;
            }
            DrawOutline();
        }

        public void Refresh() { Place(); }

        // ---- Finding what's under a finger ----

        private Piece Hit(Point at)
        {
            Piece best = null;
            double nearest = double.MaxValue;
            foreach (var piece in pieces)
            {
                bool stick = piece.Knob != null;
                // Thumbs land a little off target, so controls reach further than they look.
                double reach = editing ? 1 : stick && layout.FloatingSticks ? 1.35 : 1.18;
                double dx = Math.Abs(at.X - piece.Control.X * ActualWidth) / (piece.Width / 2 * reach);
                double dy = Math.Abs(at.Y - piece.Control.Y * ActualHeight) / (piece.Height / 2 * reach);
                bool round = !(piece.Face is Rectangle);
                double distance = round ? Math.Sqrt(dx * dx + dy * dy) : Math.Max(dx, dy);
                if (distance <= 1 && distance < nearest) { nearest = distance; best = piece; }
            }
            return best;
        }

        // ---- Playing ----

        private void OnDown(object sender, PointerRoutedEventArgs e)
        {
            e.Handled = true;
            if (FingerDown(e.Pointer.PointerId, e.GetCurrentPoint(this).Position)) CapturePointer(e.Pointer);
        }

        private void OnMove(object sender, PointerRoutedEventArgs e)
        {
            if (FingerMove(e.Pointer.PointerId, e.GetCurrentPoint(this).Position)) e.Handled = true;
        }

        private void OnUp(object sender, PointerRoutedEventArgs e)
        {
            if (FingerUp(e.Pointer.PointerId)) e.Handled = true;
        }

        // The rest works on plain finger numbers and positions, which lets the self-test play fingers too.
        internal bool FingerDown(uint id, Point at)
        {
            if (editing) return StartDrag(id, at);
            var finger = new Finger { Piece = Hit(at), Start = at, Last = at };
            fingers[id] = finger;
            if (finger.Piece == null) return true;
            Phone.Tick();
            Press(finger, at);
            Push();
            return true;
        }

        internal bool FingerMove(uint id, Point at)
        {
            Finger finger;
            if (!fingers.TryGetValue(id, out finger)) return false;
            if (editing) { Drag(at); return true; }
            if (finger.Piece == null) Look_(finger, at);
            else
            {
                // Rolling a thumb from one face button to the next presses the new one.
                if (faceButtons.Contains(finger.Piece.Control.Part))
                {
                    var under = Hit(at);
                    if (under != null && under != finger.Piece && faceButtons.Contains(under.Control.Part))
                    {
                        Let(finger.Piece);
                        finger.Piece = under;
                        Phone.Tick();
                    }
                }
                Press(finger, at);
            }
            finger.Last = at;
            Push();
            return true;
        }

        internal bool FingerUp(uint id)
        {
            Finger finger;
            if (!fingers.TryGetValue(id, out finger)) return false;
            fingers.Remove(id);
            if (editing) return true;
            if (finger.Piece != null) Let(finger.Piece);
            else if (layout.OpenArea == OpenArea.Look) state.RX = state.RY = 0;
            Push();
            return true;
        }

        private void Press(Finger finger, Point at)
        {
            var piece = finger.Piece;
            var part = piece.Control.Part;
            bool first = !piece.Down;
            piece.Down = true;
            if (piece.Knob != null) { MoveStick(finger, piece, at, first); return; }
            if (part == PadPart.DPad) { MoveDPad(piece, at); return; }
            if (part == PadPart.LT || part == PadPart.RT)
            {
                double top = piece.Control.Y * ActualHeight - piece.Height / 2;
                double amount = layout.AnalogTriggers ? Math.Max(0.08, Math.Min(1, (at.Y - top) / (piece.Height * 0.8))) : 1;
                if (part == PadPart.LT) { state.LT = amount; IsAiming = true; } else state.RT = amount;
                piece.Fill.Height = amount * (SizeOf(part).Height - 6);
            }
            else if (part == PadPart.Gyro) { if (first) GyroHeld?.Invoke(true); }
            else state.Buttons |= ButtonOf(part);
            if (first) Glow(piece, true);
        }

        private void Let(Piece piece)
        {
            var part = piece.Control.Part;
            piece.Down = false;
            if (piece.Knob != null)
            {
                bool left = part == PadPart.LeftStick;
                if (left) { state.LX = state.LY = 0; state.Buttons &= ~PadButtons.L3; } else { state.RX = state.RY = 0; state.Buttons &= ~PadButtons.R3; }
                piece.Centre = new Point(piece.Control.X * ActualWidth, piece.Control.Y * ActualHeight);
                var natural = SizeOf(part);
                SetLeft(piece.View, piece.Centre.X - natural.Width / 2);
                SetTop(piece.View, piece.Centre.Y - natural.Height / 2);
                var spring = (TranslateTransform)piece.Knob.RenderTransform;
                Motion.Play(Motion.To(spring, "X", null, 0, 130, 0, Motion.Out), Motion.To(spring, "Y", null, 0, 130, 0, Motion.Out));
                piece.Face.Stroke = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255));
                return;
            }
            if (part == PadPart.DPad)
            {
                state.Buttons &= ~(PadButtons.Up | PadButtons.Down | PadButtons.Left | PadButtons.Right);
                foreach (var arm in piece.Arms) arm.Stroke = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255));
                return;
            }
            if (part == PadPart.LT) { state.LT = 0; IsAiming = false; piece.Fill.Height = 0; }
            else if (part == PadPart.RT) { state.RT = 0; piece.Fill.Height = 0; }
            else if (part == PadPart.Gyro) GyroHeld?.Invoke(false);
            else state.Buttons &= ~ButtonOf(part);
            Glow(piece, false);
        }

        private void MoveStick(Finger finger, Piece piece, Point at, bool first)
        {
            bool left = piece.Control.Part == PadPart.LeftStick;
            double radius = piece.Width / 2 * 0.62;
            var spring = (TranslateTransform)piece.Knob.RenderTransform;
            if (first)
            {
                piece.Knob.RenderTransform = spring = new TranslateTransform();     // drops any spring-back still running
                piece.Face.Stroke = Look.Brush("AccentBrush");
                var now = DateTime.UtcNow;
                if ((now - piece.LastTap).TotalMilliseconds < 280) state.Buttons |= left ? PadButtons.L3 : PadButtons.R3;      // double-tap and hold clicks the stick
                piece.LastTap = now;
                if (layout.FloatingSticks)
                {
                    piece.Centre = at;
                    var natural = SizeOf(piece.Control.Part);
                    SetLeft(piece.View, at.X - natural.Width / 2);
                    SetTop(piece.View, at.Y - natural.Height / 2);
                }
            }
            double dx = at.X - piece.Centre.X, dy = at.Y - piece.Centre.Y, distance = Math.Sqrt(dx * dx + dy * dy);
            double pull = Math.Min(1, distance / radius);
            const double dead = 0.08;
            double strength = pull < dead ? 0 : (pull - dead) / (1 - dead);
            double x = distance > 0 ? dx / distance : 0, y = distance > 0 ? dy / distance : 0;
            spring.X = x * pull * radius / piece.Scale.ScaleX;
            spring.Y = y * pull * radius / piece.Scale.ScaleY;
            if (left) { state.LX = x * strength; state.LY = -y * strength; } else { state.RX = x * strength; state.RY = -y * strength; }
        }

        private void MoveDPad(Piece piece, Point at)
        {
            double dx = at.X - piece.Centre.X, dy = at.Y - piece.Centre.Y;
            var held = PadButtons.None;
            if (Math.Sqrt(dx * dx + dy * dy) > piece.Width * 0.10)
            {
                double angle = Math.Atan2(-dy, dx) * 180 / Math.PI;     // 0 is right, 90 is up. Diagonals get 45 degrees each.
                if (Math.Abs(angle) < 67.5) held |= PadButtons.Right;
                if (Math.Abs(angle) > 112.5) held |= PadButtons.Left;
                if (angle > 22.5 && angle < 157.5) held |= PadButtons.Up;
                if (angle < -22.5 && angle > -157.5) held |= PadButtons.Down;
            }
            const PadButtons all = PadButtons.Up | PadButtons.Down | PadButtons.Left | PadButtons.Right;
            if ((state.Buttons & all) != held && held != PadButtons.None) Phone.Tick();
            state.Buttons = (state.Buttons & ~all) | held;
            var order = new[] { PadButtons.Up, PadButtons.Down, PadButtons.Left, PadButtons.Right };
            for (int i = 0; i < 4; i++)
                piece.Arms[i].Stroke = (held & order[i]) != 0 ? Look.Brush("AccentLightBrush") : new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255));
        }

        // Dragging between the buttons turns the camera.
        private void Look_(Finger finger, Point at)
        {
            double dx = at.X - finger.Last.X, dy = at.Y - finger.Last.Y;
            if (layout.OpenArea == OpenArea.Mouse)
            {
                mouseX += dx * Settings.PointerSpeed;
                mouseY += dy * Settings.PointerSpeed;
                int x = (int)mouseX, y = (int)mouseY;
                if (x == 0 && y == 0) return;
                mouseX -= x; mouseY -= y;
                StreamEngine.MouseMove(x, y);
            }
            else if (layout.OpenArea == OpenArea.Look)
            {
                double reach = 70 * Unit;
                state.RX = Math.Max(-1, Math.Min(1, (at.X - finger.Start.X) / reach));
                state.RY = Math.Max(-1, Math.Min(1, -(at.Y - finger.Start.Y) / reach));
            }
        }

        private void Glow(Piece piece, bool on)
        {
            var tint = ColourOf(piece.Control.Part);
            piece.View.Opacity = on ? Math.Min(1, layout.Opacity + 0.4) : layout.Opacity;
            double size = Unit * piece.Control.Size * (on ? 0.9 : 1);       // sinks in while held
            piece.Scale.ScaleX = piece.Scale.ScaleY = size;
            if (!tint.HasValue) piece.Face.Stroke = on ? Look.Brush("AccentLightBrush") : new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255));
            piece.Face.StrokeThickness = on ? 5 : tint.HasValue ? 2.5 : 2;
        }

        private static PadButtons ButtonOf(PadPart part)
        {
            PadButtons button;
            return Enum.TryParse(part.ToString(), out button) ? button : PadButtons.None;
        }

        private void Push() { Mixer.SetTouch(state); }

        // Lets go of everything, for when the controller is hidden or the stream ends.
        public void Release()
        {
            foreach (var piece in pieces.Where(p => p.Down)) Let(piece);
            fingers.Clear();
            ReleasePointerCaptures();
            bool wasHeld = !state.Same(new PadState());
            state = new PadState();
            IsAiming = false;
            if (wasHeld) Push();
        }

        // ---- Editing ----

        public void Select(PadControl control)
        {
            selected = control == null ? null : pieces.FirstOrDefault(p => p.Control == control);
            DrawOutline();
            Selected?.Invoke(selected?.Control);
        }

        private bool StartDrag(uint id, Point at)
        {
            if (fingers.Count > 0) return false;
            var hit = Hit(at);
            Select(hit?.Control);
            if (hit == null) return false;
            fingers[id] = new Finger { Piece = hit, Start = at, Last = at };
            grab = new Point(at.X - hit.Centre.X, at.Y - hit.Centre.Y);
            return true;
        }

        private void Drag(Point at)
        {
            if (selected == null) return;
            double x = at.X - grab.X, y = at.Y - grab.Y;
            // Line up with other controls, and with the mirror image of the other side.
            const double near = 7;
            foreach (var other in pieces)
            {
                if (other == selected || other.Control.Hidden) continue;
                if (Math.Abs(other.Centre.X - x) < near) x = other.Centre.X;
                if (Math.Abs(ActualWidth - other.Centre.X - x) < near) x = ActualWidth - other.Centre.X;
                if (Math.Abs(other.Centre.Y - y) < near) y = other.Centre.Y;
            }
            selected.Control.X = Math.Max(0.02, Math.Min(0.98, x / ActualWidth));
            selected.Control.Y = Math.Max(0.03, Math.Min(0.97, y / ActualHeight));
            Place();
            Moved?.Invoke();
        }

        private void DrawOutline()
        {
            if (selected == null || !editing)
            {
                if (outline != null) { Children.Remove(outline); outline = null; }
                return;
            }
            if (outline == null)
            {
                outline = new Rectangle { Stroke = Look.Brush("AccentLightBrush"), StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
                Children.Add(outline);
            }
            outline.Width = selected.Width + 14;
            outline.Height = selected.Height + 14;
            SetLeft(outline, selected.Centre.X - outline.Width / 2);
            SetTop(outline, selected.Centre.Y - outline.Height / 2);
        }
    }
}
