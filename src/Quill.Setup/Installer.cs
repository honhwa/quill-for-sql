using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Quill.Setup
{
    /// <summary>The changes Setup makes. Every method logs what it did and throws on failure.</summary>
    internal sealed class Installer
    {
        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Quill";
        private const string SetupExeName = "Quill Setup.exe";

        private readonly Action<string> _log;

        public Installer(Action<string> log)
        {
            _log = log ?? (_ => { });
        }

        /// <summary>Where Setup 0.2.0 and earlier kept a copy of itself for Installed apps (removed now).</summary>
        public static string InstallFolder =>
            Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Quill");

        public static string SettingsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Quill");

        public static string LogFile => Path.Combine(SettingsFolder, "logs", "setup.log");

        // ---------------------------------------------------------------- SSMS

        public void InstallSsms(SsmsTarget t)
        {
            _log($"{t.Title}: installing into {t.QuillFolder}");
            Directory.CreateDirectory(t.ExtensionsFolder);
            if (Directory.Exists(t.QuillFolder))
            {
                FileLocks.EnsureNotInUse(t.QuillFolder, "click Install again");
                DeleteFolder(t.QuillFolder);
                _log("  removed the previous Quill folder");
            }
            Directory.CreateDirectory(t.QuillFolder);
            // SSMS 21+ get their own build (VS 2022 SDK), whose manifest is already extension.vsixmanifest.
            foreach (var name in Payload.SsmsFiles(t.NewShell))
            {
                if (name == Payload.Manifest || name == Payload.LegacyNewManifest) continue;
                File.WriteAllBytes(Path.Combine(t.QuillFolder, name), Payload.ReadSsmsFile(name, t.NewShell));
                _log("  copied " + name);
            }
            File.WriteAllBytes(Path.Combine(t.QuillFolder, "extension.vsixmanifest"), Payload.ReadSsmsFile(Payload.Manifest, t.NewShell));
            _log($"  copied the {(t.NewShell ? "SSMS 21+" : "SSMS 17-20")} build and manifest");
            ConfigurationChanged(t);
            ClearMefCache(t);
        }

        public void UninstallSsms(SsmsTarget t)
        {
            if (!Directory.Exists(t.QuillFolder))
            {
                _log($"{t.Title}: Quill is not installed here");
                return;
            }
            _log($"{t.Title}: removing {t.QuillFolder}");
            FileLocks.EnsureNotInUse(t.QuillFolder, "click Uninstall again");
            DeleteFolder(t.QuillFolder);
            ConfigurationChanged(t);
            ClearMefCache(t);
        }

        /// <summary>
        /// Switches SQL Complete off or on by renaming its registration files (extension.vsixmanifest and
        /// its .pkgdef). Nothing of Devart's is deleted and its activation is not touched. Returns true when
        /// anything changed, which needs SSMS to rebuild its configuration.
        /// </summary>
        public bool SetSqlComplete(SsmsTarget t, bool on)
        {
            bool changed = false;
            foreach (var dir in t.SqlCompleteFolders)
            {
                if (on)
                {
                    foreach (var file in Directory.GetFiles(dir, "*" + SsmsTarget.DisabledSuffix))
                    {
                        string original = file.Substring(0, file.Length - SsmsTarget.DisabledSuffix.Length);
                        if (File.Exists(original)) continue;
                        File.Move(file, original);
                        _log($"  SQL Complete: restored {Path.GetFileName(original)}");
                        changed = true;
                    }
                }
                else
                {
                    var files = Directory.GetFiles(dir, "*.pkgdef").ToList();
                    string manifest = Path.Combine(dir, "extension.vsixmanifest");
                    if (File.Exists(manifest)) files.Add(manifest);
                    foreach (var file in files)
                    {
                        string disabled = file + SsmsTarget.DisabledSuffix;
                        if (File.Exists(disabled)) File.Delete(disabled);
                        File.Move(file, disabled);
                        _log($"  SQL Complete: disabled {Path.GetFileName(file)}");
                        changed = true;
                    }
                }
            }
            if (changed)
            {
                _log($"{t.Title}: SQL Complete is now {(on ? "on" : "off")}");
                ConfigurationChanged(t);
                ClearMefCache(t);
            }
            return changed;
        }

        /// <summary>"Ssms.exe /setup" rebuilds the package and menu configuration; needed after SQL Complete is switched.</summary>
        public void RebuildConfiguration(SsmsTarget t)
        {
            _log($"{t.Title}: rebuilding its configuration (Ssms.exe /setup, up to two minutes)...");
            try
            {
                var psi = new ProcessStartInfo(t.Exe, "/setup") { UseShellExecute = false, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    if (p.WaitForExit(120000)) _log($"  done (exit code {p.ExitCode})");
                    else _log("  still running; leaving it to finish on its own");
                }
            }
            catch (Exception ex)
            {
                // Not fatal: the configurationchanged marker makes SSMS rebuild on its next start anyway.
                _log("  could not run it (" + ex.Message + "); SSMS will rebuild on its next start");
            }
        }

        private void ConfigurationChanged(SsmsTarget t)
        {
            foreach (var ext in t.AllExtensionFolders)
            {
                if (!Directory.Exists(ext)) continue;
                string marker = Path.Combine(ext, "extensions.configurationchanged");
                if (File.Exists(marker)) File.SetLastWriteTime(marker, DateTime.Now);
                else File.WriteAllText(marker, "");
            }
            _log("  told SSMS to reload its extensions on the next start");
        }

        /// <summary>
        /// The per-user MEF cache. A stale one is the usual reason a new editor extension does nothing;
        /// deleting it is harmless (SSMS rebuilds it).
        /// </summary>
        private void ClearMefCache(SsmsTarget t)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var root in new[] { Path.Combine(local, @"Microsoft\SQL Server Management Studio"), Path.Combine(local, @"Microsoft\SSMS") })
            {
                if (!Directory.Exists(root)) continue;
                string pattern = t.Major == 17 ? "14.0" : t.Major + ".0*";
                foreach (var dir in Directory.GetDirectories(root, pattern))
                {
                    string cache = Path.Combine(dir, "ComponentModelCache");
                    if (!Directory.Exists(cache)) continue;
                    try
                    {
                        DeleteFolder(cache);
                        _log("  cleared the MEF cache " + cache);
                    }
                    catch (Exception ex)
                    {
                        _log($"  could not clear {cache} ({ex.Message})");
                    }
                }
            }
        }

        // ---------------------------------------------------------------- VS Code / Azure Data Studio

        public void InstallCode(CodeTarget t)
        {
            _log($"{t.Title}: installing the Quill extension");
            string vsix = Payload.ExtractVsix();
            try
            {
                RunCli(t, $"--install-extension \"{vsix}\" --force");
            }
            finally
            {
                TryDelete(vsix);
            }
        }

        public void UninstallCode(CodeTarget t)
        {
            _log($"{t.Title}: removing the Quill extension");
            RunCli(t, "--uninstall-extension " + CodeTarget.ExtensionId);
        }

        private void RunCli(CodeTarget t, string args)
        {
            // .cmd files need cmd.exe; the outer quotes keep cmd from mangling the quoted paths inside.
            string output = Run.Capture(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", $"/d /s /c \"\"{t.Cli}\" {args}\"", 180000, out int exit);
            foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) _log("  " + line.Trim());
            if (exit != 0) throw new InvalidOperationException($"{Path.GetFileName(t.Cli)} exited with code {exit}");
        }

        // ---------------------------------------------------------------- the old Installed apps entry

        /// <summary>
        /// Quill is not listed in Installed apps: it is an extension, Setup itself installs and removes it, and an
        /// unsigned entry from an unknown publisher only puzzles inventory scanners. Setup 0.2.0 and earlier added
        /// one (HKLM\...\Uninstall\Quill, with a copy of Setup in Program Files\Quill); this removes both
        /// when they are there.
        /// </summary>
        public void RemoveInstalledAppsEntry()
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                bool listed;
                using (var key = hklm.OpenSubKey(UninstallKey)) listed = key != null;
                if (listed)
                {
                    hklm.DeleteSubKeyTree(UninstallKey, false);
                    _log("Removed the Installed apps entry an earlier Setup added (Setup installs and removes Quill now)");
                }
            }

            // Only Setup's own copy goes, and the folder only when nothing else is in it.
            string copy = Path.Combine(InstallFolder, SetupExeName);
            if (!File.Exists(copy)) return;
            string self = Process.GetCurrentProcess().MainModule.FileName;
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(copy);
                if (!Directory.EnumerateFileSystemEntries(InstallFolder).Any()) Directory.Delete(InstallFolder);
                _log("Removed the copy of Setup an earlier Setup kept in " + InstallFolder);
                return;
            }
            // This exe cannot delete itself while it runs: Program removes it after the window closes.
            DeleteInstallFolderOnExit = true;
            _log("The copy of Setup in " + InstallFolder + " is removed when this window closes");
        }

        /// <summary>Set when Setup runs from the folder it has to remove.</summary>
        public static bool DeleteInstallFolderOnExit { get; private set; }

        /// <summary>Starts a hidden cmd that removes the install folder once this process has exited.</summary>
        public static void ScheduleInstallFolderDeletion()
        {
            var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                $"/d /c ping -n 3 127.0.0.1 >nul & del /f /q \"{Path.Combine(InstallFolder, SetupExeName)}\" & rmdir \"{InstallFolder}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            Process.Start(psi)?.Dispose();
        }

        // ---------------------------------------------------------------- helpers

        private static void DeleteFolder(string path)
        {
            foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(path, true);
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception)
            {
                // A temp file; Windows cleans these up eventually.
            }
        }

        public static void AppendLog(string line)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception)
            {
                // Logging must never stop an install.
            }
        }
    }

    internal static class Run
    {
        /// <summary>Runs a program hidden and returns stdout and stderr together.</summary>
        public static string Capture(string file, string args, int timeoutMs, out int exitCode)
        {
            var psi = new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            var sb = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch (Exception) { }
                    throw new TimeoutException($"{Path.GetFileName(file)} did not finish in {timeoutMs / 1000} seconds");
                }
                p.WaitForExit();
                exitCode = p.ExitCode;
            }
            lock (sb) return sb.ToString();
        }
    }
}
