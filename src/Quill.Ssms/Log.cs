using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Quill.Ssms
{
    /// <summary>
    /// Small, best-effort log at %APPDATA%\Quill\logs\ssms.log (the Quill settings directory + "logs").
    /// Never throws. Rolls over to ssms.log.1 past 512 KB. Deliberately does not touch Quill.Core, so it still
    /// works (and can report the problem) when Quill.Core or ScriptDom fail to load.
    /// </summary>
    internal static class Log
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly object Gate = new object();
        private static string _path;
        private static bool _sessionStarted;

        public static string FilePath
        {
            get
            {
                if (_path != null) return _path;
                try
                {
                    _path = Path.Combine(SettingsDirectory(), "logs", "ssms.log");
                }
                catch
                {
                    _path = Path.Combine(Path.GetTempPath(), "Quill", "logs", "ssms.log");
                }
                return _path;
            }
        }

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    var path = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        var old = path + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }

                    var sb = new StringBuilder();
                    if (!_sessionStarted)
                    {
                        _sessionStarted = true;
                        sb.Append(Stamp()).Append(" ---- ").Append(SessionHeader()).Append("\r\n");
                    }
                    sb.Append(Stamp()).Append(' ').Append(message).Append("\r\n");

                    // Several SSMS instances may share the file; retry briefly, then give up.
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        try
                        {
                            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                                w.Write(sb.ToString());
                            return;
                        }
                        catch (IOException)
                        {
                            System.Threading.Thread.Sleep(20);
                        }
                    }
                }
            }
            catch
            {
                // Logging must never break the host.
            }
        }

        /// <summary>Same rule as Quill.Core's SettingsStore.DefaultDirectory (QUILL_HOME, else %APPDATA%\Quill).</summary>
        private static string SettingsDirectory()
        {
            var env = Environment.GetEnvironmentVariable("QUILL_HOME");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData)) appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(appData, "Quill");
        }

        public static void Error(string context, Exception ex) => Write($"ERROR {context}: {ex}");

        private static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");

        private static string SessionHeader()
        {
            try
            {
                var process = Process.GetCurrentProcess();
                string exe = process.MainModule?.FileName ?? "?";
                string version = "?";
                try { version = FileVersionInfo.GetVersionInfo(exe).FileVersion; } catch { }
                var quill = typeof(Log).Assembly.GetName().Version;
                return $"Quill.Ssms {quill} in {exe} ({version}), pid {process.Id}, {(Environment.Is64BitProcess ? "64" : "32")}-bit, CLR {Environment.Version}";
            }
            catch (Exception ex)
            {
                return "Quill.Ssms session (" + ex.Message + ")";
            }
        }
    }
}
