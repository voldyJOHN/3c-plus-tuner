// Controller maths, calibration, mapping and profiles.
// SAFETY: this app talks to the real controller only through XInput (read state, set vibration).
// It never opens the 8BitDo vendor HID interface, so it cannot send firmware, bootloader or
// factory calibration commands. Keep it that way.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Windows parts are loaded from the Windows folder only, never from a file placed next to the app.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PadTuner
{
    public class StickSettings
    {
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public double MinX { get; set; }
        public double MaxX { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        public double DeadZone { get; set; }
        public double OuterZone { get; set; }
        public double AntiDeadZone { get; set; }
        public double Curve { get; set; }
        public bool InvertY { get; set; }
        public string Mode { get; set; }   // None, WASD, Arrows, Mouse

        public StickSettings()
        {
            ResetCalibration();
            DeadZone = 0.08; OuterZone = 0.98; AntiDeadZone = 0; Curve = 1; Mode = "None";
        }

        public void CopyTuningFrom(StickSettings other)
        {
            DeadZone = other.DeadZone; OuterZone = other.OuterZone;
            AntiDeadZone = other.AntiDeadZone; Curve = other.Curve; InvertY = other.InvertY;
        }

        public void ResetCalibration()
        {
            CenterX = 0; CenterY = 0; MinX = -1; MaxX = 1; MinY = -1; MaxY = 1;
        }

        public void Clean()
        {
            CenterX = Num.Fix(CenterX, -0.35, 0.35, 0);
            CenterY = Num.Fix(CenterY, -0.35, 0.35, 0);
            MinX = Num.Fix(MinX, -1, -0.5, -1); MaxX = Num.Fix(MaxX, 0.5, 1, 1);
            MinY = Num.Fix(MinY, -1, -0.5, -1); MaxY = Num.Fix(MaxY, 0.5, 1, 1);
            DeadZone = Num.Fix(DeadZone, 0, 0.5, 0.08);
            OuterZone = Num.Fix(OuterZone, 0.6, 1, 0.98);
            AntiDeadZone = Num.Fix(AntiDeadZone, 0, 0.5, 0);
            Curve = Num.Fix(Curve, 0.4, 3, 1);
            if (Array.IndexOf(new[] { "None", "WASD", "Arrows", "Mouse", "Scroll" }, Mode) < 0) Mode = "None";
        }
    }

    public class TriggerSettings
    {
        public double Start { get; set; }
        public double End { get; set; }
        public TriggerSettings() { Start = 0.05; End = 0.98; }
        public void Clean() { Start = Num.Fix(Start, 0, 0.6, 0.05); End = Num.Fix(End, Math.Max(0.2, Start + 0.05), 1, 0.98); }
    }

    // How a vibration test changes over time. X and Y scale the left and right motor.
    public static class RumblePattern
    {
        public static readonly string[] Names = { "Steady", "Pulse", "Heartbeat", "Wave", "Build-up" };
        public static Vec At(string name, double t)
        {
            double k = 1;
            if (name == "Pulse") k = t % 0.8 < 0.25 ? 1 : 0;
            else if (name == "Heartbeat") { double b = t % 1.6; k = b < 0.14 ? 1 : b >= 0.4 && b < 0.54 ? 0.7 : 0; }
            else if (name == "Build-up") k = (1 + Math.Floor(t % 3 / 3 * 16)) / 16;   // from light to full in three seconds
            else if (name == "Wave") { double side = Math.Round((0.5 - 0.5 * Math.Cos(Math.PI * t)) * 16) / 16; return new Vec(1 - side, side); }   // left, right and back in two seconds
            return new Vec(k, k);
        }
    }

    // Why an option cannot work right now, shown beside it. Empty when it can.
    public static class Why
    {
        public static string Vibration(bool connected, bool bluetooth, string mode)
        {
            return !connected ? "Connect the controller to test its motors."
                : bluetooth ? "Vibration does not work over Bluetooth, here or in games. Slide the switch on the back of the controller to 2.4G and use the USB adapter."
                : mode == "Off" ? "Vibration is off. Choose Normal or Custom to test it." : "";
        }
        public static string Extra(bool connected, bool bluetooth)
        {
            const string copy = "With the adapter it can still copy another button: on the controller, hold it with the button to copy, then press the square button.";
            return bluetooth ? "Works now, over Bluetooth. If a back paddle does nothing, unlock it with the small switch beside it."
                : connected ? "Cannot be mapped over the USB adapter or cable, only over Bluetooth. " + copy : "Needs the controller connected by Bluetooth. " + copy;
        }
    }

    // The colours of the controller picture: body, front buttons, stick rings, sticks, then bumpers, triggers and paddles.
    public static class Palette
    {
        static readonly string[] White = { "#E9E7E2", "#B9B8B4", "#A3A29E", "#9A9996", "#BDBBB6" }, Black = { "#34363C", "#4A4D54", "#B9B7B2", "#3C3F44", "#C4C2BD" }, Green = { "#5E7A4E", "#B9CB5E", "#7A4432", "#B9CB5E", "#8A4E3C" };
        public static bool Valid(string s) { return s != null && System.Text.RegularExpressions.Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}(,#[0-9A-Fa-f]{6}){4}\\z"); }
        public static string[] Get(string look) { return Valid(look) ? look.Split(',') : look == "Black" ? (string[])Black.Clone() : look == "Green" ? (string[])Green.Clone() : (string[])White.Clone(); }
        public static string With(string look, int part, string colour) { var c = Get(look); c[part] = colour; return string.Join(",", c); }
        // Whether dark letters are easier to read on this colour than light ones.
        public static bool Light(int r, int g, int b) { return (0.299 * r + 0.587 * g + 0.114 * b) / 255 > 0.46; }
    }

    public class Profile
    {
        public string Name { get; set; }
        public StickSettings Left { get; set; }
        public StickSettings Right { get; set; }
        public TriggerSettings LeftTrigger { get; set; }
        public TriggerSettings RightTrigger { get; set; }
        public Dictionary<string, string> Buttons { get; set; }
        public Dictionary<string, string> PadButtons { get; set; }   // game mode: only changes from normal are stored
        public double MouseSpeed { get; set; }
        public string RumbleMode { get; set; }   // Normal, Custom, Off
        public double RumbleLeft { get; set; }
        public double RumbleRight { get; set; }
        public bool RumbleSwap { get; set; }
        public double ScrollSpeed { get; set; }   // wheel clicks per second at full tilt
        public List<string> Turbo { get; set; }   // game mode: buttons that repeat while held
        public double TurboRate { get; set; }     // presses per second
        public bool SwapSticks { get; set; }      // game mode
        public bool SticksChosen { get; set; }    // you chose what the sticks do in keyboard and mouse mode
        public string Shell { get; set; }         // colour of the picture: White, Black, Green or Own
        public string OwnColours { get; set; }    // the five colours used for Own, such as "#102030,..."
        public List<string> Apps { get; set; }    // programs that switch this profile on
        public string App { get; set; }           // the one program older versions stored; Clean moves it to Apps
        public string AppMode { get; set; }       // None, Game, Keyboard
        public string GameType { get; set; }      // Story, FPS or "" for your own settings

        public Profile()
        {
            Name = "Default"; Left = new StickSettings(); Right = new StickSettings();
            LeftTrigger = new TriggerSettings(); RightTrigger = new TriggerSettings();
            Buttons = new Dictionary<string, string>(); PadButtons = new Dictionary<string, string>(); MouseSpeed = 1200;
            RumbleMode = "Normal"; RumbleLeft = RumbleRight = 1;
            ScrollSpeed = 12; Turbo = new List<string>(); TurboRate = 10; App = ""; GameType = ""; Apps = new List<string>(); AppMode = "None"; Shell = "White"; OwnColours = "";
        }

        // What the real motors should do when a game asks for this much vibration.
        public Vec Vibration(double l, double r)
        {
            if (RumbleMode == "Off") return new Vec(0, 0);
            if (RumbleMode != "Custom") return new Vec(Num.Clamp(l, 0, 1), Num.Clamp(r, 0, 1));
            if (RumbleSwap) { double t = l; l = r; r = t; }
            return new Vec(Num.Clamp(l * RumbleLeft, 0, 1), Num.Clamp(r * RumbleRight, 0, 1));
        }

        // Turning on keyboard and mouse mode should move the pointer straight away, unless you chose otherwise.
        public bool NeedsPointer() { return !SticksChosen && Left.Mode == "None" && Right.Mode == "None"; }
        public void UsePointer()
        {
            Left.Mode = "Mouse"; Right.Mode = "Scroll";
            // Clicks are added only where that leaves your own choices alone.
            if (!Buttons.ContainsValue("Mouse:Left") && !Buttons.ContainsKey("LT")) Buttons["LT"] = "Mouse:Left";
            if (!Buttons.ContainsValue("Mouse:Right") && !Buttons.ContainsKey("RT")) Buttons["RT"] = "Mouse:Right";
        }

        // The name of a ready-made look, or your own five colours.
        public string Look() { return Shell == "Own" && OwnColours != "" ? OwnColours : Shell; }

        public void Clean()
        {
            if (Left == null) Left = new StickSettings();
            if (Right == null) Right = new StickSettings();
            if (LeftTrigger == null) LeftTrigger = new TriggerSettings();
            if (RightTrigger == null) RightTrigger = new TriggerSettings();
            Left.Clean(); Right.Clean(); LeftTrigger.Clean(); RightTrigger.Clean();
            MouseSpeed = Num.Fix(MouseSpeed, 200, 4000, 1200);
            if (RumbleMode != "Custom" && RumbleMode != "Off") RumbleMode = "Normal";
            ScrollSpeed = Num.Fix(ScrollSpeed, 2, 40, 12); TurboRate = Num.Fix(TurboRate, 4, 20, 10);
            Turbo = Turbo == null ? new List<string>() : Turbo.Where(n => Inputs.All.Contains(n)).Distinct().ToList();
            Apps = (Apps ?? new List<string>()).Concat(new[] { App }).Select(a => (a ?? "").Trim())
                .Where(a => a != "" && a.Length <= 100).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
            App = "";
            if (PadTuner.GameType.Find(GameType) == null) GameType = "";
            if (!Palette.Valid(OwnColours)) OwnColours = "";
            if (Shell != "Black" && Shell != "Green" && (Shell != "Own" || OwnColours == "")) Shell = "White";
            if (AppMode != "Game" && AppMode != "Keyboard") AppMode = "None";
            RumbleLeft = Num.Fix(RumbleLeft, 0, 1.5, 1); RumbleRight = Num.Fix(RumbleRight, 0, 1.5, 1);
            var b = new Dictionary<string, string>();
            if (Buttons != null)
                foreach (var kv in Buttons)
                    if (Inputs.All.Contains(kv.Key) && kv.Value != null && Actions.Valid(kv.Value) && kv.Value != "None")
                        b[kv.Key] = kv.Value;
            Buttons = b;
            var g = new Dictionary<string, string>();
            if (PadButtons != null)
                foreach (var kv in PadButtons)
                    if (Inputs.All.Contains(kv.Key) && (kv.Value == "Off" || Inputs.Names.Contains(kv.Value)) && kv.Key != kv.Value)
                        g[kv.Key] = kv.Value;
            PadButtons = g;
        }

        public Profile Copy()
        {
            var s = new JavaScriptSerializer();
            var p = s.Deserialize<Profile>(s.Serialize(this));
            p.Clean();
            return p;
        }

        public static Profile Desktop()
        {
            var p = new Profile { Name = "Desktop mouse" };
            p.Left.Mode = "Mouse"; p.Left.Curve = 1.8;
            p.Buttons["A"] = "Mouse:Left"; p.Buttons["B"] = "Mouse:Right";
            p.Buttons["LT"] = "Mouse:Left"; p.Buttons["RT"] = "Mouse:Right"; p.Buttons["LB"] = "Wheel:Up"; p.Buttons["RB"] = "Wheel:Down";
            p.Buttons["Up"] = "Key:38"; p.Buttons["Down"] = "Key:40";
            p.Buttons["Left"] = "Key:37"; p.Buttons["Right"] = "Key:39";
            p.Buttons["Menu"] = "Key:13"; p.Buttons["View"] = "Key:27";
            return p;
        }
    }

    // Both modes stay off while these run.
    public static class Num
    {
        public static double Clamp(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }
        public static double Fix(double v, double lo, double hi, double fallback)
        {
            return double.IsNaN(v) || double.IsInfinity(v) ? fallback : Clamp(v, lo, hi);
        }
        public static double Axis(short v) { return v < 0 ? v / 32768.0 : v / 32767.0; }
    }

    public struct Vec { public double X, Y; public Vec(double x, double y) { X = x; Y = y; } }

    public static class Shape
    {
        static double Scale(double v, double center, double min, double max)
        {
            double d = v - center;
            return d >= 0 ? d / Math.Max(0.2, max - center) : d / Math.Max(0.2, center - min);
        }

        public static double Radius(double rawX, double rawY, StickSettings s)
        {
            double x = Scale(rawX, s.CenterX, s.MinX, s.MaxX);
            double y = Scale(rawY, s.CenterY, s.MinY, s.MaxY);
            return Math.Sqrt(x * x + y * y);
        }

        // Calibration, then a round dead zone, then the response curve. The stick's angle is kept.
        public static Vec Stick(double rawX, double rawY, StickSettings s)
        {
            double x = Scale(rawX, s.CenterX, s.MinX, s.MaxX);
            double y = Scale(rawY, s.CenterY, s.MinY, s.MaxY);
            if (s.InvertY) y = -y;
            double r = Math.Sqrt(x * x + y * y);
            if (r <= s.DeadZone || r < 1e-9) return new Vec(0, 0);
            double t = Num.Clamp((r - s.DeadZone) / Math.Max(0.05, s.OuterZone - s.DeadZone), 0, 1);
            double o = s.AntiDeadZone + (1 - s.AntiDeadZone) * Math.Pow(t, s.Curve);
            return new Vec(x / r * o, y / r * o);
        }

        public static double Trigger(byte raw, TriggerSettings s)
        {
            return Num.Clamp((raw / 255.0 - s.Start) / Math.Max(0.05, s.End - s.Start), 0, 1);
        }
    }

    public class PadState
    {
        public bool Connected;
        public int Slot = -1;
        public int Buttons;      // the low 16 bits are the Xbox ones; L4, R4, PL and PR come above them
        public double LX, LY, RX, RY;
        public byte LT, RT;
        public int Battery = -1;
    }

    public static class Inputs
    {
        public static readonly string[] Names = { "A", "B", "X", "Y", "LB", "RB", "LT", "RT", "View", "Menu", "L3", "R3", "Up", "Down", "Left", "Right", "Home" };
        // These have their own signal only over Bluetooth.
        public static readonly string[] Extra = { "L4", "R4", "PL", "PR" };
        static readonly Dictionary<string, int> Bits = new Dictionary<string, int> {
            {"Up",1},{"Down",2},{"Left",4},{"Right",8},{"Menu",0x10},{"View",0x20},{"L3",0x40},{"R3",0x80},{"Home",0x400},
            {"LB",0x100},{"RB",0x200},{"A",0x1000},{"B",0x2000},{"X",0x4000},{"Y",0x8000},
            {"L4",0x10000},{"R4",0x20000},{"PL",0x40000},{"PR",0x80000} };
        public const int ExtraBits = 0xF0000;
        public static readonly string[] All = Names.Concat(Extra).ToArray();
        public static ushort Bit(string name) { int b; return Bits.TryGetValue(name, out b) ? (ushort)b : (ushort)0; }
        public static bool Down(int buttons, string name)
        {
            int b; return Bits.TryGetValue(name, out b) && (buttons & b) != 0;
        }
    }

    public class ActionItem
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public override string ToString() { return Label; }
    }

    public static class Actions
    {
        public static readonly List<ActionItem> All = Build();
        public static readonly Dictionary<string, ActionItem> ById = All.ToDictionary(a => a.Id);

        static List<ActionItem> Build()
        {
            var l = new List<ActionItem>();
            Action<string, string> add = (id, label) => l.Add(new ActionItem { Id = id, Label = label });
            add("None", "Not mapped");
            add("Mouse:Left", "Left click"); add("Mouse:Right", "Right click"); add("Mouse:Middle", "Middle click");
            add("Mouse:Slow", "Slow pointer while held");
            add("Wheel:Up", "Scroll up"); add("Wheel:Down", "Scroll down");
            add("Key:32", "Space"); add("Key:13", "Enter"); add("Key:27", "Esc"); add("Key:9", "Tab"); add("Key:8", "Backspace");
            add("Key:160", "Shift"); add("Key:162", "Ctrl"); add("Key:164", "Alt");
            add("Key:38", "Up arrow"); add("Key:40", "Down arrow"); add("Key:37", "Left arrow"); add("Key:39", "Right arrow");
            add("Keys:164+9", "Switch window (Alt+Tab)"); add("Keys:91+68", "Show desktop (Win+D)");
            add("Keys:162+67", "Copy (Ctrl+C)"); add("Keys:162+86", "Paste (Ctrl+V)"); add("Keys:162+90", "Undo (Ctrl+Z)");
            add("Key:91", "Windows key"); add("Key:175", "Volume up"); add("Key:174", "Volume down"); add("Key:173", "Mute");
            add("Key:179", "Play or pause"); add("Key:176", "Next track"); add("Key:177", "Previous track");
            for (int c = 'A'; c <= 'Z'; c++) add("Key:" + c, ((char)c).ToString());
            for (int c = '0'; c <= '9'; c++) add("Key:" + c, ((char)c).ToString());
            for (int i = 1; i <= 12; i++) add("Key:" + (111 + i), "F" + i);
            add("Key:45", "Insert"); add("Key:46", "Delete"); add("Key:36", "Home key"); add("Key:35", "End"); add("Key:33", "Page up"); add("Key:34", "Page down");
            add("Key:20", "Caps Lock"); add("Key:44", "Print Screen");
            add("Key:189", "-"); add("Key:187", "="); add("Key:219", "["); add("Key:221", "]"); add("Key:220", "\\"); add("Key:186", ";"); add("Key:222", "'");
            add("Key:188", ","); add("Key:190", "."); add("Key:191", "/"); add("Key:192", "`");
            for (int i = 0; i <= 9; i++) add("Key:" + (96 + i), "Num " + i);
            add("Key:106", "Num *"); add("Key:107", "Num +"); add("Key:109", "Num -"); add("Key:110", "Num ."); add("Key:111", "Num /");
            return l;
        }

        // Your own combinations are stored as "Keys:162+160+83", held keys first.
        public const int MostKeys = 4;
        static readonly int[] HeldFirst = { 162, 164, 160, 91 };

        public static string[] KeysOf(string id)
        {
            return id.StartsWith("Keys:", StringComparison.Ordinal) ? id.Substring(5).Split('+').Select(k => "Key:" + k).ToArray() : new[] { id };
        }
        public static bool Valid(string id)
        {
            if (ById.ContainsKey(id)) return true;
            if (!id.StartsWith("Keys:", StringComparison.Ordinal)) return false;
            var keys = KeysOf(id);
            return keys.Length >= 2 && keys.Length <= MostKeys && keys.Distinct().Count() == keys.Length && keys.All(ById.ContainsKey);
        }
        public static string Label(string id)
        {
            ActionItem known; if (ById.TryGetValue(id, out known)) return known.Label;
            return string.Join("+", KeysOf(id).Select(k => k == "Key:91" ? "Win" : ById[k].Label));
        }
        // Returns null when a key cannot be used.
        public static string Combine(IEnumerable<int> codes)
        {
            var c = codes.Distinct().ToList();
            var order = HeldFirst.Where(c.Contains).Concat(c.Where(k => !HeldFirst.Contains(k))).ToList();
            string id = order.Count == 1 ? "Key:" + order[0] : "Keys:" + string.Join("+", order);
            return order.Count > 0 && Valid(id) ? id : null;
        }
    }

    public interface IOutput
    {
        void Press(string id);
        void Release(string id);
        void Wheel(int clicks);
        void Scroll(int delta);   // 120 is one wheel click
        void Move(int dx, int dy);
    }

    // Turns controller input into keyboard and mouse actions. It compares what should be held
    // with what is held, so two buttons on one key never leave that key stuck.
    public class Mapper
    {
        readonly IOutput output;
        readonly HashSet<string> held = new HashSet<string>();
        readonly HashSet<string> wheelHeld = new HashSet<string>();
        bool ltDown, rtDown;
        double fracX, fracY, fracW;
        readonly HashSet<string> want = new HashSet<string>(), wheels = new HashSet<string>();
        readonly List<string> drop = new List<string>();
        readonly Dictionary<string, string[]> chords = new Dictionary<string, string[]>();
        public Mapper(IOutput o) { output = o; }
        public int HeldCount { get { return held.Count; } }

        static bool Latch(bool was, double v) { return was ? v > 0.4 : v > 0.5; }

        public void Update(PadState s, Profile p, double dt)
        {
            if (!s.Connected) { ReleaseAll(); return; }
            want.Clear(); wheels.Clear(); bool slow = false;
            ltDown = Latch(ltDown, Shape.Trigger(s.LT, p.LeftTrigger));
            rtDown = Latch(rtDown, Shape.Trigger(s.RT, p.RightTrigger));
            foreach (var kv in p.Buttons)
            {
                bool down = kv.Key == "LT" ? ltDown : kv.Key == "RT" ? rtDown : Inputs.Down(s.Buttons, kv.Key);
                if (!down || kv.Value == "None") continue;
                if (kv.Value == "Mouse:Slow") slow = true;
                else if (kv.Value.StartsWith("Wheel:", StringComparison.Ordinal)) wheels.Add(kv.Value);
                else
                {
                    string[] keys;
                    if (!chords.TryGetValue(kv.Value, out keys)) chords[kv.Value] = keys = Actions.KeysOf(kv.Value);
                    foreach (string key in keys) want.Add(key);
                }
            }
            double mx = 0, my = 0, scroll = 0;
            Stick(Shape.Stick(s.LX, s.LY, p.Left), p.Left.Mode, want, ref mx, ref my, ref scroll);
            Stick(Shape.Stick(s.RX, s.RY, p.Right), p.Right.Mode, want, ref mx, ref my, ref scroll);

            drop.Clear(); foreach (var id in held) if (!want.Contains(id)) drop.Add(id);
            // HashSet enumeration order changes after removals. Release modifiers last.
            for (int pass = 0; pass < 2; pass++)
                foreach (var id in drop) if (Modifier(id) == (pass == 1)) { output.Release(id); held.Remove(id); }
            for (int pass = 0; pass < 2; pass++)
                foreach (var id in want) if (Modifier(id) == (pass == 0) && held.Add(id)) output.Press(id);
            foreach (var w in wheels) if (!wheelHeld.Contains(w)) output.Wheel(w == "Wheel:Up" ? 1 : -1);
            wheelHeld.Clear(); wheelHeld.UnionWith(wheels);

            dt = Num.Clamp(dt, 0, 0.05);
            double speed = p.MouseSpeed * (slow ? 0.3 : 1) * dt;
            fracX += mx * speed; fracY -= my * speed;
            // A quarter of a wheel click at a time feels smooth and still adds up correctly.
            fracW = scroll == 0 ? 0 : fracW + scroll * p.ScrollSpeed * 120 * dt;
            int iw = (int)Math.Truncate(fracW / 30) * 30; if (iw != 0) { output.Scroll(iw); fracW -= iw; }
            int ix = (int)Math.Truncate(fracX), iy = (int)Math.Truncate(fracY);
            if (ix != 0 || iy != 0) { output.Move(ix, iy); fracX -= ix; fracY -= iy; }
        }

        static void Stick(Vec v, string mode, HashSet<string> want, ref double mx, ref double my, ref double scroll)
        {
            if (mode == "Scroll") { scroll += v.Y; return; }
            if (mode == "Mouse") { mx += v.X; my += v.Y; return; }
            if (mode != "WASD" && mode != "Arrows") return;
            bool w = mode == "WASD";
            if (v.Y > 0.38) want.Add(w ? "Key:87" : "Key:38");
            if (v.Y < -0.38) want.Add(w ? "Key:83" : "Key:40");
            if (v.X < -0.38) want.Add(w ? "Key:65" : "Key:37");
            if (v.X > 0.38) want.Add(w ? "Key:68" : "Key:39");
        }

        static bool Modifier(string id)
        {
            return id == "Key:162" || id == "Key:164" || id == "Key:160" || id == "Key:91";
        }

        public void ReleaseAll()
        {
            if (held.Count != 0)
            {
                foreach (var id in held) if (!Modifier(id)) output.Release(id);
                foreach (var id in held) if (Modifier(id)) output.Release(id);
            }
            held.Clear(); wheelHeld.Clear(); ltDown = rtDown = false; fracX = fracY = fracW = 0;
        }
    }

    // Software calibration. Results live in the profile on the PC, never in the controller.
    public class Calibrator
    {
        public const double Settle = 1.5, CenterTime = 2.5, RangeTime = 9;
        // Snapshot arrays are read only by Apply after sampling has finished.
        internal Calibrator Snapshot() { return (Calibrator)MemberwiseClone(); }
        public string Phase = "Settle";  // Settle, Center, Range, Done, Failed
        public string Error = "";
        public double Left0;             // seconds left in this phase
        double t;
        int n;
        readonly double[] sum = new double[4], lo = { 9, 9, 9, 9 }, hi = { -9, -9, -9, -9 };
        readonly double[] center = new double[4], noise = new double[4];
        readonly double[] min = new double[4], max = new double[4];

        public bool Active { get { return Phase == "Settle" || Phase == "Center" || Phase == "Range"; } }
        public void Fail(string why) { Phase = "Failed"; Error = why; }

        public void Feed(PadState s, double dt)
        {
            if (!Active) return;
            if (!s.Connected) { Fail("The controller disconnected. Nothing was changed."); return; }
            if (dt > 1) { Fail("Calibration interrupted. Try again."); return; }
            double[] v = { s.LX, s.LY, s.RX, s.RY };
            t += dt;
            if (Phase == "Settle")
            {
                Left0 = Settle - t;
                if (t >= Settle) { Phase = "Center"; t = 0; }
            }
            else if (Phase == "Center")
            {
                n++;
                for (int i = 0; i < 4; i++) { sum[i] += v[i]; lo[i] = Math.Min(lo[i], v[i]); hi[i] = Math.Max(hi[i], v[i]); }
                Left0 = CenterTime - t;
                if (t < CenterTime) return;
                for (int i = 0; i < 4; i++)
                {
                    center[i] = sum[i] / n; noise[i] = Math.Max(hi[i] - center[i], center[i] - lo[i]);
                    if (hi[i] - lo[i] > 0.15) { Fail("A stick moved while it should have been resting. Nothing was changed."); return; }
                    if (Math.Abs(center[i]) > 0.3) { Fail("A stick rests too far from the middle to correct. Nothing was changed."); return; }
                    min[i] = center[i]; max[i] = center[i];
                }
                Phase = "Range"; t = 0;
            }
            else
            {
                for (int i = 0; i < 4; i++) { min[i] = Math.Min(min[i], v[i]); max[i] = Math.Max(max[i], v[i]); }
                Left0 = RangeTime - t;
                if (t < RangeTime) return;
                for (int i = 0; i < 4; i++)
                    if (min[i] > -0.6 || max[i] < 0.6) { Fail("The sticks did not reach every edge. Nothing was changed."); return; }
                Phase = "Done";
            }
        }

        public void Apply(Profile p)
        {
            if (Phase != "Done") return;
            Set(p.Left, 0); Set(p.Right, 2); p.Clean();
        }

        void Set(StickSettings s, int i)
        {
            s.CenterX = center[i]; s.CenterY = center[i + 1];
            s.MinX = min[i]; s.MaxX = max[i]; s.MinY = min[i + 1]; s.MaxY = max[i + 1];
            s.DeadZone = Math.Round(Num.Clamp(Math.Max(noise[i], noise[i + 1]) * 1.5 + 0.03, 0.03, 0.25), 2);
        }
    }

    public sealed class Preferences
    {
        public bool KeepInTray { get; set; }
        public bool Hotkey { get; set; }
        public bool Startup { get; set; }
        public bool Flat { get; set; }          // flat pictures instead of the 3D model
        public int Modifiers { get; set; }
        public int KeyCode { get; set; }
        public string LastProfile { get; set; }   // opened again next time
        public int LastBattery { get; set; }      // the last level read over Bluetooth, or -1
        public long BatteryAt { get; set; }       // when, in UTC ticks
        public Preferences() { Hotkey = true; Modifiers = 3; KeyCode = 'M'; LastBattery = -1; }
        public Preferences Copy() { return (Preferences)MemberwiseClone(); }

        public static Preferences Read(string path)
        {
            if (!File.Exists(path)) return new Preferences();
            try { return new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(path)) ?? new Preferences(); }
            catch (Exception) { return new Preferences(); }
        }
        public void Save(string path)
        {
            File.WriteAllText(path + ".tmp", new JavaScriptSerializer().Serialize(this));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }
    }

    internal static class Shortcut
    {
        // Win32 MOD_ALT, MOD_CONTROL and MOD_SHIFT. Exclude modifier keys and reserved F12.
        public static bool Valid(int modifiers, int key)
        {
            return modifiers > 0 && modifiers <= 7 && key >= 8 && key <= 254 &&
                !(key >= 16 && key <= 18) && !(key >= 160 && key <= 165) &&
                key != 91 && key != 92 && key != 123 && key != 231;
        }

        public static bool Choose(Preferences p, bool firstRun, Func<int, int, bool> reserve)
        {
            if (Valid(p.Modifiers, p.KeyCode) && reserve(p.Modifiers, p.KeyCode)) return true;
            if (!firstRun) return false;
            foreach (int key in new[] { (int)'T', 'J', 'G', 'Y' })
            {
                if (!reserve(3, key)) continue;
                p.Modifiers = 3; p.KeyCode = key; return true;
            }
            return false;
        }
    }

    internal sealed class ModeChord
    {
        const int View = 32, Menu = 16, Pair = View | Menu, Directions = 12;
        public const int NoCommand = 2;
        const double ChordWindow = 0.120, TapDuration = 0.060;
        int previous, swallowed;
        double since;
        bool paired, used;

        struct Button
        {
            public double Started;
            double tapUntil;
            bool passed;

            public bool Update(bool down, bool wasDown, double now)
            {
                if (down && !wasDown) { Started = now; passed = false; }
                if (down && now >= Started + ChordWindow) passed = true;
                if (!down && wasDown && !passed) tapUntil = now + TapDuration;
                return (down && passed) || now < tapUntil;
            }
        }
        Button view, menu;

        public static string Cycle(string current, int direction)
        {
            if (direction == 0) return "None";
            string[] modes = { "None", "Keyboard", "Game" };
            return modes[(Array.IndexOf(modes, current) + direction + 3) % 3];
        }

        // Resolve the chord before forwarding either button on the boundary sample.
        // Once recognized, consume both buttons until both are up, even across a mode change.
        public int Filter(int raw, double now, out int command)
        {
            command = NoCommand;
            int pair = raw & Pair, directions = raw & Directions;
            swallowed &= raw;
            bool showView = view.Update((raw & View) != 0, (previous & View) != 0, now);
            bool showMenu = menu.Update((raw & Menu) != 0, (previous & Menu) != 0, now);
            if (!paired && pair == Pair && Math.Abs(view.Started - menu.Started) <= ChordWindow + 1e-9)
            {
                paired = true; used = false; since = now;
            }

            int output = raw & ~Pair;
            if (paired)
            {
                if (pair == Pair)
                {
                    swallowed |= directions;
                    int edge = directions & ~previous;
                    if (directions != 0) used = true;
                    if (directions != Directions && edge != 0) command = edge == 8 ? 1 : -1;
                    if (!used && now >= since + 1) { command = 0; used = true; }
                }
                else if (pair == 0) { paired = false; view = menu = new Button(); }
                else since = now;
            }
            else
            {
                if (showView) output |= View;
                if (showMenu) output |= Menu;
            }
            previous = raw;
            return output & ~swallowed;
        }

        public void Reset()
        {
            previous = swallowed = 0; paired = used = false;
            view = menu = new Button();
        }
    }

    public class ProfileStore
    {
        readonly string dir;
        public ProfileStore(string folder) { dir = folder; Directory.CreateDirectory(dir); }

        public static bool ValidName(string n)
        {
            return !string.IsNullOrWhiteSpace(n) && n.Length <= 40 && n == n.Trim() && !n.EndsWith(".")
                && n.All(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_')
                && !System.Text.RegularExpressions.Regex.IsMatch(n, "^(con|prn|aux|nul|com[0-9]|lpt[0-9])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        string PathOf(string name)
        {
            if (!ValidName(name)) throw new ArgumentException("Invalid profile name.");
            return Path.Combine(dir, name + ".json");
        }

        public Profile LoadOrRecover(string name, out bool recovered)
        {
            recovered = false;
            try { return Load(name); }
            catch (InvalidDataException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (FormatException) { }
            catch (OverflowException) { }
            // Never replace an earlier recovery copy or overwrite a file we couldn't read.
            string path = PathOf(name);
            string backup = path + ".damaged";
            for (int i = 2; File.Exists(backup); i++) backup = path + ".damaged." + i;
            File.Copy(path, backup, false);
            recovered = true;
            return new Profile { Name = name };
        }
        public string Folder { get { return dir; } }
        // Moves a profile aside instead of deleting it.
        public void Remove(string name)
        {
            string aside = Path.Combine(dir, "removed"); Directory.CreateDirectory(aside);
            string to = Path.Combine(aside, name + ".json"); for (int i = 2; File.Exists(to); i++) to = Path.Combine(aside, name + " " + i + ".json");
            File.Move(PathOf(name), to);
        }
        public bool Exists(string name) { return File.Exists(PathOf(name)); }
        public List<string> List()
        {
            return Directory.GetFiles(dir, "*.json").Select(Path.GetFileNameWithoutExtension).Where(ValidName)
                .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public void Save(Profile p)
        {
            if (!ValidName(p.Name)) throw new ArgumentException("That profile name cannot be used.");
            string path = PathOf(p.Name), tmp = path + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(p), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        public static void Export(Profile profile, string path)
        {
            var p = profile.Copy();
            p.App = ""; p.Apps = new List<string>(); p.AppMode = "None";
            File.WriteAllText(path, new JavaScriptSerializer().Serialize(p), new UTF8Encoding(false));
        }

        public Profile Import(string path)
        {
            if (new FileInfo(path).Length > 131072) throw new InvalidDataException("Profile exceeds 128 KB.");
            var json = new JavaScriptSerializer { RecursionLimit = 12, MaxJsonLength = 131072 };
            string data = File.ReadAllText(path, new UTF8Encoding(false, true));
            var fields = json.DeserializeObject(data) as Dictionary<string, object>;
            if (fields == null || !fields.ContainsKey("Name") || !fields.ContainsKey("Left") || !fields.ContainsKey("Right"))
                throw new InvalidDataException("Choose a 3C+ Tuner profile.");
            foreach (string key in fields.Keys)
                if (typeof(Profile).GetProperty(key) == null) throw new InvalidDataException("Unsupported profile field: " + key);
            var p = json.Deserialize<Profile>(data);
            if (!ValidName(p.Name) || p.Left == null || p.Right == null) throw new InvalidDataException("Invalid profile name or sticks.");
            p.App = ""; p.Apps = new List<string>(); p.AppMode = "None";
            string original = json.Serialize(p);
            p.Clean();
            if (original != json.Serialize(p)) throw new InvalidDataException("Invalid mapping or tuning value.");
            string name = p.Name;
            for (int n = 2; Exists(p.Name); n++)
            {
                string suffix = " " + n;
                p.Name = name.Substring(0, Math.Min(name.Length, 40 - suffix.Length)).TrimEnd() + suffix;
            }
            Save(p);
            return p;
        }

        public Profile Load(string name)
        {
            string path = PathOf(name);
            if (new FileInfo(path).Length > 2097152) throw new InvalidDataException("Profile too large.");
            string data = File.ReadAllText(path, new UTF8Encoding(false, true));
            var p = new JavaScriptSerializer().Deserialize<Profile>(data);
            if (p == null) throw new InvalidDataException("The profile file is empty.");
            p.Name = name; p.Clean();
            return p;
        }
    }

    // ---- Windows interfaces ----

    // Slots 0 to 3 are Xbox controllers. Slot 4 is a 3C+ connected by Bluetooth.
    public static class PadSources
    {
        public const int BluetoothSlot = 4;
        static PadState bluetooth = new PadState();
        public static PadState Bluetooth { get { return Volatile.Read(ref bluetooth); } set { Volatile.Write(ref bluetooth, value); } }
        public static PadState Read(int slot) { return slot == BluetoothSlot ? Bluetooth : XInput.Read(slot); }
        public static string Name(int slot) { return slot == BluetoothSlot ? "the Bluetooth controller" : "controller " + (slot + 1); }
        // How the controller is connected, or empty when Windows does not say.
        public static string Link(int slot) { return slot == BluetoothSlot ? "Bluetooth" : slot < 0 ? "" : LinkName(XInput.Product(slot)); }
        // The 3C+ sends its battery level over Bluetooth only, so the other connections show the last one that was read.
        public static string BatteryLine(bool connected, bool known, string battery, int last = -1, DateTime at = new DateTime(), DateTime now = new DateTime())
        {
            return !connected ? "No controller found" : battery != "" ? char.ToUpper(battery[0]) + battery.Substring(1) : !known ? "Battery level not reported"
                : last < 0 ? "Battery: connect by Bluetooth once to read it" : "Battery was " + last + "% " + (at.Date == now.Date ? "at " + at.ToString("t") : "on " + at.ToString("d MMM"));
        }
        public static string LinkName(uint product) { return product == 0x2DC82069 ? "2.4G adapter" : product == 0x2DC82066 ? "USB cable" : ""; }
        public static string Battery(int slot)
        {
            if (slot != BluetoothSlot) return XInput.Battery(slot);
            int b = Bluetooth.Battery; return b < 0 ? "" : "battery " + b + "%";
        }
    }

    // Estimates the time left from how fast the percentage falls. It counts from one drop to a later one,
    // needs 5% and 10 minutes before it says anything, and starts again after charging or reconnecting.
    public class BatteryLife
    {
        int low = -1, startLevel = -1; double startTime, seen; double rate;
        public void Reset() { low = startLevel = -1; rate = 0; }
        // Returns the hours left, or -1 while that is not known.
        public double Add(int percent, double now)
        {
            if (percent < 0) { Reset(); return -1; }
            if (low >= 0 && (percent > low + 1 || now - seen > 30)) Reset();
            seen = now;
            if (low < 0) { low = percent; return -1; }
            if (percent < low)
            {
                low = percent;
                if (startLevel < 0) { startLevel = percent; startTime = now; }
                else if (startLevel - percent >= 5 && now - startTime >= 600) rate = (startLevel - percent) / (now - startTime);
            }
            return rate > 0 ? low / rate / 3600 : -1;
        }
        public static string Text(double hours) { return hours < 0 ? "" : hours < 1 ? "less than 1 h left" : "about " + Math.Round(hours) + " h left"; }
    }

    // Notices when the processor stays busy although nothing is being drawn. That happens if Windows cannot restart the graphics device.
    public class BusyWatch
    {
        double from = -1, cpu; int times;
        // True once when two 5-second stretches in a row used more than half of one core while resting.
        public bool Add(bool resting, double cpuSeconds, double now)
        {
            if (!resting) { from = -1; times = 0; return false; }
            if (from < 0) { from = now; cpu = cpuSeconds; return false; }
            if (now - from < 5) return false;
            times = (cpuSeconds - cpu) / (now - from) > 0.5 ? times + 1 : 0; from = now; cpu = cpuSeconds;
            if (times < 2) return false;
            times = 0; return true;
        }
    }

    public static class BluetoothReport
    {
        static readonly int[] Hat = { 1, 9, 8, 10, 2, 6, 4, 5 };   // up, up right, right and so on round, as D-pad bits
        static double Axis(byte v) { return v < 127 ? (v - 127) / 127.0 : (v - 127) / 128.0; }

        // Null when this is not an input report of the 3C+.
        public static PadState Read(byte[] d, int at, int length)
        {
            if (length < 11 || at < 0 || at + length > d.Length || (d[at] != 1 && d[at] != 3 && d[at] != 4)) return null;
            int a = d[at + 8], m = d[at + 9], x = d[at + 10], b = d[at + 1] < 8 ? Hat[d[at + 1]] : 0;
            Action<bool, int> add = (on, bit) => { if (on) b |= bit; };
            add((a & 1) != 0, 0x1000); add((a & 2) != 0, 0x2000); add((a & 8) != 0, 0x4000); add((a & 16) != 0, 0x8000);
            add((a & 64) != 0, 0x100); add((a & 128) != 0, 0x200); add((a & 32) != 0, 0x40000); add((a & 4) != 0, 0x80000);
            add((m & 4) != 0, 0x20); add((m & 8) != 0, 0x10); add((m & 16) != 0, 0x400); add((m & 32) != 0, 0x40); add((m & 64) != 0, 0x80);
            add((x & 1) != 0, 0x10000); add((x & 2) != 0, 0x20000);
            int battery = length > 14 ? d[at + 14] & 127 : -1;
            return new PadState
            {
                Connected = true, Slot = PadSources.BluetoothSlot, Buttons = b, LX = Axis(d[at + 2]), LY = -Axis(d[at + 3]), RX = Axis(d[at + 4]), RY = -Axis(d[at + 5]),
                RT = d[at + 6], LT = d[at + 7], Battery = battery > 100 ? -1 : battery
            };
        }
    }

    public static class XInput
    {
        [StructLayout(LayoutKind.Sequential)]
        struct State { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; public uint Reserved; }   // the Home-aware read may fill the last field
        [StructLayout(LayoutKind.Sequential)]
        struct Vibration { public ushort Left, Right; }
        [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint i, out State s);
        [DllImport("xinput1_4.dll")] static extern uint XInputSetState(uint i, ref Vibration v);

        // The same read, but it also reports the Home button. Older Windows may not have it.
        [DllImport("xinput1_4.dll", EntryPoint = "#100")] static extern uint XInputGetStateEx(uint i, out State s);
        static volatile bool plain;

        public static PadState Read(int slot)
        {
            State s; uint e = 0; s = new State();
            if (!plain) try { e = XInputGetStateEx((uint)slot, out s); } catch (EntryPointNotFoundException) { plain = true; }
            if (plain) e = XInputGetState((uint)slot, out s);
            if (e != 0) return new PadState();
            return new PadState
            {
                Connected = true, Slot = slot, Buttons = s.Buttons, LT = s.LT, RT = s.RT,
                LX = Num.Axis(s.LX), LY = Num.Axis(s.LY), RX = Num.Axis(s.RX), RY = Num.Axis(s.RY)
            };
        }
        // Which device is in this slot, as its maker and product numbers. 0 when Windows does not say.
        [DllImport("xinput1_4.dll", EntryPoint = "#108")] static extern uint XInputGetCapabilitiesEx(uint one, uint i, uint flags, byte[] caps);
        public static uint Product(int slot)
        {
            var b = new byte[64];
            try { if (slot < 0 || XInputGetCapabilitiesEx(1, (uint)slot, 0, b) != 0) return 0; } catch (EntryPointNotFoundException) { return 0; }
            return (uint)BitConverter.ToUInt16(b, 20) << 16 | BitConverter.ToUInt16(b, 22);
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BatteryInfo { public byte Type, Level; }
        [DllImport("xinput1_4.dll")] static extern uint XInputGetBatteryInformation(uint i, byte device, out BatteryInfo b);
        // Empty when the controller does not report a battery.
        public static string Battery(int slot)
        {
            BatteryInfo b; if (slot < 0 || XInputGetBatteryInformation((uint)slot, 0, out b) != 0 || (b.Type != 2 && b.Type != 3)) return "";
            return b.Level == 0 ? "battery empty" : b.Level == 1 ? "battery low" : b.Level == 2 ? "battery medium" : "battery full";
        }

        public static void Rumble(int slot, double l, double r)
        {
            if (slot < 0) return;
            var v = new Vibration { Left = (ushort)(Num.Clamp(l, 0, 1) * 65535), Right = (ushort)(Num.Clamp(r, 0, 1) * 65535) };
            XInputSetState((uint)slot, ref v);
        }
    }

    public class WindowsOutput : IOutput
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MouseIn { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct KeyIn { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct Union { [FieldOffset(0)] public MouseIn mouse; [FieldOffset(0)] public KeyIn key; }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public uint type; public Union u; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, Input[] i, int size);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);

        static void Mouse(uint flags, int dx, int dy, int data)
        {
            var i = new Input { type = 0 };
            i.u.mouse = new MouseIn { dx = dx, dy = dy, data = unchecked((uint)data), flags = flags };
            SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Input)));
        }

        static void Send(string id, bool down)
        {
            if (id == "Mouse:Left") Mouse(down ? 2u : 4u, 0, 0, 0);
            else if (id == "Mouse:Right") Mouse(down ? 8u : 16u, 0, 0, 0);
            else if (id == "Mouse:Middle") Mouse(down ? 32u : 64u, 0, 0, 0);
            else if (id.StartsWith("Key:", StringComparison.Ordinal))
            {
                ushort vk = ushort.Parse(id.Substring(4));
                // Games want scan codes. Media and Windows keys are sent by name instead.
                bool named = vk == 44 || vk == 91 || (vk >= 166 && vk <= 183);
                uint f = (named ? 0u : 8u) | (down ? 0u : 2u);
                if (named || (vk >= 33 && vk <= 46) || vk == 111) f |= 1;
                var i = new Input { type = 1 };
                i.u.key = new KeyIn { vk = named ? vk : (ushort)0, scan = named ? (ushort)0 : (ushort)MapVirtualKey(vk, 0), flags = f };
                SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Input)));
            }
        }
        public void Press(string id) { Send(id, true); }
        public void Release(string id) { Send(id, false); }
        public void Wheel(int clicks) { Mouse(0x800, 0, 0, clicks * 120); }
        public void Scroll(int delta) { Mouse(0x800, 0, 0, delta); }
        public void Move(int dx, int dy) { Mouse(1, dx, dy, 0); }
    }

    // Reads the controller on its own thread: fast while a mode is on, slower while only showing, slowest when hidden.
    public class Engine : IDisposable
    {
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
        [StructLayout(LayoutKind.Sequential)] struct Throttle { public uint Version, Control, State; }
        [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr p, int kind, ref Throttle t, int size);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        // Windows 11 makes timers coarse for covered windows, which is exactly when a game is in front. Opt out.
        static void KeepTiming() { var t = new Throttle { Version = 1, Control = 4, State = 0 }; try { SetProcessInformation(GetCurrentProcess(), 4, ref t, Marshal.SizeOf(typeof(Throttle))); } catch (EntryPointNotFoundException) { } }
        readonly object gate = new object();
        readonly Mapper mapper;
        readonly Thread thread;
        readonly Stopwatch clock = Stopwatch.StartNew();
        volatile bool running = true;
        PadState state = new PadState();
        Profile profile = new Profile();
        Calibrator calib;
        double driftEnd;
        Vec peak;
        public void BeginDrift()
        {
            lock (gate) { peak = new Vec(); driftEnd = clock.Elapsed.TotalSeconds + 3; }
        }
        public bool DriftValid { get { lock (gate) return driftEnd > 0; } }
        public Vec Peak { get { lock (gate) return peak; } }
        public double DriftRemaining { get { lock (gate) return driftEnd - clock.Elapsed.TotalSeconds; } }
        // Only the polling thread submits reports and disposes published pads.
        IGamePad retired;
        // Only poll the original physical slot during the 30-second reconnect window.
        int waitingSlot = -1, padSession;
        double deadline;
        bool suspended, neutralFirst;
        public bool Waiting { get { lock (gate) return waitingSlot >= 0; } }
        readonly Func<bool> blocked;
        readonly Func<double> seconds;
        readonly Action<int, double, double> rumble;
        readonly Func<Action<double, double>, Func<bool>, IGamePad> createPad;
        int generation;
        public int Generation { get { lock (gate) return generation; } }
        bool mapping, plugging; PadReport sent; double sentAt = -9;
        volatile bool watching = true; volatile int rate;
        IGamePad pad; int padSlot = -1; string padError = "";
        readonly PadBuilder builder = new PadBuilder();
        readonly ModeChord chord = new ModeChord();
        internal event Action<int> ModeRequested;
        string rumblePattern = "Steady"; Vec rumbleFull, rumbleNow; double rumbleFrom, rumbleUntil = -1, gameL, gameR;

        readonly Func<int, PadState> read;
        public Engine() : this(PadSources.Read, new WindowsOutput(), () => false, null,
            (callback, cancelled) => new VirtualPad(callback, cancelled), XInput.Rumble) { }

        internal Engine(Func<int, PadState> reader, IOutput output = null, Func<bool> guard = null,
            Func<double> time = null, Func<Action<double, double>, Func<bool>, IGamePad> factory = null,
            Action<int, double, double> vibration = null)
        {
            read = reader; mapper = new Mapper(output);
            blocked = guard ?? (() => true);
            seconds = time ?? (() => clock.Elapsed.TotalSeconds);
            createPad = factory; rumble = vibration ?? delegate { };
            thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }
        public PadState State { get { lock (gate) return state; } }
        public bool Mapping { get { lock (gate) return mapping && waitingSlot < 0; } }
        public bool Stopping { get { lock (gate) return retired != null; } }
        public bool GameMode { get { lock (gate) return pad != null && waitingSlot < 0; } }
        public bool Watching { set { watching = value; } }   // false while the window is hidden
        public int Rate { get { return rate; } }             // reads per second
        public int GameSlot { get { lock (gate) return padSlot; } }
        public string GameError { get { lock (gate) return padError; } }
        public bool Calibrating { get { lock (gate) return calib != null; } }
        public Calibrator Calibration { get { lock (gate) return calib == null ? null : calib.Snapshot(); } }

        public void SetProfile(Profile p)
        {
            var c = p.Copy();
            lock (gate)
            {
                mapper.ReleaseAll(); builder.Reset(); profile = c;
                if (rumbleUntil >= 0 && c.RumbleMode == "Off") StopRumble();
                SendGameRumble();
            }
        }
        // Blocks for up to a few seconds while Windows starts the virtual controller. Call it off the UI thread.
        public void StartGameMode(int request)
        {
            if (Generation != request) return;
            if (blocked()) { StopAll(); return; }
            lock (gate)
            {
                if (!running || generation != request || pad != null || retired != null || plugging || calib != null || !state.Connected) return;
                mapping = false; mapper.ReleaseAll(); padError = ""; plugging = true;
            }
            IGamePad p = null;
            try
            {
                p = createPad((l, r) => GameRumble(request, l, r), () => Generation != request);
                int slot = -1;
                for (int i = 0; i < 30 && slot < 0; i++)
                {
                    if (Generation != request) return;
                    slot = p.FindSlot();
                    if (slot < 0) Thread.Sleep(80);
                }
                if (blocked()) { StopAll(); return; }
                lock (gate)
                {
                    if (!running || request != generation || !state.Connected || calib != null) return;
                    if (slot < 0 || slot == state.Slot) throw new InvalidOperationException("No separate Xbox slot available.");
                    padSession = request; pad = p; padSlot = slot; p = null; sentAt = -9; builder.Reset();
                }
            }
            catch (Exception e) { lock (gate) if (request == generation) padError = e.Message; }
            finally
            {
                try { if (p != null) p.Dispose(); }
                finally { lock (gate) { plugging = false; Monitor.PulseAll(gate); } }
            }
        }

        void StopRumble()
        {
            if (state.Connected) rumble(state.Slot, 0, 0);
            gameL = gameR = 0; rumbleUntil = -1;
        }

        public void StopAll()
        {
            lock (gate)
            {
                generation++;
                if (waitingSlot >= 0) padError = "";
                waitingSlot = -1;
                mapping = false; mapper.ReleaseAll(); builder.Reset();
                if (pad != null || rumbleUntil >= 0) StopRumble();
                if (pad != null) { retired = pad; pad = null; padSlot = -1; }
            }
        }

        void GameRumble(int request, double l, double r)
        {
            lock (gate)
            {
                if (padSession != request || waitingSlot >= 0 || pad == null) return;
                gameL = l; gameR = r; SendGameRumble();
            }
        }
        void SendGameRumble()
        {
            if (pad == null || !state.Connected || rumbleUntil >= 0) return;
            var v = profile.Vibration(gameL, gameR); rumble(state.Slot, v.X, v.Y);
        }

        public void StartMapping(int request)
        {
            if (Generation != request) return;
            if (blocked()) { StopAll(); return; }
            lock (gate)
            {
                if (!running || request != generation || !state.Connected || calib != null || plugging) return;
                StopAll(); mapping = true;
            }
        }
        public void StartCalibration()
        {
            lock (gate)
            {
                StopAll();
                if (running && state.Connected) calib = new Calibrator();
            }
        }
        public void EndCalibration() { lock (gate) calib = null; }
        public void TestRumble(double l, double r, double duration = 1, string pattern = "Steady")
        {
            lock (gate) { if (!running || !state.Connected || profile.RumbleMode == "Off") return; var v = profile.Vibration(l, r); rumblePattern = pattern; rumbleFull = v; rumbleNow = RumblePattern.At(pattern, 0);
                rumble(state.Slot, v.X * rumbleNow.X, v.Y * rumbleNow.Y); rumbleFrom = clock.Elapsed.TotalSeconds; rumbleUntil = rumbleFrom + duration;
            }
        }

        public void PowerChanged(bool sleep)
        {
            lock (gate)
            {
                if (!running || suspended == sleep) return;
                suspended = sleep;
                if (!sleep) return;
                if (calib != null && calib.Active) calib.Fail("Calibration interrupted. Try again.");
                driftEnd = 0;
                if (state.Connected) Disconnect(seconds());
                else if (plugging) StopAll();
            }
        }

        // Called under gate. Keep the virtual slot neutral until expiry or explicit Off.
        void Disconnect(double when)
        {
            chord.Reset();
            if (!mapping && pad == null) StopAll();
            else
            {
                generation++; neutralFirst = true; waitingSlot = state.Slot; deadline = when + 30;
                mapper.ReleaseAll(); builder.Reset(); sentAt = -9;
                if (pad != null || rumbleUntil >= 0) StopRumble();
                padError = "Waiting for " + PadSources.Name(waitingSlot) + ". Select Off to cancel.";
            }
            state = new PadState();
        }

        void Loop()
        {
            KeepTiming(); bool fine = false; int loops = 0; double counted = 0;
            double last = clock.Elapsed.TotalSeconds, scan = -9;
            try
            {
                while (running)
                {
                    double now = clock.Elapsed.TotalSeconds, dt = now - last; last = now;
                    IGamePad target = null; PadReport pending = new PadReport(); bool busy;
                    loops++; if (now - counted >= 1) { rate = (int)Math.Round(loops / (now - counted)); loops = 0; counted = now; }
                    DrainRetired();
                    int source, ticket;
                    bool canScan, retry, pause;
                    lock (gate)
                    {
                        // A sleep or long scheduling gap invalidates held output and sampled timing.
                        if (dt > 1)
                        {
                            if (calib != null && calib.Active) calib.Fail("Calibration interrupted. Try again.");
                            driftEnd = 0;
                            if (state.Connected) Disconnect(seconds() - dt);
                            dt = 0;
                        }
                        if (waitingSlot >= 0 && seconds() > deadline) StopAll();
                        retry = waitingSlot >= 0;
                        pause = suspended || (retry && neutralFirst);
                        source = retry ? waitingSlot : state.Slot;
                        ticket = generation;
                        canScan = !plugging && retired == null && pad == null;
                    }
                    var s = pause || source < 0 ? State : read(source);
                    // Without a virtual controller the app can safely follow you from Bluetooth to the adapter, or back. Other controllers are ignored.
                    if (retry && !pause && canScan && !s.Connected && now - scan > 0.5)
                    {
                        scan = now;
                        for (int i = 0; i < 5 && !s.Connected; i++) if ((i == PadSources.BluetoothSlot) != (source == PadSources.BluetoothSlot)) s = read(i);
                        if (s.Connected) source = s.Slot;
                    }
                    if (!pause && source < 0 && canScan && now - scan > 1)
                    {
                        scan = now;
                        for (int i = 0; i < 5 && !s.Connected; i++) s = read(i);
                    }
                    // Check outside gate so Off and shutdown can still cancel a slow check.
                    bool resume = retry && s.Connected && s.Slot == source && !blocked();
                    lock (gate)
                    {
                        if (!running) break;
                        if (ticket != generation) continue;
                        if (retry && pause) neutralFirst = false;
                        if (retry && s.Connected)
                        {
                            if (!resume || seconds() > deadline || calib != null) StopAll();
                            else
                            {
                                waitingSlot = -1; padError = ""; dt = 0;
                                sentAt = -9;
                            }
                        }
                        if (!retry && source >= 0 && !s.Connected)
                        {
                            Disconnect(seconds()); neutralFirst = false; scan = now;
                        }
                        if (source < 0 && s.Connected) padError = "";
                        state = s;
                        if (!s.Connected) driftEnd = 0;
                        if (now < driftEnd)
                        {
                            peak.X = Math.Max(peak.X, Shape.Radius(s.LX, s.LY, profile.Left));
                            peak.Y = Math.Max(peak.Y, Shape.Radius(s.RX, s.RY, profile.Right));
                        }
                        if (rumbleUntil >= 0 && now < rumbleUntil && rumblePattern != "Steady")
                        {
                            var k = RumblePattern.At(rumblePattern, now - rumbleFrom);
                            if (k.X != rumbleNow.X || k.Y != rumbleNow.Y) { rumbleNow = k; rumble(s.Slot, rumbleFull.X * k.X, rumbleFull.Y * k.Y); }
                        }
                        if (rumbleUntil >= 0 && now >= rumbleUntil) { rumble(s.Slot, 0, 0); rumbleUntil = -1; SendGameRumble(); }
                        if (calib != null) calib.Feed(s, dt);
                        var output = s;
                        if (s.Connected)
                        {
                            int command;
                            int filtered = chord.Filter(s.Buttons, now, out command);
                            if (filtered != s.Buttons)
                                output = new PadState { Connected = true, Slot = s.Slot, Buttons = filtered,
                                    LX = s.LX, LY = s.LY, RX = s.RX, RY = s.RY, LT = s.LT, RT = s.RT };
                            var request = ModeRequested;
                            if (command != ModeChord.NoCommand && request != null && calib == null) request(command);
                        }
                        if (pad != null)
                        {
                            var report = builder.Build(output, profile, now);
                            if (!report.Equals(sent) || now - sentAt > 0.25)
                            {
                                sent = report; sentAt = now;
                                target = pad; pending = report;
                            }
                        }
                        if (s.Connected && mapping) mapper.Update(output, profile, dt);
                        busy = s.Connected && (mapping || pad != null || calib != null);
                    }
                    if (target != null && !target.Submit(pending))
                    {
                        lock (gate) if (target == pad) { StopAll(); padError = "The virtual controller stopped."; }
                    }
                    if (busy != fine) { fine = busy; if (busy) timeBeginPeriod(1); else timeEndPeriod(1); }
                    Thread.Sleep(busy ? 2 : !s.Connected ? 100 : watching ? 8 : 16);
                }
            }
            finally
            {
                StopAll(); DrainRetired();
                if (fine) timeEndPeriod(1);
            }
        }

        void DrainRetired()
        {
            IGamePad old;
            lock (gate) old = retired;
            if (old == null) return;
            try { old.Dispose(); }
            finally { lock (gate) retired = null; }
        }

        public void Dispose()
        {
            lock (gate)
            {
                running = false; StopAll();
                // A stalled driver must not hold the WPF shutdown path forever.
                // Workers retain ownership of handles/buffers until native I/O completes.
                if (plugging) Monitor.Wait(gate, 1500);
            }
            thread.Join(2000);
        }
    }
}
