using System.Web.Script.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;

namespace PadTuner
{
    class FakeOutput : IOutput
    {
        public List<string> Log = new List<string>();
        public HashSet<string> Down = new HashSet<string>();
        public int X, Y;
        public void Press(string id) { Log.Add("+" + id); Down.Add(id); }
        public void Release(string id) { Log.Add("-" + id); Down.Remove(id); }
        public void Wheel(int c) { Log.Add("w" + c); }
        public int Rolled; public void Scroll(int d) { Rolled += d; }
        public void Move(int dx, int dy) { X += dx; Y += dy; }
    }

    // No XInput, SendInput, vibration, process scanning or driver access in this fixture.
    sealed class Simulation : IGamePad
    {
        public volatile int Slot = 0, Time, Key, Buttons, Disposals, Reads, Motor;
        public volatile int Input = 0x1000, Leaks;
        public volatile bool Blocked, Fail, Checking, PauseCheck, Finding, PauseFind;
        public Action<double, double> Feedback;
        public Engine Open()
        {
            var engine = new Engine(Read, new Keys(this), Check, () => Time,
                (callback, cancelled) => { Feedback = callback; return this; },
                (slot, l, r) => Motor = (int)(l * 100));
            var p = new Profile(); p.Buttons["A"] = "Key:32"; engine.SetProfile(p);
            return engine;
        }
        bool Check()
        {
            if (PauseCheck)
            {
                Checking = true;
                SpinWait.SpinUntil(() => !PauseCheck, 2000);
            }
            return Blocked;
        }
        PadState Read(int slot)
        {
            Reads++;
            return slot == Slot ? new PadState { Connected = true, Slot = slot, Buttons = (ushort)Input } : new PadState();
        }
        sealed class Keys : IOutput
        {
            readonly Simulation sim;
            public Keys(Simulation s) { sim = s; }
            public void Press(string id) { sim.Key = 1; sim.Leaks++; }
            public void Release(string id) { sim.Key = 0; }
            public void Move(int x, int y) { }
            public void Wheel(int clicks) { }
            public void Scroll(int delta) { }
        }
        public int FindSlot()
        {
            Finding = true;
            if (PauseFind) SpinWait.SpinUntil(() => !PauseFind, 2000);
            return 2;
        }
        public bool Submit(PadReport r) { Buttons = r.Buttons; if (Buttons != 0) Leaks++; return !Fail; }
        public void Dispose() { Disposals++; }
    }

    static class Tests
    {
        static int fails, count;
        static void Ok(bool c, string name) { count++; if (!c) { fails++; Console.WriteLine("FAIL  " + name); } else Console.WriteLine("ok    " + name); }
        static bool Near(double a, double b) { return Math.Abs(a - b) < 1e-6; }
        static PadState Pad(int b, double lx, double ly) { return new PadState { Connected = true, Slot = 0, Buttons = b, LX = lx, LY = ly }; }

        static Calibrator RunCal(Func<string, double, PadState> f)
        {
            var c = new Calibrator(); double t = 0;
            for (int i = 0; i < 20000 && c.Active; i++) { c.Feed(f(c.Phase, t), 0.004); t += 0.004; }
            return c;
        }

        sealed class Moves : IOutput { public int Count; public void Press(string id) { } public void Release(string id) { } public void Wheel(int c) { } public void Scroll(int d) { } public void Move(int x, int y) { Interlocked.Increment(ref Count); } }
        static bool Until(Func<bool> condition) { return SpinWait.SpinUntil(condition, 2500); }

        static void Dropout(bool game, string reason)
        {
            var sim = new Simulation();
            string label = (game ? "game " : "keyboard ") + reason;
            using (var eng = sim.Open())
            {
                Ok(Until(() => eng.State.Connected), label + " connects");
                if (game) eng.StartGameMode(eng.Generation); else eng.StartMapping(eng.Generation);
                Ok(Until(() => game ? sim.Buttons != 0 : sim.Key == 1), label + " produces simulated output");
                if (game) sim.Feedback(1, 0);
                if (reason == "sleep") eng.PowerChanged(true);
                else sim.Slot = 1;
                Ok(Until(() => eng.Waiting && sim.Key == 0 && sim.Buttons == 0 && sim.Motor == 0), label + " releases everything first");
                if (game) sim.Feedback(1, 0);
                int reads = sim.Reads;
                Ok(Until(() => sim.Reads > reads || reason == "sleep") && !eng.State.Connected && sim.Motor == 0,
                    label + " ignores other slots and stale rumble");
                sim.Time = reason == "expired" ? 31 : 29;
                if (reason == "off") eng.StopAll();
                if (reason == "calibration") { eng.StartCalibration(); eng.EndCalibration(); }
                if (reason == "blocked") sim.Blocked = true;
                if (reason == "race") sim.PauseCheck = true;
                sim.Slot = 0;
                if (reason == "sleep") eng.PowerChanged(false);
                if (reason == "race")
                {
                    Ok(Until(() => sim.Checking), "reconnect check entered");
                    eng.StopAll(); sim.PauseCheck = false;
                }
                bool resume = reason == "return" || reason == "sleep";
                Ok(Until(() => eng.State.Connected && !eng.Waiting &&
                    (resume ? (game ? eng.GameMode && sim.Buttons != 0 : eng.Mapping && sim.Key == 1)
                            : !eng.GameMode && !eng.Mapping && sim.Key == 0 && sim.Buttons == 0)),
                    label + (resume ? " resumes original mode" : " stays off"));
                if (game && resume)
                {
                    sim.Fail = true;
                    Ok(Until(() => sim.Disposals == 1 && !eng.GameMode && !eng.Waiting), "failed submission tears down once");
                }
            }
            Ok(sim.Key == 0 && sim.Disposals == (game ? 1 : 0), label + " shutdown releases resources");
        }

