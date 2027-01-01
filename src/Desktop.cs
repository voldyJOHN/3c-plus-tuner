using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using Microsoft.Win32;

namespace PadTuner
{
    public partial class App
    {
        const int FirstHotkeyId = 0x3C, SecondHotkeyId = 0x3D;
        const uint NoRepeat = 0x4000;
        int hotkeyId;
        bool capturing;
        const string WakeName = "PadTuner3CPlus.Open";
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetStyle(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] static extern IntPtr SetStyle(IntPtr h, int index, IntPtr style);

        readonly string prefPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
        Preferences prefs;
        Forms.NotifyIcon tray;
        Forms.ContextMenuStrip menu;
        Drawing.Icon icon;
        HwndSource source;
        bool quitting, sessionEnding;
        EventWaitHandle wake;
        RegisteredWaitHandle listener;
        string hotError = "", shownMode = "None";
        Window toast;
        DispatcherTimer toastTimer;

        static void WakeFirst()
        {
            for (int i = 0; i < 30; i++)
            {
                try
                {
                    using (var signal = EventWaitHandle.OpenExisting(WakeName))
                    {
                        using (var current = System.Diagnostics.Process.GetCurrentProcess())
                            foreach (var p in System.Diagnostics.Process.GetProcessesByName(current.ProcessName))
                                using (p) if (p.Id != current.Id && p.SessionId == current.SessionId) AllowSetForegroundWindow((uint)p.Id);
                        signal.Set(); return;
                    }
                }
                catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(100); }
            }
            MessageBox.Show("3C+ Tuner is still starting. Try again shortly.");
        }

        void OpenWindow()
        {
            if (closing) return;
            win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate(); SetForegroundWindow(new WindowInteropHelper(win).Handle);
        }

