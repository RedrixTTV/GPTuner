using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GpuClocksmith.Ui
{
    /// <summary>
    /// Settings, drawn natively. It reads the host's "state" message (the same one the web page gets) and sends
    /// the same messages back, so the host handles everything exactly as before: see renderSettings,
    /// renderGpuList, renderHotkeys and renderProbe in app.js for the original.
    /// </summary>
    public partial class SettingsPage : UserControl
    {
        private static readonly (string Id, string Name)[] HotkeyNames =
        {
            ("osd", "Show / hide overlay"),
            ("profile1", "Apply profile 1"), ("profile2", "Apply profile 2"), ("profile3", "Apply profile 3"),
            ("profile4", "Apply profile 4"), ("profile5", "Apply profile 5"),
            ("reset", "Reset to defaults"),
            ("nextGpu", "Switch to the next GPU"),
            ("curve", "Open the curve editor"),
            ("boostLock", "Toggle boost lock"),
            ("perfRecord", "Start / stop performance recording"),
        };

        private readonly Action<object> send;
        private readonly Action<string, string> toast;
        private readonly Action openImport;
        private JsonElement state;
        private bool hasState;
        private bool rendering;
        private readonly HashSet<Slider> dragging = new HashSet<Slider>();
        private string? listeningHotkey;

        public const string SupportUrl = "https://buymeacoffee.com/redrixgt";

        /// <summary>
        /// Opens the support page in the user's browser. GPU Clocksmith runs as administrator, so the link is handed
        /// to Explorer, which opens it in the normal (not elevated) browser.
        /// </summary>
        private void OpenSupportLink()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + SupportUrl + "\"") { UseShellExecute = false }); }
            catch { toast("Couldn't open the browser: " + SupportUrl, "error"); }
        }

        public SettingsPage(Action<object> send, Action<string, string> toast, Action openImport)
        {
            this.send = send;
            this.toast = toast;
            this.openImport = openImport;
            InitializeComponent();
            CoffeeLink.Click += (_, _) => OpenSupportLink();

            Wire(SetStartup, v => new { type = "startWithWindows", value = v });
            Wire(SetMinimized, v => new { type = "startMinimized", value = v });
            Wire(SetTray, v => new { type = "closeToTray", value = v });
            Wire(SetCrashGuard, v => new { type = "crashGuard", value = v });
            Wire(SetResume, v => new { type = "reapplyOnResume", value = v });
            Wire(SetSync, v => new { type = "syncSimilar", value = v });
            Wire(SetPerf, v => new { type = "perfEnabled", value = v });
            Wire(SetAutoReapply, v => new { type = "verifySettings", autoReapply = v });

            WireSlider(DelayRange, DelayVal, " s", v => new { type = "startupDelay", value = v });
            WireSlider(PollRange, PollVal, " ms", v => new { type = "pollMs", value = v });

            StartupProfile.SelectionChanged += (_, _) =>
            {
                if (rendering || StartupProfile.SelectedItem is not ComboBoxItem it) return;
                send(new { type = "startupProfile", value = (int)it.Tag });
            };
            VerifyInterval.SelectionChanged += (_, _) =>
            {
                if (rendering || VerifyInterval.SelectedItem is not ComboBoxItem it) return;
                send(new { type = "verifySettings", intervalSec = Convert.ToInt32(it.Tag) });
            };

            ImportBtn.Click += (_, _) => openImport();
            ProbeBtn.Click += (_, _) =>
            {
                ProbeBtn.IsEnabled = false;
                ProbeBtnText.Text = "Reading…";
                ProbeResult.Visibility = Visibility.Visible;
                ProbeResult.Children.Clear();
                ProbeResult.Children.Add(new TextBlock { Text = "Reading the curve. Nothing on the GPU is changed.", Style = (Style)FindResource("Hint") });
                send(new { type = "runProbe" });
            };

            PreviewKeyDown += OnPreviewKeyDown;
        }

        private void Wire(CheckBox box, Func<bool, object> message)
        {
            // Click only fires for the user's own changes, never when Render sets IsChecked.
            box.Click += (_, _) => send(message(box.IsChecked == true));
        }

        /// <summary>Label follows the thumb while dragging; the value is sent on release (like the page's "change").</summary>
        private void WireSlider(Slider s, TextBlock label, string unit, Func<int, object> message)
        {
            s.ValueChanged += (_, _) =>
            {
                label.Text = (int)Math.Round(s.Value) + unit;
                if (!rendering && !dragging.Contains(s)) send(message((int)Math.Round(s.Value)));
            };
            s.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging.Add(s)));
            s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
            {
                dragging.Remove(s);
                send(message((int)Math.Round(s.Value)));
            }));
        }

        public void Render(JsonElement s)
        {
            state = s;
            hasState = true;
            rendering = true;
            try
            {
                SetStartup.IsChecked = s.Bool("startWithWindows");
                SetMinimized.IsChecked = s.Bool("startMinimized");
                SetTray.IsChecked = s.Bool("closeToTray");
                SetCrashGuard.IsChecked = s.Bool("crashGuard");
                SetResume.IsChecked = s.Bool("reapplyOnResume");
                SetSync.IsChecked = s.Bool("syncSimilar");
                SetAutoReapply.IsChecked = s.Bool("autoReapply");
                SetPerf.IsChecked = s.Bool("perfEnabled");

                int similar = s.Int("similarCount");
                SyncRow.Visibility = similar > 0 ? Visibility.Visible : Visibility.Collapsed;
                SyncHint.Text = similar > 0 ? $"{similar} other card{(similar > 1 ? "s" : "")} identical to this one will get the same settings." : "";

                if (!dragging.Contains(DelayRange)) { DelayRange.Value = s.Int("startupDelaySec"); DelayVal.Text = s.Int("startupDelaySec") + " s"; }
                if (!dragging.Contains(PollRange)) { PollRange.Value = s.Int("pollMs", 1000); PollVal.Text = s.Int("pollMs", 1000) + " ms"; }

                RenderStartupProfiles(s);
                RenderVerifyInterval(s);
                RenderGpuList(s);
                RenderHotkeys();

                var g = s.Obj("gpu");
                ImportBtn.IsEnabled = g.Bool("tunable");

                string version = s.Str("version");
                AboutVersion.Text = $"GPU Clocksmith version {version}" + (s.Bool("admin") ? "" : " · not running as administrator: changes and frame rates are unavailable");
            }
            finally { rendering = false; }
        }

        private string profileOptionsKey = "";

        private void RenderStartupProfiles(JsonElement s)
        {
            var profiles = s.Arr("profiles");
            var labels = new List<(string Text, bool Enabled)> { ("Last applied settings", true) };
            for (int i = 0; i < profiles.Count; i++)
            {
                var p = profiles[i];
                bool have = p.ValueKind == JsonValueKind.Object;
                string name = have ? p.Str("name") : "";
                labels.Add(($"Profile {i + 1}" + (have ? (name.Length > 0 ? " · " + name : "") : " (empty)"), have));
            }
            string key = string.Join("|", labels.Select(l => l.Text + l.Enabled));
            if (key != profileOptionsKey)
            {
                profileOptionsKey = key;
                StartupProfile.Items.Clear();
                for (int i = 0; i < labels.Count; i++)
                    StartupProfile.Items.Add(new ComboBoxItem { Content = labels[i].Text, Tag = i, IsEnabled = labels[i].Enabled });
            }
            int sel = s.Int("startupProfile");
            StartupProfile.SelectedIndex = sel >= 0 && sel < StartupProfile.Items.Count ? sel : 0;
        }

        private void RenderVerifyInterval(JsonElement s)
        {
            int iv = s.Num("verifyIntervalSec") is double d ? (int)d : 30;
            var match = VerifyInterval.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Convert.ToInt32(i.Tag) == iv);
            if (match == null)
            {
                match = new ComboBoxItem { Tag = iv, Content = $"Every {iv} s" };
                VerifyInterval.Items.Add(match);
            }
            VerifyInterval.SelectedItem = match;
        }

        // ---------- Graphics cards ----------

        private string gpuListKey = "";

        private void RenderGpuList(JsonElement s)
        {
            var all = s.Arr("allGpus");
            GpuListCard.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            string key = string.Join("|", all.Select(g => g.GetRawText()));
            if (key == gpuListKey) return;
            gpuListKey = key;

            GpuList.Children.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                var g = all[i];
                bool ignored = g.Bool("ignored");
                string name = g.Str("name");
                var row = new Border { Style = (Style)FindResource("SettingRow") };
                if (i == all.Count - 1) row.BorderThickness = new Thickness(0);
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = ignored ? 0.55 : 1 };
                left.Children.Add(Theme.VendorChip(g.Str("vendor"), 48));
                var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = Format.ShortName(name), TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock
                {
                    Text = Format.GpuSubtitle(g, forceTunable: true) + " · " + UseNote(g),
                    Style = (Style)FindResource("Hint"),
                    Margin = new Thickness(0, 2, 0, 0)
                });
                left.Children.Add(text);
                grid.Children.Add(left);

                var sw = new CheckBox
                {
                    Style = (Style)FindResource("Switch"),
                    IsChecked = !ignored,
                    ToolTip = ignored ? "Show this card in GPU Clocksmith" : "Hide this card and leave it alone",
                    Margin = new Thickness(24, 0, 0, 0)
                };
                System.Windows.Automation.AutomationProperties.SetName(sw, "Show " + name);
                string gpuKey = g.Str("key");
                sw.Click += (_, _) => send(new { type = "ignoreGpu", key = gpuKey, value = sw.IsChecked != true });
                Grid.SetColumn(sw, 1);
                grid.Children.Add(sw);
                row.Child = grid;
                GpuList.Children.Add(row);
            }
        }

        private static string UseNote(JsonElement g)
        {
            string kind = g.Bool("tunable") ? "Tuning + monitoring" : "Monitor only";
            return g.Bool("ignored") ? $"{kind} · hidden" : $"{kind} · in the GPU switcher";
        }

        // ---------- Hotkeys ----------

        private void RenderHotkeys()
        {
            if (!hasState) return;
            var hotkeys = state.Obj("hotkeys");
            var failures = state.Arr("hotkeyFailures").Select(f => f.GetString()).ToHashSet();
            bool perf = state.Bool("perfEnabled");
            HotkeyList.Children.Clear();
            var ids = HotkeyNames.Where(h => h.Id != "perfRecord" || perf).ToList();
            for (int i = 0; i < ids.Count; i++)
            {
                var (id, label) = ids[i];
                var hk = hotkeys.ValueKind == JsonValueKind.Object ? hotkeys.Obj(id) : default;
                int keyCode = hk.ValueKind == JsonValueKind.Object ? hk.Int("key") : 0;
                string text = hk.ValueKind == JsonValueKind.Object ? hk.Str("text") : "";
                bool failed = failures.Contains(id);

                var row = new Border { Style = (Style)FindResource("SettingRow") };
                if (i == ids.Count - 1) row.BorderThickness = new Thickness(0);
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(new TextBlock { Text = label });
                if (failed)
                    left.Children.Add(new TextBlock { Text = "Another app already uses this combination.", Style = (Style)FindResource("Hint"), Foreground = Theme.Res("DangerBrush"), Margin = new Thickness(0, 2, 0, 0) });
                grid.Children.Add(left);

                bool listening = listeningHotkey == id;
                var btn = new Button
                {
                    Style = (Style)FindResource("HotkeyButton"),
                    Content = listening ? "Press keys…" : keyCode != 0 ? text : "Not set",
                    Tag = listening ? "listening" : failed ? "failed" : keyCode == 0 ? "empty" : "",
                    Margin = new Thickness(24, 0, 0, 0)
                };
                btn.Click += (_, _) =>
                {
                    listeningHotkey = listeningHotkey == id ? null : id;
                    RenderHotkeys();
                    if (listeningHotkey != null) Dispatcher.BeginInvoke(new Action(() => Focus()));
                };
                Grid.SetColumn(btn, 1);
                grid.Children.Add(btn);
                row.Child = grid;
                HotkeyList.Children.Add(row);
            }
        }

        /// <summary>Records a hotkey: same rules as the page (Esc clears; Ctrl/Alt/Shift needed unless it's an F-key).</summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (listeningHotkey == null) return;
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed) return;

            string id = listeningHotkey;
            listeningHotkey = null;
            if (key == Key.Escape)
            {
                send(new { type = "hotkey", id, mods = 0, key = 0, text = "" });
                RenderHotkeys();
                return;
            }
            var m = Keyboard.Modifiers;
            bool win = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
            int mods = (m.HasFlag(ModifierKeys.Alt) ? 1 : 0) | (m.HasFlag(ModifierKeys.Control) ? 2 : 0)
                     | (m.HasFlag(ModifierKeys.Shift) ? 4 : 0) | (win ? 8 : 0);
            int vk = KeyInterop.VirtualKeyFromKey(key);
            bool isF = vk >= 112 && vk <= 135;
            if (mods == 0 && !isF)
            {
                toast("Use Ctrl, Alt or Shift with the key (F-keys work on their own).", "error");
                RenderHotkeys();
                return;
            }
            var parts = new List<string>();
            if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (win) parts.Add("Win");
            parts.Add(KeyName(key));
            send(new { type = "hotkey", id, mods, key = vk, text = string.Join(" + ", parts) });
            RenderHotkeys();
        }

        /// <summary>The same key names the page shows (KeyA → "A", Digit1 → "1", Numpad1 → "Num 1", F5 → "F5").</summary>
        private static string KeyName(Key k)
        {
            if (k >= Key.A && k <= Key.Z) return k.ToString();
            if (k >= Key.D0 && k <= Key.D9) return ((int)(k - Key.D0)).ToString();
            if (k >= Key.NumPad0 && k <= Key.NumPad9) return "Num " + (int)(k - Key.NumPad0);
            if (k >= Key.F1 && k <= Key.F24) return k.ToString();
            return k switch
            {
                Key.Multiply => "Num Multiply", Key.Add => "Num Add", Key.Subtract => "Num Subtract",
                Key.Divide => "Num Divide", Key.Decimal => "Num Decimal",
                Key.Up => "ArrowUp", Key.Down => "ArrowDown", Key.Left => "ArrowLeft", Key.Right => "ArrowRight",
                Key.PageUp => "PageUp", Key.PageDown => "PageDown", Key.Home => "Home", Key.End => "End",
                Key.Insert => "Insert", Key.Delete => "Delete", Key.Back => "Backspace", Key.Tab => "Tab",
                Key.Return => "Enter", Key.Space => " ", Key.Pause => "Pause", Key.Scroll => "ScrollLock",
                Key.OemMinus => "-", Key.OemPlus => "=", Key.OemComma => ",", Key.OemPeriod => ".",
                Key.OemQuestion => "/", Key.OemSemicolon => ";", Key.OemQuotes => "'", Key.OemOpenBrackets => "[",
                Key.OemCloseBrackets => "]", Key.OemPipe => "\\", Key.OemTilde => "`",
                _ => k.ToString()
            };
        }

        // ---------- Curve diagnostic result ----------

        public void RenderProbe(JsonElement m)
        {
            ProbeBtn.IsEnabled = true;
            ProbeBtnText.Text = "Run diagnostic";
            ProbeResult.Visibility = Visibility.Visible;
            ProbeResult.Children.Clear();

            Brush ok = Theme.Res("OkBrush"), bad = Theme.Solid(Theme.C("#F3E27A"));
            string error = m.Str("error");
            if (error.Length > 0) ProbeResult.Children.Add(ProbeBox(new TextBlock { Text = error, Foreground = bad, TextWrapping = TextWrapping.Wrap }));

            foreach (var g in m.Arr("gpus"))
            {
                bool ready = g.Bool("maskOk") && g.Bool("curveOk") && g.Bool("tableOk");
                var p = new StackPanel();
                p.Children.Add(new TextBlock { Text = g.Str("name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
                p.Children.Add(new TextBlock { Text = g.Str("verdict"), Foreground = ready ? ok : bad, TextWrapping = TextWrapping.Wrap });
                var checks = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                void Check(bool good, string label) => checks.Children.Add(new TextBlock
                {
                    Text = (good ? "✓ " : "✗ ") + label, FontSize = 12, Foreground = good ? ok : bad, Margin = new Thickness(0, 0, 14, 6)
                });
                Check(g.Bool("maskOk"), "point list");
                Check(g.Bool("curveOk"), "curve");
                Check(g.Bool("tableOk"), "per-point offsets");
                int mv = g.Int("voltageMv");
                Check(g.Bool("voltageOk"), "live voltage" + (mv != 0 ? $" {mv} mV" : ""));
                p.Children.Add(checks);
                ProbeResult.Children.Add(ProbeBox(p));
            }

            string path = m.Str("reportPath");
            if (path.Length > 0)
            {
                var foot = new DockPanel();
                var open = new Button { Content = "Open report", Style = (Style)FindResource("GhostButtonSmall"), Margin = new Thickness(12, 0, 0, 0) };
                open.Click += (_, _) => send(new { type = "openProbe", path });
                DockPanel.SetDock(open, Dock.Right);
                foot.Children.Add(open);
                foot.Children.Add(new TextBlock { Text = path, FontSize = 12, Foreground = Theme.Res("Text3Brush"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                ProbeResult.Children.Add(foot);
            }
        }

        private static Border ProbeBox(UIElement child) => new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(4),
            Background = Theme.Res("Surface2Brush"),
            Margin = new Thickness(0, 0, 0, 8),
            Child = child
        };
    }
}
