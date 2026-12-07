using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace GpuClocksmith.Osd
{
    public sealed class OsdLine
    {
        public string Label { get; }
        public string Value { get; }
        public string Unit { get; }

        public OsdLine(string label, string value, string unit)
        {
            Label = label;
            Value = value;
            Unit = unit;
        }
    }

    /// <summary>
    /// The on-screen display: a transparent, always-on-top window drawn by Windows' compositor.
    /// Two modes, same look:
    ///  • "pinned": click-through, in a corner of the main display, over the game;
    ///  • "floating": a movable window, like PresentMon's overlay, that can sit on any monitor
    ///    (e.g. a second screen) while it keeps reading the game. "Lock position" makes it click-through.
    /// It never takes focus from the game, and nothing is injected into the game process.
    ///
    /// Drawing cost (what Windows' compositor, DWM, has to do):
    ///  • By default the window is a normal Direct3D-drawn window with a transparent background that DWM
    ///    composes as it is (DwmExtendFrameIntoClientArea + a constant-alpha layered style for click-through).
    ///    WPF's AllowsTransparency path instead draws on the GPU, copies the whole bitmap back to system memory
    ///    and hands it to DWM with UpdateLayeredWindow on every change; that path is kept only as a
    ///    compatibility mode (OsdSettings.CompatibleWindow).
    ///  • The window never shrinks while it shows the same rows, so a value gaining a digit doesn't make DWM
    ///    reallocate the window's surface every second.
    ///  • It only re-asserts "always on top" when a visible top-most window really covers it.
    /// </summary>
    internal sealed class OverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_NOACTIVATE = 0x8000000;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
        private const int WDA_EXCLUDEFROMCAPTURE = 0x11;
        private const uint GW_HWNDPREV = 3;
        private const uint LWA_ALPHA = 0x2;
        private const int DWMWA_CLOAKED = 14;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_DONOTROUND = 1;
        private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

        [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int Left, Right, Top, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint key, byte alpha, uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS m);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, int affinity);

        private readonly Border card;
        private readonly StackPanel body;
        private readonly Grid table;
        private readonly List<TextBlock[]> rows = new List<TextBlock[]>();
        private Size grown;
        private readonly Polyline graph;
        private readonly Border graphBox;
        private readonly TextBlock graphLabel;
        private readonly ScaleTransform scale = new ScaleTransform(1, 1);
        private readonly DispatcherTimer topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private IntPtr hwnd;

        private string corner = "tl";
        private string mode = "pinned";
        private bool locked;
        private double floatX = 60, floatY = 60;

        /// <summary>Raised after the user drags the floating window (new Left/Top in WPF units).</summary>
        public event Action<double, double>? Moved;
        private double offsetX = 16, offsetY = 16;
        private Brush labelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x8C, 0x1A)));
        private static readonly Brush ValueBrush = Brushes.White;
        private static readonly Brush UnitBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xB0)));
        private static readonly FontFamily Font = new FontFamily("Segoe UI Variable Display, Segoe UI");

        /// <summary>Frozen brushes are shared without change tracking, so WPF never re-checks them.</summary>
        private static Brush Frozen(SolidColorBrush b) { b.Freeze(); return b; }

        /// <summary>True for the old AllowsTransparency window (see the class summary).</summary>
        public bool Compatible { get; }

        public OverlayWindow(bool compatible = false)
        {
            Compatible = compatible;
            Title = "GPU Clocksmith OSD";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = compatible;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 16;
            Top = 16;

            table = new Grid();
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            graph = new Polyline
            {
                Stroke = labelBrush,
                StrokeThickness = 1.4,
                StrokeLineJoin = PenLineJoin.Round
            };
            graphLabel = new TextBlock
            {
                Foreground = UnitBrush,
                FontSize = 10,
                Margin = new Thickness(0, 0, 0, 2)
            };
            var graphCanvas = new Canvas { Width = 180, Height = 36, ClipToBounds = true };
            graphCanvas.Children.Add(graph);
            var graphStack = new StackPanel();
            graphStack.Children.Add(graphLabel);
            graphStack.Children.Add(graphCanvas);
            graphBox = new Border { Margin = new Thickness(0, 6, 0, 0), Child = graphStack };

            var stack = body = new StackPanel();
            stack.Children.Add(table);
            stack.Children.Add(graphBox);

            card = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 9),
                Background = Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0x16, 0x16, 0x16))),
                BorderBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF))),
                BorderThickness = new Thickness(1),
                Child = stack,
                LayoutTransform = scale
            };
            Content = card;

            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            SourceInitialized += (_, _) =>
            {
                hwnd = new WindowInteropHelper(this).Handle;
                if (!Compatible) MakeComposited();
                ApplyStyles();
            };
            SizeChanged += (_, _) => Reposition();
            MouseLeftButtonDown += (_, e) =>
            {
                if (mode != "floating" || locked) return;
                try { DragMove(); } catch (InvalidOperationException) { return; }
                floatX = Left;
                floatY = Top;
                Moved?.Invoke(Left, Top);
            };
            topmostTimer.Tick += (_, _) => KeepOnTop();
        }

        public void Configure(string cornerName, double x, double y, double scaleFactor, double backgroundOpacity,
                              string accentHex, bool showGraph, bool hideFromCapture,
                              string displayMode, bool lockPosition, double floatLeft, double floatTop)
        {
            mode = displayMode == "floating" ? "floating" : "pinned";
            locked = lockPosition;
            floatX = floatLeft;
            floatY = floatTop;
            ApplyStyles();
            corner = cornerName is "tl" or "tr" or "bl" or "br" ? cornerName : "tl";
            offsetX = Math.Clamp(x, 0, 2000);
            offsetY = Math.Clamp(y, 0, 2000);
            double sc = Math.Clamp(scaleFactor, 0.6, 2.5);
            scale.ScaleX = scale.ScaleY = sc;

            byte a = (byte)Math.Round(Math.Clamp(backgroundOpacity, 0, 1) * 255);
            card.Background = Frozen(new SolidColorBrush(Color.FromArgb(a, 0x16, 0x16, 0x16)));
            card.BorderBrush = Frozen(new SolidColorBrush(Color.FromArgb((byte)(a / 4), 0xFF, 0xFF, 0xFF)));

            try
            {
                var c = (Color)ColorConverter.ConvertFromString(accentHex);
                labelBrush = Frozen(new SolidColorBrush(c));
            }
            catch { labelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x8C, 0x1A))); }
            graph.Stroke = labelBrush;
            foreach (var r in rows) r[0].Foreground = labelBrush;
            graphBox.Visibility = showGraph ? Visibility.Visible : Visibility.Collapsed;
            ResetSize();

            if (hwnd != IntPtr.Zero) SetWindowDisplayAffinity(hwnd, hideFromCapture ? WDA_EXCLUDEFROMCAPTURE : 0);
            hideFromCaptureWanted = hideFromCapture;
            Reposition();
        }

        private bool hideFromCaptureWanted;

        public void Render(IReadOnlyList<OsdLine> lines, double[]? frameTimes)
        {
            // Reuse the rows that exist; only add or remove the difference.
            int need = lines.Count;
            if (rows.Count != need) ResetSize();
            while (rows.Count < need) AddRow();
            while (rows.Count > need) RemoveLastRow();

            // Setting Text to the string it already has changes nothing, so unchanged rows aren't redrawn.
            for (int i = 0; i < need; i++)
            {
                var r = rows[i];
                r[0].Text = lines[i].Label;
                r[1].Text = lines[i].Value;
                r[2].Text = lines[i].Unit;
            }

            if (graphBox.Visibility == Visibility.Visible) DrawGraph(frameTimes);
            GrowOnly();
        }

        /// <summary>
        /// Keeps the card at the largest size it has needed for these rows. Without this, "99" → "100"
        /// resizes the window, and every resize makes DWM allocate a new surface for it.
        /// </summary>
        private void GrowOnly()
        {
            body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var d = body.DesiredSize;
            if (d.Width <= grown.Width && d.Height <= grown.Height) return;
            grown = new Size(Math.Max(grown.Width, Math.Ceiling(d.Width)), Math.Max(grown.Height, Math.Ceiling(d.Height)));
            body.MinWidth = grown.Width;
            body.MinHeight = grown.Height;
        }

        private void ResetSize()
        {
            grown = default;
            body.MinWidth = 0;
            body.MinHeight = 0;
        }

        private void AddRow()
        {
            int r = rows.Count;
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = labelBrush,
                Margin = new Thickness(0, 1, 14, 1)
            };
            var value = new TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Foreground = ValueBrush,
                TextAlignment = TextAlignment.Right,
                MinWidth = 44,
                Margin = new Thickness(0, 0, 4, 0)
            };
            var unit = new TextBlock { FontSize = 11, Foreground = UnitBrush, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
            foreach (var t in new[] { label, value, unit })
            {
                t.FontFamily = Font;
                Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
                Grid.SetRow(t, r);
            }
            Grid.SetColumn(label, 0);
            Grid.SetColumn(value, 1);
            Grid.SetColumn(unit, 2);
            table.Children.Add(label);
            table.Children.Add(value);
            table.Children.Add(unit);
            rows.Add(new[] { label, value, unit });
        }

        private void RemoveLastRow()
        {
            int r = rows.Count - 1;
            foreach (var t in rows[r]) table.Children.Remove(t);
            rows.RemoveAt(r);
            table.RowDefinitions.RemoveAt(r);
        }

        private void DrawGraph(double[]? frameTimes)
        {
            var pts = new PointCollection();
            if (frameTimes == null || frameTimes.Length < 2)
            {
                graph.Points = pts;
                graphLabel.Text = "Frame time";
                return;
            }
            double avg = frameTimes.Average();
            double top = Math.Max(frameTimes.Max(), avg * 2);
            if (top <= 0) top = 1;
            const double w = 180, h = 36;
            double step = w / Math.Max(1, frameTimes.Length - 1);
            for (int i = 0; i < frameTimes.Length; i++)
                pts.Add(new Point(i * step, h - 1 - Math.Min(1, frameTimes[i] / top) * (h - 2)));
            pts.Freeze();
            graph.Points = pts;
            graphLabel.Text = $"Frame time  ·  max {frameTimes.Max():0.0} ms";
        }

        private void Reposition()
        {
            if (mode == "floating")
            {
                // Wherever the user left it — on any monitor — as long as that monitor is still there.
                double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
                double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
                if (floatX < vl - 20 || floatY < vt - 20 || floatX > vl + vw - 40 || floatY > vt + vh - 40)
                {
                    floatX = 60;
                    floatY = 60;
                }
                Left = floatX;
                Top = floatY;
                return;
            }
            // Games run on the primary display; place the card in the chosen corner of it.
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double w = ActualWidth > 0 ? ActualWidth : 200;
            double h = ActualHeight > 0 ? ActualHeight : 120;
            Left = corner is "tr" or "br" ? sw - w - offsetX : offsetX;
            Top = corner is "bl" or "br" ? sh - h - offsetY : offsetY;
        }

        /// <summary>Never takes focus; click-through unless it's a floating window that can be moved.</summary>
        private void ApplyStyles()
        {
            bool movable = mode == "floating" && !locked;
            IsHitTestVisible = movable;
            Cursor = movable ? System.Windows.Input.Cursors.SizeAll : null;
            if (hwnd == IntPtr.Zero) return;
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex |= WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE;
            if (movable) ex &= ~(long)WS_EX_TRANSPARENT; else ex |= WS_EX_TRANSPARENT;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
            // A layered window needs its attributes set once to be shown. Constant alpha 255 keeps DWM
            // composing WPF's own Direct3D surface (with its per-pixel alpha) instead of a copied bitmap.
            if (!Compatible) SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
            if (hideFromCaptureWanted) SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        }

        /// <summary>
        /// Transparent background without AllowsTransparency: WPF clears to transparent, and the whole client
        /// area counts as DWM "frame", so DWM blends the surface by its own alpha. No rounded corners or
        /// accent border on Windows 11 (those calls do nothing on Windows 10).
        /// </summary>
        private void MakeComposited()
        {
            try
            {
                var src = HwndSource.FromHwnd(hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref m);
                int round = DWMWCP_DONOTROUND, border = DWMWA_COLOR_NONE;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
            }
            catch { /* DWM call unavailable: the window still shows, without see-through corners */ }
        }

        /// <summary>
        /// Games that go fullscreen push themselves to the top; this puts the OSD back above them, but only
        /// when a visible, top-most window really overlaps it. Re-asserting when nothing covers it would make
        /// Windows re-sort and recompose the top-most windows for nothing.
        /// </summary>
        private void KeepOnTop(bool force = false)
        {
            if (hwnd == IntPtr.Zero || !IsVisible) return;
            if (!force && !Covered()) return;
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private bool Covered()
        {
            if (!GetWindowRect(hwnd, out var me)) return true;
            // Every window above a top-most window is top-most too, so walking up is enough.
            for (IntPtr w = GetWindow(hwnd, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
            {
                if (!IsWindowVisible(w)) continue;
                if (DwmGetWindowAttribute(w, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
                if (!GetWindowRect(w, out var r)) continue;
                bool overlaps = r.Left < me.Right && r.Right > me.Left && r.Top < me.Bottom && r.Bottom > me.Top;
                if (overlaps) return true;
            }
            return false;
        }

        public void ShowOverlay()
        {
            if (IsVisible) return;
            Show();
            topmostTimer.Start();
            KeepOnTop(force: true);
        }

        public void HideOverlay()
        {
            topmostTimer.Stop();
            if (IsVisible) Hide();
        }
    }
}