        static void TimingTests()
        {
            foreach (ushort button in new ushort[] { 16, 32 })
            {
                string name = button == 16 ? "Menu" : "View";
                var filter = new ModeChord();
                int command;
                Ok(filter.Filter(button, 0, out command) == 0 &&
                   filter.Filter(button, .119, out command) == 0 &&
                   filter.Filter(button, .120, out command) == button &&
                   filter.Filter(button, 3, out command) == button &&
                   filter.Filter(0, 3.01, out command) == 0, name + " hold passes after 120 ms through release");

                filter.Reset();
                filter.Filter(button, 0, out command);
                Ok(filter.Filter(0x38, .120, out command) == 0 && command == 1 &&
                   filter.Filter(button, .250, out command) == 0 &&
                   filter.Filter(0, .270, out command) == 0 &&
                   filter.Filter(0, .280, out command) == 0, name + " chord at 120 ms never leaks");

                filter.Reset();
                filter.Filter(button, 0, out command);
                Ok(filter.Filter(0x30, .121, out command) == button &&
                   filter.Filter(0x30, .242, out command) == 0x30 &&
                   filter.Filter(0x30, 2, out command) == 0x30 && command == ModeChord.NoCommand,
                   name + " late second button stays independent");

                // Sample the same filtered state through both output paths every 2 ms.
                filter.Reset();
                var p = new Profile(); p.Buttons[name] = "Key:32";
                var keys = new FakeOutput(); var mapper = new Mapper(keys); var builder = new PadBuilder();
                bool matching = true; int frames = 0;
                for (int ms = 0; ms <= 200; ms += 2)
                {
                    double time = ms / 1000.0;
                    var input = Pad(filter.Filter(ms < 80 ? button : (ushort)0, time, out command), 0, 0);
                    mapper.Update(input, p, .002);
                    bool game = (builder.Build(input, p, time).Buttons & button) != 0;
                    matching &= game == keys.Down.Contains("Key:32") && game == (ms >= 80 && ms < 140);
                    if (game) frames++;
                }
                Ok(matching && frames == 30 && keys.Log.Count == 2, name + " 60 ms release pulse reaches Xbox and keyboard");
                filter.Filter(button, 1, out command); filter.Filter(0, 1.01, out command);
                filter.Reset();
                Ok(filter.Filter(0, 1.02, out command) == 0, name + " disconnect cancels pulse");
            }
        }

        static void HotkeyTests()
        {
            Ok(Shortcut.Valid(1, 'T') && Shortcut.Valid(2, 'J') && Shortcut.Valid(4, 'G') &&
               Shortcut.Valid(7, 112), "one or more Alt, Ctrl and Shift modifiers accepted");
            Ok(!Shortcut.Valid(0, 'M') && !Shortcut.Valid(2, 162) && !Shortcut.Valid(8, 'T') &&
               !Shortcut.Valid(3, 0) && !Shortcut.Valid(4, 123), "plain, modifier-only and reserved shortcuts rejected");
            var pref = new Preferences();
            Ok(Shortcut.Choose(pref, true, (m,k) => k == 'J') && pref.KeyCode == 'J', "first run skips occupied shortcuts");
            Ok(!Shortcut.Choose(pref, false, (m,k) => k != 'J') && pref.KeyCode == 'J', "occupied saved shortcut is preserved");
            Ok(!Shortcut.Choose(pref, true, (m,k) => false) && pref.KeyCode == 'J', "no candidate available leaves settings unchanged");
        }

        static void ShortcutTests()
        {
            Ok(ModeChord.Cycle("None", 1) == "Keyboard" && ModeChord.Cycle("Keyboard", 1) == "Game" &&
                ModeChord.Cycle("Game", 1) == "None" && ModeChord.Cycle("None", -1) == "Game" &&
                ModeChord.Cycle("Game", -1) == "Keyboard" && ModeChord.Cycle("Keyboard", -1) == "None",
                "mode shortcuts wrap in both directions");
            var filter = new ModeChord();
            int cmd;
            Ok(filter.Filter(0x20, 0, out cmd) == 0 && filter.Filter(0, .1, out cmd) == 0x20 &&
                filter.Filter(0, .2, out cmd) == 0, "standalone View tap survives once");
            filter.Filter(0x30, 1, out cmd);
            filter.Filter(0x30, 1.99, out cmd); Ok(cmd == 2, "hold waits one second");
            filter.Filter(0x30, 2, out cmd); Ok(cmd == 0, "one second turns off");
            filter.Filter(0x30, 3, out cmd); Ok(cmd == 2, "holding does not repeat Off");
            filter.Reset();
            Ok(filter.Filter(0x1038, 4, out cmd) == 0x1000 && cmd == 1, "chord leaves unrelated buttons untouched");
            filter.Filter(0x38, 6, out cmd); Ok(cmd == 2, "stepping never fires delayed Off");
            filter.Filter(0x30, 7, out cmd); filter.Filter(0x34, 8, out cmd);
            Ok(cmd == -1 && filter.Filter(4, 9, out cmd) == 0, "previous step and swallowed direction release");
            var hidden = new Simulation { Input = 0 };
            using (var eng = hidden.Open())
            {
                int requests = 0;
                eng.Watching = false;
                eng.ModeRequested += direction => Interlocked.Add(ref requests, direction);
                Ok(Until(() => eng.State.Connected), "hidden reader available");
                hidden.Input = 0x30;
                bool armed = Until(() => eng.State.Buttons == 0x30);
                hidden.Input = 0x38;
                Ok(armed && Until(() => Volatile.Read(ref requests) == 1), "tray reader still detects mode shortcut");
            }
            foreach (bool game in new[] { false, true })
            {
                var sim = new Simulation { Input = 0 };
                using (var eng = sim.Open())
                {
                    var p = new Profile();
                    foreach (string n in new[] { "View", "Menu", "Left", "Right" }) p.Buttons[n] = "Key:32";
                    eng.SetProfile(p);
                    int moves = 0;
                    eng.ModeRequested += direction => Interlocked.Add(ref moves, direction);
                    Ok(Until(() => eng.State.Connected), "shortcut fixture connected");
                    if (game) eng.StartGameMode(eng.Generation); else eng.StartMapping(eng.Generation);
                    bool seen = true;
                    foreach (int input in new[] { 0x20, 0x30, 0x38, 0x30, 0x38, 8, 0 })
                    {
                        sim.Input = input;
                        seen &= Until(() => eng.State.Buttons == input);
                    }
                    Ok(seen && moves == 2 && sim.Leaks == 0, "two presses consumed before " + (game ? "virtual game output" : "keyboard output"));
                    eng.TestRumble(0.3, 0.3, 0.105);
                    Ok(sim.Motor == 30 && Until(() => sim.Motor == 0), "short feedback stops");
                    p.RumbleMode = "Off"; eng.SetProfile(p); eng.TestRumble(1, 1, .1);
                    Ok(sim.Motor == 0, "feedback respects vibration Off");
                }
            }
        }

