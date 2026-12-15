using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Quill.Setup
{
    /// <summary>
    /// Which programs have files open, from Windows' Restart Manager, and Quill Settings windows left running (it stays open
    /// after SSMS closes, and holds QuillSettings.exe and its DLLs in Quill's SSMS folder).
    /// </summary>
    internal static class FileLocks
    {
        /// <summary>The processes with any of <paramref name="files"/> open. Empty when none, or when Windows can't say.</summary>
        public static List<Holder> Holders(IReadOnlyCollection<string> files)
        {
            var result = new List<Holder>();
            if (files.Count == 0) return result;
            var key = new StringBuilder(33);
            if (RmStartSession(out uint session, 0, key) != 0) return result;
            try
            {
                if (RmRegisterResources(session, (uint)files.Count, files.ToArray(), 0, null, 0, null) != 0) return result;
                uint needed = 0, count = 0, reasons = 0;
                int error = RmGetList(session, out needed, ref count, null, ref reasons);
                if (error != ErrorMoreData || needed == 0) return result;
                var infos = new RmProcessInfo[needed];
                count = needed;
                if (RmGetList(session, out needed, ref count, infos, ref reasons) != 0) return result;
                foreach (var info in infos.Take((int)count))
                {
                    string exe = "";
                    try
                    {
                        using (var p = Process.GetProcessById(info.Process.ProcessId)) exe = p.ProcessName + ".exe";
                    }
                    catch (Exception)
                    {
                        // Gone already.
                    }
                    result.Add(new Holder(info.Process.ProcessId, string.IsNullOrWhiteSpace(info.AppName) ? exe : info.AppName.Trim(), exe));
                }
            }
            catch (Exception)
            {
                // No Restart Manager answer: callers fall back to the plain error.
            }
            finally
            {
                RmEndSession(session);
            }
            return result;
        }

        /// <summary>The files under <paramref name="folder"/> (at most a few hundred: enough to find who holds them).</summary>
        public static List<string> FilesIn(string folder)
        {
            try
            {
                return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Take(400).ToList() : new List<string>();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        /// <summary>
        /// Throws <see cref="FilesInUseException"/>, before anything is deleted, when a program has a file under the folder open:
        /// Directory.Delete would otherwise remove what it can and stop at the first locked file, leaving half an extension.
        /// </summary>
        public static void EnsureNotInUse(string folder, string retry)
        {
            var holders = Holders(FilesIn(folder));
            if (holders.Count == 0) return;
            throw new FilesInUseException(Explain(holders, folder, retry));
        }

        public static string Explain(IReadOnlyList<Holder> holders, string folder, string retry)
        {
            if (holders.Any(h => h.IsQuillSettings))
                return "Quill Settings is still open, and Windows won't let Setup replace Quill's files while it runs. "
                    + $"Close Quill Settings (it stays open after SSMS closes), then {retry}.";
            var names = holders.Select(h => h.Exe.Length > 0 && !string.Equals(h.Name, h.Exe, StringComparison.OrdinalIgnoreCase) ? $"{h.Name} ({h.Exe})" : h.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string who = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names.Last();
            return $"{who} {(names.Count == 1 ? "has" : "have")} Quill's files open in {folder}, so Windows won't let Setup replace them. "
                + $"Close {(names.Count == 1 ? "it" : "them")}, then {retry}.";
        }

        // ---------------------------------------------------------------- Quill Settings

        /// <summary>Running QuillSettings.exe processes and where each runs from (null when Windows won't say).</summary>
        public static List<(int Id, string Path)> RunningSettings()
        {
            var list = new List<(int, string)>();
            foreach (var p in Process.GetProcessesByName("QuillSettings"))
            {
                try
                {
                    string path = null;
                    try
                    {
                        path = p.MainModule.FileName;
                    }
                    catch (Exception)
                    {
                        // Treated as "could be any Quill folder".
                    }
                    list.Add((p.Id, path));
                }
                finally
                {
                    p.Dispose();
                }
            }
            return list;
        }

        /// <summary>Asks each Quill Settings window to close, as its close button would (it asks about unsaved changes).</summary>
        public static void AskSettingsToClose(IEnumerable<int> ids)
        {
            foreach (int id in ids)
            {
                try
                {
                    using (var p = Process.GetProcessById(id)) p.CloseMainWindow();
                }
                catch (Exception)
                {
                    // Closed already.
                }
            }
        }

        internal sealed class Holder
        {
            public Holder(int id, string name, string exe)
            {
                Id = id;
                Name = name;
                Exe = exe;
            }

            public int Id { get; }
            public string Name { get; }
            public string Exe { get; }
            public bool IsQuillSettings => string.Equals(Exe, "QuillSettings.exe", StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- Restart Manager

        private const int ErrorMoreData = 234;

        [StructLayout(LayoutKind.Sequential)]
        private struct RmUniqueProcess
        {
            public int ProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint session);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint applications, RmUniqueProcess[] processes, uint services, string[] serviceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[] infos, ref uint rebootReasons);
    }

    /// <summary>A program has Quill's files open; the message says which and what to do.</summary>
    internal sealed class FilesInUseException : IOException
    {
        public FilesInUseException(string message) : base(message)
        {
        }
    }
}