        void InitDesktop()
        {
            source = HwndSource.FromHwnd(new WindowInteropHelper(win).Handle);
            source.AddHook(Messages);
            wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName);
            listener = ThreadPool.RegisterWaitForSingleObject(wake, (o, timed) =>
                Dispatcher.BeginInvoke(new Action(OpenWindow)), null, Timeout.Infinite, false);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.ico"))
                icon = new Drawing.Icon(stream, 32, 32);
            menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open", null, (s, e) => OpenWindow());
            menu.Items.Add(new Forms.ToolStripSeparator());
            foreach (string m in new[] { "None", "Keyboard", "Game" })
            {
                string id = m;
                menu.Items.Add(ModeName(id), null, (s, e) => SetMode(id));
            }
            menu.Opening += (s, e) =>
            {
                for (int i = 0; i < 3; i++)
                {
                    var item = (Forms.ToolStripMenuItem)menu.Items[i + 2];
                    item.Checked = item.Text == ModeName(CurrentMode()) && !engine.Waiting;
                    item.Enabled = i == 0 || (engine.State.Connected && !engine.Calibrating);
                }
            };
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, e) => { quitting = true; win.Close(); });
            tray = new Forms.NotifyIcon { Icon = icon, Text = "3C+ Tuner", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => OpenWindow();
            RegisterInitialShortcut();
        }

        IntPtr Messages(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x312 && hotkeyId != 0 && w.ToInt64() == hotkeyId)
            {
                handled = true;
                if (!capturing) StepMode(1);
            }
            return IntPtr.Zero;
        }

        static string ShortcutName(int modifiers, int code)
        {
            Key key = KeyInterop.KeyFromVirtualKey(code);
            string name = code >= '0' && code <= '9' ? ((char)code).ToString() : key.ToString();
            return ((modifiers & 2) != 0 ? "Ctrl+" : "") + ((modifiers & 1) != 0 ? "Alt+" : "") +
                ((modifiers & 4) != 0 ? "Shift+" : "") + name;
        }

        void ShortcutStatus(string message)
        {
            string label = ShortcutName(prefs.Modifiers, prefs.KeyCode);
            F<CheckBox>("Hotkey").Content = label;
            F<CheckBox>("Hotkey").IsChecked = prefs.Hotkey;
            F<Button>("RecordKey").Content = capturing ? "Cancel" : "Change shortcut";
            F<TextBlock>("HotStatus").Text = message;
            headerDirty = true;
        }

        bool Reserve(int id, int mods, int key)
        {
            if (RegisterHotKey(source.Handle, id, NoRepeat | (uint)mods, (uint)key)) return true;
            int error = Marshal.GetLastWin32Error();
            hotError = ShortcutName(mods, key) + (error == 1409 ? " is already in use." : " is unavailable.");
            return false;
        }

        void RegisterInitialShortcut()
        {
            if (!prefs.Hotkey) return;
            var next = prefs.Copy();
            bool first = !File.Exists(prefPath);
            if (!Shortcut.Choose(next, first, (mods, key) => Reserve(FirstHotkeyId, mods, key)))
            {
                ShortcutStatus(hotError + " Choose a different shortcut.");
                return;
            }
            hotkeyId = FirstHotkeyId;
            bool fallback = next.KeyCode != prefs.KeyCode;
            prefs = next;
            hotError = "";
            if (fallback)
            {
                string label = ShortcutName(next.Modifiers, next.KeyCode);
                try { prefs.Save(prefPath); }
                catch (Exception ex) { ShortcutStatus(label + " works for this session. " + ex.Message); return; }
                ShortcutStatus("Ctrl+Alt+M was taken. Using " + label + " instead.");
            }
        }

        // Keep the current registration until Windows accepts the replacement and the file is saved.
        void SaveShortcut(Preferences next)
        {
            int candidate = hotkeyId == FirstHotkeyId ? SecondHotkeyId : FirstHotkeyId;
            bool changed = next.KeyCode != prefs.KeyCode || next.Modifiers != prefs.Modifiers;
            bool reserve = changed || (next.Hotkey && hotkeyId == 0);
            string previousError = hotError;
            if (reserve && !Reserve(candidate, next.Modifiers, next.KeyCode))
            {
                ShortcutStatus(hotError + " Shortcut unchanged.");
                hotError = previousError;
                return;
            }
            try { next.Save(prefPath); }
            catch (Exception ex)
            {
                if (reserve) UnregisterHotKey(source.Handle, candidate);
                ShortcutStatus("Could not save shortcut. " + ex.Message);
                return;
            }
            if (hotkeyId != 0 && (reserve || !next.Hotkey)) UnregisterHotKey(source.Handle, hotkeyId);
            if (reserve && !next.Hotkey) UnregisterHotKey(source.Handle, candidate);
            hotkeyId = !next.Hotkey ? 0 : reserve ? candidate : hotkeyId;
            hotError = ""; prefs = next;
            ShortcutStatus(next.Hotkey ? "Switch to the next mode from any app." : "Global shortcut disabled.");
        }

        void EndCapture()
        {
            capturing = false;
            ShortcutStatus(hotError != "" ? hotError : prefs.Hotkey ? "Switch to the next mode from any app." : "Global shortcut disabled.");
        }

        void CaptureShortcut(object sender, KeyEventArgs e)
        {
            if (!capturing) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) { EndCapture(); return; }
            e.Handled = true;
            if (key == Key.Escape) { EndCapture(); return; }
            int code = KeyInterop.VirtualKeyFromKey(key);
            if (e.IsRepeat || (code >= 160 && code <= 165)) return;
            int mods = (int)Keyboard.Modifiers;
            if (!Shortcut.Valid(mods, code))
            {
                ShortcutStatus("Use Ctrl, Alt or Shift with another key. Esc cancels.");
                return;
            }
            capturing = false;
            var next = prefs.Copy();
            next.Modifiers = mods; next.KeyCode = code;
            SaveShortcut(next);
        }

        void DisposeDesktop()
        {
            if (listener != null) listener.Unregister(null);
            if (wake != null) wake.Dispose();
            if (source != null && !source.IsDisposed)
            {
                if (hotkeyId != 0) UnregisterHotKey(source.Handle, hotkeyId);
                source.RemoveHook(Messages);
            }
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (menu != null) menu.Dispose();
            if (icon != null) icon.Dispose();
            if (toastTimer != null) toastTimer.Stop();
            if (toast != null) toast.Close();
        }

        // Only an explicit Settings click can change this user's shortcut.
        static string StartupFile()
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (string.IsNullOrEmpty(folder)) throw new IOException("Windows Startup folder unavailable.");
            return Path.Combine(folder, "3C+ Tuner.lnk");
        }
        static void SetStartup(bool enable)
        {
            string path = StartupFile(), exe = Assembly.GetExecutingAssembly().Location;
            if (!enable && !File.Exists(path)) return;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic link = null;
            try
            {
                link = shell.CreateShortcut(path);
                if (File.Exists(path) && !string.Equals((string)link.TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Another program owns the 3C+ Tuner Startup shortcut.");
                if (!enable) { File.Delete(path); return; }
                link.TargetPath = exe; link.Arguments = ""; link.WorkingDirectory = Path.GetDirectoryName(exe);
                link.IconLocation = exe + ",0"; link.Save();
            }
            finally
            {
                if (link != null) Marshal.FinalReleaseComObject(link);
                Marshal.FinalReleaseComObject(shell);
            }
        }

        void BuildSettings()
        {
            prefs = demo ? new Preferences() : Preferences.Read(prefPath);
            var keep = F<CheckBox>("KeepTray"); var start = F<CheckBox>("Startup"); var shortcut = F<CheckBox>("Hotkey"); var solidBox = F<CheckBox>("Solid");
            Action sync = () => { keep.IsChecked = prefs.KeepInTray; start.IsChecked = prefs.Startup; shortcut.IsChecked = prefs.Hotkey; solidBox.IsChecked = !prefs.Flat; };
            if (RenderCapability.Tier >> 16 == 0) { solidBox.IsEnabled = false; solidBox.Content = "Show the controller in 3D (not available: this computer has no 3D graphics)"; }
            sync(); EndCapture(); ShowPictures();
            if (demo) return;
            var changeKey = F<Button>("RecordKey");
            changeKey.Click += (sender, args) =>
            {
                if (capturing) { EndCapture(); return; }
                changeKey.Focus(); capturing = true;
                ShortcutStatus("Press Ctrl, Alt or Shift with a key. Esc cancels.");
            };
            changeKey.LostKeyboardFocus += (sender, args) => { if (capturing) EndCapture(); };
            win.Deactivated += (sender, args) => { if (capturing) EndCapture(); };
            win.PreviewKeyDown += CaptureShortcut;
            Ticked(shortcut, () => prefs.Hotkey, on =>
            {
                var next = prefs.Copy(); next.Hotkey = on;
                SaveShortcut(next);
            });
            Action<bool> change = on =>
            {
                var next = prefs.Copy();
                next.KeepInTray = keep.IsChecked == true; next.Startup = start.IsChecked == true; next.Flat = solidBox.IsChecked != true;
                bool startupChanged = next.Startup != prefs.Startup;
                try
                {
                    if (startupChanged) SetStartup(next.Startup);
                    try { next.Save(prefPath); }
                    catch { if (startupChanged) SetStartup(prefs.Startup); throw; }
                    prefs = next; ShowPictures();
                    F<TextBlock>("SettingsStatus").Text = "Settings saved";
                }
                catch (Exception ex) { sync(); F<TextBlock>("SettingsStatus").Text = ex.Message; }
            };
            Ticked(keep, () => prefs.KeepInTray, change); Ticked(start, () => prefs.Startup, change); Ticked(solidBox, () => !prefs.Flat, change);
            win.SourceInitialized += (s, e) => InitDesktop();
            SessionEnding += (s, e) => sessionEnding = true;
            engine.ModeRequested += direction => Dispatcher.BeginInvoke(new Action(() => StepMode(direction)));
        }

        string CurrentMode() { return engine.GameMode ? "Game" : engine.Mapping ? "Keyboard" : "None"; }
        static string ModeName(string mode) { return mode == "Game" ? "Game" : mode == "Keyboard" ? "Keyboard and mouse" : "Off"; }
        string desired;
        void StepMode(int direction)
        {
            SetMode(ModeChord.Cycle(desired ?? CurrentMode(), direction));
        }

        void ModeFeedback()
        {
            if (demo || closing || starting || engine.Waiting) return;
            string mode = CurrentMode();
            if (shownMode == mode) return;
            shownMode = mode;
            if (tray != null) tray.Text = "3C+ Tuner  -  " + ModeName(mode);
            if (engine.State.Connected) engine.TestRumble(0.22, 0.36, 0.105);
            if (toast == null)
            {
                toast = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true,
                    Background = Brushes.Transparent, Topmost = true, ShowActivated = false,
                    ShowInTaskbar = false, Focusable = false, IsHitTestVisible = false,
                    ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight };
                toast.SourceInitialized += (sender, args) =>
                {
                    var h = new WindowInteropHelper(toast).Handle;
                    // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
                    SetStyle(h, -20, new IntPtr(GetStyle(h, -20).ToInt64() | 0x080000A0));
                };
                toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                toastTimer.Tick += (s, e) => { toastTimer.Stop(); toast.Hide(); };
            }
            toast.Content = Notice(mode, engine.GameSlot);
            Rect area = SystemParameters.WorkArea;
            toast.Left = area.Left + (area.Width - 320) / 2; toast.Top = area.Top + 32;
            var handle = new WindowInteropHelper(toast).EnsureHandle();
            if ((GetStyle(handle, -20).ToInt64() & 0x080000A0) != 0x080000A0) return;
            toast.Show(); toastTimer.Stop(); toastTimer.Start();
        }

        Border Notice(string mode, int slot)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 22,
                Text = mode == "Game" ? "\uE7FC" : mode == "Keyboard" ? "\uE765" : "\uE7E8",
                Foreground = Res("Accent"), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = ModeName(mode), FontSize = 16, FontWeight = FontWeights.SemiBold,
                Foreground = Res("Text"), Margin = new Thickness(12,0,0,0), VerticalAlignment = VerticalAlignment.Center });
            if (mode == "Game") row.Children.Add(new TextBlock { Text = "Controller " + (slot + 1),
                Foreground = Res("Muted"), FontSize = 15, Margin = new Thickness(18,0,0,0), VerticalAlignment = VerticalAlignment.Center });
            return new Border { Width = 320, Height = 56, CornerRadius = new CornerRadius(12),
                Background = Res("Bg"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), Child = row };
        }

        void ProfileFiles()
        {
            F<Button>("Export").Click += (s, e) =>
            {
                var dialog = new SaveFileDialog { FileName = profile.Name + ".json", Filter = "Tuner profile (*.json)|*.json" };
                if (dialog.ShowDialog(win) != true) return;
                try
                {
                    string path = dialog.FileName;
                    if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Choose a .json file.");
                    if (string.Equals(path, prefPath, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Path.GetDirectoryName(path), store.Folder, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Choose a location outside the live profiles folder and settings file.");
                    ProfileStore.Export(profile, path);
                    F<TextBlock>("ProfNote").Text = "Profile exported without automatic program switching.";
                }
                catch (Exception ex) { F<TextBlock>("ProfNote").Text = ex.Message; }
            };
            F<Button>("Import").Click += (s, e) =>
            {
                var dialog = new OpenFileDialog { Filter = "Tuner profile (*.json)|*.json" };
                if (dialog.ShowDialog(win) != true || !FlushProfile()) return;
                try
                {
                    var imported = store.Import(dialog.FileName);
                    engine.StopAll(); LoadProfile(imported.Name); Remember();
                    F<TextBlock>("ProfNote").Text = "Imported " + imported.Name + ". Both modes are off.";
                }
                catch (Exception ex) { F<TextBlock>("ProfNote").Text = "Import failed. " + ex.Message; }
            };
        }
    }
}

