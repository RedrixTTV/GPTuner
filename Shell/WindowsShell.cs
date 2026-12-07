using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace GpuClocksmith.Shell
{
    internal static class DarkTitleBar
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_CAPTION_COLOR = 35;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void Apply(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            int on = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
            int caption = 0x00202020; // COLORREF (BGR) matching the app background; Windows 11 only
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        }
    }

    /// <summary>
    /// GPU Clocksmith runs as administrator (the driver only accepts clock and fan changes from an
    /// elevated app), and Windows won't start elevated apps from the Run key. So "Start with
    /// Windows" is a Task Scheduler logon task with highest privileges, which starts without a UAC prompt.
    /// </summary>
    internal static class StartupTask
    {
        private const string TaskName = "GPU Clocksmith";

        public static bool IsEnabled() => Run($"/Query /TN \"{TaskName}\"") == 0;

        /// <summary>Whether a task of another name exists (the pre-1.6.0 "GPTuner" task).</summary>
        public static bool Exists(string name) => Run($"/Query /TN \"{name}\"") == 0;

        public static void Delete(string name) => Run($"/Delete /F /TN \"{name}\"");

        public static string? Set(bool enabled, int delaySec = 10)
        {
            if (!enabled)
            {
                int del = Run($"/Delete /F /TN \"{TaskName}\"");
                return del == 0 || !IsEnabled() ? null : "Windows Task Scheduler refused the change (code " + del + ").";
            }

            string? exe = Environment.ProcessPath;
            if (exe == null) return "Couldn't find GPU Clocksmith's own path.";
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;

            // An XML definition, because plain schtasks options would stop the app after 3 days
            // and refuse to start it on battery power.
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
                "  <RegistrationInfo><Description>Starts GPU Clocksmith in the tray when you sign in.</Description></RegistrationInfo>\n" +
                "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Esc(user) + "</UserId><Delay>PT" + Math.Clamp(delaySec, 0, 300) + "S</Delay></LogonTrigger></Triggers>\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + Esc(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n" +
                "  <Settings>\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\n" +
                "    <Enabled>true</Enabled>\n" +
                "    <Hidden>false</Hidden>\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\n" +
                "    <WakeToRun>false</WakeToRun>\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\n" +
                "    <Priority>5</Priority>\n" +
                "  </Settings>\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + Esc(exe) + "</Command><Arguments>--tray</Arguments></Exec></Actions>\n" +
                "</Task>\n";

            string file = Path.Combine(Path.GetTempPath(), "GPUClocksmith-startup-task.xml");
            try
            {
                File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
                int rc = Run($"/Create /F /TN \"{TaskName}\" /XML \"{file}\"");
                return rc == 0 ? null : "Windows Task Scheduler refused the change (code " + rc + ").";
            }
            catch (Exception ex)
            {
                return "Couldn't create the startup task: " + ex.Message;
            }
            finally
            {
                try { File.Delete(file); } catch { /* temp file */ }
            }
        }

        private static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? s;

        private static int Run(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                if (p == null) return -1;
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                return p.WaitForExit(10000) ? p.ExitCode : -1;
            }
            catch { return -1; }
        }
    }

    /// <summary>System-wide hotkeys (they work while a game has focus).</summary>
    internal sealed class Hotkeys : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly HwndSource source;
        private readonly Dictionary<int, string> idToName = new Dictionary<int, string>();
        private readonly Action<string> onPressed;
        private int nextId = 0x5A00;

        public Hotkeys(Window window, Action<string> onPressed)
        {
            this.onPressed = onPressed;
            IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
            source = HwndSource.FromHwnd(hwnd);
            source.AddHook(Hook);
        }

        /// <summary>Replaces all hotkeys. Returns the names of those another app already owns.</summary>
        public List<string> Register(IDictionary<string, HotkeySetting> keys)
        {
            UnregisterAll();
            var failed = new List<string>();
            foreach (var kv in keys)
            {
                if (kv.Value == null || kv.Value.Key == 0) continue;
                int id = nextId++;
                if (RegisterHotKey(source.Handle, id, (kv.Value.Mods & 0x000F) | MOD_NOREPEAT, kv.Value.Key))
                    idToName[id] = kv.Key;
                else
                    failed.Add(kv.Key);
            }
            return failed;
        }

        private void UnregisterAll()
        {
            foreach (int id in idToName.Keys) UnregisterHotKey(source.Handle, id);
            idToName.Clear();
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && idToName.TryGetValue(wParam.ToInt32(), out string? name))
            {
                handled = true;
                onPressed(name);
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            UnregisterAll();
            source.RemoveHook(Hook);
        }
    }

    internal sealed class TrayIcon : IDisposable
    {
        private readonly Forms.NotifyIcon icon;
        private readonly Forms.ToolStripMenuItem osdItem;
        private readonly Forms.ToolStripMenuItem perfItem;
        private readonly Forms.ToolStripMenuItem quietItem;
        private readonly Forms.ToolStripMenuItem fullItem;
        private readonly Forms.ToolStripSeparator caseSep;
        private readonly Forms.ToolStripMenuItem[] profileItems = new Forms.ToolStripMenuItem[AppSettings.ProfileCount];
        private bool hintShown;

        public TrayIcon(Action open, Action<int> loadProfile, Action reset, Action toggleOsd, Action exit, Action? togglePerf = null, Action<string>? caseFans = null)
        {
            var menu = DarkMenu.Create();
            menu.Items.Add("Open GPU Clocksmith", null, (_, _) => open());
            menu.Items.Add(new Forms.ToolStripSeparator());
            for (int i = 0; i < profileItems.Length; i++)
            {
                int slot = i + 1;
                profileItems[i] = new Forms.ToolStripMenuItem("Profile " + slot, null, (_, _) => loadProfile(slot));
                menu.Items.Add(profileItems[i]);
            }
            menu.Items.Add("Reset to defaults", null, (_, _) => reset());
            menu.Items.Add(new Forms.ToolStripSeparator());
            osdItem = new Forms.ToolStripMenuItem("Show on-screen display", null, (_, _) => toggleOsd());
            menu.Items.Add(osdItem);
            perfItem = new Forms.ToolStripMenuItem("Start performance recording", null, (_, _) => togglePerf?.Invoke()) { Visible = false };
            menu.Items.Add(perfItem);
            // Case fans: quiet and full speed are toggles; turning the ticked one off goes back to normal.
            caseSep = new Forms.ToolStripSeparator { Visible = false };
            menu.Items.Add(caseSep);
            quietItem = new Forms.ToolStripMenuItem("Case fans: quiet", null, (_, _) => caseFans?.Invoke("quiet")) { Visible = false };
            fullItem = new Forms.ToolStripMenuItem("Case fans: full speed", null, (_, _) => caseFans?.Invoke("full")) { Visible = false };
            menu.Items.Add(quietItem);
            menu.Items.Add(fullItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => exit());

            DarkMenu.StyleItems(menu);

            icon = new Forms.NotifyIcon
            {
                Text = "GPU Clocksmith " + MainWindow.AppVersion,
                Icon = LoadIcon(),
                ContextMenuStrip = menu,
                Visible = true
            };
            icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        }

        public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");

        private static System.Drawing.Icon LoadIcon()
        {
            var size = Forms.SystemInformation.SmallIconSize;
            if (File.Exists(IconPath)) return new System.Drawing.Icon(IconPath, size);
            var fromExe = Environment.ProcessPath != null ? System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath) : null;
            return fromExe ?? System.Drawing.SystemIcons.Application;
        }

        /// <summary>perf: null hides the recording item (feature off); true while recording.</summary>
        /// <summary>caseMode: null hides the case fan items (no case fans); else normal, quiet or full.</summary>
        public void Update(Profile?[] profiles, int activeProfile, bool osdOn, string tooltip, bool? perf = null, string? caseMode = null, int quietPercent = 35)
        {
            caseSep.Visible = quietItem.Visible = fullItem.Visible = caseMode != null;
            quietItem.Checked = caseMode == "quiet";
            fullItem.Checked = caseMode == "full";
            quietItem.Text = $"Case fans: quiet ({quietPercent} %)";
            perfItem.Visible = perf.HasValue;
            perfItem.Text = perf == true ? "Stop performance recording" : "Start performance recording";
            for (int i = 0; i < profileItems.Length; i++)
            {
                var p = profiles[i];
                profileItems[i].Text = p == null ? $"Profile {i + 1} (empty)"
                    : string.IsNullOrWhiteSpace(p.Name) ? $"Profile {i + 1}" : $"{i + 1}. {p.Name}";
                profileItems[i].Enabled = p != null;
                profileItems[i].Checked = activeProfile == i + 1;
            }
            osdItem.Checked = osdOn;
            // NotifyIcon text is limited to 127 characters.
            icon.Text = tooltip.Length > 127 ? tooltip.Substring(0, 127) : tooltip;
        }

        public void ShowHintOnce()
        {
            if (hintShown) return;
            hintShown = true;
            icon.ShowBalloonTip(3000, "GPU Clocksmith " + MainWindow.AppVersion, "Still running in the tray, keeping your fan curve and overlay going. Right-click the icon to exit.", Forms.ToolTipIcon.Info);
        }

        public void Dispose()
        {
            icon.Visible = false;
            icon.Dispose();
        }
    }

    /// <summary>Dark tray menu to match the app: near-black background, white text, orange checks.</summary>
    internal static class DarkMenu
    {
        private static readonly System.Drawing.Color Back = System.Drawing.Color.FromArgb(32, 32, 32);
        private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(56, 56, 56);
        private static readonly System.Drawing.Color Border = System.Drawing.Color.FromArgb(58, 58, 58);
        private static readonly System.Drawing.Color Text = System.Drawing.Color.White;
        /// <summary>Tick colour; follows the selected GPU's brand.</summary>
        public static System.Drawing.Color Accent { get; set; } = System.Drawing.Color.FromArgb(118, 185, 0);

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static Forms.ContextMenuStrip Create()
        {
            var menu = new Forms.ContextMenuStrip
            {
                Renderer = new Renderer(),
                BackColor = Back,
                ForeColor = Text,
                ShowImageMargin = false,
                ShowCheckMargin = true,
                Font = new System.Drawing.Font("Segoe UI", 9.5f),
                Padding = new Forms.Padding(2, 4, 2, 4)
            };
            // Rounded corners like native Windows 11 menus (ignored on Windows 10).
            menu.HandleCreated += (_, _) =>
            {
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(menu.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            };
            return menu;
        }

        public static void StyleItems(Forms.ContextMenuStrip menu)
        {
            foreach (Forms.ToolStripItem item in menu.Items)
            {
                item.ForeColor = Text;
                item.BackColor = Back;
                if (item is Forms.ToolStripMenuItem) item.Padding = new Forms.Padding(4, 5, 12, 5);
            }
        }

        private sealed class Renderer : Forms.ToolStripProfessionalRenderer
        {
            public Renderer() : base(new Colors()) { RoundedEdges = false; }

            protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Text : System.Drawing.Color.FromArgb(120, 120, 120);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
            {
                var bounds = new System.Drawing.Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var fill = new System.Drawing.SolidBrush(e.Item.Selected && e.Item.Enabled ? Hover : Back);
                if (e.Item.Selected && e.Item.Enabled)
                {
                    using var path = RoundRect(bounds, 4);
                    e.Graphics.FillPath(fill, path);
                }
            }

            protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
            {
                // Orange tick instead of the default boxed check.
                var r = e.ImageRectangle;
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var pen = new System.Drawing.Pen(Accent, 2f)
                {
                    StartCap = System.Drawing.Drawing2D.LineCap.Round,
                    EndCap = System.Drawing.Drawing2D.LineCap.Round,
                    LineJoin = System.Drawing.Drawing2D.LineJoin.Round
                };
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                g.DrawLines(pen, new[]
                {
                    new System.Drawing.PointF(cx - 5, cy),
                    new System.Drawing.PointF(cx - 1.5f, cy + 3.5f),
                    new System.Drawing.PointF(cx + 5, cy - 4)
                });
            }

            protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using var pen = new System.Drawing.Pen(Border);
                e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
            }

            protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
            {
                using var pen = new System.Drawing.Pen(Border);
                e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            }

            private static System.Drawing.Drawing2D.GraphicsPath RoundRect(System.Drawing.Rectangle r, int radius)
            {
                int d = radius * 2;
                var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }
        }

        private sealed class Colors : Forms.ProfessionalColorTable
        {
            public override System.Drawing.Color ToolStripDropDownBackground => Back;
            public override System.Drawing.Color ImageMarginGradientBegin => Back;
            public override System.Drawing.Color ImageMarginGradientMiddle => Back;
            public override System.Drawing.Color ImageMarginGradientEnd => Back;
            public override System.Drawing.Color MenuBorder => Border;
            public override System.Drawing.Color MenuItemBorder => Hover;
            public override System.Drawing.Color MenuItemSelected => Hover;
            public override System.Drawing.Color SeparatorDark => Border;
            public override System.Drawing.Color SeparatorLight => Back;
            public override System.Drawing.Color CheckBackground => Back;
            public override System.Drawing.Color CheckSelectedBackground => Hover;
            public override System.Drawing.Color CheckPressedBackground => Hover;
        }
    }
}
