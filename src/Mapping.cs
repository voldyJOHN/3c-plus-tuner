using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace PadTuner
{
    // Recording your own key combinations, and the list of games for each profile.
    public partial class App
    {
        // ---- key combinations ----

        bool recording;
        readonly List<int> recorded = new List<int>();
        readonly HashSet<int> pressing = new HashSet<int>();

        // A combination you recorded is not in the standard list, so it is added at the top while it is in use.
        void ShowAction(ComboBox box, string id)
        {
            ActionItem item;
            if (Actions.ById.TryGetValue(id, out item)) { if (box.ItemsSource != Actions.All) box.ItemsSource = Actions.All; }
            else
            {
                item = new ActionItem { Id = id, Label = Actions.Label(id) };
                box.ItemsSource = new[] { item }.Concat(Actions.All).ToList();
            }
            box.SelectedItem = item;
        }

        static int KeyCode(KeyEventArgs e)
        {
            int code = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
            // Right and left Ctrl, Alt, Shift and Windows keys count as the same key.
            return code == 161 ? 160 : code == 163 ? 162 : code == 165 ? 164 : code == 92 ? 91 : code;
        }

        void BuildRecorder(Action<string> done)
        {
            const string hint = "Up to 4 together";
            var button = F<Button>("Record"); var text = F<TextBlock>("RecordNote");
            Action<string> stop = message => { recording = false; recorded.Clear(); pressing.Clear(); button.Content = "Record keys"; text.Text = message; };
            button.Click += (s, e) =>
            {
                if (recording) { stop(hint); return; }
                engine.StopAll();   // so the controller cannot type into the recording
                button.Focus(); recording = true; button.Content = "Cancel"; text.Text = "Press the keys now";
            };
            button.LostKeyboardFocus += (s, e) => { if (recording) stop(hint); };
            win.Deactivated += (s, e) => { if (recording) stop(hint); };
            win.PreviewKeyDown += (s, e) =>
            {
                if (!recording) return;
                e.Handled = true; if (e.IsRepeat) return;
                int code = KeyCode(e);
                if (code == 27 && recorded.Count == 0) { stop(hint); return; }
                pressing.Add(code);
                if (!recorded.Contains(code)) recorded.Add(code);
                string id = Actions.Combine(recorded);
                if (id != null) text.Text = Actions.Label(id);
                else stop(recorded.Count > Actions.MostKeys ? "Use 4 keys or fewer" : "That key can't be used");
            };
            win.PreviewKeyUp += (s, e) =>
            {
                if (!recording) return;
                e.Handled = true;
                int code = KeyCode(e);
                // Windows reports only the release of Print Screen.
                if (code == 44 && !recorded.Contains(code)) recorded.Add(code);
                else if (!pressing.Remove(code)) return;
                // The first release ends the recording, so the keys must be held together.
                string id = Actions.Combine(recorded);
                if (id == null) { stop("That key can't be used"); return; }
                stop("Saved"); done(id);
            };
        }

        // ---- games ----

        void BuildGames()
        {
            var pick = F<ComboBox>("AppPick"); const string prompt = "Add an open game";
            int ownId; using (var current = Process.GetCurrentProcess()) ownId = current.Id;
            Action<bool> fill = open =>
            {
                bool was = loading; loading = true;
                var names = new List<string>();
                if (open)
                    foreach (var p in Process.GetProcesses())
                        using (p)
                            try { if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle != "" && p.Id != ownId) names.Add(p.ProcessName); }
                            catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                pick.ItemsSource = new[] { prompt }.Concat(names.Except(profile.Apps, StringComparer.OrdinalIgnoreCase).OrderBy(x => x)).ToList();
                pick.SelectedIndex = 0; loading = was;
            };
            pick.DropDownOpened += (s, e) => fill(true);
            refresh.Add(() => { fill(false); ShowGames(); });
            pick.SelectionChanged += (s, e) =>
            {
                if (loading || pick.SelectedIndex < 1) return;
                string name = (string)pick.SelectedItem; AddGame(name);
                Dispatcher.BeginInvoke(new Action(() => fill(false)));
            };
            F<Button>("AppBrowse").Click += (s, e) =>
            {
                var dialog = new OpenFileDialog { Title = "Choose the game's program file", Filter = "Programs (*.exe)|*.exe" };
                if (dialog.ShowDialog(win) == true) AddGame(System.IO.Path.GetFileNameWithoutExtension(dialog.FileName));
            };
        }

        // ---- game types ----

        void BuildTypes()
        {
            var host = F<StackPanel>("TypeHost");
            Action<string, string> add = (id, label) =>
            {
                var button = new RadioButton { Content = label, Tag = id, Style = (Style)win.FindResource("Seg") };
                System.Windows.Automation.AutomationProperties.SetName(button, id == "" ? "No game type" : label + " game type");
                Chosen(button, () => UseType(id));
                // Clicking the selected type again brings back its settings after you changed some.
                button.Click += (s, e) => { var t = GameType.Find(id); if (t != null && !t.Matches(profile)) UseType(id); };
                host.Children.Add(button);
            };
            add("", "None"); foreach (var t in GameType.All) add(t.Id, t.Label);
            refresh.Add(ShowType);
        }

        void UseType(string id)
        {
            var t = GameType.Find(id);
            if (t == null) profile.GameType = ""; else t.Apply(profile);
            Refresh(); Changed();
        }

        void ShowType()
        {
            if (profile == null) return;
            bool was = loading; loading = true;
            foreach (RadioButton b in F<StackPanel>("TypeHost").Children) b.IsChecked = (string)b.Tag == profile.GameType;
            loading = was;
            var t = GameType.Find(profile.GameType);
            F<TextBlock>("TypeNote").Text = t == null ? "Sets the sticks and triggers for a kind of game. Dead zones and buttons stay the same."
                : t.Matches(profile) ? t.About : "You changed some settings. Click " + t.Label + " again to restore its settings.";
        }

        void AddGame(string name)
        {
            var note = F<TextBlock>("ProfNote");
            if (profile.Apps.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
            // A game belongs to one profile, so adding it here takes it out of the other one.
            string owner; string text = name + " added.";
            if (autoMap.TryGetValue(name, out owner) && owner != profile.Name)
            {
                try
                {
                    var other = store.Load(owner); other.Apps.RemoveAll(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)); store.Save(other);
                    text = name + " moved here from " + owner + ".";
                }
                catch (Exception ex) { note.Text = "Could not change " + owner + ". " + ex.Message; return; }
            }
            profile.Apps.Add(name); Changed(); ShowGames(); note.Text = text;
        }

        void ShowGames()
        {
            if (profile == null) return;
            var list = F<WrapPanel>("GameList"); list.Children.Clear();
            foreach (string game in profile.Apps)
            {
                string name = game;
                var chip = new Button { Content = name + "   \u2715", Margin = new Thickness(0, 0, 8, 8), ToolTip = "Remove from this profile" };
                System.Windows.Automation.AutomationProperties.SetName(chip, "Remove " + name);
                chip.Click += (s, e) => { profile.Apps.Remove(name); Changed(); ShowGames(); };
                list.Children.Add(chip);
            }
            var others = autoMap.Where(a => a.Value != profile.Name && !profile.Apps.Contains(a.Key, StringComparer.OrdinalIgnoreCase))
                .GroupBy(a => a.Value).OrderBy(g => g.Key).Select(g => g.Key + ": " + string.Join(", ", g.Select(a => a.Key).OrderBy(x => x)));
            var text = F<TextBlock>("OtherGames"); text.Text = string.Join("\n", others);
            text.Visibility = text.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
