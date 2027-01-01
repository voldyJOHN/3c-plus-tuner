using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace PadTuner
{
    // Mesh helpers. X is right, Y is up and Z comes out of the front of the controller.
    // Outlines use the same 440 by 300 space as the flat pictures.
    static class Mesh
    {
        public static Point3D At(double x, double y, double z) { return new Point3D(x - 220, 168 - y, z); }

        public static List<Point> Outline(Geometry g, double tolerance)
        {
            var flat = g.GetFlattenedPathGeometry(tolerance, ToleranceType.Absolute); var p = new List<Point>();
            foreach (var f in flat.Figures)
            {
                p.Add(f.StartPoint);
                foreach (var s in f.Segments)
                {
                    var many = s as PolyLineSegment; var one = s as LineSegment;
                    if (many != null) p.AddRange(many.Points); else if (one != null) p.Add(one.Point);
                }
                break;
            }
            for (int i = p.Count - 1; i >= 0 && p.Count > 3; i--) if ((p[i] - p[(i + 1) % p.Count]).Length < 0.05) p.RemoveAt(i);
            if (Area(p) < 0) p.Reverse();
            return p;
        }
        static double Area(List<Point> p) { double a = 0; for (int i = 0; i < p.Count; i++) { var q = p[(i + 1) % p.Count]; a += p[i].X * q.Y - q.X * p[i].Y; } return a / 2; }
        static double Cross(Point a, Point b, Point c) { return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X); }

        static List<int> Triangulate(List<Point> p)
        {
            var left = Enumerable.Range(0, p.Count).ToList(); var t = new List<int>(); int guard = p.Count * p.Count;
            while (left.Count > 3 && guard-- > 0)
            {
                bool cut = false;
                for (int i = 0; i < left.Count; i++)
                {
                    int a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
                    if (Cross(p[a], p[b], p[c]) <= 1e-9) continue;
                    if (left.Any(k => k != a && k != b && k != c && Cross(p[a], p[b], p[k]) >= 0 && Cross(p[b], p[c], p[k]) >= 0 && Cross(p[c], p[a], p[k]) >= 0)) continue;
                    t.Add(a); t.Add(b); t.Add(c); left.RemoveAt(i); cut = true; break;
                }
                if (!cut) left.RemoveAt(0);
            }
            if (left.Count == 3) t.AddRange(left);
            return t;
        }

        static List<Point> Inset(List<Point> p, double by)
        {
            var r = new List<Point>();
            for (int i = 0; i < p.Count; i++)
            {
                Vector a = p[i] - p[(i + p.Count - 1) % p.Count], b = p[(i + 1) % p.Count] - p[i]; a.Normalize(); b.Normalize();
                var n = new Vector(-a.Y - b.Y, a.X + b.X); if (n.Length < 1e-6) n = new Vector(-a.Y, a.X); n.Normalize();
                r.Add(p[i] + n * by);
            }
            return r;
        }

        static MeshGeometry3D Finish(MeshGeometry3D m) { m.Freeze(); return m; }

        // A slab with rounded edges: the outline runs from z 'low' to 'high', and both faces are softened by 'round'.
        public static MeshGeometry3D Slab(Geometry shape, double low, double high, double round)
        {
            var p = Outline(shape, 0.08); var m = new MeshGeometry3D(); int n = p.Count, steps = 4;
            var rings = new List<Tuple<double, double>>();   // inset, z
            for (int i = 0; i <= steps; i++) { double a = Math.PI / 2 * i / steps; rings.Add(Tuple.Create(round * (1 - Math.Sin(a)), low + round * (1 - Math.Cos(a)))); }
            for (int i = 0; i <= steps; i++) { double a = Math.PI / 2 * i / steps; rings.Add(Tuple.Create(round * (1 - Math.Cos(a)), high - round * (1 - Math.Sin(a)))); }
            foreach (var r in rings) foreach (var q in Inset(p, r.Item1)) m.Positions.Add(At(q.X, q.Y, r.Item2));
            for (int r = 0; r + 1 < rings.Count; r++)
                for (int i = 0; i < n; i++)
                {
                    int a = r * n + i, b = r * n + (i + 1) % n, c = a + n, d = b + n;
                    Add(m, a, c, b); Add(m, b, c, d);
                }
            // The faces get their own corners, so they stay flat next to the rounded edge.
            foreach (bool top in new[] { false, true })
            {
                int start = m.Positions.Count; var face = Inset(p, round); double z = top ? high : low;
                foreach (var q in face) m.Positions.Add(At(q.X, q.Y, z));
                var t = Triangulate(face);
                for (int i = 0; i < t.Count; i += 3) if (top) Add(m, start + t[i], start + t[i + 2], start + t[i + 1]); else Add(m, start + t[i], start + t[i + 1], start + t[i + 2]);
            }
            return Finish(m);
        }
        static void Add(MeshGeometry3D m, int a, int b, int c) { m.TriangleIndices.Add(a); m.TriangleIndices.Add(b); m.TriangleIndices.Add(c); }

        // A round part. The profile is radius, height pairs from the outside bottom to the middle of the top.
        public static MeshGeometry3D Round(Point at, double z, params double[] profile)
        {
            const int parts = 56; var m = new MeshGeometry3D(); int rows = profile.Length / 2;
            for (int r = 0; r < rows; r++) for (int i = 0; i < parts; i++)
            {
                double a = 2 * Math.PI * i / parts;
                m.Positions.Add(At(at.X + profile[2 * r] * Math.Cos(a), at.Y - profile[2 * r] * Math.Sin(a), z + profile[2 * r + 1]));
            }
            for (int r = 0; r + 1 < rows; r++) for (int i = 0; i < parts; i++)
            {
                int a = r * parts + i, b = r * parts + (i + 1) % parts, c = a + parts, d = b + parts;
                Add(m, a, b, c); Add(m, b, d, c);
            }
            return Finish(m);
        }

        // The shell, measured from photos: nearly flat walls at the top edge, rounder sides, and grips that lean back.
        static double Grip(double y) { double t = Num.Clamp((y - 165) / 125, 0, 1); return t * t * (3 - 2 * t); }
        static double Dome(double edge, double y)
        {
            double t = Num.Clamp(edge / Rim(y), 0, 1); return Math.Pow(1 - Math.Pow(1 - t, 2.5), 1 / 2.5);
        }
        public static double Front(double edge, double y) { return 28 * Dome(edge, y) - 34 * Grip(y); }
        public static double Back(double edge, double y) { return -(50 + 8 * Grip(y)) * Dome(edge, y) - 34 * Grip(y); }
        public static double Edge(List<Point> p, Point q, out Point near)
        {
            double best = 1e9; near = q;
            for (int i = 0; i < p.Count; i++)
            {
                Point a = p[i], b = p[(i + 1) % p.Count]; Vector ab = b - a, aq = q - a;
                double t = Num.Clamp((ab.X * aq.X + ab.Y * aq.Y) / Math.Max(1e-9, ab.LengthSquared), 0, 1); var c = a + ab * t; double d = (q - c).Length;
                if (d < best) { best = d; near = c; }
            }
            return best;
        }

        static bool Contains(List<Point> p, Point q)
        {
            bool on = false;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) if ((p[i].Y > q.Y) != (p[j].Y > q.Y) && q.X < (p[j].X - p[i].X) * (q.Y - p[i].Y) / (p[j].Y - p[i].Y) + p[i].X) on = !on;
            return on;
        }
        // Covers a shape: fine rings follow the outline for the width of 'band', where the surface bends most, and a grid fills the middle.
        // 'map' places each point from its position and its distance to the edge. Every point gets the true direction
        // of the surface, so the shading has no facets.
        static void Sheet(MeshGeometry3D m, Geometry shape, double step, Func<Point, double, Point3D> map, double band, bool front)
        {
            var outline = Outline(shape, 0.04); int first = m.TriangleIndices.Count;
            Func<Point, Vector, double, int> put = (near, into, edge) =>
            {
                const double d = 0.02; var q = near + into * edge; var side = new Vector(-into.Y, into.X) * d; double low = Math.Max(0, edge - d), high = edge + d;
                m.Positions.Add(map(q, edge));
                var n = Vector3D.CrossProduct(map(q + side, edge) - map(q - side, edge), map(near + into * high, high) - map(near + into * low, low)); if (n.Length > 0) n.Normalize(); m.Normals.Add(n);
                return m.Positions.Count - 1;
            };

            var at = new List<Point>(); var inward = new List<Vector>(); int count = outline.Count;
            Func<int, Vector> line = i => { var v = outline[(i + 1) % count] - outline[i % count]; v.Normalize(); return new Vector(-v.Y, v.X); };
            for (int i = 0; i < count; i++)
            {
                Point from = outline[i], to = outline[(i + 1) % count]; Vector n = line(i + count - 1) + line(i), next = line(i) + line(i + 1); n.Normalize(); next.Normalize();
                int parts = (int)Math.Ceiling((to - from).Length / step);
                for (int k = 0; k < parts; k++) { double t = (double)k / parts; var v = n * (1 - t) + next * t; v.Normalize(); at.Add(from + (to - from) * t); inward.Add(v); }
            }
            const int rings = 10; int begin = m.Positions.Count, round = at.Count;
            // The last ring reaches a little under the grid, so no gap can show.
            for (int r = 0; r <= rings; r++) for (int i = 0; i < round; i++) put(at[i], inward[i], r == rings ? band * 1.1 : band * Math.Pow((double)r / (rings - 1), 2.2));
            for (int r = 0; r < rings; r++) for (int i = 0; i < round; i++)
            {
                int a = begin + r * round + i, b = begin + r * round + (i + 1) % round, c = a + round, d = b + round;
                if (front) { Add(m, a, c, b); Add(m, b, c, d); } else { Add(m, a, b, c); Add(m, b, d, c); }
            }

            var box = shape.Bounds; int w = (int)Math.Ceiling(box.Width / step) + 2, h = (int)Math.Ceiling(box.Height / step) + 2;
            var deep = new double[w, h]; var index = new int[w, h]; var spot = new Point[w, h]; var close = new Point[w, h];
            for (int x = 0; x < w; x++) for (int y = 0; y < h; y++) { spot[x, y] = new Point(box.X + (x - 0.37) * step, box.Y + (y - 0.37) * step); deep[x, y] = Contains(outline, spot[x, y]) ? Edge(outline, spot[x, y], out close[x, y]) : 0; index[x, y] = -1; }
            for (int x = 0; x < w; x++) for (int y = 0; y < h; y++)
            {
                if (deep[x, y] == 0) continue;
                if (deep[x, y] < band)
                {
                    bool touches = false;
                    for (int i = Math.Max(0, x - 1); i <= Math.Min(w - 1, x + 1); i++) for (int j = Math.Max(0, y - 1); j <= Math.Min(h - 1, y + 1); j++) touches |= deep[i, j] >= band;
                    if (!touches) continue;
                }
                var into = spot[x, y] - close[x, y]; if (into.Length < 1e-4) continue; into.Normalize(); index[x, y] = put(close[x, y], into, Math.Max(band, deep[x, y]));
            }
            for (int x = 0; x + 1 < w; x++) for (int y = 0; y + 1 < h; y++)
            {
                int a = index[x, y], b = index[x + 1, y], c = index[x, y + 1], d = index[x + 1, y + 1];
                if (Math.Max(Math.Max(deep[x, y], deep[x + 1, y]), Math.Max(deep[x, y + 1], deep[x + 1, y + 1])) < band) continue;
                if (a >= 0 && b >= 0 && c >= 0) { if (front) Add(m, a, c, b); else Add(m, a, b, c); }
                if (b >= 0 && c >= 0 && d >= 0) { if (front) Add(m, b, c, d); else Add(m, b, d, c); }
            }
            // The directions all agree with each other, so one vote settles whether they point out or in.
            double vote = 0; int start = m.Positions.Count;
            for (int i = first; i < m.TriangleIndices.Count; i += 3)
            {
                int a = m.TriangleIndices[i], b = m.TriangleIndices[i + 1], c = m.TriangleIndices[i + 2]; start = Math.Min(start, Math.Min(a, Math.Min(b, c)));
                vote += Vector3D.DotProduct(Vector3D.CrossProduct(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]), m.Normals[a]);
            }
            if (vote < 0) for (int i = start; i < m.Normals.Count; i++) m.Normals[i] = -m.Normals[i];
        }
        static double Rim(double y) { return 12 + 22 * Num.Clamp((y - 50) / 60, 0, 1); }
        public static MeshGeometry3D Shell(Geometry body, bool front)
        {
            var m = new MeshGeometry3D(); Sheet(m, body, 4, (p, e) => At(p.X, p.Y, front ? Front(e, p.Y) : Back(e, p.Y)), 10, front); return Finish(m);
        }

        // Where the top edge of the body is at a given x.
        public static double Top(List<Point> outline, double x)
        {
            double best = 1e9;
            for (int i = 0; i < outline.Count; i++)
            {
                Point a = outline[i], b = outline[(i + 1) % outline.Count]; if (Math.Min(a.X, b.X) > x || Math.Max(a.X, b.X) < x || a.X == b.X) continue;
                best = Math.Min(best, a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X));
            }
            return best;
        }
        // A button that follows the top edge. Its shape is drawn as x and depth, with depth running from the front to the back.
        public static MeshGeometry3D OnTop(Geometry shape, List<Point> outline, Func<double, double> height)
        {
            var m = new MeshGeometry3D(); Func<double, double, double> round = (e, size) => { double t = Num.Clamp(e / size, 0, 1); return Math.Sqrt(1 - (1 - t) * (1 - t)); };
            Sheet(m, shape, 2.2, (p, e) => At(p.X, Top(outline, p.X) - height(p.Y) * round(e, 4.5) + 2 * (1 - round(e, 4.5)), -p.Y), shape.Bounds.Height / 11, false);
            Sheet(m, shape, 4, (p, e) => At(p.X, Top(outline, p.X) + 2 + 12 * round(e, 9), -p.Y), Math.Min(3, shape.Bounds.Height / 4), true);
            return Finish(m);
        }
        // A flat label. 'across' and 'up' give its direction and half size.
        public static MeshGeometry3D Label(Point3D mid, Vector3D across, Vector3D up)
        {
            var m = new MeshGeometry3D();
            foreach (var p in new[] { mid - across + up, mid + across + up, mid - across - up, mid + across - up }) m.Positions.Add(p);
            foreach (var p in new[] { new Point(0, 0), new Point(1, 0), new Point(0, 1), new Point(1, 1) }) m.TextureCoordinates.Add(p);
            Add(m, 0, 2, 1); Add(m, 1, 2, 3); return Finish(m);
        }
    }

    // The solid controller.
    public class PadSolid
    {
        static Color C(string s) { return (Color)ColorConverter.ConvertFromString(s); }
        static readonly Color Live = C("#F2A93B");
        static Color Mix(Color a, Color b, double t) { return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t)); }

        class Part { public string Name; public Color Normal; public SolidColorBrush Brush, Glow; public TranslateTransform3D Move; public Vector3D Press; public double On = -1; public int Mark = -1; }
        readonly Dictionary<string, Part> parts = new Dictionary<string, Part>();
        readonly Dictionary<Model3D, string> names = new Dictionary<Model3D, string>();
        public readonly Model3DGroup Model = new Model3DGroup();
        readonly Model3DGroup labels = new Model3DGroup();
        readonly SolidColorBrush shell = new SolidColorBrush(), ring = new SolidColorBrush(), flat = new SolidColorBrush(), icon = new SolidColorBrush(); readonly Dictionary<DiffuseMaterial, string> letters = new Dictionary<DiffuseMaterial, string>(); readonly SolidColorBrush[] collar = { new SolidColorBrush(), new SolidColorBrush() };
        readonly RotateTransform3D[] tilt = new RotateTransform3D[2]; readonly AxisAngleRotation3D[] lean = { new AxisAngleRotation3D(), new AxisAngleRotation3D() };
        string colours;

        static Material Plastic(Brush b, Brush glow, double shine)
        {
            var g = new MaterialGroup(); g.Children.Add(new DiffuseMaterial(b)); if (glow != null) g.Children.Add(new EmissiveMaterial(glow));
            if (shine > 0) g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb((byte)(255 * shine), 255, 255, 255)), 38));
            return g;
        }
        static Geometry Flip(Geometry g) { var c = g.Clone(); c.Transform = new MatrixTransform(g.Transform.Value * new Matrix(-1, 0, 0, 1, 440, 0)); c.Freeze(); return c; }

        void Fixed(MeshGeometry3D m, Brush b, double shine, string name = null, Transform3D move = null)
        {
            var g = new GeometryModel3D(m, Plastic(b, null, shine)); if (move != null) g.Transform = move; Model.Children.Add(g); if (name != null) names[g] = name;
        }
        Part Key(string name, MeshGeometry3D m, Vector3D press, Transform3D also = null)
        {
            var p = new Part { Name = name, Brush = new SolidColorBrush(), Glow = new SolidColorBrush(Colors.Black), Move = new TranslateTransform3D(), Press = press };
            Transform3D move = p.Move; if (also != null) { var t = new Transform3DGroup(); t.Children.Add(p.Move); t.Children.Add(also); move = t; }
            var g = new GeometryModel3D(m, Plastic(p.Brush, p.Glow, 0.22)) { Transform = move }; Model.Children.Add(g); names[g] = name; parts[name] = p; return p;
        }
        void Text(string name, string text, Point3D mid, Vector3D across, Vector3D up)
        {
            var v = new DrawingVisual(); double ratio = across.Length / up.Length; int h = 64, w = (int)(h * ratio);
            using (var d = v.RenderOpen())
            {
                var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 46, Brushes.White, 1.0);
                d.DrawText(t, new Point((w - t.Width) / 2, (h - t.Height) / 2));
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bmp.Render(v); bmp.Freeze();
            var paint = new DiffuseMaterial(new ImageBrush(bmp)); letters[paint] = name; var g = new GeometryModel3D(Mesh.Label(mid, across, up), paint); Part p;
            if (parts.TryGetValue(name, out p)) g.Transform = p.Move;
            labels.Children.Add(g); names[g] = name;
        }

        public PadSolid(Geometry body, Geometry cross, Geometry star)
        {
            var outline = Mesh.Outline(body, 0.01); Point skip;
            Func<double, double, double> front = (x, y) => Mesh.Front(Mesh.Edge(outline, new Point(x, y), out skip), y), back = (x, y) => Mesh.Back(Mesh.Edge(outline, new Point(x, y), out skip), y);
            var dark = Ink.B("#16191B"); var metal = Ink.B("#3A4043"); var X = new Vector3D(1, 0, 0); var Y = new Vector3D(0, 1, 0); var Z = new Vector3D(0, 0, 1); var In = new Vector3D(0, 0, -3);
            Fixed(Mesh.Shell(body, true), shell, 0.16); Fixed(Mesh.Shell(body, false), shell, 0.16);

            // Top edge: LB wraps around L4, and LT hangs below LB and flares out.
            var lb = Ink.G("M 82,-9 C 92,-14 112,-15 150,-15 Q 155,-15 155,-10 L 155,1 Q 155,5 150,5 L 134,5 Q 124,5 124,12 Q 124,18 118,18 L 80,18 Q 76,18 76,13 L 76,0 Q 77,-5 82,-9 Z");
            var l4 = Ink.G("M 133,8 L 150,8 Q 155,8 155,13 L 155,24 Q 155,32 147,32 L 132,32 Q 127,32 127,27 L 127,14 Q 127,8 133,8 Z");
            var lt = Ink.G("M 83,21 L 118,21 Q 124,21 124,27 L 124,54 C 124,68 114,75 100,75 C 86,75 77,68 77,54 L 77,27 Q 77,21 83,21 Z");
            var pl = PadView.Paddle;
            Func<double, double> flat5 = v => 5, flare = v => 5 + 20 * Math.Pow(Num.Clamp((v - 21) / 54, 0, 1), 2);
            foreach (bool left in new[] { true, false })
            {
                string s = left ? "L" : "R"; Func<Geometry, Geometry> side = g => left ? g : Flip(g); Func<double, double> at = x => left ? x : 440 - x; double d = left ? 1 : -1;
                Key(s + "B", Mesh.OnTop(side(lb), outline, flat5), new Vector3D(0, -3, 0)); Key(s + "4", Mesh.OnTop(side(l4), outline, flat5), new Vector3D(0, -3, 0)); Key(s + "T", Mesh.OnTop(side(lt), outline, flare), new Vector3D(0, -9, 0));
                Action<string, double, double, double, Func<double, double>> top = (n, x, v, size, h) =>
                {
                    double y = Mesh.Top(outline, at(x)) - h(v), slope = (Mesh.Top(outline, at(x) - 4) - Mesh.Top(outline, at(x) + 4)) / 8, lift = (h(v + 2) - h(v - 2)) / 4; var along = new Vector3D(1, slope, 0); along.Normalize(); var away = new Vector3D(0, lift, -1); away.Normalize();
                    Text(n, n, Mesh.At(at(x), y - 1, -v), along * size * 1.6, away * size);
                };
                top(s + "B", 102, 3, 8.5, flat5); top(s + "4", 141, 20, 6.5, flat5); top(s + "T", 100, 48, 9.5, flare);
                // Back: paddle, its lock switch, the trigger switch and a screw.
                double deep = back(at(132), 172); Key("P" + s, Mesh.Slab(side(pl), deep - 5, deep + 14, 4.5), -In); Text("P" + s, "P" + s, Mesh.At(at(129), 180, deep - 5.5), X * 15, -Y * 9.4);
                foreach (var hole in new[] { new Point(164, 190), new Point(165, 88) })
                {
                    double z = back(at(hole.X), hole.Y); Fixed(Mesh.Slab(new RectangleGeometry(new Rect(at(hole.X) - 8, hole.Y - 4, 16, 8), 3.9, 3.9), z - 0.8, z + 6, 0.5), dark, 0.1);
                    Fixed(Mesh.Slab(new EllipseGeometry(new Point(at(hole.X + 4), hole.Y), 3.4, 3.4), z - 4, z + 4, 1), shell, 0.2);
                }
                double hz = back(at(181), 68); Fixed(Mesh.Slab(new EllipseGeometry(new Point(at(181), 68), 3.6, 6), hz - 0.8, hz + 6, 0.4), dark, 0);
            }
            // USB-C, the pairing button and the charge light, between the bumpers.
            Func<double, double> low = v => 1;
            Fixed(Mesh.OnTop(new RectangleGeometry(new Rect(209, 6, 22, 9), 4.4, 4.4), outline, low), dark, 0);
            Fixed(Mesh.OnTop(new EllipseGeometry(new Point(195, 10.5), 5, 5), outline, v => 2), metal, 0.1); Fixed(Mesh.OnTop(new EllipseGeometry(new Point(245, 10.5), 2, 2), outline, low), dark, 0);

            // Front.
            foreach (var n in new[] { "A", "B", "X", "Y" })
            {
                var p = PadView.Spot(n); double z = front(p.X, p.Y);
                Fixed(Mesh.Round(p, z, 14, -6, 14, 0.5, 13.4, 0.7, 13, 0.4, 13, -2), dark, 0);
                Key(n, Mesh.Round(p, z, 12.6, -6, 12.6, 4, 12, 5.6, 10, 6.8, 5, 7.6, 0, 7.8), In); Text(n, n, Mesh.At(p.X, p.Y, z + 8.3), X * 9.5, Y * 9.5);
            }
            foreach (var n in new[] { "View", "Menu", "Home", "Square", "Star" })
            {
                var p = PadView.Spot(n); double z = front(p.X, p.Y), r = n == "Home" ? 11.5 : 8.5; var press = new Vector3D(0, 0, -1.6);
                if (n == "Home") Fixed(Mesh.Round(p, z, 15, -4, 15, 0.8, 14, 1.2, 12, 0.8, 12, -2), Ink.B("#F4F8FA"), 0.2);
                else Fixed(Mesh.Round(p, z, 9.5, -4, 9.5, 0.4, 9, 0.5, 8.7, 0.3, 8.7, -2), dark, 0);
                var cap = Mesh.Round(p, z, r, -4, r, 1.6, r - 0.8, 2.6, r * 0.5, 2.9, 0, 3);
                if (n == "Square" || n == "Star") Fixed(cap, flat, 0.2); else Key(n, cap, press);
                if (n == "View" || n == "Menu") Text(n, n == "View" ? "\u2212" : "+", Mesh.At(p.X, p.Y, z + 3.5), X * 7.5, Y * 7.5);
                if (n == "Square") Fixed(Mesh.Slab(new RectangleGeometry(new Rect(p.X - 3.6, p.Y - 3.6, 7.2, 7.2), 1.6, 1.6), z, z + 3.5, 0.1), icon, 0); if (n == "Star") Fixed(Mesh.Slab(star, z, z + 3.5, 0.1), icon, 0);
            }
            Fixed(Mesh.Round(new Point(220, 109), front(220, 109), 2.2, -2, 2.2, 0.5, 0, 0.6), dark, 0);
            var hub = PadView.Pad; double face = front(hub.X, hub.Y);
            Fixed(Mesh.Round(hub, face, 37, -6, 37, 0.3, 36, 0.5, 34, 0.2, 0, 0.2), shell, 0.1); Fixed(Mesh.Slab(cross, face - 6, face + 0.9, 0.3), dark, 0);
            Key("Hub", Mesh.Slab(new RectangleGeometry(new Rect(hub.X - 10.5, hub.Y - 10.5, 21, 21)), face - 6, face + 7, 0.5), new Vector3D()); Fixed(Mesh.Round(hub, face, 6.5, 6.5, 6.5, 7.3, 5.5, 7.4, 0, 7.1), metal, 0.1);
            foreach (var n in new[] { "Up", "Down", "Left", "Right" })
            {
                bool tall = n == "Up" || n == "Down"; double sign = n == "Up" || n == "Left" ? -1 : 1, mid = 20.4; var q = tall ? new Point(hub.X, hub.Y + sign * mid) : new Point(hub.X + sign * mid, hub.Y); double w = tall ? 21 : 19.5, h = tall ? 19.5 : 21;
                Key(n, Mesh.Slab(new RectangleGeometry(new Rect(q.X - w / 2, q.Y - h / 2, w, h), 2.5, 2.5), face - 6, face + 8, 1.8), new Vector3D(0, 0, -2.6));
            }
            for (int i = 0; i < 2; i++)
            {
                string n = i == 0 ? "L3" : "R3"; var p = PadView.Spot(n); double z = front(p.X, p.Y); var pivot = Mesh.At(p.X, p.Y, z - 8);
                Fixed(Mesh.Round(p, z, 33, -6, 33, 0.3, 32, 0.6, 31, 0.4), shell, 0.1, n);
                Fixed(Mesh.Round(p, z, 31, -12, 31, 5, 29.6, 6.6, 26, 6.4, 24.5, 4, 24, 0), collar[i], 0.15, n); Fixed(Mesh.Round(p, z, 25, 0.5, 14, -1.5, 0, -2), dark, 0, n);
                tilt[i] = new RotateTransform3D(lean[i], pivot);
                Fixed(Mesh.Round(p, z, 12, -6, 9, 6, 9, 17, 0, 17), dark, 0.1, n, tilt[i]);
                Key(n, Mesh.Round(p, z, 16, 15.5, 20.4, 17, 21.6, 19, 21.2, 22, 19, 23.4, 16.6, 23.4, 14.4, 21.8, 7, 20.8, 0, 20.6), new Vector3D(0, 0, -3), tilt[i]);
            }
            // The dark plate on the back, where the adapter is stored, and the 2.4G / Bluetooth switch below it.
            double plate = back(220, 122); Fixed(Mesh.Slab(new RectangleGeometry(new Rect(180, 98, 80, 48), 7, 7), plate - 1, plate + 6, 0.6), dark, 0.12);
            double sw = back(220, 162); Fixed(Mesh.Slab(new RectangleGeometry(new Rect(211, 158, 18, 8), 3.9, 3.9), sw - 0.8, sw + 6, 0.5), dark, 0.1); Fixed(Mesh.Slab(new EllipseGeometry(new Point(224, 162), 3.4, 3.4), sw - 4, sw + 4, 1), shell, 0.2);
            Model.Children.Add(labels);
            Colour("White");
        }

        public void Colour(string name)
        {
            if (colours == name) return; colours = name;
            string[] c = Palette.Get(name);
            shell.Color = C(c[0]); ring.Color = C(c[2]); flat.Color = Mix(C(c[0]), C(c[1]), name == "Black" ? 0.6 : name == "Green" ? 0.1 : 0.25);
            // Letters are dark on light buttons and light on dark ones.
            Color ink = C("#202426"), pale = C("#E4E2DD"); Func<Color, bool> light = k => Palette.Light(k.R, k.G, k.B); icon.Color = light(flat.Color) ? C("#3A4043") : C("#B9B7B2");
            foreach (var l in letters) l.Key.Color = l.Key.AmbientColor = light(l.Value.Length == 1 ? C(c[1]) : l.Value == "View" || l.Value == "Menu" ? flat.Color : C(c[4])) ? ink : pale;
            foreach (var p in parts.Values)
            {
                string n = p.Name; p.On = -1;
                p.Normal = n == "L3" || n == "R3" ? C(c[3]) : n == "View" || n == "Menu" || n == "Home" ? flat.Color : n.Length == 2 && n != "Up" ? C(c[4]) : C(c[1]);
            }
        }

        public string NameOf(Model3D m) { string n; return names.TryGetValue(m, out n) ? n : null; }

        // Only changes what is different from last time, so an idle controller costs nothing.
        public void Show(PadState s, Vec l, Vec r, double tl, double tr, string picked, string hover)
        {
            foreach (var p in parts.Values)
            {
                double on = p.Name == "LT" ? tl : p.Name == "RT" ? tr : Inputs.Down(s.Buttons, p.Name) ? 1 : 0; int mark = hover == p.Name ? 2 : picked == p.Name ? 1 : 0;
                if (Math.Abs(on - p.On) < 0.004 && mark == p.Mark) continue;
                p.On = on; p.Mark = mark;
                p.Brush.Color = Mix(p.Normal, Live, Math.Max(on, mark * 0.3)); p.Glow.Color = Mix(Colors.Black, Live, on * 0.35 + mark * 0.06);
                p.Move.OffsetX = p.Press.X * on; p.Move.OffsetY = p.Press.Y * on; p.Move.OffsetZ = p.Press.Z * on;
            }
            Lean(0, l); Lean(1, r);
            Rim(0, l); Rim(1, r);
        }
        // A moved stick gets an amber collar.
        void Rim(int i, Vec v) { var c = v.X != 0 || v.Y != 0 ? Live : ring.Color; if (collar[i].Color != c) collar[i].Color = c; }
        void Lean(int i, Vec v)
        {
            double size = Math.Min(1, Math.Sqrt(v.X * v.X + v.Y * v.Y)), angle = size * 17;
            if (Math.Abs(lean[i].Angle - angle) < 0.05 && size < 0.001) return;
            if (size > 0.001) lean[i].Axis = new Vector3D(-v.Y, v.X, 0);
            lean[i].Angle = angle;
        }
    }

    // The window onto the model. Drag to turn it freely, scroll to zoom, or turn it to one of the named sides.
    public class SolidView : Border
    {
        readonly PadSolid solid; readonly Viewport3D view = new Viewport3D { ClipToBounds = true }; readonly PerspectiveCamera camera = new PerspectiveCamera { LookDirection = new Vector3D(0, 0, -1), UpDirection = new Vector3D(0, 1, 0), FieldOfView = 20 };
        readonly QuaternionRotation3D turn = new QuaternionRotation3D(); readonly Point3D middle = new Point3D(0, 2, -24);
        Point from; bool dragging, moved; string hover; double zoom = 1;
        public event Action<string> Pick, Hovered, Turned;
        // The side being shown, or null after turning it by hand.
        public string Side { get; private set; }

        public SolidView(PadSolid solid)
        {
            this.solid = solid;
            var t = new Transform3DGroup(); t.Children.Add(new TranslateTransform3D(-middle.X, -middle.Y, -middle.Z)); t.Children.Add(new RotateTransform3D(turn));
            var lights = new Model3DGroup(); lights.Children.Add(new AmbientLight(Color.FromRgb(92, 94, 98))); lights.Children.Add(new DirectionalLight(Color.FromRgb(150, 148, 142), new Vector3D(0.35, -0.75, -0.75))); lights.Children.Add(new DirectionalLight(Color.FromRgb(52, 56, 64), new Vector3D(-0.7, 0.2, -0.6)));
            view.Children.Add(new ModelVisual3D { Content = lights }); view.Children.Add(new ModelVisual3D { Content = solid.Model, Transform = t });
            view.Camera = camera; view.IsHitTestVisible = false; Child = view; Background = Brushes.Transparent; Cursor = Cursors.Hand;
            ToolTip = "Drag to turn. Scroll to zoom. Double-click to put it back. Click a button to change what it does.";
            // Drawn into a picture of its own size. Otherwise Windows smooths the edges over the whole window, which takes about 80 MB more.
            Loaded += (s, e) => { var at = PresentationSource.FromVisual(this); if (at != null && at.CompositionTarget != null) view.CacheMode = new BitmapCache(at.CompositionTarget.TransformToDevice.M11); };
            SizeChanged += (s, e) => Fit(); Side = "Front"; turn.Quaternion = Facing(Side);
        }

        // Left stays left on every side, so the back runs from bottom to top.
        static Quaternion Facing(string side) { return new Quaternion(new Vector3D(1, 0, 0), side == "Back" ? 143 : side == "Top" ? 82 : 8); }

        public void Face(string side, bool smooth)
        {
            var now = turn.Quaternion; var to = Facing(side); turn.BeginAnimation(QuaternionRotation3D.QuaternionProperty, null);
            if (smooth && SystemParameters.ClientAreaAnimation)
            {
                turn.Quaternion = to;
                turn.BeginAnimation(QuaternionRotation3D.QuaternionProperty, new QuaternionAnimation(now, to, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
            }
            else turn.Quaternion = to;
            SetSide(side);
        }
        void SetSide(string side) { if (side == Side) return; Side = side; if (Turned != null) Turned(side); }

        // Turns only when the named control faces away.
        public void Reveal(string name)
        {
            bool back = name == "PL" || name == "PR", shoulder = name == "LB" || name == "RB" || name == "LT" || name == "RT", top = shoulder || name == "L4" || name == "R4";
            var q = (Quaternion)turn.GetAnimationBaseValue(QuaternionRotation3D.QuaternionProperty); var m = new Matrix3D(); m.Rotate(q);
            var facing = m.Transform(back ? new Vector3D(0, 0, -1) : top ? new Vector3D(0, 1, 0) : new Vector3D(0, 0, 1));
            if (facing.Z < (shoulder ? 0.1 : 0.3)) Face(back ? "Back" : top ? "Top" : "Front", true);
        }

        void Fit()
        {
            if (ActualWidth < 10 || ActualHeight < 10) return;
            double wide = Math.Max(384, 290 * ActualWidth / ActualHeight) / zoom; camera.Position = new Point3D(0, 0, wide / 2 / Math.Tan(camera.FieldOfView * Math.PI / 360) + 40);
        }
        string Hit(Point p)
        {
            string found = null; bool done = false;
            VisualTreeHelper.HitTest(view, null, r => { var m = r as RayMeshGeometry3DHitTestResult; if (m != null && !done) { done = true; found = solid.NameOf(m.ModelHit); } return HitTestResultBehavior.Stop; }, new PointHitTestParameters(p));
            return found;
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { zoom = 1; Fit(); Face(Side ?? "Front", true); return; }
            from = e.GetPosition(this); dragging = CaptureMouse(); moved = false;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (!dragging) { Hover(Hit(p)); return; }
            var by = p - from; if (!moved && by.Length < 4) return;
            moved = true; TurnBy(by);
            from = p;
        }
        // Turned around the screen's own axes, so it follows the pointer from any side.
        public void TurnBy(Vector by)
        {
            if (by.Length == 0) return;
            var now = turn.Quaternion; turn.BeginAnimation(QuaternionRotation3D.QuaternionProperty, null);
            var q = new Quaternion(new Vector3D(by.Y, by.X, 0), by.Length * 0.5) * now; q.Normalize(); turn.Quaternion = q; SetSide(null);
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!dragging) return; ReleaseMouseCapture();
            if (!moved) { var n = Hit(e.GetPosition(this)); if (n != null && Pick != null) Pick(n); }
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e) { zoom = Num.Clamp(zoom * Math.Pow(1.1, e.Delta / 120.0), 0.8, 2.5); Fit(); e.Handled = true; }
        protected override void OnLostMouseCapture(MouseEventArgs e) { dragging = false; }
        protected override void OnMouseLeave(MouseEventArgs e) { Hover(null); }
        void Hover(string n) { if (n == hover) return; hover = n; if (Hovered != null) Hovered(n); }
    }
}
