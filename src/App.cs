using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using IOPath = System.IO.Path;

[assembly: AssemblyTitle("3C+ Tuner")]
[assembly: AssemblyProduct("3C+ Tuner")]
[assembly: AssemblyVersion("2.0.0.0")]

namespace PadTuner
{
    public partial class App : Application
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        Engine engine; ProfileStore store; Profile profile; Window win; bool loading, starting, demo, closing;
        DispatcherTimer saveTimer, idle; Timer watch; int watchBusy; volatile string battery = ""; volatile Tuple<int, string> link = Tuple.Create(-1, ""); readonly BatteryLife life = new BatteryLife();
        PadView pad, rear; StickGraph graphL, graphR; TextBlock numL, numR, status, note; Ellipse dot; RadioButton off, game, keys; TabControl tabs; Button[] tests;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly List<Action> refresh = new List<Action>();
        readonly Dictionary<string, TextBlock[]> rows = new Dictionary<string, TextBlock[]>();
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly Stack<string> undo = new Stack<string>(); string saved;
        string picked = "A";

        static readonly Dictionary<string, string> Labels = new Dictionary<string, string> { { "Up", "D-pad up" }, { "Down", "D-pad down" }, { "Left", "D-pad left" }, { "Right", "D-pad right" }, { "L3", "L3 press" }, { "R3", "R3 press" }, { "L4", "L4 bumper" }, { "R4", "R4 bumper" }, { "PL", "PL back" }, { "PR", "PR back" } };
        static string Label(string n) { string l; return Labels.TryGetValue(n, out l) ? l : n; }

