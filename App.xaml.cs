using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace GpuClocksmith
{
    public partial class App : System.Windows.Application
    {
        private const string MutexName = "GpuClocksmith.SingleInstance";
        private const string ShowEventName = "GpuClocksmith.ShowWindow";

        private Mutex? instanceMutex;
        private EventWaitHandle? showEvent;

        /// <summary>Set by the main window: hands the fans back to the card if GPU Clocksmith crashes.</summary>
        public static Action? EmergencyRelease { get; set; }

        public const string CommandEventName = "GpuClocksmith.Command";
        public static string CommandFile => Path.Combine(AppSettings.Folder, "command.txt");

        private static readonly string HelpText = string.Join(Environment.NewLine, new[]
        {
            "GPU Clocksmith command line",
            "  --list-gpus            List GPUs and what GPU Clocksmith can do with each",
            "  --status               Current clocks, offsets, limits, temperatures and fans",
            "  --vf-curve             Print the voltage/frequency curve (NVIDIA)",
            "  --apply-profile N      Apply profile 1-5 (GPU Clocksmith keeps running in the tray)",
            "  --reset                Back to the card's defaults",
            "  --boost-lock           Toggle the boost lock",
            "  --gpu N                Show GPU N in the app",
            "  --read-only            Start without applying any saved settings (recovery)",
            "  --tray                 Start in the tray",
            "  --nvapi-probe          Read-only curve diagnostic report"
        });

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

        /// <summary>Prints to the console GPU Clocksmith was started from, or opens the text in Notepad.</summary>
        private static void Output(string text)
        {
            bool attached = false;
            try { attached = AttachConsole(-1); } catch { }
            if (attached)
            {
                var w = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
                w.WriteLine();
                w.WriteLine(text);
                return;
            }
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                string f = Path.Combine(AppSettings.Folder, "command-output.txt");
                File.WriteAllText(f, text);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + f + "\"") { UseShellExecute = true });
            }
            catch { }
        }

        private static string? Arg(string[] args, string name, out string? value)
        {
            value = null;
            for (int i = 0; i < args.Length; i++)
                if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length) value = args[i + 1];
                    return name;
                }
            return null;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // The app runs with invariant globalization (no culture data), but WPF tags every element "en-US"
            // and some bindings (pop-ups closing on a click) then fail to find that culture. Use the invariant one.
            try
            {
                FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
                    new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.Empty));
            }
            catch { /* already set */ }

            // Bring settings from older installs into %AppData%\GPU Clocksmith and clear their leftovers (once per version).
            try { GpuClocksmith.Shell.Migration.Run(typeof(App).Assembly.GetName().Version?.ToString(3) ?? ""); }
            catch { /* never block startup */ }

            // Used by the installer's "Start with Windows" option.
            if (e.Args.Any(a => a.Equals("--register-startup", StringComparison.OrdinalIgnoreCase)))
            {
                GpuClocksmith.Shell.StartupTask.Set(true);
                Shutdown();
                return;
            }

            if (e.Args.Any(a => a is "--help" or "-h" or "/?"))
            {
                Output(HelpText);
                Shutdown();
                return;
            }
            if (e.Args.Any(a => a.Equals("--list-gpus", StringComparison.OrdinalIgnoreCase)
                             || a.Equals("--status", StringComparison.OrdinalIgnoreCase)
                             || a.Equals("--vf-curve", StringComparison.OrdinalIgnoreCase)))
            {
                Output(Cli.Report(e.Args));
                Shutdown();
                return;
            }

            // Commands for a running GPU Clocksmith (or for this one, once it has started).
            string? command = null;
            if (Arg(e.Args, "--apply-profile", out string? slot) != null) command = "apply-profile " + slot;
            else if (e.Args.Any(a => a.Equals("--reset", StringComparison.OrdinalIgnoreCase))) command = "reset";
            else if (e.Args.Any(a => a.Equals("--boost-lock", StringComparison.OrdinalIgnoreCase))) command = "boost-lock";
            else if (Arg(e.Args, "--gpu", out string? gpuNo) != null) command = "gpu " + gpuNo;

            // Read-only voltage/frequency curve diagnostic: writes a report and opens it.
            if (e.Args.Any(a => a.Equals("--nvapi-probe", StringComparison.OrdinalIgnoreCase)))
            {
                var result = GpuClocksmith.Gpu.NvApiProbe.Run(typeof(App).Assembly.GetName().Version?.ToString(3) ?? "", null);
                if (result.ReportPath.Length > 0)
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + result.ReportPath + "\"") { UseShellExecute = true }); }
                    catch { /* the file is still there */ }
                }
                else
                {
                    MessageBox.Show(result.Error ?? "The diagnostic couldn't run.", "GPU Clocksmith", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                Shutdown();
                return;
            }

            // One copy only: two copies would fight over the fans.
            instanceMutex = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                try
                {
                    if (command != null)
                    {
                        Directory.CreateDirectory(AppSettings.Folder);
                        File.WriteAllText(CommandFile, command);
                        using var cmd = EventWaitHandle.OpenExisting(CommandEventName);
                        cmd.Set();
                    }
                    else
                    {
                        using var existing = EventWaitHandle.OpenExisting(ShowEventName);
                        existing.Set();
                    }
                }
                catch { /* the other copy is shutting down */ }
                Shutdown();
                return;
            }

            DispatcherUnhandledException += (_, args) =>
            {
                Log(args.Exception);
                args.Handled = true; // keep running: the fan curve must not stop because of a UI glitch
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex) Log(ex);
                try { EmergencyRelease?.Invoke(); } catch { /* best effort */ }
            };

            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

            var settings = AppSettings.Load();
            bool startHidden = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase))
                               || settings.StartMinimized || command != null;
            bool readOnly = e.Args.Any(a => a.Equals("--read-only", StringComparison.OrdinalIgnoreCase));

            var window = new MainWindow(settings, readOnly);
            if (command != null) window.RunCommand(command);
            MainWindow = window;
            if (!startHidden) window.Show();

            var listener = new Thread(() =>
            {
                while (showEvent.WaitOne())
                    Dispatcher.BeginInvoke(new Action(window.ShowFromTray));
            })
            { IsBackground = true, Name = "ShowWindowListener" };
            listener.Start();
        }

        /// <summary>Records an error that was handled (the app keeps running).</summary>
        public static void LogError(Exception ex) => Log(ex);

        private static void Log(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                File.AppendAllText(Path.Combine(AppSettings.Folder, "errors.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
            }
            catch { /* nowhere to write */ }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            showEvent?.Dispose();
            instanceMutex?.Dispose();
            base.OnExit(e);
        }
    }
}
