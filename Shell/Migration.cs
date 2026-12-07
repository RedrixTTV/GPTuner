using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace GpuClocksmith.Shell
{
    /// <summary>
    /// Brings settings from older installs into the current location (%AppData%\GPU Clocksmith, where
    /// settings and profiles live) and clears what older installs left behind. The app was called GPTuner
    /// before 1.6.0, so both names are recognised:
    ///  • %AppData%\GPTuner (settings, profiles, curve calibrations, recordings) is copied whole into the new
    ///    folder when there is no current settings file, and its settings.json renamed to settings.json.migrated;
    ///  • settings.json found next to the exe, in Program Files, LocalAppData, ProgramData, an old per-user
    ///    install folder or Documents is copied in when there is no current one (the newest wins). The old
    ///    file is then renamed to settings.json.migrated, so nothing is ever lost;
    ///  • old program folders (a GPTuner.exe or GPUClocksmith.exe that isn't this one) and their WebView2 caches are removed;
    ///  • "Run" registry entries and the old "GPTuner" sign-in task are replaced by the current sign-in task
    ///    (start-with-Windows stays on);
    ///  • shortcuts under either name whose target no longer exists are removed.
    /// Runs once per version; everything is logged to migration.log.
    /// </summary>
    internal static class Migration
    {
        private static readonly string[] SettingsNames = { "settings.json", "config.json", "gptuner.json" };
        /// <summary>Every name the program has had, newest first. Files, folders, shortcuts and processes go by these.</summary>
        private static readonly string[] Names = { "GPU Clocksmith", "GPTuner" };
        private static readonly string[] ExeNames = { "GPUClocksmith.exe", "GPTuner.exe" };
        private static readonly string[] KnownKeys = { "Profiles", "Osd", "AppliedByGpu", "FanCurve", "Hotkeys", "SelectedGpu" };

        public static void Run(string version)
        {
            string target = AppSettings.Folder;
            string marker = Path.Combine(target, "migration.txt");
            try
            {
                if (File.Exists(marker) && File.ReadAllText(marker).Trim() == version) return;
            }
            catch { /* run it again */ }

            var log = new List<string> { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  GPU Clocksmith {version}" };
            void Step(string what, Action a)
            {
                try { a(); }
                catch (Exception ex) { log.Add($"  {what}: {ex.Message}"); }
            }

            string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            var oldFolders = OldFolders(exeDir).ToList();

            Step("renamed app", () => CopyRenamedFolder(target, log));
            Step("settings", () => MigrateSettings(target, oldFolders, log));
            Step("old program folders", () => RemoveOldPrograms(target, exeDir, oldFolders, log));
            Step("startup entries", () => ReplaceRunKeys(log));
            Step("old sign-in task", () => ReplaceOldTask(log));
            Step("shortcuts", () => RemoveDeadShortcuts(log));

            try
            {
                Directory.CreateDirectory(target);
                if (log.Count == 1) log.Add("  nothing to migrate");
                File.AppendAllLines(Path.Combine(target, "migration.log"), log);
                File.WriteAllText(marker, version);
            }
            catch { /* not fatal */ }
        }

        /// <summary>
        /// 1.6.0 renamed GPTuner to GPU Clocksmith, and the settings folder with it. The whole old folder is
        /// copied (profiles, curve calibrations, recordings, logs), except its browser cache, as long as the
        /// new folder has no settings yet. The old settings file is then set aside so it isn't imported twice.
        /// </summary>
        private static void CopyRenamedFolder(string target, List<string> log)
        {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GPTuner");
            string oldSettings = Path.Combine(old, "settings.json");
            if (!File.Exists(oldSettings) || File.Exists(Path.Combine(target, "settings.json"))) return;

            Directory.CreateDirectory(target);
            CopyTree(old, target, top: true);
            log.Add($"  renamed app: copied {old} to {target}");
            File.Delete(Path.Combine(target, "migration.txt"));    // the old version's marker
            try { File.Move(oldSettings, oldSettings + ".migrated"); log.Add($"  renamed app: renamed {oldSettings} -> settings.json.migrated"); }
            catch (Exception ex) { log.Add($"  renamed app: couldn't rename {oldSettings}: {ex.Message}"); }
        }

        private static void CopyTree(string from, string to, bool top)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.EnumerateFiles(from))
            {
                string dest = Path.Combine(to, Path.GetFileName(f));
                if (!File.Exists(dest)) File.Copy(f, dest);
            }
            foreach (var d in Directory.EnumerateDirectories(from))
            {
                string name = Path.GetFileName(d);
                if (top && (name.Equals("WebView2", StringComparison.OrdinalIgnoreCase) || name.Equals("WebView2-gpu", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("EBWebView", StringComparison.OrdinalIgnoreCase))) continue;
                CopyTree(d, Path.Combine(to, name), top: false);
            }
        }

        /// <summary>Every place an older install may have kept its files, except the current settings folder.</summary>
        private static IEnumerable<string> OldFolders(string? exeDir)
        {
            string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            var list = new List<string?> { exeDir };
            foreach (var n in Names)
            {
                list.Add(Path.Combine(Sf(Environment.SpecialFolder.ProgramFiles), n));
                list.Add(Path.Combine(Sf(Environment.SpecialFolder.ProgramFilesX86), n));
                list.Add(Path.Combine(Sf(Environment.SpecialFolder.LocalApplicationData), n));
                list.Add(Path.Combine(Sf(Environment.SpecialFolder.LocalApplicationData), "Programs", n));
                list.Add(Path.Combine(Sf(Environment.SpecialFolder.CommonApplicationData), n));
                list.Add(Path.Combine(Sf(Environment.SpecialFolder.MyDocuments), n));
                list.Add(Path.Combine(Sf(Environment.SpecialFolder.ApplicationData), n));
            }
            string current = Norm(AppSettings.Folder);
            return list.Where(p => !string.IsNullOrEmpty(p))
                       .Select(p => Norm(p!))
                       .Distinct(StringComparer.OrdinalIgnoreCase)
                       .Where(p => !p.Equals(current, StringComparison.OrdinalIgnoreCase) && Directory.Exists(p));
        }

        private static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\');

        /// <summary>A file counts as old settings only if it's a JSON object with the app's own keys.</summary>
        private static bool LooksLikeSettings(string file)
        {
            try
            {
                if (new FileInfo(file).Length > 20 * 1024 * 1024) return false;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                return doc.RootElement.EnumerateObject().Any(p => KnownKeys.Contains(p.Name, StringComparer.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        private static void MigrateSettings(string target, List<string> oldFolders, List<string> log)
        {
            var found = oldFolders
                .SelectMany(d => SettingsNames.Select(n => Path.Combine(d, n)))
                .Where(File.Exists)
                .Where(LooksLikeSettings)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
            if (found.Count == 0) return;

            string current = Path.Combine(target, "settings.json");
            if (!File.Exists(current))
            {
                Directory.CreateDirectory(target);
                File.Copy(found[0], current);
                log.Add($"  settings: imported {found[0]}");
            }
            else
            {
                log.Add($"  settings: kept the current {current}; older copies were set aside");
            }

            foreach (var f in found)
            {
                string aside = f + ".migrated";
                if (File.Exists(aside)) aside = f + $".migrated-{DateTime.Now:yyyyMMddHHmmss}";
                try { File.Move(f, aside); log.Add($"  settings: renamed {f} -> {Path.GetFileName(aside)}"); }
                catch (Exception ex) { log.Add($"  settings: couldn't rename {f}: {ex.Message}"); }
            }
        }

        /// <summary>
        /// Removes old program folders: ones with a GPTuner.exe or GPUClocksmith.exe that isn't the running one. The folder the
        /// installer manages (this exe's folder) is never touched, and nor is the settings folder.
        /// </summary>
        private static void RemoveOldPrograms(string target, string? exeDir, List<string> oldFolders, List<string> log)
        {
            string? me = exeDir != null ? Norm(exeDir) : null;
            foreach (var dir in oldFolders)
            {
                if (me != null && dir.Equals(me, StringComparison.OrdinalIgnoreCase)) continue;

                // An old copy of the program.
                if (ExeNames.Any(e => File.Exists(Path.Combine(dir, e))))
                {
                    if (IsRunningFrom(dir)) { log.Add($"  program: {dir} is in use, left for next time"); continue; }
                    // Keep anything that isn't the program itself (a renamed settings file, logs).
                    foreach (var f in Directory.EnumerateFiles(dir))
                    {
                        string n = Path.GetFileName(f);
                        if (n.Contains(".migrated", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                            || n.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                        TryDelete(f);
                    }
                    foreach (var sub in Directory.EnumerateDirectories(dir)) TryDeleteDir(sub);
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) TryDeleteDir(dir);
                    log.Add($"  program: removed the old copy in {dir}");
                    continue;
                }

                // An old data folder: its browser cache is no use any more.
                foreach (var name in new[] { "WebView2", "WebView2-gpu", "EBWebView" })
                {
                    string cache = Path.Combine(dir, name);
                    if (Directory.Exists(cache)) { TryDeleteDir(cache); log.Add($"  cache: removed {cache}"); }
                }
            }
        }

        private static bool IsRunningFrom(string dir)
        {
            try
            {
                int me = Environment.ProcessId;
                foreach (var p in ExeNames.SelectMany(e => System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(e))))
                {
                    using (p)
                    {
                        if (p.Id == me) continue;
                        string? path = null;
                        try { path = p.MainModule?.FileName; } catch { /* other session */ }
                        if (path == null || Norm(Path.GetDirectoryName(path) ?? "").Equals(dir, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
            }
            catch { return true; }
            return false;
        }

        /// <summary>Older builds started via a Run value; now a sign-in task does it (it can start elevated).</summary>
        private static void ReplaceRunKeys(List<string> log)
        {
            bool hadOne = false;
            var places = new (RegistryKey root, string path)[]
            {
                (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
                (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run"),
                (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
            };
            foreach (var (root, path) in places)
            {
                try
                {
                    using var key = root.OpenSubKey(path, writable: true);
                    if (key == null) continue;
                    foreach (var name in key.GetValueNames())
                    {
                        string data = key.GetValue(name)?.ToString() ?? "";
                        if (Names.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase))
                            || ExeNames.Any(e => data.Contains(e, StringComparison.OrdinalIgnoreCase)))
                        {
                            key.DeleteValue(name, throwOnMissingValue: false);
                            hadOne = true;
                            log.Add($"  startup: removed Run value '{name}' ({root.Name}\\{path})");
                        }
                    }
                }
                catch (Exception ex) { log.Add($"  startup: {root.Name}\\{path}: {ex.Message}"); }
            }
            if (hadOne && !StartupTask.IsEnabled())
            {
                string? err = StartupTask.Set(true);
                log.Add(err == null ? "  startup: start with Windows kept, now as a sign-in task" : "  startup: " + err);
            }
        }

        /// <summary>
        /// Before 1.6.0 the sign-in task was called "GPTuner" and started GPTuner.exe. If it exists, start-with-Windows
        /// was on: the old task is removed and the current one created in its place.
        /// </summary>
        private static void ReplaceOldTask(List<string> log)
        {
            if (!StartupTask.Exists("GPTuner")) return;
            StartupTask.Delete("GPTuner");
            string? err = StartupTask.IsEnabled() ? null : StartupTask.Set(true);
            log.Add(err == null ? "  startup: replaced the old GPTuner sign-in task" : "  startup: " + err);
        }

        /// <summary>Removes shortcuts under either name (desktop, Start menu, Startup folder) that point to a missing file.</summary>
        private static void RemoveDeadShortcuts(List<string> log)
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return;
            try
            {
                string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
                var roots = new[]
                {
                    (Sf(Environment.SpecialFolder.DesktopDirectory), false),
                    (Sf(Environment.SpecialFolder.CommonDesktopDirectory), false),
                    (Sf(Environment.SpecialFolder.Startup), false),
                    (Sf(Environment.SpecialFolder.CommonStartup), false),
                    (Sf(Environment.SpecialFolder.Programs), true),
                    (Sf(Environment.SpecialFolder.CommonPrograms), true),
                };
                foreach (var (root, deep) in roots)
                {
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    var links = Directory.EnumerateFiles(root, "*.lnk", deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                                         .Where(f => Names.Any(n => Path.GetFileName(f).Contains(n, StringComparison.OrdinalIgnoreCase)
                                                     || (Path.GetDirectoryName(f) ?? "").EndsWith(n, StringComparison.OrdinalIgnoreCase)))
                                         .ToList();
                    foreach (var lnk in links)
                    {
                        string targetPath = "";
                        try { targetPath = (string)(shell.CreateShortcut(lnk).TargetPath ?? ""); } catch { continue; }
                        if (targetPath.Length == 0 || File.Exists(targetPath)) continue;
                        TryDelete(lnk);
                        log.Add($"  shortcut: removed {lnk} (pointed to missing {targetPath})");
                        string? folder = Path.GetDirectoryName(lnk);
                        if (deep && folder != null && !folder.Equals(root, StringComparison.OrdinalIgnoreCase)
                            && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                            TryDeleteDir(folder);
                    }
                }
            }
            finally
            {
                try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); } catch { /* released */ }
            }
        }

        private static void TryDelete(string f) { try { File.Delete(f); } catch { /* in use */ } }
        private static void TryDeleteDir(string d) { try { Directory.Delete(d, true); } catch { /* in use */ } }
    }
}