        T F<T>(string n) where T : class { return win.FindName(n) as T; }
        Brush Res(string n) { return (Brush)win.FindResource(n); }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--icon") { SaveIcons(args[1]); return; }
            bool first;
            using (var mx = new Mutex(true, "PadTuner3CPlus", out first))
            {
                if (!first) { WakeFirst(); return; }
                new App().Start(args);
            }
        }

        static BitmapSource Picture(int size)
        {
            var b = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32); b.Render(PadView.Logo(size)); b.Freeze(); return b;
        }
        static void SavePng(BitmapSource b, string path)
        {
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(path)) enc.Save(f);
        }
        static void SaveIcons(string dir) { foreach (int s in new[] { 16, 24, 32, 48, 64, 128, 256 }) SavePng(Picture(s), IOPath.Combine(dir, s + ".png")); }

        void Start(string[] args)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            store = new ProfileStore(IOPath.Combine(baseDir, "profiles"));
            if (store.List().Count == 0) { store.Save(new Profile()); store.Save(Profile.Desktop()); }
            string xaml;
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))) xaml = r.ReadToEnd();
            win = (Window)XamlReader.Parse(xaml);
            normalBrushes = win.Resources.Keys.OfType<string>().Where(k => win.Resources[k] is Brush)
                .ToDictionary(k => k, k => (Brush)win.Resources[k]);
            ApplyContrast(SystemParameters.HighContrast);
            ShutdownMode = ShutdownMode.OnMainWindowClose; MainWindow = win;
            win.Icon = Picture(64); F<Image>("Logo").Source = Picture(96);
            demo = Array.IndexOf(args, "--demo") >= 0;
            if (!demo) BluetoothPad.Start();
            engine = demo ? new Engine(slot => new PadState()) : new Engine();
            try
            {
                DispatcherUnhandledException += (s, e) => { engine.StopAll(); MessageBox.Show(win, e.Exception.Message, "3C+ Tuner"); e.Handled = true; };
                saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                saveTimer.Tick += (s, e) => SaveNow();
                tabs = F<TabControl>("Tabs"); status = F<TextBlock>("Status"); note = F<TextBlock>("MapNote"); dot = F<Ellipse>("Dot");
                BuildLive(); BuildSticks(); BuildButtons(); BuildRumble(); BuildProfile(); BuildTop(); BuildSettings(); ProfileFiles();
                var names = store.List();
                LoadProfile(names.FirstOrDefault(n => string.Equals(n, prefs.LastProfile, StringComparison.OrdinalIgnoreCase)) ?? (names.Contains("Default") ? "Default" : names[0]));
                if (profile == null) return;

                idle = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
                idle.Tick += (s, e) => { if (!fast) Frame(); }; idle.Start();
                win.StateChanged += (s, e) => Visible(); win.IsVisibleChanged += (s, e) => Visible();
                win.Closing += (s, e) =>
                {
                    if (!demo && !quitting && !sessionEnding && prefs.KeepInTray && tray != null)
                    {
                        e.Cancel = true; win.Hide(); return;
                    }
                    closing = true; engine.StopAll();
                    if (!FlushProfile())
                        e.Cancel = MessageBox.Show(win, "Could not save this profile. Close and discard changes?",
                            "3C+ Tuner", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes;
                    closing = !e.Cancel; if (e.Cancel) { quitting = false; OpenWindow(); }
                };
                int shot = Array.IndexOf(args, "--shot");
                if (demo && Array.IndexOf(args, "--layouts") >= 0) RenderLayouts();
                else if (shot >= 0 && args.Length > shot + 2) { win.IsHitTestVisible = false; Shoot(int.Parse(args[shot + 1]), args[shot + 2]); }
                else if (!demo) watch = new Timer(Watch, null, 0, 750);
                SystemParameters.StaticPropertyChanged += OnSystemSettings;
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
                try { Run(win); }
                finally
                {
                    SystemParameters.StaticPropertyChanged -= OnSystemSettings;
                    Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
                }
            }
            finally
            {
                Fast(false);
                if (idle != null) idle.Stop();
                if (saveTimer != null) saveTimer.Stop();
                if (watch != null) watch.Dispose();
                DisposeDesktop(); engine.Dispose(); BluetoothPad.Stop();
            }
        }

        Dictionary<string, Brush> normalBrushes;

        void OnSystemSettings(object sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "HighContrast")
                Dispatcher.BeginInvoke(new Action(() => ApplyContrast(SystemParameters.HighContrast)));
        }

        void ApplyContrast(bool enabled)
        {
            foreach (var item in normalBrushes) win.Resources[item.Key] = item.Value;
            if (enabled)
            {
                foreach (string key in new[] { "Bg", "Well", "Raised", "Hover", "Selected", "Highlight" })
                    win.Resources[key] = SystemColors.WindowBrush;
                foreach (string key in new[] { "Text", "Muted", "Line", "Outline", "Good", "ControlEdge", "Fill" })
                    win.Resources[key] = SystemColors.WindowTextBrush;
                win.Resources["Accent"] = SystemColors.HighlightBrush;
                win.Resources["Ink"] = SystemColors.HighlightTextBrush;
            }
            headerDirty = true;
            if (profile != null) Refresh();
        }

        void OnPower(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) engine.PowerChanged(true);
            if (e.Mode == Microsoft.Win32.PowerModes.Resume) engine.PowerChanged(false);
        }

        // Saves a picture of the app's own window, for checking the layout.
        void RenderLayouts()
        {
            win.IsHitTestVisible = false;
            int frame = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (sender, args) =>
            {
                if (frame > 0)
                {
                    var root = (FrameworkElement)win.Content;
                    var b = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    b.Render(root); SavePng(b, "layout" + (frame - 1) + ".png");
                }
                if (frame == 10)
                {
                    timer.Stop();
                    foreach (string mode in new[] { "Game", "Keyboard", "None" })
                    {
                        var panel = Notice(mode, 1);
                        panel.Measure(new Size(320,56)); panel.Arrange(new Rect(0,0,320,56)); panel.UpdateLayout();
                        var bitmap = new RenderTargetBitmap(320,56,96,96,PixelFormats.Pbgra32);
                        bitmap.Render(panel); SavePng(bitmap, "layout" + mode + ".png");
                    }
                    win.Close(); return;
                }
                if (frame == 5) { win.Width = 1020; win.Height = 660; }
                tabs.SelectedIndex = frame++ % 5;
            };
            timer.Start();
        }

        void Shoot(int tab, string path)
        {
            tabs.SelectedIndex = tab;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            t.Tick += (s, e) =>
            {
                t.Stop(); var root = (FrameworkElement)win.Content;
                var b = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                b.Render(root); SavePng(b, path); win.Close();
            };
            t.Start();
        }

        // ---- building the window ----

        PadSolid solid; SolidView solidView; string solidHover;
        // The model is made the first time it is wanted. Computers without 3D graphics get the flat pictures.
        void ShowPictures()
        {
            bool on = !prefs.Flat && RenderCapability.Tier >> 16 > 0;
            if (on && solid == null)
            {
                solid = PadView.Solid();
                solidView = new SolidView(solid); F<Border>("SolidFront").Child = solidView;
                solidView.Pick += n => { tabs.SelectedIndex = 1; Select(n); }; solidView.Hovered += n => { solidHover = n; dirty = true; };
                var sides = new[] { "Front", "Top", "Back" };
                foreach (var side in sides) { string name = side; F<RadioButton>("Side" + name).Click += (s, e) => solidView.Face(name, true); }
                solidView.Turned += now => { foreach (var side in sides) F<RadioButton>("Side" + side).IsChecked = side == now; };
            }
            F<Grid>("SolidHost").Visibility = on ? Visibility.Visible : Visibility.Collapsed; F<Grid>("FlatHost").Visibility = on ? Visibility.Collapsed : Visibility.Visible; dirty = true;
        }

        void BuildLive()
        {
            pad = new PadView(false); rear = new PadView(true); F<Border>("PadHost").Child = pad; F<Border>("BackHost").Child = rear;
            pad.Pick += n => { tabs.SelectedIndex = 1; Select(n); }; rear.Pick += n => { tabs.SelectedIndex = 1; Select(n); };
            win.SizeChanged += (sender, args) => F<Border>("GraphL").Height = F<Border>("GraphR").Height = win.ActualHeight < 715 ? 80 : 118;
            graphL = new StickGraph(); graphR = new StickGraph(); F<Border>("GraphL").Child = graphL; F<Border>("GraphR").Child = graphR;
            numL = F<TextBlock>("NumL"); numR = F<TextBlock>("NumR");
            tabs.SelectionChanged += (s, e) =>
            {
                if (e.OriginalSource != tabs) return;
                preview.Reset();
                var page = ((TabItem)tabs.SelectedItem).Content as UIElement; dirty = true;
                if (page != null && SystemParameters.ClientAreaAnimation)
                    page.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { FillBehavior = FillBehavior.Stop });
                pad.Picked = rear.Picked = tabs.SelectedIndex == 1 ? picked : null;
            };
        }

        // The ordinary Windows colour window. Null when it is cancelled.
        string PickColour(string now, string[] others)
        {
            Func<string, System.Drawing.Color> from = System.Drawing.ColorTranslator.FromHtml;
            using (var d = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = from(now), CustomColors = others.Select(o => System.Drawing.ColorTranslator.ToOle(from(o))).ToArray() })
            {
                var owner = new System.Windows.Forms.NativeWindow(); owner.AssignHandle(new System.Windows.Interop.WindowInteropHelper(win).Handle);
                try { return d.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK ? string.Format("#{0:X2}{1:X2}{2:X2}", d.Color.R, d.Color.G, d.Color.B) : null; }
                finally { owner.ReleaseHandle(); }
            }
        }

        static void ResetOnDoubleClick(Slider slider, double value)
        {
            slider.ToolTip = "Double-click to reset.";
            slider.PreviewMouseLeftButtonDown += (sender, e) =>
            {
                if (e.ClickCount == 2) { e.Handled = true; slider.Value = value; }
            };
        }

        Grid AddSlider(Panel host, string label, string hint, double min, double max, double step, Func<double> get, Action<double> set, Func<double, string> show, double reset, double width = 108)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6), ToolTip = hint };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var v = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
            v.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var s = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 5, IsMoveToPointEnabled = true };
            string side = host.Name == "LeftCol" ? "Left stick " : host.Name == "RightCol" ? "Right stick " : "";
            System.Windows.Automation.AutomationProperties.SetName(s, label.StartsWith("LT ") || label.StartsWith("RT ") ? label : side + label);
            System.Windows.Automation.AutomationProperties.SetHelpText(s, hint);
            ResetOnDoubleClick(s, reset); s.ToolTip = hint + " Double-click to reset.";
            s.ValueChanged += (a, e) => { v.Text = show(s.Value); if (!loading) { set(Math.Round(s.Value, 3)); Changed(); } };
            Grid.SetColumn(s, 1); Grid.SetColumn(v, 2);
            g.Children.Add(l); g.Children.Add(s); g.Children.Add(v); host.Children.Add(g);
            refresh.Add(() => { s.Value = get(); v.Text = show(s.Value); });
            return g;
        }

        static string Pct(double v) { return Math.Round(v * 100) + "%"; }

        void BuildSticks()
        {
            StickColumn(F<StackPanel>("LeftCol"), () => profile.Left, () => profile.LeftTrigger, "LT");
            StickColumn(F<StackPanel>("RightCol"), () => profile.Right, () => profile.RightTrigger, "RT");
            F<Button>("FeelPrecise").Click += (s, e) => Feel(1.8, 0.98);
            F<Button>("FeelEven").Click += (s, e) => Feel(1, 0.98);
            F<Button>("FeelQuick").Click += (s, e) => Feel(0.7, 0.9);
            F<Button>("Drift").Click += (s, e) =>
            {
                if (!engine.State.Connected || engine.Calibrating) return;
                engine.BeginDrift(); measuring = true;
            };
            F<Button>("CopyStick").Click += (sender, args) =>
            {
                profile.Right.CopyTuningFrom(profile.Left); Refresh(); Changed();
            };
            var swap = F<CheckBox>("Swap");
            Ticked(swap, () => profile.SwapSticks, on => { profile.SwapSticks = on; Changed(); });
            refresh.Add(() => swap.IsChecked = profile.SwapSticks);
            F<Button>("Calibrate").Click += (s, e) =>
            {
                if (!engine.State.Connected) { F<TextBlock>("CalText").Text = "Connect the controller first."; return; }
                if (engine.Calibrating) { CancelCalibration(); return; }
                measuring = false; F<TextBlock>("DriftResult").Text = "";
                engine.StartCalibration();
                headerDirty = true;
            };
            F<Button>("ResetCal").Click += (s, e) =>
            {
                profile.Left.ResetCalibration(); profile.Right.ResetCalibration(); Changed();
                F<TextBlock>("CalText").Text = "Calibration cleared. The sticks are back to their normal readings.";
            };
        }

        void CancelCalibration()
        {
            engine.EndCalibration();
            F<ProgressBar>("CalBar").Visibility = Visibility.Hidden;
            F<TextBlock>("CalText").Text = "Calibration cancelled. Settings unchanged.";
        }

        void Feel(double curve, double outer)
        {
            foreach (var s in new[] { profile.Left, profile.Right }) { s.Curve = curve; s.OuterZone = outer; }
            Refresh(); Changed();
        }

        void StickColumn(StackPanel p, Func<StickSettings> s, Func<TriggerSettings> t, string trigger)
        {
            AddSlider(p, "Dead zone", "Ignores small movement around the middle. Raise it if the stick drifts.", 0, 0.5, 0.01, () => s().DeadZone, v => s().DeadZone = v, Pct, 0.08);
            AddSlider(p, "Full tilt at", "How far you push before it counts as full.", 0.6, 1, 0.01, () => s().OuterZone, v => s().OuterZone = v, Pct, 0.98);
            AddSlider(p, "Smallest output", "Starts movement at this level once you leave the dead zone. Helps when a game has its own dead zone.", 0, 0.5, 0.01, () => s().AntiDeadZone, v => s().AntiDeadZone = v, Pct, 0);
            AddSlider(p, "Curve", "Above 1 gives finer control near the middle. Below 1 reacts faster.", 0.4, 3, 0.1, () => s().Curve, v => s().Curve = v, v => v.ToString("0.0"), 1);
            var c = new CheckBox { Content = "Invert up and down", Margin = new Thickness(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(c, trigger == "LT" ? "Invert left stick Y axis" : "Invert right stick Y axis");
            Ticked(c, () => s().InvertY, on => { s().InvertY = on; Changed(); });
            refresh.Add(() => c.IsChecked = s().InvertY); p.Children.Add(c);
            AddSlider(p, trigger + " starts", "How far you pull before the trigger counts.", 0, 0.6, 0.01, () => t().Start, v => { t().Start = v; if (t().End < v + 0.05) { t().End = Math.Round(v + 0.05, 2); Refresh(); } }, Pct, 0.05);
            AddSlider(p, trigger + " full at", "How far you pull before it counts as full. Lower it for a fast trigger.", 0.2, 1, 0.01, () => t().End, v => { t().End = v; if (t().Start > v - 0.05) { t().Start = Math.Round(v - 0.05, 2); Refresh(); } }, Pct, 0.98);
        }

        ComboBox Row(Panel host, string label, System.Collections.IEnumerable items)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            var c = new ComboBox { ItemsSource = items }; Grid.SetColumn(c, 1);
            System.Windows.Automation.AutomationProperties.SetName(c, label);
            g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }); g.Children.Add(c); host.Children.Add(g);
            return c;
        }

        void BuildButtons()
        {
            var list = F<ListBox>("Keys");
            foreach (var n in Inputs.Names.Concat(Inputs.Extra))
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });
                var t = new TextBlock[3];
                for (int i = 0; i < 3; i++) { t[i] = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 5, 0) }; Grid.SetColumn(t[i], i); g.Children.Add(t[i]); }
                t[0].Text = Label(n); rows[n] = t;
                var item = new ListBoxItem { Content = g, Tag = n }; System.Windows.Automation.AutomationProperties.SetName(item, Label(n)); list.Items.Add(item);
            }
            var ids = Inputs.Names.Concat(new[] { "Off" }).ToArray();
            var kg = F<ComboBox>("KeyGame"); var km = F<ComboBox>("KeyMap"); var turbo = F<CheckBox>("KeyTurbo");
            kg.ItemsSource = ids.Select(n => n == "Off" ? "Nothing" : Label(n)).ToArray(); km.ItemsSource = Actions.All;
            var rate = AddSlider(F<StackPanel>("TurboHost"), "Speed", "Presses per second. All turbo buttons share it.", 4, 20, 1, () => profile.TurboRate, v => profile.TurboRate = v, v => v + "/s", 10, 52);

            Action editor = () =>
            {
                bool was = loading; loading = true; string to, act;
                System.Windows.Automation.AutomationProperties.SetName(kg, Label(picked) + " in Game mode");
                System.Windows.Automation.AutomationProperties.SetName(km, Label(picked) + " keyboard or mouse action");
                System.Windows.Automation.AutomationProperties.SetName(turbo, Label(picked) + " turbo while held");
                F<TextBlock>("KeyName").Text = Label(picked); bool extra = Inputs.Extra.Contains(picked); var en = F<TextBlock>("ExtraNote");
                en.Visibility = extra ? Visibility.Visible : Visibility.Collapsed;
                en.Text = Why.Extra(reached, overBluetooth);
                kg.SelectedIndex = Array.IndexOf(ids, profile.PadButtons.TryGetValue(picked, out to) ? to : extra ? "Off" : picked);
                ShowAction(km, profile.Buttons.TryGetValue(picked, out act) ? act : "None");
                turbo.IsChecked = profile.Turbo.Contains(picked); rate.Visibility = turbo.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                foreach (var n in Inputs.All)
                {
                    bool same = !profile.PadButtons.TryGetValue(n, out to), none = !profile.Buttons.TryGetValue(n, out act), fire = profile.Turbo.Contains(n);
                    rows[n][1].Text = (same ? (Inputs.Extra.Contains(n) ? "Nothing" : Label(n)) : to == "Off" ? "Nothing" : Label(to)) + (fire ? ", turbo" : ""); rows[n][1].Foreground = same && !fire ? Res("Muted") : Res("Accent");
                    rows[n][2].Text = none ? "Not mapped" : Actions.Label(act); rows[n][2].Foreground = none ? Res("Muted") : Res("Accent");
                }
                loading = was;
            };
            refresh.Add(editor);
            list.SelectionChanged += (s, e) =>
            {
                var i = list.SelectedItem as ListBoxItem; if (i == null) return;
                picked = (string)i.Tag; if (tabs.SelectedIndex == 1) { pad.Picked = rear.Picked = picked; if (solidView != null) solidView.Reveal(picked); } dirty = true; if (profile != null) editor();
            };
            kg.SelectionChanged += (s, e) =>
            {
                if (loading || kg.SelectedIndex < 0) return;
                string to = ids[kg.SelectedIndex]; if (to == picked || (to == "Off" && Inputs.Extra.Contains(picked))) profile.PadButtons.Remove(picked); else profile.PadButtons[picked] = to;
                Changed(); editor();
            };
            km.SelectionChanged += (s, e) =>
            {
                if (loading || km.SelectedItem == null) return;
                string id = ((ActionItem)km.SelectedItem).Id; if (id == "None") profile.Buttons.Remove(picked); else profile.Buttons[picked] = id;
                Changed(); editor();
            };
            Ticked(turbo, () => profile.Turbo.Contains(picked), on => { if (on) profile.Turbo.Add(picked); else profile.Turbo.Remove(picked); Changed(); editor(); });
            list.SelectedIndex = 0;
            BuildRecorder(id => { profile.Buttons[picked] = id; Changed(); editor(); });

            var modes = new[] { "Not mapped", "Mouse", "Scroll", "WASD keys", "Arrow keys" }; var mids = new[] { "None", "Mouse", "Scroll", "WASD", "Arrows" };
            StickMode(Row(F<StackPanel>("StickHost"), "Left stick", modes), mids, () => profile.Left);
            StickMode(Row(F<StackPanel>("StickHost"), "Right stick", modes), mids, () => profile.Right);
            AddSlider(F<StackPanel>("MouseHost"), "Pointer", "How fast the pointer moves at full tilt.", 200, 4000, 100, () => profile.MouseSpeed, v => profile.MouseSpeed = v, v => v.ToString("0"), 1200, 52);
            AddSlider(F<StackPanel>("MouseHost"), "Scroll", "How fast a stick scrolls at full tilt.", 2, 40, 1, () => profile.ScrollSpeed, v => profile.ScrollSpeed = v, v => v.ToString("0"), 12, 52);
            F<Button>("StickMouse").Click += (s, e) => { UseStickMouse(); SetMode("Keyboard"); };
        }

        void Select(string n)
        {
            var list = F<ListBox>("Keys"); int i = Array.IndexOf(Inputs.Names.Concat(Inputs.Extra).ToArray(), n); if (i < 0) return;
            list.SelectedIndex = i; list.ScrollIntoView(list.SelectedItem);
        }

        void StickMode(ComboBox c, string[] ids, Func<StickSettings> s)
        {
            c.SelectionChanged += (a, e) => { if (!loading && c.SelectedIndex >= 0) { s().Mode = ids[c.SelectedIndex]; profile.SticksChosen = true; Changed(); headerDirty = true; } };
            refresh.Add(() => c.SelectedIndex = Array.IndexOf(ids, s().Mode));
        }

        void UseStickMouse()
        {
            profile.Left.Mode = "Mouse"; if (profile.Right.Mode == "None") profile.Right.Mode = "Scroll";
            profile.Buttons["LT"] = "Mouse:Left"; profile.Buttons["RT"] = "Mouse:Right";
            Refresh(); Changed();
        }

        // Works for the mouse, the keyboard and screen readers, but not when the app itself updates the choice.
        bool syncing;
        // Screen readers change a checkbox without a click, so listen to the value itself.
        // When the app shows a saved value, box and setting already match and nothing runs.
        void Ticked(CheckBox c, Func<bool> saved, Action<bool> act)
        {
            RoutedEventHandler changed = (s, e) => { bool on = c.IsChecked == true; if (!loading && on != saved()) act(on); };
            c.Checked += changed; c.Unchecked += changed;
        }
        void Chosen(RadioButton b, Action act) { b.Checked += (s, e) => { if (!loading && !syncing) act(); }; }

        void BuildRumble()
        {
            var custom = F<StackPanel>("RumbleHost"); double power = 0.6;
            AddSlider(custom, "Left motor", "Usually the heavier rumble. Above 100% boosts weak effects.", 0, 1.5, 0.05, () => profile.RumbleLeft, v => profile.RumbleLeft = v, Pct, 1);
            AddSlider(custom, "Right motor", "Usually the lighter buzz. Above 100% boosts weak effects.", 0, 1.5, 0.05, () => profile.RumbleRight, v => profile.RumbleRight = v, Pct, 1);
            var swap = new CheckBox { Content = "Swap left and right" }; custom.Children.Add(swap);
            Ticked(swap, () => profile.RumbleSwap, on => { profile.RumbleSwap = on; Changed(); });
            var pw = new Slider { Minimum = 0.1, Maximum = 1, Value = power }; System.Windows.Automation.AutomationProperties.SetName(pw, "Test strength");
            ResetOnDoubleClick(pw, 0.6);
            pw.ValueChanged += (s, e) => power = pw.Value;
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) }); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            Grid.SetColumn(pw, 1); g.Children.Add(new TextBlock { Text = "Test strength", VerticalAlignment = VerticalAlignment.Center }); g.Children.Add(pw); F<StackPanel>("PowerHost").Children.Add(g);
            tests = new[] { F<Button>("RumbleL"), F<Button>("RumbleR"), F<Button>("RumbleBoth") };
            double length = 3; string pattern = "Steady";
            var ls = new Slider { Minimum = 1, Maximum = 10, Value = length, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 2, IsMoveToPointEnabled = true }; System.Windows.Automation.AutomationProperties.SetName(ls, "Test length in seconds"); ResetOnDoubleClick(ls, 3);
            var lt = new TextBlock { Text = "3 s", VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right }; lt.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            ls.ValueChanged += (s, e) => { length = ls.Value; lt.Text = length.ToString("0") + " s"; };
            var lg = new Grid { Margin = new Thickness(0, 6, 0, 0) }; lg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) }); lg.ColumnDefinitions.Add(new ColumnDefinition()); lg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            Grid.SetColumn(ls, 1); Grid.SetColumn(lt, 2); lg.Children.Add(new TextBlock { Text = "Test length", VerticalAlignment = VerticalAlignment.Center }); lg.Children.Add(ls); lg.Children.Add(lt); F<StackPanel>("PowerHost").Children.Add(lg);
            foreach (string n in RumblePattern.Names)
            {
                string name = n; var b = new RadioButton { Content = n, GroupName = "Pattern", IsChecked = n == pattern, Style = (Style)win.FindResource("Seg"), ToolTip = n == "Steady" ? "One even vibration" : n == "Pulse" ? "Short bursts with a clear pause between them" : n == "Heartbeat" ? "Two beats, then a long rest" : n == "Build-up" ? "Grows from light to full in three seconds" : "Moves from the left motor to the right and back. Use Both to feel it." };
                b.Checked += (s, e) => pattern = name; F<StackPanel>("PatternHost").Children.Add(b);
            }
            Action<double, double> test = (l, r) => engine.TestRumble(l, r, length, pattern);
            tests[0].Click += (s, e) => test(power, 0); tests[1].Click += (s, e) => test(0, power); tests[2].Click += (s, e) => test(power, power);
            Action show = () =>
            {
                custom.Visibility = profile.RumbleMode == "Custom" ? Visibility.Visible : Visibility.Collapsed; headerDirty = true;
                F<TextBlock>("VibNote").Text = profile.RumbleMode == "Normal" ? "Games control the vibration, unchanged." : profile.RumbleMode == "Custom" ? "Set each motor yourself. This applies in Game mode and to the test below." : "No vibration in Game mode.";
            };
            foreach (var n in new[] { "Normal", "Custom", "Off" })
            {
                string id = n; var b = F<RadioButton>("Vib" + n);
                Chosen(b, () => { profile.RumbleMode = id; show(); Changed(); }); refresh.Add(() => b.IsChecked = profile.RumbleMode == id);
            }
            refresh.Add(() => { swap.IsChecked = profile.RumbleSwap; show(); });
        }

        void BuildProfile()
        {
            BuildGames(); BuildTypes();
            foreach (var n in new[] { "None", "Game", "Keyboard" })
            {
                string id = n; var b = F<RadioButton>("Auto" + n);
                Chosen(b, () => { profile.AppMode = id; Changed(); }); refresh.Add(() => b.IsChecked = profile.AppMode == id);
            }
            // Each part of the picture can have its own colour. Choosing one starts from the colours being shown.
            var swatches = new List<Border>(); Action paint = () =>
            {
                string look = profile.Look(); pad.Shell = rear.Shell = look; var c = Palette.Get(look); dirty = true;
                for (int i = 0; i < swatches.Count; i++) swatches[i].Background = Ink.B(c[i]);
            };
            string[] partNames = { "Body", "Buttons", "Stick rings", "Sticks", "Triggers" };
            for (int i = 0; i < partNames.Length; i++)
            {
                int part = i; var swatch = new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), BorderBrush = Res("Outline"), Margin = new Thickness(0, 0, 7, 0) }; swatches.Add(swatch);
                var inside = new StackPanel { Orientation = Orientation.Horizontal }; inside.Children.Add(swatch); inside.Children.Add(new TextBlock { Text = partNames[i], VerticalAlignment = VerticalAlignment.Center });
                var b = new Button { Content = inside, Padding = new Thickness(7, 6, 8, 6), Margin = new Thickness(0, 0, 5, 6), ToolTip = i == 4 ? "Choose the colour of the bumpers, triggers, L4, R4 and paddles" : "Choose the colour" };
                System.Windows.Automation.AutomationProperties.SetName(b, partNames[i] + " colour"); F<WrapPanel>("Colours").Children.Add(b);
                b.Click += (s, e) => { var p = profile; var now = Palette.Get(p.Look()); string got = PickColour(now[part], now); if (got == null || p != profile) return; p.OwnColours = Palette.With(p.Look(), part, got); p.Shell = "Own"; Changed(); Refresh(); };
            }
            foreach (var n in new[] { "White", "Black", "Green", "Own" })
            {
                string id = n; var b = F<RadioButton>("Shell" + n);
                Chosen(b, () => { if (id == "Own" && profile.OwnColours == "") profile.OwnColours = string.Join(",", Palette.Get(profile.Shell)); profile.Shell = id; paint(); Changed(); }); refresh.Add(() => b.IsChecked = profile.Shell == id);
            }
            refresh.Add(paint);
            F<Button>("ResetAll").Click += (s, e) =>
            {
                var p = new Profile { Name = profile.Name, Apps = profile.Apps, AppMode = profile.AppMode, Shell = profile.Shell, OwnColours = profile.OwnColours };
                Keep(profile.Left, p.Left); Keep(profile.Right, p.Right); profile = p; Refresh(); Changed();
                F<TextBlock>("ProfNote").Text = "Settings reset. Undo brings them back.";
            };
            F<Button>("RemoveProfile").Click += (s, e) =>
            {
                if (store.List().Count < 2) { F<TextBlock>("ProfNote").Text = "This is your only profile, so it stays."; return; }
                string gone = profile.Name; if (!FlushProfile()) return;
                engine.StopAll(); store.Remove(gone); LoadProfile(store.List()[0]); Remember();
                F<TextBlock>("ProfNote").Text = gone + " was moved to the removed folder.";
            };
            F<Button>("OpenFolder").Click += (s, e) => Process.Start(store.Folder);
        }
        static void Keep(StickSettings a, StickSettings b) { b.CenterX = a.CenterX; b.CenterY = a.CenterY; b.MinX = a.MinX; b.MaxX = a.MaxX; b.MinY = a.MinY; b.MaxY = a.MaxY; }

        void BuildTop()
        {
            off = F<RadioButton>("ModeOff"); game = F<RadioButton>("ModeGame"); keys = F<RadioButton>("ModeKeys");
            Chosen(off, () => SetMode("None")); Chosen(game, () => SetMode("Game")); Chosen(keys, () => SetMode("Keyboard"));
            F<ComboBox>("Profiles").SelectionChanged += (s, e) =>
            {
                var n = F<ComboBox>("Profiles").SelectedItem as string;
                if (loading || n == null || n == profile.Name) return;
                if (!FlushProfile())
                {
                    loading = true; F<ComboBox>("Profiles").SelectedItem = profile.Name; loading = false;
                    return;
                }
                engine.StopAll(); LoadProfile(n); Remember();
            };
            F<Button>("NewProfile").Click += (s, e) => { F<Popup>("NamePop").IsOpen = true; F<TextBox>("NameBox").Text = ""; F<TextBlock>("NameError").Text = ""; F<TextBox>("NameBox").Focus(); };
            F<Button>("NameOk").Click += (s, e) => CreateProfile();
            var popup = F<Popup>("NamePop");
            popup.Opened += (s, e) => Keyboard.Focus(F<TextBox>("NameBox"));
            popup.Closed += (s, e) => F<Button>("NewProfile").Focus();
            popup.Child.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; popup.IsOpen = false; }
                else if (e.Key == Key.Enter) { e.Handled = true; CreateProfile(); }
            };
            F<Button>("Undo").Click += (s, e) => UndoLast();
            F<Button>("SaveProfile").Click += (s, e) => SaveClicked();
            win.PreviewKeyDown += (s, e) => { if (!capturing && !recording && e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { SaveClicked(); e.Handled = true; } };
            win.PreviewKeyDown += (s, e) => { if (!capturing && !recording && e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && !(e.OriginalSource is TextBox)) { UndoLast(); e.Handled = true; } };
        }

        // Changes save by themselves. This saves at once and shows the time, so you can see it worked.
        void SaveClicked() { if (SaveNow()) F<TextBlock>("SaveNote").Text = "Saved at " + DateTime.Now.ToString("t"); }

        void CreateProfile()
        {
            string n = F<TextBox>("NameBox").Text.Trim();
            if (!ProfileStore.ValidName(n)) { F<TextBlock>("NameError").Text = "Use letters, numbers and spaces."; return; }
            if (store.Exists(n)) { F<TextBlock>("NameError").Text = "That name is already used."; return; }
            if (!FlushProfile()) return;
            var p = profile.Copy(); p.Name = n; p.Apps.Clear(); store.Save(p);
            F<Popup>("NamePop").IsOpen = false; engine.StopAll(); LoadProfile(n); Remember();
        }
        // Opens the profile you chose again next time. Automatic switching does not count as choosing.
        void Remember()
        {
            if (demo || prefs.LastProfile == profile.Name) return;
            prefs.LastProfile = profile.Name;
            try { prefs.Save(prefPath); } catch (Exception) { /* only the next start is affected */ }
        }

        // ---- modes ----

        int queuedTicket = -1;
        async void SetMode(string mode)
        {
            if (mode == "None") { desired = null; engine.StopAll(); headerDirty = true; ModeFeedback(); return; }
            if (starting)
            {
                if (desired != mode) { desired = mode; engine.StopAll(); queuedTicket = engine.Generation; }
                return;
            }
            if (mode == CurrentMode()) { headerDirty = true; return; }
            if (closing || demo || !engine.State.Connected || engine.Calibrating) { headerDirty = true; return; }
            starting = true; desired = mode; queuedTicket = -1; headerDirty = true;
            try
            {
                if (mode == "Keyboard" && profile.NeedsPointer()) { profile.UsePointer(); Refresh(); Changed(); }
                int request = engine.Generation;
                await Task.Run(() =>
                {
                    while (engine.Stopping && request == engine.Generation) Thread.Sleep(10);
                    if (request != engine.Generation) return;
                    if (mode == "Game") engine.StartGameMode(request);
                    else if (engine.State.Connected) engine.StartMapping(request);
                });
            }
            finally
            {
                starting = false; headerDirty = true;
                string next = desired; desired = null;
                if (next != null && queuedTicket == engine.Generation) SetMode(next);
                else
                {
                    ModeFeedback();
                    if (!win.IsVisible && tray != null && engine.GameError != "" && !engine.Waiting)
                        tray.ShowBalloonTip(3000, "3C+ Tuner", engine.GameError, System.Windows.Forms.ToolTipIcon.Info);
                }
            }
        }

        // Runs off the drawing thread, so looking at other programs never makes the app stutter.
        volatile string autoApp; string autoBack; volatile Dictionary<string, string> autoMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Watch(object o)
        {
            if (Interlocked.Exchange(ref watchBusy, 1) == 1) return;
            try
            {
                int ticket = engine.Generation;
                using (var me = Process.GetCurrentProcess())
                    if (stalled.Add(!fast, me.TotalProcessorTime.TotalSeconds, clock.Elapsed.TotalSeconds)) Dispatcher.BeginInvoke(new Action(DrawSimply));
                int from = engine.State.Slot; link = Tuple.Create(from, PadSources.Link(from));
                string left = BatteryLife.Text(life.Add(from == PadSources.BluetoothSlot ? PadSources.Bluetooth.Battery : -1, clock.Elapsed.TotalSeconds));
                battery = PadSources.Battery(from) + (left == "" ? "" : ", " + left);
                var map = autoMap; string now = autoApp;
                if (now != null)
                {
                    var ps = Process.GetProcessesByName(now); foreach (var p in ps) p.Dispose();
                    if (ps.Length == 0) { Dispatcher.BeginInvoke(new Action(() => { if (!closing) AutoEnd(now); })); return; }
                }
                if (map.Count > 0)
                {
                    uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); string name = "";
                    try { using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName; } catch (ArgumentException) { } catch (InvalidOperationException) { }
                    string prof;
                    if (!string.Equals(name, now, StringComparison.OrdinalIgnoreCase) && map.TryGetValue(name, out prof))
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            uint current;
                            GetWindowThreadProcessId(GetForegroundWindow(), out current);
                            if (!closing && current == pid && engine.Generation == ticket) AutoStart(name, prof);
                        }));
                }
            }
            catch (InvalidOperationException) { /* a program closed while it was being looked at; the next look finds it gone */ }
            catch (System.ComponentModel.Win32Exception) { }
            finally { Volatile.Write(ref watchBusy, 0); }
        }

        // Draws without the graphics device until the app is opened again.
        readonly BusyWatch stalled = new BusyWatch();
        void DrawSimply()
        {
            if (closing || RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly) return;
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly; dirty = true; win.InvalidateVisual();
        }

        void AutoStart(string app, string prof)
        {
            if (starting || !engine.State.Connected || engine.Waiting || engine.Calibrating || autoApp == app || !store.Exists(prof)) return;
            if (!FlushProfile()) return;
            string current;
            if (!autoMap.TryGetValue(app, out current) || current != prof) return;
            // Moving between two games keeps the profile you had before the first one.
            bool first = autoApp == null; if (first) autoBack = profile.Name;
            autoApp = app; if (!first && prof == profile.Name) return;
            if (prof != profile.Name) { engine.StopAll(); LoadProfile(prof); }
            if (profile.Name == prof) SetMode(profile.AppMode);
        }
        void AutoEnd(string app)
        {
            if (autoApp != app) return;
            autoApp = null; SetMode("None"); if (!FlushProfile()) return;
            if (autoBack != profile.Name && store.Exists(autoBack)) LoadProfile(autoBack);
        }
        void ReadAuto()
        {
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in store.List()) try { var p = n == profile.Name ? profile : store.Load(n); foreach (var a in p.Apps) m[a] = n; } catch (Exception) { /* a damaged profile is reported when it is opened */ }
            autoMap = m; ShowGames();
        }

        // ---- saving ----

        void Refresh()
        {
            bool was = loading; loading = true;
            try { foreach (var r in refresh) r(); }
            finally { loading = was; dirty = true; }
        }

        void LoadProfile(string name)
        {
            if (engine.Calibrating) CancelCalibration();
            measuring = false; headerDirty = true;
            F<TextBlock>("DriftResult").Text = "";
            Profile p; string text = "Autosave on";
            bool recovered;
            try
            {
                p = store.LoadOrRecover(name, out recovered);
                if (recovered) text = "Damaged profile copied. Showing defaults.";
            }
            catch (Exception ex)
            {
                engine.StopAll();
                if (profile == null)
                {
                    MessageBox.Show("Could not safely open " + name + ". " + ex.Message, "3C+ Tuner");
                    return;
                }
                loading = true; F<ComboBox>("Profiles").SelectedItem = profile.Name; loading = false;
                F<TextBlock>("SaveNote").Text = "Cannot open profile. " + ex.Message;
                return;
            }
            loading = true;
            profile = p; F<ComboBox>("Profiles").ItemsSource = store.List(); F<ComboBox>("Profiles").SelectedItem = name;
            loading = false; preview.Reset(); Refresh(); undo.Clear(); saved = json.Serialize(profile); F<Button>("Undo").IsEnabled = false;
            engine.SetProfile(profile); ReadAuto(); F<TextBlock>("SaveNote").Text = text;
        }

        void ResetDiagnostics()
        {
            measuring = false; headerDirty = true;
            F<TextBlock>("DriftResult").Text = "";
            preview.Reset();
        }

        void Changed()
        {
            ResetDiagnostics(); engine.SetProfile(profile); dirty = true; ShowType();
            F<TextBlock>("SaveNote").Text = "Saving";
            saveTimer.Stop(); saveTimer.Start();
        }

        bool FlushProfile() { return saved == json.Serialize(profile) || SaveNow(); }

        bool SaveNow()
        {
            saveTimer.Stop();
            try
            {
                string now = json.Serialize(profile);
                if (now != saved) { store.Save(profile); undo.Push(saved); saved = now; ReadAuto(); }
                F<Button>("Undo").IsEnabled = undo.Count > 0; F<TextBlock>("SaveNote").Text = "Saved"; return true;
            }
            catch (Exception e) { F<TextBlock>("SaveNote").Text = "Could not save: " + e.Message; return false; }
        }

        void UndoLast()
        {
            if (!FlushProfile()) return;
            if (undo.Count == 0) return;
            string old = undo.Peek(); var previous = json.Deserialize<Profile>(old); previous.Clean();
            try { store.Save(previous); undo.Pop(); profile = previous; saved = old; ResetDiagnostics(); Refresh(); engine.SetProfile(profile); ReadAuto(); F<TextBlock>("SaveNote").Text = "Change undone"; } catch (Exception e) { F<TextBlock>("SaveNote").Text = "Could not save: " + e.Message; }
            F<Button>("Undo").IsEnabled = undo.Count > 0;
        }

        // ---- drawing: full screen speed while you move something, almost nothing when you do not ----

        bool dirty = true, fast; double movedAt; bool rearOn; PadState last = new PadState();
        // Cache individual fields so drawing an unchanged header allocates no strings.
        bool headerDirty = true;
        int lastFlags, lastSource, lastGame, lastRate;
        string lastError, lastBattery, lastLink;

        void Visible()
        {
            bool on = win.IsVisible && win.WindowState != WindowState.Minimized;
            engine.Watching = on; idle.Interval = TimeSpan.FromMilliseconds(on ? 33 : 500); if (!on) Fast(false); dirty = true;
        }
        void Fast(bool on)
        {
            if (on == fast) return;
            fast = on; if (on) CompositionTarget.Rendering += OnRendering; else CompositionTarget.Rendering -= OnRendering;
        }
        void OnRendering(object s, EventArgs e) { Frame(); }

        static bool Near(double a, double b) { return Math.Abs(a - b) < 0.004; }
        static bool Same(PadState a, PadState b)
        {
            return a.Connected == b.Connected && a.Buttons == b.Buttons && a.LT == b.LT && a.RT == b.RT && Near(a.LX, b.LX) && Near(a.LY, b.LY) && Near(a.RX, b.RX) && Near(a.RY, b.RY);
        }

        bool measuring;
        readonly PadBuilder preview = new PadBuilder();
        void Diagnostics(PadState s, double now)
        {
            if (!s.Connected && (measuring || last.Connected)) ResetDiagnostics();
            if (measuring && engine.DriftRemaining <= 0 && !engine.DriftValid) ResetDiagnostics();
            if (measuring)
            {
                var result = F<TextBlock>("DriftResult");
                double left = engine.DriftRemaining;
                if (left > 0) result.Text = "Hands off both sticks   " + Math.Ceiling(left) + " s";
                else
                {
                    var v = engine.Peak;
                    result.Text = "Peak L " + v.X.ToString("P1") + "   R " + v.Y.ToString("P1") +
                        (v.X > profile.Left.DeadZone || v.Y > profile.Right.DeadZone ? "   Outside dead zone" : "   Within dead zones");
                    measuring = false;
                }
            }
            if (tabs.SelectedIndex != 1) return;
            if (!dirty && profile.Turbo.Count == 0 && s.Connected == last.Connected && s.Buttons == last.Buttons && s.LT == last.LT && s.RT == last.RT) return;
            var r = preview.Build(s, profile, now);
            string buttons = PreviewButtons(r.Buttons);
            F<TextBlock>("Preview").Text = !s.Connected ? "Connect a controller to preview" :
                "LT " + Pct(r.LT / 255.0) + "     RT " + Pct(r.RT / 255.0) + "     " + (buttons == "" ? "No buttons" : buttons);
        }

        static string PreviewButtons(ushort buttons)
        {
            return string.Join(" + ", Inputs.Names.Where(n => Inputs.Down(buttons, n)));
        }

        static readonly PadState DemoState = new PadState
        {
            Connected = true, Slot = 0, Buttons = 0x1101, LX = 0.55, LY = 0.5, RX = -0.3, RY = 0.1, LT = 150
        };

        void Frame()
        {
            ModeFeedback();
            var s = demo ? DemoState : engine.State;
            if (win.IsVisible && win.WindowState != WindowState.Minimized) Header(s);
            var cal = engine.Calibration; if (cal != null) ShowCalibration(cal);
            double now = clock.Elapsed.TotalSeconds;
            if (!win.IsVisible || win.WindowState == WindowState.Minimized) return;
            Diagnostics(s, now);
            if (!dirty && Same(s, last)) { if (fast && now - movedAt > 0.4) Fast(false); return; }
            byte previousLT = last.LT, previousRT = last.RT;
            int pressed = s.Buttons & ~last.Buttons; movedAt = now; bool redraw = dirty; dirty = false; last = s;
            Fast(true);
            if (tabs.SelectedIndex == 1 && !demo && !engine.Mapping && !engine.GameMode)
            {
                if (s.LT >= 128 && previousLT < 128) Select("LT");
                else if (s.RT >= 128 && previousRT < 128) Select("RT");
            }
            if (pressed != 0 && tabs.SelectedIndex == 1 && !demo && !engine.Mapping && !engine.GameMode)
                foreach (var n in Inputs.All) if (Inputs.Down(pressed, n)) { Select(n); dirty = false; break; }

            pad.State = s; pad.L = s.Connected ? Shape.Stick(s.LX, s.LY, profile.Left) : new Vec(); pad.R = s.Connected ? Shape.Stick(s.RX, s.RY, profile.Right) : new Vec();
            pad.TL = Shape.Trigger(s.LT, profile.LeftTrigger); pad.TR = Shape.Trigger(s.RT, profile.RightTrigger); pad.InvalidateVisual();
            rear.State = s; rear.TL = pad.TL; rear.TR = pad.TR; if (s.LT + s.RT > 0 || rearOn || redraw || pressed != 0 || (s.Buttons & (0x300 | Inputs.ExtraBits)) != 0) rear.InvalidateVisual(); rearOn = s.LT + s.RT > 0 || (s.Buttons & (0x300 | Inputs.ExtraBits)) != 0;
            if (solid != null && !prefs.Flat) { solid.Colour(profile.Look()); solid.Show(s, pad.L, pad.R, pad.TL, pad.TR, pad.Picked, solidHover); }
            if (tabs.SelectedIndex == 0) { Plot(graphL, s.LX, s.LY, profile.Left, pad.L); Plot(graphR, s.RX, s.RY, profile.Right, pad.R); }
            numL.Text = string.Format("Left stick  {0:0.00}, {1:0.00}", pad.L.X, pad.L.Y); numR.Text = string.Format("Right stick  {0:0.00}, {1:0.00}", pad.R.X, pad.R.Y);
        }

        static void Plot(StickGraph g, double x, double y, StickSettings s, Vec o) { g.RawX = x; g.RawY = y; g.Set = s; g.Out = o; g.InvalidateVisual(); }

        bool reached, overBluetooth;
        void Header(PadState s)
        {
            bool map = engine.Mapping, gm = engine.GameMode, cal = engine.Calibrating;
            bool waiting = engine.Waiting, stopping = engine.Stopping;
            int slot = engine.GameSlot, rate = (engine.Rate + 5) / 10 * 10;
            string err = engine.GameError, bat = battery; var way = link;
            if (!demo && s.Slot == PadSources.BluetoothSlot && s.Battery >= 0)
            {
                long ticks = DateTime.UtcNow.Ticks; bool changed = s.Battery != prefs.LastBattery;
                if (changed || ticks - prefs.BatteryAt > TimeSpan.TicksPerMinute)
                {
                    prefs.LastBattery = s.Battery; prefs.BatteryAt = ticks;
                    try { prefs.Save(prefPath); } catch (Exception) { /* only the remembered level is affected */ }
                }
            }
            string by = demo ? "2.4G adapter" : s.Slot == PadSources.BluetoothSlot ? "Bluetooth" : way.Item1 == s.Slot ? way.Item2 : "";
            int flags = (s.Connected ? 1 : 0) | (map ? 2 : 0) | (gm ? 4 : 0) | (cal ? 8 : 0) |
                (waiting ? 16 : 0) | (stopping ? 32 : 0) | (starting ? 64 : 0);
            if (!headerDirty && flags == lastFlags && s.Slot == lastSource && slot == lastGame &&
                rate == lastRate && err == lastError && bat == lastBattery && by == lastLink) return;
            headerDirty = false;
            lastFlags = flags; lastSource = s.Slot; lastGame = slot; lastRate = rate;
            lastError = err; lastBattery = bat; lastLink = by;
            status.Text = PadSources.BatteryLine(s.Connected, by != "", bat, prefs.LastBattery < 0 || prefs.LastBattery > 100 || prefs.BatteryAt < 0 || prefs.BatteryAt > DateTime.UtcNow.Ticks ? -1 : prefs.LastBattery, new DateTime(Math.Max(0, Math.Min(prefs.BatteryAt, DateTime.UtcNow.Ticks)), DateTimeKind.Utc).ToLocalTime(), DateTime.Now);
            status.ToolTip = s.Connected && s.Slot == PadSources.BluetoothSlot ? "Time left appears after the battery has dropped by about 5% while connected." : s.Connected && by != "" && bat == "" ? "The controller sends its battery level only over Bluetooth. This is the last one it sent." : null;
            var place = F<TextBlock>("LinkText"); place.Text = !s.Connected ? "Not connected" : by != "" ? "Connected by " + by : "Controller " + (s.Slot + 1) + " connected";
            place.ToolTip = s.Connected ? "Reads the controller " + rate + " times a second" : null; System.Windows.Automation.AutomationProperties.SetHelpText(place, rate.ToString());
            dot.Fill = s.Connected ? Res("Good") : Res("Muted");
            syncing = true; off.IsChecked = !waiting && !starting && !map && !gm; game.IsChecked = gm; keys.IsChecked = map; syncing = false;
            bool free = s.Connected && !starting && !stopping && !cal;
            off.IsEnabled = true; game.IsEnabled = keys.IsEnabled = free;
            F<Button>("Calibrate").Content = cal ? "Cancel calibration" : "Calibrate sticks";
            F<Button>("Calibrate").IsEnabled = !demo && (cal || (s.Connected && !starting));
            F<Button>("ResetCal").IsEnabled = !cal;
            F<Button>("Drift").IsEnabled = !demo && s.Connected && !cal;
            F<Button>("StickMouse").IsEnabled = free;
            note.Text = demo ? "Preview only" : starting ? "Starting mode... Select Off to cancel." : stopping ? "Removing virtual controller..." : map ? (profile.Left.Mode == "None" && profile.Right.Mode == "None" ? "No stick is set to do anything. Choose one under Buttons." : "Hold View and Menu to turn off.") : gm ? "In your game, choose controller " + (slot + 1) + "." : err != "" ? err : hotError != "" ? hotError : !s.Connected ? "Connect the controller, or press a button to wake it." : "";
            bool wireless = s.Connected && s.Slot == PadSources.BluetoothSlot; foreach (var b in tests) b.IsEnabled = !demo && s.Connected && !wireless && profile.RumbleMode != "Off";
            var why = F<TextBlock>("RumbleNote"); why.Text = Why.Vibration(s.Connected, wireless, profile.RumbleMode); why.Visibility = why.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            reached = s.Connected; overBluetooth = wireless; F<TextBlock>("ExtraNote").Text = Why.Extra(reached, overBluetooth);
            // Only replaces its own message, so a calibration or drift result stays.
            foreach (string id in new[] { "CalText", "DriftResult" })
            {
                var t = F<TextBlock>(id); string need = id == "CalText" ? "Connect the controller to calibrate its sticks." : "Connect the controller first.", normal = id == "CalText" ? "Saved in this profile. Calibration turns both modes off." : "";
                if (!s.Connected && !cal && t.Text == normal) t.Text = need; else if (s.Connected && t.Text == need) t.Text = normal;
            }
        }

        void ShowCalibration(Calibrator c)
        {
            var t = F<TextBlock>("CalText"); var bar = F<ProgressBar>("CalBar"); bar.Visibility = Visibility.Visible;
            if (c.Phase == "Settle") { t.Text = "Let go of both sticks."; bar.Value = 0; }
            else if (c.Phase == "Center") { t.Text = "Keep your hands off the sticks."; bar.Value = 1 - c.Left0 / Calibrator.CenterTime; }
            else if (c.Phase == "Range") { t.Text = "Roll both sticks slowly around the full edge."; bar.Value = 1 - c.Left0 / Calibrator.RangeTime; }
            else
            {
                if (c.Phase == "Done") { c.Apply(profile); Refresh(); Changed(); t.Text = "Calibration complete. Use Undo to restore the previous settings."; }
                else t.Text = c.Error;
                bar.Visibility = Visibility.Hidden; engine.EndCalibration(); F<Button>("Calibrate").IsEnabled = true;
            }
        }
    }
}
