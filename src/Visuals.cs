// The drawings: the live controller, the stick graphs and the logo. All vector, no image files.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PadTuner
{
    public static class Ink
    {
        public static Brush B(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
        public static Pen P(Brush b, double w) { var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }
        public static Geometry G(string path) { var g = Geometry.Parse(path); g.Freeze(); return g; }
        public static Brush Fade(string top, string bottom)
        {
            var b = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90); b.Freeze(); return b;
        }
        public static readonly Brush Live = B("#F2A93B"), LiveDim = B("#55F2A93B"), Well = B("#101314"), Line = B("#343B3E"), Muted = B("#98A1A3"),
            Dead = B("#262C2E"), OnLive = B("#1A1408");
        static readonly Typeface Face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Dictionary<string, FormattedText> texts = new Dictionary<string, FormattedText>();
        public static void Text(DrawingContext d, string s, Point mid, double size, Brush b)
        {
            FormattedText t; string key = s + size + b.GetHashCode();
            if (!texts.TryGetValue(key, out t))
                texts[key] = t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, b, 1.0);
            d.DrawText(t, new Point(mid.X - t.Width / 2, mid.Y - t.Height / 2));
        }
    }

    public class ShellColours
    {
        public readonly Brush Shell, Side, Keys, Text, Ring, Trim, TrimText, Cap; public readonly Pen Edge;
        ShellColours(string a, string b, string k1, string k2, string text, string ring, string edge)
        {
            Shell = Ink.Fade(a, b); Side = Ink.Fade(k2, k1); Keys = Ink.Fade(k1, k2); Text = Ink.B(text); Ring = Ink.B(ring); Edge = Ink.P(Ink.B(edge), 1);
            Trim = Keys; TrimText = Text; Cap = Ink.Fade("#4A5053", "#23282A");
        }
        static readonly Brush Dark = Ink.B("#202426"), Pale = Ink.B("#E4E2DD");
        static Brush Shade(Color c, out Brush text) { text = Palette.Light(c.R, c.G, c.B) ? Dark : Pale; return Shade(c); }
        static Brush Shade(Color c) { var b = new LinearGradientBrush(Color.Multiply(c, 1.06f), Color.Multiply(c, 0.84f), 90); b.Freeze(); return b; }
        ShellColours(string look)
        {
            var c = Array.ConvertAll(Palette.Get(look), s => (Color)ColorConverter.ConvertFromString(s));
            Shell = Shade(c[0]); Keys = Shade(c[1], out Text); Ring = Shade(c[2]); Cap = Shade(c[3]); Trim = Side = Shade(c[4], out TrimText);
            Edge = Ink.P(new SolidColorBrush(Palette.Light(c[0].R, c[0].G, c[0].B) ? Color.Multiply(c[0], 0.6f) : Color.Add(Color.Multiply(c[0], 0.8f), Color.FromRgb(60, 60, 60))), 1);
        }
        static readonly ShellColours White = new ShellColours("#F4F2ED", "#CFCBC3", "#C2BFB8", "#A19E97", "#2B2D2C", "#8D8A84", "#8C877B"),
            Black = new ShellColours("#45474F", "#26272D", "#33353B", "#1C1D21", "#DAD8D2", "#9B9890", "#6A6D76"),
            Green = new ShellColours("#7C9769", "#50683F", "#CDD37C", "#A3AA55", "#2F3B1C", "#6A3A2A", "#9DB48C");
        public static ShellColours Get(string n) { return n == "Black" ? Black : n == "Green" ? Green : Palette.Valid(n) ? new ShellColours(n) : White; }
    }

    // The 3C+ from the front or the back, drawn in a 440 by 296 space and scaled to fit.
    public class PadView : FrameworkElement
    {
        public const double W = 440, H = 300;
        // Measured from 8BitDo's front photo.
        const string BodyPath = "M 73,70 C 95,57 128,47 158,46 C 200,45.5 240,45.5 282,46 C 312,47 345,57 367,70 C 392,86 402,140 408,190 C 412,225 411,262 396,282 C 388,294 372,299 362,291 C 346,278 338,250 320,234 C 312,226 303,222 290,222 L 150,222 C 137,222 128,226 120,234 C 102,250 94,278 78,291 C 68,299 52,294 44,282 C 29,262 28,225 32,190 C 38,140 48,86 73,70 Z";
        static readonly Geometry Body = Ink.G(BodyPath);
        // Front: the bumpers just show over the top edge.
        static readonly Geometry TopL = Ink.G("M 76,70 C 78,58 92,51 110,46 C 124,42 138,41 150,42 C 154,43 155,46 156,50 Z"), TopR = Flip(TopL);
        static readonly Geometry Cross = Ink.G("M 157,140 h 24 v 20 h 20 v 24 h -20 v 20 h -24 v -20 h -20 v -24 h 20 Z");
        static readonly Geometry Star = Ink.G("M 245,103.5 l 1.9,3.9 4.3,0.6 -3.1,3 0.7,4.3 -3.8,-2 -3.8,2 0.7,-4.3 -3.1,-3 4.3,-0.6 Z");
        // Back: the controller tipped over towards you, so left stays on the left and the grips point up.
        static readonly Geometry BackBody = Turn(Body);
        static readonly Geometry BackLB = Turn(Ink.G("M 262,58 C 264,53 270,52 278,52 C 312,50 336,54 347,70 C 352,78 355,84 356,90 L 308,89 C 306,79 302,76 294,76 L 262,76 Z")), BackRB = Flip(BackLB);
        static readonly Geometry BackL4 = Turn(Ink.G("M 262,80 L 292,80 C 300,80 304,84 304,92 L 304,104 L 276,104 C 266,104 262,99 262,91 Z")), BackR4 = Flip(BackL4);
        static readonly Geometry BackLT = Turn(Ink.G("M 308,93 L 357,94 C 361,112 361,126 356,138 C 350,150 322,150 314,139 C 308,130 308,112 308,93 Z")), BackRT = Flip(BackLT);
        // The left paddle seen from the front: narrow end up and towards the middle, as in the manual's diagram.
        public static readonly Geometry Paddle = Move(Ink.G("M 154,176 C 153,168 144,168 134,163 C 116,154 94,161 88,180 C 83,200 94,214 110,209 C 126,204 132,194 145,189 C 152,186 155,182 154,176 Z"), new RotateTransform(-40, 120, 185).Value * new Matrix(0.88, 0, 0, 0.88, 32.4, 7.2));
        static readonly Geometry BackPL = Move(Paddle, new Matrix(1, 0, 0, -1, 0, 336)), BackPR = Flip(BackPL);
        static readonly Brush Shadow = MakeShadow(), Plate = Ink.B("#1D2022"), Slot = Ink.B("#66000000");
        static readonly Pen HoverPen = Ink.P(Ink.Live, 2.2), PickPen = Ink.P(Ink.Live, 1.6), RimPen = Ink.P(Ink.B("#565E61"), 1.2), LivePen = Ink.P(Ink.Live, 3), HomePen = Ink.P(Ink.B("#F7F5EF"), 2.2), HomeLive = Ink.P(Ink.Live, 3);
        static readonly Point LS = new Point(116, 113), RS = new Point(271, 172);
        public static readonly Point Pad = new Point(169, 172);
        static readonly Dictionary<string, Point> At = new Dictionary<string, Point> {
            {"A",new Point(324,139)},{"B",new Point(350.5,113)},{"X",new Point(297.5,113)},{"Y",new Point(324,86.5)},{"View",new Point(171.5,81.5)},{"Menu",new Point(268.5,81.5)},{"Home",new Point(220,81.5)},
            {"Square",new Point(195,109)},{"Star",new Point(245,109)},{"Up",new Point(169,151)},{"Down",new Point(169,193)},{"Left",new Point(148,172)},{"Right",new Point(190,172)},{"L3",LS},{"R3",RS} };

        public static Point Spot(string n) { return At[n]; }
        public static PadSolid Solid() { return new PadSolid(Body, Cross, Star); }
        static Geometry Flip(Geometry g) { return Move(g, new Matrix(-1, 0, 0, 1, 440, 0)); }
        static Geometry Turn(Geometry g) { return Move(g, new Matrix(-1, 0, 0, -1, 440, 336)); }
        static Geometry Move(Geometry g, Matrix m) { var c = g.Clone(); c.Transform = new MatrixTransform(g.Transform.Value * m); c.Freeze(); return c; }
        static Brush MakeShadow() { var b = new RadialGradientBrush(Color.FromArgb(110, 0, 0, 0), Color.FromArgb(0, 0, 0, 0)); b.Freeze(); return b; }

        readonly bool back; ShellColours c = ShellColours.Get("White");
        public PadState State = new PadState(); public Vec L, R; public double TL, TR; public string Picked, Hover;
        public event Action<string> Pick;
        public string Shell { get { return shell; } set { shell = value; c = ShellColours.Get(value); InvalidateVisual(); } }
        string shell = "White";
        public PadView(bool back) { this.back = back; Cursor = Cursors.Hand; ToolTip = "Click a button to see or change what it does"; }

        double Fit { get { return Math.Min(ActualWidth / W, ActualHeight / H); } }
        Point Origin { get { double k = Fit; return new Point((ActualWidth - W * k) / 2, (ActualHeight - H * k) / 2); } }

        string Hit(Point p)
        {
            double k = Fit; var o = Origin; p = new Point((p.X - o.X) / k, (p.Y - o.Y) / k);
            if (back)
            {
                if (BackLB.FillContains(p)) return "LB"; if (BackRB.FillContains(p)) return "RB"; if (BackL4.FillContains(p)) return "L4"; if (BackR4.FillContains(p)) return "R4";
                if (BackLT.FillContains(p)) return "LT"; if (BackRT.FillContains(p)) return "RT"; if (BackPL.FillContains(p)) return "PL"; if (BackPR.FillContains(p)) return "PR";
                return null;
            }
            foreach (var kv in At) if (kv.Key != "L3" && kv.Key != "R3" && kv.Key != "Square" && kv.Key != "Star" && (kv.Value - p).Length < (kv.Key.Length == 1 ? 14 : kv.Key == "Home" ? 13 : 10)) return kv.Key;
            if ((LS - p).Length < 32) return "L3"; if ((RS - p).Length < 32) return "R3";
            if (Body.FillContains(p)) return null;
            return TopL.FillContains(p) ? "LB" : TopR.FillContains(p) ? "RB" : null;
        }
        protected override void OnMouseMove(MouseEventArgs e) { var h = Hit(e.GetPosition(this)); if (h != Hover) { Hover = h; InvalidateVisual(); } }
        protected override void OnMouseLeave(MouseEventArgs e) { if (Hover != null) { Hover = null; InvalidateVisual(); } }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { var h = Hit(e.GetPosition(this)); if (h != null && Pick != null) Pick(h); }

        bool Down(string n) { return Inputs.Down(State.Buttons, n); }
        Pen Mark(string n, Pen otherwise) { return Hover == n ? HoverPen : Picked == n ? PickPen : otherwise; }

        protected override void OnRender(DrawingContext d)
        {
            if (ActualWidth < 20 || ActualHeight < 20) return;
            d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            var o = Origin; d.PushTransform(new MatrixTransform(Fit, 0, 0, Fit, o.X, o.Y));
            d.DrawEllipse(Shadow, null, new Point(220, 284), 205, 15);
            if (back) Back(d); else Front(d);
            d.Pop();
        }

        void Front(DrawingContext d)
        {
            d.DrawGeometry(Down("LB") ? Ink.Live : c.Side, Mark("LB", c.Edge), TopL); d.DrawGeometry(Down("RB") ? Ink.Live : c.Side, Mark("RB", c.Edge), TopR);
            d.DrawGeometry(c.Shell, c.Edge, Body);
            foreach (var n in new[] { "Y", "X", "B", "A" })
            {
                bool on = Down(n); d.DrawEllipse(on ? Ink.Live : c.Keys, c.Edge, At[n], 12, 12);
                if (Hover == n || Picked == n) d.DrawEllipse(null, Mark(n, null), At[n], 15, 15);
                Ink.Text(d, n, At[n], 12, on ? Ink.OnLive : c.Text);
            }
            Small(d, "View", false); Small(d, "Menu", true);
            d.DrawEllipse(Down("Home") ? Ink.Live : c.Keys, Down("Home") ? HomeLive : HomePen, At["Home"], 10.5, 10.5);
            if (Hover == "Home" || Picked == "Home") d.DrawEllipse(null, Mark("Home", null), At["Home"], 14.5, 14.5);
            d.DrawEllipse(c.Shell, c.Edge, At["Square"], 8.5, 8.5); d.DrawEllipse(c.Shell, c.Edge, At["Star"], 8.5, 8.5); d.DrawRoundedRectangle(null, c.Edge, new Rect(191.4, 105.4, 7.2, 7.2), 1.6, 1.6); d.DrawGeometry(null, c.Edge, Star);

            d.DrawEllipse(Slot, null, Pad, 36, 36); d.DrawGeometry(c.Keys, c.Edge, Cross);
            foreach (var n in new[] { "Up", "Down", "Left", "Right" })
            {
                var r = new Rect(At[n].X - 7, At[n].Y - 7, 14, 14);
                if (Down(n)) d.DrawRoundedRectangle(Ink.Live, null, r, 3, 3);
                if (Hover == n || Picked == n) d.DrawRoundedRectangle(null, Mark(n, null), r, 3, 3);
            }
            Stick(d, LS, L, "L3"); Stick(d, RS, R, "R3");
        }

        void Small(DrawingContext d, string n, bool plus)
        {
            bool on = Down(n); var p = At[n]; var pen = on ? OnPen : c.Edge; d.DrawEllipse(on ? Ink.Live : c.Keys, c.Edge, p, 7.5, 7.5);
            d.DrawLine(pen, new Point(p.X - 3, p.Y), new Point(p.X + 3, p.Y)); if (plus) d.DrawLine(pen, new Point(p.X, p.Y - 3), new Point(p.X, p.Y + 3));
            if (Hover == n || Picked == n) d.DrawEllipse(null, Mark(n, null), p, 10.5, 10.5);
        }
        static readonly Pen OnPen = Ink.P(Ink.OnLive, 1.4);

        void Stick(DrawingContext d, Point at, Vec v, string n)
        {
            bool on = Down(n), moved = v.X != 0 || v.Y != 0; d.DrawEllipse(c.Ring, c.Edge, at, 29, 29); d.DrawEllipse(Ink.Well, null, at, 25, 25);
            if (Hover == n || Picked == n) d.DrawEllipse(null, Mark(n, null), at, 32, 32);
            var p = new Point(at.X + v.X * 9, at.Y - v.Y * 9);
            d.DrawEllipse(c.Cap, on || moved ? LivePen : RimPen, p, 18, 18); d.DrawEllipse(on ? Ink.Live : Ink.Well, null, p, 11, 11);
        }

        void Back(DrawingContext d)
        {
            d.DrawGeometry(c.Shell, c.Edge, BackBody);
            d.DrawRoundedRectangle(Plate, null, new Rect(182, 191, 76, 46), 7, 7);
            d.DrawRoundedRectangle(Slot, null, new Rect(211, 172, 18, 8), 4, 4); d.DrawEllipse(c.Keys, c.Edge, new Point(224, 176), 4.5, 4.5);
            foreach (double x in new double[] { 276, 164 }) { d.DrawRoundedRectangle(Slot, null, new Rect(x - 9, 218, 18, 8), 4, 4); d.DrawEllipse(c.Keys, c.Edge, new Point(x + (x > 220 ? 4 : -4), 222), 4.5, 4.5); }
            foreach (double x in new double[] { 278, 162 }) { d.DrawRoundedRectangle(Slot, null, new Rect(x - 7, 143.5, 14, 7), 3.5, 3.5); d.DrawEllipse(c.Keys, c.Edge, new Point(x + (x > 220 ? 3 : -3), 147), 3.8, 3.8); }
            Plain(d, BackLB, "LB", new Point(112, 263), Down("LB")); Plain(d, BackRB, "RB", new Point(328, 263), Down("RB"));
            Plain(d, BackL4, "L4", new Point(157, 244), Down("L4")); Plain(d, BackR4, "R4", new Point(283, 244), Down("R4"));
            Pull(d, BackLT, "LT", TL, new Point(107, 218)); Pull(d, BackRT, "RT", TR, new Point(333, 218));
            Plain(d, BackPL, "PL", new Point(129, 156), Down("PL")); Plain(d, BackPR, "PR", new Point(311, 156), Down("PR"));
        }
        void Plain(DrawingContext d, Geometry g, string n, Point label, bool on)
        {
            d.DrawGeometry(on ? Ink.Live : c.Trim, Mark(n, c.Edge), g); Ink.Text(d, n, label, 11, on ? Ink.OnLive : c.TrimText);
        }
        void Pull(DrawingContext d, Geometry g, string n, double v, Point label)
        {
            d.DrawGeometry(c.Trim, Mark(n, c.Edge), g); var b = g.Bounds;
            if (v > 0) { d.PushClip(g); d.DrawRectangle(Ink.Live, null, new Rect(b.X, b.Y, b.Width, b.Height * v)); d.Pop(); }
            Ink.Text(d, n, label, 12, v > 0.55 ? Ink.OnLive : c.TrimText);
        }

        // The logo: this controller with one stick pushed, on a clear background. The outline keeps it visible on white.
        public static DrawingVisual Logo(double size)
        {
            var v = new DrawingVisual(); double k = size / 256; bool tiny = size < 40; var w = ShellColours.Get("White");
            using (var d = v.RenderOpen())
            {
                d.PushTransform(new ScaleTransform(k, k));
                double edge = tiny ? 20 : 9; var box = Body.Bounds; double fit = 250 / (Math.Max(box.Width, box.Height) + edge);
                d.PushTransform(new MatrixTransform(fit, 0, 0, fit, 128 - (box.X + box.Width / 2) * fit, 128 - (box.Y + box.Height / 2) * fit));
                d.DrawGeometry(w.Shell, Ink.P(Ink.Well, edge), Body);
                d.DrawEllipse(Ink.Well, null, new Point(128, 118), tiny ? 44 : 40, tiny ? 44 : 40);
                d.DrawEllipse(Ink.Live, null, new Point(tiny ? 132 : 139, tiny ? 114 : 107), tiny ? 31 : 26, tiny ? 31 : 26);
                if (tiny) d.DrawEllipse(Ink.Well, null, new Point(312, 118), 34, 34);
                else foreach (var p in new[] { new Point(312, 89), new Point(312, 147), new Point(283, 118), new Point(341, 118) }) d.DrawEllipse(Ink.Well, null, p, 14.5, 14.5);
                d.Pop(); d.Pop();
            }
            return v;
        }
    }

    // One stick: where it is (round plot) and how it responds (curve).
    public class StickGraph : FrameworkElement
    {
        public double RawX, RawY; public Vec Out; public StickSettings Set = new StickSettings();
        static readonly Pen Ring = Ink.P(Ink.Line, 1.5), Hair = Ink.P(Ink.Line, 1), RawPen = Ink.P(Ink.Muted, 1.5), Curve = Ink.P(Ink.Live, 2), Ray = Ink.P(Ink.LiveDim, 2);
        StreamGeometry line; Rect lineBox; StickSettings plain;

        protected override void OnRender(DrawingContext d)
        {
            double h = ActualHeight, r = h / 2 - 9; if (r < 12 || ActualWidth < h + 40) return;
            var c = new Point(h / 2, h / 2);
            d.DrawEllipse(Ink.Well, Ring, c, r, r);
            d.DrawEllipse(Ink.Dead, null, new Point(c.X + Set.CenterX * r, c.Y - Set.CenterY * r), r * Set.DeadZone, r * Set.DeadZone);
            d.DrawLine(Hair, new Point(c.X - r, c.Y), new Point(c.X + r, c.Y)); d.DrawLine(Hair, new Point(c.X, c.Y - r), new Point(c.X, c.Y + r));
            var o = new Point(c.X + Out.X * r, c.Y - Out.Y * r);
            d.DrawLine(Ray, c, o); d.DrawEllipse(null, RawPen, new Point(c.X + RawX * r, c.Y - RawY * r), 7.5, 7.5); d.DrawEllipse(Ink.Live, null, o, 5, 5);

            var box = new Rect(h + 14, 9, ActualWidth - h - 15, h - 18);
            d.DrawRoundedRectangle(Ink.Well, Ring, box, 5, 5);
            d.DrawRectangle(Ink.Dead, null, new Rect(box.X + 1, box.Y + 1, Math.Max(0, (box.Width - 2) * Set.DeadZone), box.Height - 2));
            if (plain == null || box != lineBox || plain.DeadZone != Set.DeadZone ||
                plain.OuterZone != Set.OuterZone || plain.AntiDeadZone != Set.AntiDeadZone || plain.Curve != Set.Curve)
            {
                lineBox = box; line = new StreamGeometry(); plain = new StickSettings { DeadZone = Set.DeadZone, OuterZone = Set.OuterZone, AntiDeadZone = Set.AntiDeadZone, Curve = Set.Curve };
                using (var g = line.Open())
                {
                    g.BeginFigure(Spot(box, 0, 0), false, false);
                    for (int i = 1; i <= 60; i++) { double x = i / 60.0; g.LineTo(Spot(box, x, Shape.Stick(x, 0, plain).X), true, true); }
                }
                line.Freeze();
            }
            d.DrawGeometry(null, Curve, line);
            double push = Math.Min(1, Shape.Radius(RawX, RawY, Set)), got = Math.Min(1, Math.Sqrt(Out.X * Out.X + Out.Y * Out.Y));
            if (got > 0) d.DrawEllipse(Ink.Live, null, Spot(box, push, got), 5, 5);
        }
        static Point Spot(Rect b, double x, double y) { return new Point(b.X + 6 + x * (b.Width - 12), b.Bottom - 6 - y * (b.Height - 12)); }
    }
}
