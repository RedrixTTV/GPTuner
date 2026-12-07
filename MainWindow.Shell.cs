using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using GpuClocksmith.Ui;

namespace GpuClocksmith
{
    /// <summary>
    /// The native window: sidebar, page switching, toasts and the Afterburner import dialog.
    ///
    /// Pages are being moved from the web view to WPF one at a time. Ported pages are listed in NativePages;
    /// the rest are drawn by the web view in embedded mode (index.html?embed=1: no sidebar of its own). The web
    /// view is only started when one of those pages is opened, and is hidden and suspended while a native page
    /// shows. Both sides speak the same messages: the host posts every message to the web view (when running)
    /// and to this shell, and both send their requests through HandleMessage.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Pages drawn natively so far. Every other page is shown by the web view.</summary>
        private static readonly HashSet<string> NativePages = new() { "settings" };

        private static readonly Dictionary<string, string> VerifyStates = new()
        {
            ["ok"] = "Verified", ["mismatch"] = "Differs", ["failed"] = "Refused", ["sent"] = "Sent"
        };

        private bool nativeReady;
        private bool UiReady => nativeReady || webReady;
        private string currentPage = "tune";
        private string? pendingWebPage;
        private bool pendingOpenCurve;
        private bool navigating;
        private JsonElement uiState;
        private bool hasUiState;
        private SettingsPage? settingsPage;
        private readonly Dictionary<string, RadioButton> navButtons = new();
        private Border gpuChip = Theme.VendorChip(null);
        private string gpuMenuKey = "";
        private DispatcherTimer? perfTimer;
        private DispatcherTimer? blinkTimer;
        private bool blinkOn;
        private readonly List<UIElement> blinking = new();
        private long perfStartedAt;
        private CheckBox? impApplyNow, impStartup;

        private bool IsNativePage(string page) => NativePages.Contains(page);