        static void BluetoothTests()
        {
            var d = new byte[] { 9, 1, 15, 127, 127, 127, 127, 0, 0, 0, 0, 0, 0, 0, 0, 80, 0 };   // one byte in front, as in a real message
            Func<PadState> read = () => BluetoothReport.Read(d, 1, 16);
            var s = read(); Ok(s.Connected && s.Slot == 4 && s.Buttons == 0 && s.LX == 0 && s.RY == 0 && s.Battery == 80, "Bluetooth report at rest");
            var bits = new[] { new { At = 9, Bit = 1, Name = "A" }, new { At = 9, Bit = 2, Name = "B" }, new { At = 9, Bit = 8, Name = "X" }, new { At = 9, Bit = 16, Name = "Y" }, new { At = 9, Bit = 64, Name = "LB" }, new { At = 9, Bit = 128, Name = "RB" },
                new { At = 9, Bit = 32, Name = "PL" }, new { At = 9, Bit = 4, Name = "PR" }, new { At = 10, Bit = 4, Name = "View" }, new { At = 10, Bit = 8, Name = "Menu" }, new { At = 10, Bit = 16, Name = "Home" }, new { At = 10, Bit = 32, Name = "L3" },
                new { At = 10, Bit = 64, Name = "R3" }, new { At = 11, Bit = 1, Name = "L4" }, new { At = 11, Bit = 2, Name = "R4" } };
            bool good = true;
            foreach (var x in bits) { d[x.At] = (byte)x.Bit; var only = Inputs.All.Where(n => Inputs.Down(read().Buttons, n)).ToArray(); good &= only.Length == 1 && only[0] == x.Name; d[x.At] = 0; }
            Ok(good, "every Bluetooth button is its own button");
            var hats = new[] { "Up", "Up,Right", "Right", "Down,Right", "Down", "Down,Left", "Left", "Up,Left" }; good = true;
            for (int i = 0; i < 8; i++) { d[2] = (byte)i; good &= string.Join(",", Inputs.All.Where(n => Inputs.Down(read().Buttons, n))) == hats[i]; }
            d[2] = 15; Ok(good, "all eight D-pad directions");
            d[3] = 255; d[4] = 0; d[5] = 0; d[6] = 255; d[7] = 200; d[8] = 100; s = read();
            Ok(s.LX == 1 && s.LY == 1 && s.RX == -1 && s.RY == -1 && s.RT == 200 && s.LT == 100, "Bluetooth sticks and triggers point the right way");
            d[1] = 77; Ok(read() == null && BluetoothReport.Read(d, 1, 5) == null && BluetoothReport.Read(d, 10, 16) == null, "other reports are ignored");
            var p = new Profile(); p.PadButtons["L4"] = "A"; p.Buttons["PR"] = "Key:65"; p.Turbo.Add("PL"); p = p.Copy();
            var pb = new PadBuilder(); var extra = Pad(Inputs.ExtraBits, 0, 0);
            Ok(p.PadButtons["L4"] == "A" && p.Buttons["PR"] == "Key:65" && p.Turbo.Count == 1, "extra button settings survive saving");
            Ok(pb.Build(extra, p).Buttons == 0x1000 && pb.Build(extra, new Profile()).Buttons == 0, "only a mapped extra button reaches the game");
            var o = new FakeOutput(); var m = new Mapper(o); m.Update(extra, p, 0.01); Ok(string.Join(",", o.Log) == "+Key:65", "an extra button can press a key");
        }

        static void TypeTests()
        {
            Ok(GameType.All.Select(t => t.Id).Distinct().Count() == GameType.All.Length && GameType.Find("Story") != null && GameType.Find("FPS") != null, "Story and FPS types exist once each");
            foreach (var t in GameType.All)
            {
                var p = Profile.Desktop(); p.Left.DeadZone = 0.11; p.Right.CenterX = 0.03; p.Right.InvertY = true; p.PadButtons["A"] = "B"; int keys = p.Buttons.Count;
                t.Apply(p); p = p.Copy();
                Ok(p.GameType == t.Id && t.Matches(p), t.Id + " values are valid and survive saving");
                Ok(p.Left.DeadZone == 0.11 && p.Right.CenterX == 0.03 && p.Right.InvertY && p.PadButtons["A"] == "B" && p.Buttons.Count == keys && p.Left.Mode == "Mouse", t.Id + " keeps dead zones, calibration and buttons");
                p.Right.Curve = 2.5; Ok(!t.Matches(p), t.Id + " notices your own changes");
            }
            var fps = new Profile(); GameType.Find("FPS").Apply(fps); var story = new Profile(); GameType.Find("Story").Apply(story);
            Ok(Shape.Trigger(110, fps.RightTrigger) > 0.95 && Shape.Trigger(110, story.RightTrigger) < 0.6, "FPS triggers reach full earlier");
            Ok(Shape.Stick(0.3, 0, fps.Right).X < Shape.Stick(0.3, 0, story.Right).X && Shape.Stick(0.9, 0, fps.Left).X > 0.99, "FPS aims finer and runs sooner");
            var odd = new Profile { GameType = "Nope" }; odd.Clean(); Ok(odd.GameType == "", "unknown game type ignored");
        }

