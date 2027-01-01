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
        public readonly Brush Shell, Side, Keys, Text, Ring; public readonly Pen Edge;
        ShellColours(string a, string b, string k1, string k2, string text, string ring, string edge)
        {
            Shell = Ink.Fade(a, b); Side = Ink.Fade(k2, k1); Keys = Ink.Fade(k1, k2); Text = Ink.B(text); Ring = Ink.B(ring); Edge = Ink.P(Ink.B(edge), 1);
        }
        static readonly ShellColours White = new ShellColours("#F4F2ED", "#CFCBC3", "#C2BFB8", "#A19E97", "#2B2D2C", "#8D8A84", "#8C877B"),
            Black = new ShellColours("#45474F", "#26272D", "#33353B", "#1C1D21", "#DAD8D2", "#9B9890", "#6A6D76"),
            Green = new ShellColours("#7C9769", "#50683F", "#CDD37C", "#A3AA55", "#2F3B1C", "#6A3A2A", "#9DB48C");
        public static ShellColours Get(string n) { return n == "Black" ? Black : n == "Green" ? Green : White; }
    }

    // The 3C+ from the front or the back, drawn in a 440 by 296 space and scaled to fit.
    public class PadView : FrameworkElement
    {
        public const double W = 440, H = 300;
        const string BodyPath = "M 96,58 C 130,45 180,46 220,46 C 260,46 310,45 344,58 C 372,70 384,104 394,150 C 406,206 410,268 392,284 C 378,296 360,290 348,270 C 330,238 318,205 290,198 C 270,194 170,194 150,198 C 122,205 110,238 92,270 C 80,290 62,296 48,284 C 30,268 34,206 46,150 C 56,104 68,70 96,58 Z";
        static readonly Geometry Body = Ink.G(BodyPath);
        // Front: the bumpers just show over the top edge.
        static readonly Geometry TopL = Ink.G("M 86,66 C 92,46 112,36 140,34 C 156,33 166,36 170,50 Z"), TopR = Flip(TopL);
        static readonly Geometry Cross = Ink.G("M 163,136 h 16 v 15 h 15 v 16 h -15 v 15 h -16 v -15 h -15 v -16 h 15 Z");
        static readonly Geometry Star = Ink.G("M 243,97 l 1.9,3.9 4.3,0.6 -3.1,3 0.7,4.3 -3.8,-2 -3.8,2 0.7,-4.3 -3.1,-3 4.3,-0.6 Z");
        // Back: seen from behind, so the left hand buttons are on the right.
        static readonly Geometry BackLB = Ink.G("M 262,58 C 264,53 270,52 278,52 C 312,50 336,54 347,70 C 352,78 355,84 356,90 L 308,89 C 306,79 302,76 294,76 L 262,76 Z"), BackRB = Flip(BackLB);
        static readonly Geometry BackL4 = Ink.G("M 262,80 L 292,80 C 300,80 304,84 304,92 L 304,104 L 276,104 C 266,104 262,99 262,91 Z"), BackR4 = Flip(BackL4);
        static readonly Geometry BackLT = Ink.G("M 308,93 L 357,94 C 361,112 361,126 356,138 C 350,150 322,150 314,139 C 308,130 308,112 308,93 Z"), BackRT = Flip(BackLT);
        static readonly Geometry BackPL = Ink.G("M 286,176 C 287,168 296,168 306,163 C 324,154 346,161 352,180 C 357,200 346,214 330,209 C 314,204 308,194 295,189 C 288,186 285,182 286,176 Z"), BackPR = Flip(BackPL);
        static readonly Brush Shadow = MakeShadow(), CapTop = Ink.Fade("#4A5053", "#23282A"), Plate = Ink.B("#1D2022"), Slot = Ink.B("#66000000");
        static readonly Pen HoverPen = Ink.P(Ink.Live, 2.2), PickPen = Ink.P(Ink.Live, 1.6), RimPen = Ink.P(Ink.B("#565E61"), 1.2), LivePen = Ink.P(Ink.Live, 3), HomePen = Ink.P(Ink.B("#F7F5EF"), 2.2), HomeLive = Ink.P(Ink.Live, 3);
        static readonly Point LS = new Point(119, 99), RS = new Point(272, 156);
        static readonly Dictionary<string, Point> At = new Dictionary<string, Point> {
            {"A",new Point(319,128)},{"B",new Point(344,103)},{"X",new Point(294,103)},{"Y",new Point(319,78)},{"View",new Point(180,76)},{"Menu",new Point(260,76)},{"Home",new Point(220,76)},
            {"Up",new Point(171,142)},{"Down",new Point(171,176)},{"Left",new Point(154,159)},{"Right",new Point(188,159)},{"L3",LS},{"R3",RS} };

        static Geometry Flip(Geometry g) { var c = g.Clone(); c.Transform = new MatrixTransform(-1, 0, 0, 1, 440, 0); c.Freeze(); return c; }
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
            foreach (var kv in At) if (kv.Key != "L3" && kv.Key != "R3" && (kv.Value - p).Length < (kv.Key.Length == 1 ? 14 : kv.Key == "Home" ? 13 : 10)) return kv.Key;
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
            d.DrawRoundedRectangle(null, c.Edge, new Rect(193, 99, 9, 9), 2, 2); d.DrawGeometry(null, c.Edge, Star);

            d.DrawEllipse(Slot, null, new Point(171, 159), 29, 29); d.DrawGeometry(c.Keys, c.Edge, Cross);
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
            d.DrawEllipse(CapTop, on || moved ? LivePen : RimPen, p, 18, 18); d.DrawEllipse(on ? Ink.Live : Ink.Well, null, p, 11, 11);
        }

        void Back(DrawingContext d)
        {
            d.DrawGeometry(c.Shell, c.Edge, Body);
            d.DrawRoundedRectangle(Plate, null, new Rect(184, 112, 72, 46), 7, 7);
            d.DrawRoundedRectangle(Slot, null, new Rect(208, 92, 24, 8), 4, 4); d.DrawEllipse(c.Keys, c.Edge, new Point(226, 96), 4.5, 4.5);
            foreach (double x in new double[] { 283, 157 }) { d.DrawRoundedRectangle(Slot, null, new Rect(x - 9, 122, 18, 8), 4, 4); d.DrawEllipse(c.Keys, c.Edge, new Point(x + (x > 220 ? 4 : -4), 126), 4.5, 4.5); }
            foreach (double x in new double[] { 268, 172 }) { d.DrawRoundedRectangle(Slot, null, new Rect(x - 7, 178, 14, 7), 3.5, 3.5); d.DrawEllipse(c.Keys, c.Edge, new Point(x + (x > 220 ? 3 : -3), 181.5), 3.8, 3.8); }
            Plain(d, BackLB, "LB", new Point(328, 73), Down("LB")); Plain(d, BackRB, "RB", new Point(112, 73), Down("RB"));
            Plain(d, BackL4, "L4", new Point(283, 92), false); Plain(d, BackR4, "R4", new Point(157, 92), false);
            Pull(d, BackLT, "LT", TL, new Point(333, 118)); Pull(d, BackRT, "RT", TR, new Point(107, 118));
            Plain(d, BackPL, "PL", new Point(329, 184), false); Plain(d, BackPR, "PR", new Point(111, 184), false);
        }
        void Plain(DrawingContext d, Geometry g, string n, Point label, bool on)
        {
            d.DrawGeometry(on ? Ink.Live : c.Keys, Mark(n, c.Edge), g); Ink.Text(d, n, label, 11, on ? Ink.OnLive : c.Text);
        }
        void Pull(DrawingContext d, Geometry g, string n, double v, Point label)
        {
            d.DrawGeometry(c.Keys, Mark(n, c.Edge), g); var b = g.Bounds;
            if (v > 0) { d.PushClip(g); d.DrawRectangle(Ink.Live, null, new Rect(b.X, b.Y, b.Width, b.Height * v)); d.Pop(); }
            Ink.Text(d, n, label, 12, v > 0.55 ? Ink.OnLive : c.Text);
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