        private void InitShell()
        {
            foreach (var rb in new[] { Nav_tune, Nav_fan, Nav_casefans, Nav_monitor, Nav_sensors, Nav_memory, Nav_osd, Nav_compare, Nav_settings })
            {
                var page = (string)rb.Tag;
                navButtons[page] = rb;
                rb.Checked += (_, _) => { if (!navigating) ShowPage(page); };
            }

            GpuCurChipHost.Content = gpuChip;
            GpuCurrent.Checked += (_, _) =>
            {
                if (!hasUiState || uiState.Arr("gpus").Count == 0) { GpuCurrent.IsChecked = false; return; }
                GpuChevTurn.Angle = 180;
            };
            GpuCurrent.Unchecked += (_, _) => GpuChevTurn.Angle = 0;
            // A click outside a StaysOpen="False" pop-up closes it and still reaches the button under the mouse,
            // which would open it again: the buttons ignore clicks while their pop-up is open.
            GpuMenu.Opened += (_, _) => GpuCurrent.IsHitTestVisible = false;
            GpuMenu.Closed += (_, _) => GpuCurrent.IsHitTestVisible = true;
            VerifyPop.Opened += (_, _) => VerifyPill.IsHitTestVisible = false;
            VerifyPop.Closed += (_, _) => VerifyPill.IsHitTestVisible = true;

            PerfPlay.Click += (_, _) => UiSend(new { type = "perfToggle" });
            PerfStop.Click += (_, _) => UiSend(new { type = "perfToggle" });

            VerifyCheck.Click += (_, _) =>
            {
                SetVerifyLook("checking");
                VerifyText.Text = "Checking settings…";
                UiSend(new { type = "verifyNow" });
            };
            VerifyReapply.Click += (_, _) => { UiSend(new { type = "reapply" }); VerifyPill.IsChecked = false; };

            ImportChoose.Click += (_, _) => UiSend(new { type = "abImportFile" });
            ImportCancel.Click += (_, _) => CloseImport();
            ImportClose.Click += (_, _) => CloseImport();
            ImportConfirm.Click += (_, _) =>
            {
                bool now = impApplyNow?.IsChecked == true;
                bool start = impStartup?.IsChecked == true;
                UiSend(new { type = "abImportConfirm", applyNow = now, applyAtStartup = start });
                PostWeb(new { type = "syncNext" });
                ImportModal.Visibility = Visibility.Collapsed;
            };
            ImportModal.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == ImportModal) CloseImport(); };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && ImportModal.Visibility == Visibility.Visible) { CloseImport(); e.Handled = true; }
            };

            nativeReady = true;
            ShowPage("tune");
            PushState();
            PushHistory();
        }

        /// <summary>Requests from native pages go through the same handler as the web page's.</summary>
        private void UiSend(object message)
        {
            // Switching GPU here must also drop unapplied edits on the web Tune page, as its own switcher did.
            if (message.GetType().GetProperty("type")?.GetValue(message) as string == "gpu") PostWeb(new { type = "syncNext" });
            HandleMessage(JsonSerializer.Serialize(message, WebJson));
        }

        // ---------- Pages ----------

        private void ShowPage(string page)
        {
            if (page == "compare" && hasUiState && !uiState.Bool("perfEnabled")) page = "tune";
            currentPage = page;
            navigating = true;
            if (navButtons.TryGetValue(page, out var rb)) rb.IsChecked = true;
            navigating = false;

            if (IsNativePage(page))
            {
                NativePage.Content = PageFor(page);
                NativeScroll.ScrollToTop();
                NativeScroll.Visibility = Visibility.Visible;
                if (hasUiState) RenderNativePage();
                // The web view stops its page work (sensor polling, the compare page) while it's hidden.
                PostWeb(new { type = "showPage", page = "none" });
            }
            else
            {
                NativeScroll.Visibility = Visibility.Collapsed;
                Toasts.Children.Clear();
                Web.Visibility = Visibility.Visible;
                if (webReady) PostWeb(new { type = "showPage", page });
                else
                {
                    pendingWebPage = page;
                    _ = InitWebAsync();
                }
            }
            UpdateBackgroundState();
        }

        private FrameworkElement PageFor(string page) => page switch
        {
            "settings" => settingsPage ??= new SettingsPage(UiSend, ShowToast, OpenImport),
            _ => new TextBlock()
        };

        private void RenderNativePage()
        {
            if (currentPage == "settings") settingsPage?.Render(uiState);
        }

        /// <summary>The web page finished loading: show the page that was asked for, and anything queued for it.</summary>
        private void OnWebReady()
        {
            string page = pendingWebPage ?? (IsNativePage(currentPage) ? "none" : currentPage);
            pendingWebPage = null;
            PostWeb(new { type = "showPage", page });
            if (pendingOpenCurve)
            {
                pendingOpenCurve = false;
                PostWeb(new { type = "openCurve" });
            }
            UpdateBackgroundState();
        }

        /// <summary>Hotkey or tray: open the curve editor, which lives on the (web) Tune page.</summary>
        private void OpenCurveEditor()
        {
            ShowPage("tune");
            if (webReady) PostWeb(new { type = "openCurve" });
            else pendingOpenCurve = true;
        }

        // ---------- Messages from the host ----------

        private void OnUiMessage(string json)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch { return; }
            using (doc)
            {
                var m = doc.RootElement;
                switch (m.Str("type"))
                {
                    case "state":
                        uiState = m.Clone();
                        hasUiState = true;
                        RenderShell(uiState);
                        if (IsNativePage(currentPage)) RenderNativePage();
                        break;
                    case "sample":
                        RenderNavStats(m.Obj("values"));
                        break;
                    case "notice":
                        ShowToast(m.Str("text"), m.Str("kind", "ok"));
                        break;
                    case "verify":
                        if (hasUiState && m.Str("gpu") == uiState.Obj("gpu").Str("key"))
                            RenderVerify(m.Obj("verify"), uiState.Obj("gpu").Bool("tunable"));
                        break;
                    case "probeResult":
                        settingsPage?.RenderProbe(m);
                        break;
                    case "importPreview":
                        RenderImportPreview(m);
                        break;
                    case "importMissing":
                        RenderImportMissing(m.Str("reason"));
                        break;
                }
            }
        }

        private void RenderShell(JsonElement s)
        {
            var g = s.Obj("gpu");
            Theme.SetVendor(g.Str("vendor", "other"));
            RenderGpuSwitch(s);
            RenderVerify(s.Obj("verify"), g.Bool("tunable"));
            RenderPerf(s);
            string version = s.Str("version");
            NavVersion.Text = version.Length > 0 ? "v" + version : "";
        }

        private void RenderNavStats(JsonElement v)
        {
            NavTemp.Text = v.Num("gpuTemp") is double t ? Format.Num(t) + " °C" : "–";
            NavLoad.Text = v.Num("gpuUsage") is double u ? Format.Num(u) + " %" : "–";
            NavFps.Text = v.Num("fps") is double f ? Format.Num(f) : "–";
        }

        // ---------- GPU switcher ----------

        private void RenderGpuSwitch(JsonElement s)
        {
            var gpus = s.Arr("gpus");
            string selKey = s.Obj("gpu").Str("key");
            int idx = gpus.FindIndex(x => x.Str("key") == selKey);
            JsonElement? cur = idx >= 0 ? gpus[idx] : null;

            Theme.SetChip(gpuChip, cur?.Str("vendor", "other"));
            GpuCurName.Text = cur is { } c ? Format.ShortName(c.Str("name")) : "No GPU";
            GpuCurSub.Text = cur is { } c2
                ? (gpus.Count > 1 ? $"GPU {idx + 1} of {gpus.Count} · " : "") + (c2.Bool("integrated") ? "Integrated" : "Discrete")
                : " ";
            GpuCurrent.ToolTip = gpus.Count > 1 ? "Switch GPU" : cur is { } c3 ? c3.Str("name") : "No GPU";

            var next = s.Obj("hotkeys").Obj("nextGpu");
            GpuMenuFoot.Text = next.Int("key") != 0 ? "Next GPU: " + next.Str("text") : "Set a \"next GPU\" hotkey in Settings";

            string key = selKey + "|" + string.Join("|", gpus.Select(x => x.GetRawText()));
            if (key == gpuMenuKey) return;
            gpuMenuKey = key;
            GpuMenuList.Children.Clear();
            for (int i = 0; i < gpus.Count; i++)
            {
                var g = gpus[i];
                string gk = g.Str("key");
                bool isSel = gk == selKey;
                var row = new DockPanel();
                var chip = Theme.VendorChip(g.Str("vendor", "other"));
                chip.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(chip, Dock.Left);
                row.Children.Add(chip);
                var tick = new Path
                {
                    Data = Geometry.Parse("M 3.5 8.5 L 6.5 11.5 L 12.5 4.5"),
                    Stroke = Theme.Res("AccentBrush"), StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                    Width = 16, Height = 16, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Visibility = isSel ? Visibility.Visible : Visibility.Hidden
                };
                tick.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                DockPanel.SetDock(tick, Dock.Right);
                row.Children.Add(tick);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = $"{i + 1}. {Format.ShortName(g.Str("name"))}", FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = Format.GpuSubtitle(g), FontSize = 11, Foreground = Theme.Res("Text3Brush"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
                row.Children.Add(text);

                var opt = new Button { Style = (Style)FindResource("FlatButton"), Padding = new Thickness(8), Content = row };
                System.Windows.Automation.AutomationProperties.SetName(opt, g.Str("name"));
                opt.Click += (_, _) =>
                {
                    GpuCurrent.IsChecked = false;
                    if (hasUiState && gk != uiState.Obj("gpu").Str("key")) UiSend(new { type = "gpu", key = gk });
                };
                GpuMenuList.Children.Add(opt);
            }
        }

        // ---------- Applied-settings check ----------

        private void SetVerifyLook(string status)
        {
            VerifyPill.Tag = status;
            VerifyDot.Fill = status switch
            {
                "ok" => Theme.Res("GoodDotBrush"),
                "problem" => Theme.Res("BadDotBrush"),
                "checking" => Theme.Res("CheckingDotBrush"),
                _ => Theme.Res("Text3Brush")
            };
            VerifyDot.Effect = status is "ok" or "problem"
                ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.6, Color = ((SolidColorBrush)VerifyDot.Fill).Color }
                : null;
            SetBlink(VerifyDot, status == "checking");
        }

        private void RenderVerify(JsonElement v, bool tunable)
        {
            bool show = tunable && v.ValueKind == JsonValueKind.Object;
            VerifyBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) { VerifyPill.IsChecked = false; SetBlink(VerifyDot, false); return; }

            string status = v.Str("status");
            SetVerifyLook(status);
            int problems = v.Int("problems"), unreadable = v.Int("unreadable");
            string at = v.Str("at");
            VerifyText.Text = status switch
            {
                "idle" => "Nothing applied yet",
                "checking" => "Checking settings…",
                "ok" => unreadable > 0 ? $"Settings verified · {unreadable} sent" : "Settings verified",
                _ => $"{problems} setting{(problems == 1 ? "" : "s")} not applied"
            };
            VerifyTime.Text = at;
            VerifyPill.ToolTip = status == "idle"
                ? "Apply settings and GPU Clocksmith reads them back from the driver to confirm they took effect."
                : "Read back from the driver" + (at.Length > 0 ? " at " + at : "") + ". Click for details.";
            VerifyPopSub.Text = at.Length > 0 ? "Read back at " + at : "";

            VerifyList.Children.Clear();
            var items = v.Arr("items");
            if (items.Count == 0)
                VerifyList.Children.Add(new TextBlock { Text = "Apply settings to check them.", Style = (Style)FindResource("Hint") });
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                string st = it.Str("state"), note = it.Str("note"), expected = it.Str("expected"), actual = it.Str("actual");
                string detail = st == "ok" ? actual
                    : st == "sent" ? expected + (note.Length > 0 ? " · " + note : "")
                    : $"Set {expected}, driver has {actual}" + (note.Length > 0 ? " · " + note : "");
                bool bad = st is "mismatch" or "failed";

                var grid = new Grid { Margin = new Thickness(0, 7, 0, 7) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition());
                grid.RowDefinitions.Add(new RowDefinition());
                var icon = new Ellipse
                {
                    Width = st == "sent" ? 5 : 8, Height = st == "sent" ? 5 : 8, Margin = new Thickness(0, 4, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
                    Fill = st == "ok" ? Theme.Res("GoodDotBrush") : bad ? Theme.Res("BadDotBrush") : st == "sent" ? Brushes.Transparent : Theme.Res("Text3Brush"),
                    Stroke = st == "sent" ? Theme.Res("Text3Brush") : null, StrokeThickness = 1.5
                };
                Grid.SetRowSpan(icon, 2);
                grid.Children.Add(icon);
                var name = new TextBlock { Text = it.Str("name"), FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
                Grid.SetColumn(name, 1);
                grid.Children.Add(name);
                var state = new TextBlock
                {
                    Text = VerifyStates.TryGetValue(st, out var label) ? label : "", FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
                    Foreground = bad ? Theme.Res("BadDotBrush") : Theme.Res("Text3Brush"), TextAlignment = TextAlignment.Right
                };
                Grid.SetColumn(state, 2);
                grid.Children.Add(state);
                var det = new TextBlock { Text = detail, FontSize = 12, Foreground = Theme.Res("Text2Brush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 2, 0, 0) };
                Grid.SetColumn(det, 1);
                Grid.SetColumnSpan(det, 2);
                Grid.SetRow(det, 1);
                grid.Children.Add(det);

                var line = new Border { Child = grid, BorderBrush = Theme.Res("StrokeBrush"), BorderThickness = new Thickness(0, 0, 0, i == items.Count - 1 ? 0 : 1) };
                VerifyList.Children.Add(line);
            }
            VerifyReapply.Visibility = status == "problem" ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------- Performance recording ----------

        private void RenderPerf(JsonElement s)
        {
            bool on = s.Bool("perfEnabled");
            PerfBox.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            Nav_compare.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on)
            {
                perfTimer?.Stop();
                SetBlink(PerfRunA, false);
                SetBlink(PerfRunB, false);
                if (currentPage == "compare") ShowPage("tune");
                return;
            }
            var p = s.Obj("perf");
            bool rec = p.Bool("recording");
            JsonElement a = p.Obj("a"), b = p.Obj("b");
            bool haveA = a.ValueKind == JsonValueKind.Object, haveB = b.ValueKind == JsonValueKind.Object;
            PerfPlay.IsEnabled = !rec && s.Obj("gpu").Bool("available");
            PerfStop.IsEnabled = rec;
            PerfStop.BorderBrush = rec ? Theme.Solid(Theme.C("#99F85149")) : Theme.Res("StrokeBrush");
            string next = haveA ? "B" : "A";
            RunLook(PerfRunA, PerfRunADash, PerfRunAText, rec && next == "A", haveA);
            RunLook(PerfRunB, PerfRunBDash, PerfRunBText, rec && next == "B", haveB);
            PerfRunA.ToolTip = haveA ? RunTip("A", a) : "Run A: not recorded yet";
            PerfRunB.ToolTip = haveB ? RunTip("B", b) : "Run B: not recorded yet";
            PerfHint.Text = rec ? $"Recording run {next}…"
                : !haveA ? "Press play when your benchmark starts, stop when it ends. That is run A."
                : !haveB ? "Change your GPU settings, then record the same benchmark as run B."
                : "Both runs ready. Open Benchmark compare. Recording again replaces B.";

            perfStartedAt = (long)(p.Num("startedAt") ?? 0);
            PerfTime.Foreground = rec ? Theme.Res("RecBrush") : Theme.Res("Text3Brush");
            TickPerf(rec);
            if (rec)
            {
                if (perfTimer == null)
                {
                    perfTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    perfTimer.Tick += (_, _) => TickPerf(true);
                }
                perfTimer.Start();
            }
            else perfTimer?.Stop();
        }

        private void TickPerf(bool rec)
        {
            PerfTime.Text = rec ? "● " + Format.Duration((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - perfStartedAt) / 1000.0) : "";
        }

        private static string RunTip(string name, JsonElement r)
        {
            string game = r.Str("game");
            return $"Run {name}: {r.Str("start")}, {Format.Duration(r.Num("seconds") ?? 0)}" + (game.Length > 0 ? " · " + game : "");
        }

        private void RunLook(Border box, Rectangle dash, TextBlock text, bool now, bool have)
        {
            dash.Visibility = now || have ? Visibility.Collapsed : Visibility.Visible;
            if (now)
            {
                box.BorderBrush = Theme.Res("BadDotBrush");
                box.Background = Brushes.Transparent;
                text.Foreground = Theme.Res("RecBrush");
            }
            else if (have)
            {
                box.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                box.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                text.Foreground = Theme.Res("TextBrush");
            }
            else
            {
                box.BorderBrush = Brushes.Transparent;
                box.Background = Brushes.Transparent;
                text.Foreground = Theme.Res("Text3Brush");
            }
            SetBlink(box, now);
        }

        /// <summary>
        /// "In progress" markers blink once a second: one redraw a second, and none at all when nothing blinks
        /// (a looping animation would redraw at the monitor's refresh rate).
        /// </summary>
        private void SetBlink(UIElement el, bool on)
        {
            if (on) { if (!blinking.Contains(el)) blinking.Add(el); }
            else { blinking.Remove(el); el.Opacity = 1; }
            if (blinking.Count > 0)
            {
                if (blinkTimer == null)
                {
                    blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    blinkTimer.Tick += (_, _) =>
                    {
                        blinkOn = !blinkOn;
                        foreach (var b in blinking) b.Opacity = blinkOn ? 0.35 : 1;
                    };
                }
                blinkTimer.Start();
            }
            else blinkTimer?.Stop();
        }

        // ---------- Toasts ----------

        private void ShowToast(string text, string kind)
        {
            // The web view draws its own toasts; WPF can't draw over it.
            if (!IsNativePage(currentPage) || string.IsNullOrEmpty(text)) return;
            var dot = new Ellipse
            {
                Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
                Fill = kind == "error" ? Theme.Res("DangerBrush") : Theme.Res("OkBrush")
            };
            var panel = new DockPanel();
            DockPanel.SetDock(dot, Dock.Left);
            panel.Children.Add(dot);
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var toast = new Border { Style = (Style)FindResource("Toast"), Child = panel };
            Toasts.Children.Add(toast);

            var life = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(kind == "error" ? 6000 : 3000) };
            life.Tick += (_, _) =>
            {
                life.Stop();
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
                fade.Completed += (_, _) => Toasts.Children.Remove(toast);
                toast.BeginAnimation(OpacityProperty, fade);
            };
            life.Start();
        }

        // ---------- MSI Afterburner import ----------

        private void OpenImport()
        {
            ImportSub.Text = "Looking for Afterburner…";
            ImportBody.Children.Clear();
            impApplyNow = impStartup = null;
            ImportConfirm.IsEnabled = false;
            ImportModal.Visibility = Visibility.Visible;
            UiSend(new { type = "abImport" });
        }

        private void CloseImport()
        {
            if (ImportModal.Visibility != Visibility.Visible) return;
            ImportModal.Visibility = Visibility.Collapsed;
            UiSend(new { type = "abImportCancel" });
        }

        private void RenderImportMissing(string reason)
        {
            ImportSub.Text = "Afterburner profile not found";
            ImportBody.Children.Clear();
            impApplyNow = impStartup = null;
            ImportBody.Children.Add(new Border
            {
                Padding = new Thickness(14), CornerRadius = new CornerRadius(8), Background = Theme.Res("Surface2Brush"),
                Child = new TextBlock { Text = reason, Foreground = Theme.Res("Text2Brush"), TextWrapping = TextWrapping.Wrap }
            });
            ImportConfirm.IsEnabled = false;
            ImportModal.Visibility = Visibility.Visible;
        }

        private void RenderImportPreview(JsonElement m)
        {
            ImportSub.Text = $"For {m.Str("gpu")}. Nothing changes until you press Import.";
            ImportBody.Children.Clear();
            impApplyNow = impStartup = null;
            ImportBody.Children.Add(new TextBlock { Text = m.Str("file"), FontSize = 12, Foreground = Theme.Res("Text3Brush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });

            var list = new StackPanel { Margin = new Thickness(0, 4, 0, 12) };
            void Row(string label, string text, bool empty)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
                var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0), Foreground = Theme.Res(empty ? "Text3Brush" : "Text2Brush") };
                Grid.SetColumn(t, 1);
                g.Children.Add(t);
                list.Children.Add(new Border { Padding = new Thickness(10, 9, 10, 9), CornerRadius = new CornerRadius(4), Background = Theme.Res("Surface2Brush"), Margin = new Thickness(0, 0, 0, 2), Child = g });
            }

            var startup = m.Obj("startup");
            bool hasStartup = startup.ValueKind == JsonValueKind.Object;
            Row("Startup", hasStartup ? ProfileSummary(startup) : "Not set in Afterburner", !hasStartup);
            var existing = hasUiState ? uiState.Arr("profiles") : new List<JsonElement>();
            var profiles = m.Arr("profiles");
            for (int i = 0; i < profiles.Count; i++)
            {
                bool have = profiles[i].ValueKind == JsonValueKind.Object;
                bool mine = i < existing.Count && existing[i].ValueKind == JsonValueKind.Object;
                Row("Profile " + (i + 1), have ? ProfileSummary(profiles[i]) : mine ? "Empty in Afterburner: your GPU Clocksmith profile stays" : "Empty in Afterburner", !have);
            }
            var fan = m.Arr("fanCurve");
            if (m.Has("fanCurve"))
                Row("Fan curve", $"{fan.Count} points: " + string.Join(", ", fan.Select(p => JsNum(p.Num("temp")) + "°→" + JsNum(p.Num("speed")) + "%")), false);
            else
                Row("Fan curve", "Not found: your current curve is kept", true);
            ImportBody.Children.Add(list);

            var notes = m.Arr("notes");
            if (notes.Count > 0)
            {
                var box = new StackPanel();
                foreach (var n in notes)
                {
                    var line = new DockPanel { Margin = new Thickness(0, box.Children.Count > 0 ? 4 : 0, 0, 0) };
                    var bullet = new TextBlock { Text = "•", Margin = new Thickness(0, 0, 8, 0) };
                    DockPanel.SetDock(bullet, Dock.Left);
                    line.Children.Add(bullet);
                    line.Children.Add(new TextBlock { Text = n.GetString() ?? "", TextWrapping = TextWrapping.Wrap });
                    box.Children.Add(line);
                }
                var notesBox = new Border
                {
                    Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 12),
                    Background = Theme.Solid(Color.FromArgb(0x0F, 0xFC, 0xE1, 0x00)),
                    Child = box
                };
                TextElement.SetFontSize(notesBox, 13);
                TextElement.SetForeground(notesBox, Theme.Solid(Theme.C("#E9DC8A")));
                ImportBody.Children.Add(notesBox);
            }

            ImportBody.Children.Add(new TextBlock
            {
                Text = "Numbers are copied exactly as Afterburner saved them. The first time a memory offset is applied, GPU Clocksmith checks it against NVIDIA's own P-state offset (the value Afterburner writes) and corrects its units if the driver counts differently.",
                Style = (Style)FindResource("Hint")
            });

            if (hasStartup)
            {
                var opts = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
                impApplyNow = new CheckBox { Content = "Apply Afterburner's startup settings now", IsChecked = true, Style = (Style)FindResource("Check"), Margin = new Thickness(0, 10, 0, 0) };
                impStartup = new CheckBox { Content = "Apply them every time GPU Clocksmith starts", IsChecked = true, Style = (Style)FindResource("Check"), Margin = new Thickness(0, 10, 0, 0) };
                opts.Children.Add(impApplyNow);
                opts.Children.Add(impStartup);
                ImportBody.Children.Add(opts);
            }

            bool empty = m.Bool("empty");
            ImportConfirm.IsEnabled = !empty;
            if (empty) ImportSub.Text = "This Afterburner file has no saved settings.";
            ImportModal.Visibility = Visibility.Visible;
        }

        /// <summary>profileSummary() from app.js.</summary>
        private static string ProfileSummary(JsonElement st)
        {
            var t = st.Obj("tune");
            string fanMode = st.Str("fanMode");
            string fan = fanMode == "fixed" ? $"fan {JsNum(st.Num("fanFixed"))}%" : fanMode == "curve" ? "fan curve" : "auto fan";
            string cap = t.Num("maxClock") is double mx && mx != 0 ? $" · max {JsNum(mx)} MHz" : "";
            var deltas = t.Arr("curveDeltas");
            bool curveOff = t.Get("curveEnabled") is { ValueKind: JsonValueKind.False };
            string core = deltas.Count > 0 && !curveOff ? $"Custom curve ({deltas.Count} points)" : "Core " + Format.Signed(t.Num("coreOffset") ?? 0);
            string volt = t.Num("voltageBoost") is double vb && vb != 0 ? $" · voltage +{JsNum(vb)}%" : "";
            string power = t.Num("powerW") is double w && w != 0 ? JsNum(w) + " W" : JsNum(t.Num("powerPct")) + "%";
            return $"{core}{cap} · Mem {Format.Signed(t.Num("memOffset") ?? 0)} · {power} · {JsNum(t.Num("tempLimit"))}°C{volt} · {fan}";
        }

        /// <summary>A number written the way JavaScript's template strings write it (200, 200.5).</summary>
        private static string JsNum(double? v) => v is double d ? d.ToString("0.############", CultureInfo.InvariantCulture) : "undefined";
    }
}