        static void MappingTests()
        {
            Ok(Actions.Combine(new[] { 83, 160, 162 }) == "Keys:162+160+83" && Actions.Label("Keys:162+160+83") == "Ctrl+Shift+S", "own combination puts held keys first");
            Ok(Actions.Combine(new[] { 65 }) == "Key:65" && Actions.Combine(new int[0]) == null, "one key stays a single key");
            Ok(Actions.Combine(new[] { 65, 66, 67, 68, 69 }) == null && Actions.Combine(new[] { 65, 7 }) == null, "too many or unknown keys refused");
            Ok(!Actions.Valid("Keys:65") && !Actions.Valid("Keys:65+65") && !Actions.Valid("Keys:65+x") && !Actions.Valid("Keys:") && !Actions.Valid("Run:cmd"), "damaged combinations refused");
            var p = new Profile(); p.Buttons["A"] = "Keys:162+160+83"; p.Buttons["B"] = "Keys:81+87"; p.Buttons["X"] = "Keys:1+2"; p = p.Copy();
            Ok(p.Buttons.Count == 2 && p.Buttons["A"] == "Keys:162+160+83", "own combinations survive saving");
            var o = new FakeOutput(); var mapper = new Mapper(o);
            mapper.Update(Pad(0x1000, 0, 0), p, 0.01); mapper.Update(Pad(0, 0, 0), p, 0.01);
            Ok(string.Join(",", o.Log) == "+Key:162,+Key:160,+Key:83,-Key:83,-Key:162,-Key:160", "three keys press in order and release modifiers last");
            mapper.Update(Pad(0x2000, 0, 0), p, 0.01); Ok(o.Down.Count == 2, "two plain keys are held together"); mapper.ReleaseAll(); Ok(o.Down.Count == 0, "combination releases fully");
            var g = new Profile { App = "forza", Apps = new List<string> { "f1", "F1", " ", null } }; g.Clean();
            Ok(string.Join(",", g.Apps) == "f1,forza" && g.App == "", "several games per profile, older file moved over, empty names dropped");
            Ok(g.Copy().Apps.Count == 2, "game list survives saving");
        }

        static void TransferTests(string dir)
        {
            string file = Path.Combine(dir, "transfer.json");
            var store = new ProfileStore(dir);
            var p = Profile.Desktop(); p.Name = "Travel"; p.App = "sample"; p.AppMode = "Game";
            p.Right.CenterX = 0.03; p.Right.Mode = "Scroll"; p.Right.CopyTuningFrom(p.Left);
            Ok(p.Right.CenterX == 0.03 && p.Right.Mode == "Scroll" && p.Right.Curve == p.Left.Curve, "copy preserves calibration and mapping");
            ProfileStore.Export(p, file);
            var first = store.Import(file); var second = store.Import(file);
            Ok(first.Name != second.Name && first.Buttons["A"] == "Mouse:Left" && first.Right.CenterX == .03, "profile round trip avoids overwriting existing profiles");
            Ok(first.App == "" && first.AppMode == "None" && p.App == "sample", "portable profile cannot enable automatic switching");
            foreach (string bad in new[] { "{}", "{broken", "../escape", "invalidMapping", "range" })
            {
                if (bad == "../escape") p.Name = bad;
                else p.Name = "Travel";
                if (bad == "invalidMapping") p.Buttons["A"] = "Run:cmd";
                if (bad == "range") { p.Buttons.Clear(); p.Left.Curve = 123; }
                File.WriteAllText(file, bad.StartsWith("{") ? bad : new JavaScriptSerializer().Serialize(p));
                bool failed = false;
                try { store.Import(file); } catch (Exception) { failed = true; }
                Ok(failed, "invalid profile rejected " + bad);
            }
            File.Delete(file); File.Delete(Path.Combine(dir, first.Name + ".json")); File.Delete(Path.Combine(dir, second.Name + ".json"));
            string settings = Path.Combine(dir, "test-prefs.tmp");
            var prefs = new Preferences();
            Ok(!prefs.Startup && !prefs.KeepInTray && prefs.Hotkey, "Windows options default to opt-in");
            prefs.KeepInTray = true; prefs.Hotkey = false; prefs.Modifiers = 5; prefs.KeyCode = 113; prefs.Save(settings);
            var back = Preferences.Read(settings);
            Ok(back.KeepInTray && !back.Hotkey && !back.Startup && back.KeyCode == 113 && back.Modifiers == 5, "preferences persist without creating a shortcut");
            File.Delete(settings);
        }

        static int Main(string[] args)
        {
            {
                Ok(Why.Vibration(true, true, "Normal").Contains("Bluetooth") && Why.Vibration(true, false, "Normal") == "" && Why.Vibration(true, false, "Off").Contains("off") && Why.Vibration(false, false, "Normal") != "", "the vibration test says why it is unavailable");
                Ok(Why.Extra(true, true).StartsWith("Works now") && Why.Extra(true, false).StartsWith("Cannot") && Why.Extra(false, false).StartsWith("Needs"), "the extra buttons say when they work");
                Ok(RumblePattern.At("Steady", 2.3).X == 1 && RumblePattern.At("Pulse", 0.1).X == 1 && RumblePattern.At("Pulse", 0.3).X == 0 && RumblePattern.At("Heartbeat", 0.45).Y == 0.7 && RumblePattern.At("Heartbeat", 0.3).X == 0 && RumblePattern.At("Heartbeat", 0.9).Y == 0, "pulse and heartbeat switch on and off");
                Ok(RumblePattern.At("Build-up", 0).X < 0.1 && RumblePattern.At("Build-up", 2.95).X == 1, "the build-up grows to full");
                Ok(RumblePattern.At("Wave", 0).X == 1 && RumblePattern.At("Wave", 1).Y == 1 && RumblePattern.At("Wave", 1).X == 0 && RumblePattern.At("Wave", 2).X == 1, "the wave goes left, right and back");
                {
                    var felt = new List<Vec>(); var gateway = new object();
                    using (var run = new Engine(i => new PadState { Connected = i == 0, Slot = i }, null, null, null, null, (i, l, r) => { lock (gateway) felt.Add(new Vec(l, r)); }))
                    {
                        run.SetProfile(new Profile()); Until(() => run.State.Connected); run.TestRumble(0.5, 0.5, 0.9, "Pulse"); Thread.Sleep(1200);
                        lock (gateway) Ok(felt.Count(v => v.X == 0.5 && v.Y == 0.5) == 2 && felt.Count > 3 && felt.Last().X == 0 && felt.Last().Y == 0, "a pulse test beats twice and then stops");
                    }
                }
                {
                    var plain = new Profile(); plain.Buttons["LT"] = "Mouse:Right"; plain.Buttons["A"] = "Key:32";
                    Ok(plain.NeedsPointer(), "mapped buttons do not stop the pointer being set up"); plain.UsePointer();
                    Ok(plain.Left.Mode == "Mouse" && plain.Buttons["LT"] == "Mouse:Right" && !plain.Buttons.ContainsKey("RT") && plain.Buttons["A"] == "Key:32" && !plain.NeedsPointer(), "setting up the pointer keeps your own buttons");
                    plain.Left.Mode = plain.Right.Mode = "None"; plain.SticksChosen = true; Ok(!plain.NeedsPointer(), "sticks you turned off stay off");
                }
                {
                    int place = 4; var moved = new Moves();
                    using (var run = new Engine(i => new PadState { Connected = i == Volatile.Read(ref place), Slot = i, LX = 1 }, moved, () => false))
                    {
                        var plain = new Profile(); plain.UsePointer(); run.SetProfile(plain); Until(() => run.State.Connected); run.StartMapping(run.Generation);
                        Ok(Until(() => Volatile.Read(ref moved.Count) > 5), "the left stick moves the pointer");
                        Volatile.Write(ref place, 0); Until(() => run.Waiting); int had = Volatile.Read(ref moved.Count);
                        Ok(Until(() => run.Mapping && run.State.Slot == 0) && Until(() => Volatile.Read(ref moved.Count) > had + 5), "the pointer keeps working after moving from Bluetooth to the adapter");
                    }
                }
                Ok(PadSources.LinkName(0x2DC82069) == "2.4G adapter" && PadSources.LinkName(0x2DC82066) == "USB cable" && PadSources.LinkName(0x045E028E) == "" && PadSources.Link(4) == "Bluetooth" && PadSources.Link(-1) == "", "connection names");
                Ok(PadSources.BatteryLine(true, true, "battery 98%") == "Battery 98%" && PadSources.BatteryLine(true, true, "") == "Battery: connect by Bluetooth once to read it" && PadSources.BatteryLine(true, false, "", 50) == "Battery level not reported" && PadSources.BatteryLine(false, true, "battery 98%") == "No controller found", "battery line");
                {
                    var cell = new BatteryLife(); double hours = -1, early = -1;
                    for (int t = 0; t <= 7200; t += 10) { hours = cell.Add(80 - t / 720, t); if (t == 3000) early = hours; }
                    Ok(early < 0, "battery time waits for enough information"); Ok(Math.Abs(hours - 14) < 0.1, "battery time at 5% an hour is right");
                    Ok(cell.Add(95, 7210) < 0, "charging starts the battery estimate again");
                    for (int t = 7220; t < 14420; t += 10) hours = cell.Add(95 - (t - 7220) / 720, t);
                    Ok(hours > 0 && cell.Add(85, 14600) < 0, "a break starts the battery estimate again");
                    Ok(BatteryLife.Text(-1) == "" && BatteryLife.Text(0.4) == "less than 1 h left" && BatteryLife.Text(13.6) == "about 14 h left", "battery time text");
                }
                {
                    var day = new DateTime(2030, 5, 6, 14, 5, 0);
                    Ok(PadSources.BatteryLine(true, true, "", 97, day, day.AddHours(2)) == "Battery was 97% at " + day.ToString("t") && PadSources.BatteryLine(true, true, "", 97, day, day.AddDays(1)).StartsWith("Battery was 97% on 6 "), "the last battery level shows on the adapter and cable");
                    var busy = new BusyWatch(); bool calm = false, caught = false, used = false;
                    for (int t = 0; t < 60; t++) { calm |= busy.Add(true, t * 0.1, t); }
                    for (int t = 60; t < 90; t++) used |= busy.Add(t % 4 != 0, t * 0.9, t);
                    for (int t = 90; t < 105; t++) caught |= busy.Add(true, t * 0.85, t);
                    Ok(!calm && !used && caught, "only a stalled picture is noticed");
                }
                var own = new Profile { Shell = "Own", OwnColours = Palette.With("Black", 1, "#FF0000") }; own.Clean();
                Ok(own.Look() == "#34363C,#FF0000,#B9B7B2,#3C3F44,#C4C2BD", "own colours start from the look being shown");
                var json = new System.Web.Script.Serialization.JavaScriptSerializer(); var again = json.Deserialize<Profile>(json.Serialize(own)); again.Clean(); Ok(again.Look() == own.Look(), "own colours are saved with the profile");
                own.Shell = "Green"; own.Clean(); Ok(own.Look() == "Green" && own.OwnColours != "", "own colours are kept when a ready-made look is used");
                var broken = new Profile { Shell = "Own", OwnColours = "#12,red" }; broken.Clean(); Ok(broken.Look() == "White" && broken.OwnColours == "", "damaged colours fall back to white");
                Ok(Palette.Get("White")[0] == "#E9E7E2", "changing a colour leaves the ready-made looks alone");
            }
            var s = new StickSettings { DeadZone = 0.1, OuterZone = 1 };
            Ok(Shape.Stick(0.06, 0.06, s).X == 0, "inside dead zone is zero");
            Ok(Near(Shape.Stick(1, 0, s).X, 1), "full tilt is one");
            Ok(Shape.Stick(0.11, 0, s).X < 0.02, "no jump at dead zone edge");
            var d = Shape.Stick(1, 1, s);
            Ok(Near(Math.Sqrt(d.X * d.X + d.Y * d.Y), 1), "diagonal never exceeds one");
            var e = Shape.Stick(0.3, 0.6, s);
            Ok(Near(e.Y / e.X, 2), "angle is kept");
            double prev = -1; bool mono = true; s.Curve = 2.2;
            for (int i = 0; i <= 100; i++) { double v = Shape.Stick(i / 100.0, 0, s).X; if (v < prev) mono = false; prev = v; }
            Ok(mono, "curve always rises");
            s.AntiDeadZone = 0.2; Ok(Shape.Stick(0.101, 0, s).X >= 0.2, "minimum output applies");
            var inv = new StickSettings { InvertY = true }; Ok(Shape.Stick(0, 1, inv).Y < 0, "invert Y");
            var off = new StickSettings { CenterX = 0.1, MinX = -0.9, MaxX = 0.95 };
            Ok(Shape.Stick(0.1, 0, off).X == 0 && Near(Shape.Stick(0.95, 0, off).X, 1) && Near(Shape.Stick(-0.9, 0, off).X, -1), "calibrated centre and range");
            Ok(Near(Num.Axis(short.MinValue), -1) && Near(Num.Axis(short.MaxValue), 1), "raw axis limits");
            var tr = new TriggerSettings { Start = 0.2, End = 0.8 };
            Ok(Shape.Trigger(30, tr) == 0 && Shape.Trigger(255, tr) == 1, "trigger range");

            var o = new FakeOutput(); var m = new Mapper(o); var p = new Profile();
            p.Buttons["A"] = "Key:32"; p.Buttons["B"] = "Key:32"; p.Buttons["LB"] = "Wheel:Up"; p.Left.Mode = "WASD";
            m.Update(Pad(0x1000, 0, 0), p, 0.004); m.Update(Pad(0x3000, 0, 0), p, 0.004); m.Update(Pad(0x2000, 0, 0), p, 0.004);
            Ok(string.Join(",", o.Log) == "+Key:32", "shared key pressed once and still held");
            m.Update(Pad(0, 0, 0), p, 0.004); Ok(o.Down.Count == 0, "shared key released");
            o.Log.Clear(); m.Update(Pad(0x100, 0, 0), p, 0.004); m.Update(Pad(0x100, 0, 0), p, 0.004);
            Ok(o.Log.Count == 1 && o.Log[0] == "w1", "scroll fires once per press");
            m.Update(Pad(0, 0.8, 0.8), p, 0.004); Ok(o.Down.SetEquals(new[] { "Key:87", "Key:68" }), "stick diagonal is W and D");
            m.ReleaseAll(); Ok(o.Down.Count == 0 && m.HeldCount == 0, "release all leaves nothing held");
            p.Left.Mode = "Mouse"; p.MouseSpeed = 1000; p.Left.Curve = 1;
            for (int i = 0; i < 250; i++) m.Update(Pad(0, 1, 0), p, 0.004);
            Ok(Math.Abs(o.X - 1000) <= 1 && o.Y == 0, "mouse speed is right over one second");
            o.X = 0; m.Update(Pad(0, 1, 0), p, 30); Ok(o.X <= 51, "no mouse jump after a pause");
            p.Buttons["RT"] = "Mouse:Left"; var q = Pad(0, 0, 0);
            q.RT = 140; m.Update(q, p, 0.004); bool on = o.Down.Contains("Mouse:Left"); q.RT = 120; m.Update(q, p, 0.004);
            bool still = o.Down.Contains("Mouse:Left"); q.RT = 60; m.Update(q, p, 0.004);
            Ok(on && still && !o.Down.Contains("Mouse:Left"), "trigger does not flicker at its threshold");

            var cf = new FakeOutput(); var cm = new Mapper(cf); var clickP = Profile.Desktop(); var cs = Pad(0, 0, 0);
            cs.LT = 255; cm.Update(cs, clickP, 0.004); Ok(cm.HeldCount == 1, "LT holds one click");
            cs.RT = 255; cm.Update(cs, clickP, 0.004); Ok(cm.HeldCount == 2, "RT holds the other click");
            cs.LT = cs.RT = 0; cm.Update(cs, clickP, 0.004); Ok(cm.HeldCount == 0, "both clicks let go");
            var vp = new Profile(); var vr = vp.Vibration(0.6, 0.2); Ok(vr.X == 0.6 && vr.Y == 0.2, "normal vibration is unchanged");
            vp.RumbleMode = "Custom"; vp.RumbleLeft = 0.5; vp.RumbleRight = 1.5; vr = vp.Vibration(0.6, 0.9); Ok(Math.Abs(vr.X - 0.3) < 1e-9 && vr.Y == 1, "custom vibration scales and stops at full");
            vp.RumbleSwap = true; vr = vp.Vibration(0, 1); Ok(vr.X == 0.5 && vr.Y == 0, "vibration motors swap");
            vp.RumbleMode = "Off"; vr = vp.Vibration(1, 1); Ok(vr.X == 0 && vr.Y == 0, "vibration off is silent");
            vp.RumbleMode = "junk"; vp.RumbleLeft = double.NaN; vp.Clean(); Ok(vp.RumbleMode == "Normal" && vp.RumbleLeft == 1, "bad vibration settings are repaired");
            var tb = new PadBuilder(); var tp = new Profile(); tp.Turbo.Add("A"); tp.TurboRate = 10; int ups = 0; bool was = false;
            for (int i = 0; i < 500; i++) { bool a = (tb.Build(Pad(0x1000, 0, 0), tp, i * 0.002).Buttons & 0x1000) != 0; if (a && !was) ups++; was = a; }
            Ok(ups == 10, "turbo presses ten times a second");
            Ok((tb.Build(Pad(0x2000, 0, 0), tp, 5).Buttons & 0x2000) != 0, "turbo leaves other buttons alone");
            var sw = new Profile { SwapSticks = true }; var sr = new PadBuilder().Build(Pad(0, 1, 0), sw); Ok(sr.LX == 0 && sr.RX == 32767, "sticks swap in games");
            var so = new FakeOutput(); var sm = new Mapper(so); var sp = new Profile(); sp.Left.Mode = "Scroll"; sp.ScrollSpeed = 10;
            for (int i = 0; i < 500; i++) sm.Update(Pad(0, 0, 1), sp, 0.002); Ok(Math.Abs(so.Rolled - 1200) <= 60, "stick scrolls at the chosen speed");
            var lo = new FakeOutput(); var lm = new Mapper(lo); var lp = new Profile(); lp.Left.Mode = "Mouse"; lp.Buttons["LB"] = "Mouse:Slow";
            for (int i = 0; i < 100; i++) lm.Update(Pad(0, 1, 0), lp, 0.002); int quick = lo.X; lo.X = 0;
            for (int i = 0; i < 100; i++) lm.Update(Pad(0x100, 1, 0), lp, 0.002); Ok(lo.X > 0 && lo.X < quick * 0.4 && lm.HeldCount == 0, "slow pointer works while held");
            var old = new JavaScriptSerializer().Deserialize<Profile>("{\"Name\":\"x\",\"App\":null,\"AppMode\":\"junk\",\"Turbo\":null}"); old.Clean();
            Ok(old.App == "" && old.AppMode == "None" && old.Turbo.Count == 0 && old.TurboRate == 10, "new settings are repaired");
            Ok(Actions.All.Select(x => x.Id).Distinct().Count() == Actions.All.Count, "every action is unique");

            var pb = new PadBuilder(); var gp = new Profile(); gp.PadButtons["A"] = "B"; gp.PadButtons["X"] = "RT"; gp.PadButtons["LT"] = "LB"; gp.PadButtons["Y"] = "Off";
            var gs = Pad(0xD001, 1, -1); gs.LT = 255; var rep = pb.Build(gs, gp);
            Ok(rep.Buttons == (0x2000 | 0x100 | 1) && rep.RT == 255 && rep.LT == 0, "game mode remaps buttons and triggers");
            Ok(rep.LX > 20000 && rep.LY < -20000, "game mode keeps stick direction");
            var full = pb.Build(Pad(0, 1, 0), gp); Ok(full.LX == 32767 && pb.Build(Pad(0, -1, 0), gp).LX == -32768, "game mode reaches full tilt");
            var rest = pb.Build(new PadState(), gp); Ok(rest.Buttons == 0 && rest.LX == 0 && rest.RT == 0, "disconnect sends a neutral controller");

            Func<string, double, PadState> good = (ph, t) => ph == "Range"
                ? new PadState { Connected = true, LX = 0.05 + 0.9 * Math.Cos(t * 4), LY = 0.9 * Math.Sin(t * 4), RX = 0.95 * Math.Cos(t * 4), RY = 0.95 * Math.Sin(t * 4) }
                : new PadState { Connected = true, LX = 0.05 + 0.01 * Math.Sin(t * 90) };
            var c = RunCal(good); var cp = new Profile(); c.Apply(cp);
            Ok(c.Phase == "Done" && Math.Abs(cp.Left.CenterX - 0.05) < 0.005 && Math.Abs(cp.Left.MaxX - 0.95) < 0.01, "calibration finds centre and range");
            Ok(Shape.Stick(0.05, 0, cp.Left).X == 0, "calibrated stick rests at zero");
            var c2 = RunCal((ph, t) => new PadState { Connected = true, LX = 0.5 * Math.Sin(t * 3) }); var cp2 = new Profile(); c2.Apply(cp2);
            Ok(c2.Phase == "Failed" && cp2.Left.CenterX == 0, "moving during rest fails, nothing changed");
            Ok(RunCal((ph, t) => Pad(0, 0, 0)).Phase == "Failed", "not rotating fails");
            Ok(RunCal((ph, t) => new PadState { Connected = t < 3 }).Phase == "Failed", "disconnect fails");

            var limits = new TriggerSettings { Start = 0.6, End = 0.2 };
            limits.Clean();
            Ok(Near(limits.End, 0.65) && Shape.Trigger(166, limits) == 1, "trigger endpoints stay ordered");
            var drift = new StickSettings { CenterX = 0.1, MaxX = 0.9, DeadZone = 0.2 };
            Ok(Near(Shape.Radius(0.18, 0, drift), 0.1) && Shape.Stick(0.18, 0, drift).X == 0, "drift uses calibrated travel before dead zone");
            var half = Pad(0, 0, 0); half.LT = 120;
            pb.Build(gs, gp); pb.Build(new PadState(), gp);
            Ok(!Inputs.Down(pb.Build(half, gp).Buttons, "LB"), "trigger latch clears across disconnect");
            int activeSlot = 0;
            using (var engine = new Engine(slot => slot == Volatile.Read(ref activeSlot)
                ? new PadState { Connected = true, Slot = slot, LX = 0.03, LY = 0.04 }
                : new PadState()))
            {
                Ok(SpinWait.SpinUntil(() => engine.State.Connected, 2000), "poller finds simulated source");
                engine.BeginDrift();
                Ok(SpinWait.SpinUntil(() => Near(engine.Peak.X, 0.05), 1000), "drift check measures radial peak");
                engine.StartCalibration();
                var snapshot = engine.Calibration;
                int ticket = engine.Generation;
                Volatile.Write(ref activeSlot, 1);
                Ok(SpinWait.SpinUntil(() => engine.Calibration.Phase == "Failed", 2000), "disconnect fails active calibration before rescan");
                Ok(snapshot.Active && engine.Generation != ticket && engine.DriftRemaining <= 0, "disconnect invalidates pending starts and stops drift sampling");
                Ok(SpinWait.SpinUntil(() => engine.State.Slot == 1, 3000) && !engine.GameMode && !engine.Mapping, "replacement controller arrives with both modes off");
            }

            foreach (string reason in new[] { "return", "off", "calibration", "blocked", "expired", "race", "sleep" })
                Dropout(false, reason);
            Dropout(true, "return"); Dropout(true, "blocked"); Dropout(true, "sleep");

            var pending = new Simulation { PauseFind = true };
            using (var eng = pending.Open())
            {
                Ok(Until(() => eng.State.Connected), "startup race fixture connected");
                int ticket = eng.Generation;
                var startup = new Thread(() => eng.StartGameMode(ticket));
                startup.Start();
                Ok(Until(() => pending.Finding), "virtual slot probe started");
                eng.StopAll(); pending.PauseFind = false;
                Ok(startup.Join(2500) && pending.Disposals == 1 && !eng.GameMode, "Off during startup discards the unpublished pad");
                eng.StartMapping(ticket);
                Ok(!eng.Mapping, "queued request cannot reverse Off");
                pending.Blocked = true;
                eng.StartGameMode(eng.Generation); eng.StartMapping(eng.Generation);
                Ok(!eng.Mapping && !eng.GameMode && pending.Disposals == 1, "guard prevents both simulated starts");
            }
            var shutdown = new Simulation { PauseFind = true };
            var closing = shutdown.Open();
            Ok(Until(() => closing.State.Connected), "shutdown fixture connected");
            var start = new Thread(() => closing.StartGameMode(closing.Generation));
            start.Start();
            Ok(Until(() => shutdown.Finding), "shutdown during slot probe");
            var close = new Thread(closing.Dispose); int issued = closing.Generation;
            close.Start();
            Ok(Until(() => closing.Generation != issued), "shutdown invalidates the pending request");
            shutdown.PauseFind = false;
            Ok(close.Join(2500) && start.Join(2500) && shutdown.Disposals == 1 && !closing.GameMode,
                "shutdown and probing complete without deadlock");

            var chord = new Profile(); chord.Buttons["A"] = "Keys:162+67"; chord.Buttons["B"] = "Key:162";
            var keys = new FakeOutput(); var mapper = new Mapper(keys);
            mapper.Update(Pad(0x3000, 0, 0), chord, 0.01);
            mapper.Update(Pad(0x2000, 0, 0), chord, 0.01);
            Ok(string.Join(",", keys.Log) == "+Key:162,+Key:67,-Key:67", "releasing a shortcut preserves a shared modifier");
            mapper.Update(new PadState(), chord, 0.01);
            Ok(keys.Down.Count == 0, "disconnected mapper drops shortcuts");
            var interrupted = new Calibrator(); interrupted.Feed(Pad(0, 0, 0), 15);
            Ok(interrupted.Phase == "Failed", "sleep cannot complete a calibration phase");
            var raw = Pad(0xffff, 0.5, -0.2); raw.LT = 123; raw.RT = 233;
            var normal = new Profile(); var slow = new Profile(); slow.Turbo.Add("A");
            Ok(new PadBuilder().Build(raw, normal).Equals(new PadBuilder().Build(raw, slow)), "default report matches full builder and masks reserved bit");

            string dir = Path.Combine(args[0], "profiles-test"); var st = new ProfileStore(dir);
            var dp = Profile.Desktop(); st.Save(dp); st.Save(dp); var back = st.Load("Desktop mouse");
            Ok(back.Buttons["A"] == "Mouse:Left" && back.Left.Mode == "Mouse" && back.Left.Curve == 1.8, "profile saves and loads");
            File.WriteAllText(Path.Combine(dir, "Odd.json"), "{\"MouseSpeed\":9e9,\"Left\":{\"DeadZone\":-5,\"Mode\":\"zzz\"},\"Right\":null,\"Buttons\":{\"A\":\"Run:cmd\",\"Q\":\"Key:65\"}}");
            var odd = st.Load("Odd");
            Ok(odd.MouseSpeed == 4000 && odd.Left.DeadZone == 0 && odd.Left.Mode == "None" && odd.Right != null && odd.Buttons.Count == 0, "bad profile values are made safe");
            Ok(!ProfileStore.ValidName("..\\x") && !ProfileStore.ValidName("con") && !ProfileStore.ValidName("") && ProfileStore.ValidName("GTA 6"), "unsafe profile names refused");
            Ok(Actions.All.Select(a => a.Id).Distinct().Count() == Actions.All.Count, "action list has no duplicates");

            // Use a unique fixture so repeated builds never consume old recovery copies.
            string fixture = "Broken" + Guid.NewGuid().ToString("N");
            string bad = Path.Combine(dir, fixture + ".json");
            File.WriteAllText(bad, "{broken");
            bool repaired;
            var recovered = st.LoadOrRecover(fixture, out repaired);
            Ok(repaired && recovered.Name == fixture && File.ReadAllText(bad) == "{broken", "malformed profile preserved with safe defaults");
            File.WriteAllText(bad, "");
            st.LoadOrRecover(fixture, out repaired);
            Ok(repaired && File.ReadAllText(bad + ".damaged") == "{broken" && File.Exists(bad + ".damaged.2"), "empty profile cannot replace a previous backup");
            File.WriteAllBytes(bad, new byte[] { 0xff, 0xff, 0x80 });
            st.LoadOrRecover(fixture, out repaired);
            Ok(repaired && File.ReadAllBytes(bad).Length == 3, "invalid encoding preserved for recovery");
            foreach (string suffix in new[] { "", ".damaged", ".damaged.2", ".damaged.3" })
                File.Delete(bad + suffix);
            bool rejected = false;
            try { st.Load("../outside"); } catch (ArgumentException) { rejected = true; }
            Ok(rejected, "invalid profile path rejected before reading");

            MappingTests(); TypeTests(); BluetoothTests();
            TimingTests(); HotkeyTests(); ShortcutTests(); TransferTests(dir);
            Console.WriteLine("{0} checks, {1} failed", count, fails);
            return fails;
        }
    }
}
