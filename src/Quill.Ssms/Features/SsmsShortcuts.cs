using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features
{
    /// <summary>
    /// SSMS 17-style shortcuts, applied once to an SSMS install when Quill Setup asked for it (its "SSMS 17
    /// shortcuts" box writes the install's Ssms.exe folder into <see cref="RequestFile"/>):
    /// - Alt+R toggles the results pane;
    /// - Ctrl+Shift+N opens a new query, and Ctrl+N no longer does;
    /// - Ctrl+R, alone or as the first key of a chord, is taken off every command, so Vim's redo gets it;
    /// - Ctrl+Shift+L (lowercase) and Ctrl+K, Ctrl+S (surround with) are removed.
    /// Each command's bindings are changed through DTE, so every other shortcut stays as it was (importing a
    /// .vssettings file would replace the whole set). The request is removed once applied.
    /// </summary>
    internal static class SsmsShortcuts
    {
        public const string RequestFile = "ssms-shortcuts-pending.txt";

        private static readonly (string Command, string Binding)[] Assign =
        {
            ("Window.ShowResultsPane", "Global::Alt+R"),
            ("File.NewQuery", "Global::Ctrl+Shift+N"),
        };

        private static readonly (string Command, string Keys)[] Remove =
        {
            ("File.NewQuery", "Ctrl+N"),
            ("Edit.MakeLowercase", "Ctrl+Shift+L"),
            ("Edit.SurroundWith", "Ctrl+K, Ctrl+S"),
        };

        public static void Run()
        {
            string request = Path.Combine(QuillHost.Store.Directory, RequestFile);
            if (!File.Exists(request)) return;
            string install = InstallKey();
            var pending = File.ReadAllLines(request).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (!pending.Any(l => string.Equals(l.TrimEnd('\\'), install, StringComparison.OrdinalIgnoreCase))) return;

            var dte = Dte.Get();
            if (dte == null)
            {
                Log.Write("Shortcuts: DTE not available; trying again on the next start");
                return;
            }
            var watch = Stopwatch.StartNew();
            var commands = Late.Get(dte, "Commands");
            int count = Convert.ToInt32(Late.Get(commands, "Count"));
            var taken = new HashSet<string>(Assign.Select(a => Keys(a.Binding)), StringComparer.OrdinalIgnoreCase);
            int changed = 0;
            for (int i = 1; i <= count; i++)
            {
                object command;
                string name;
                object[] bindings;
                try
                {
                    command = Late.Call(commands, "Item", i, -1);
                    name = Late.Get(command, "Name") as string;
                    bindings = Late.Get(command, "Bindings") as object[];
                }
                catch (Exception)
                {
                    continue;
                }
                if (string.IsNullOrEmpty(name) || bindings == null || bindings.Length == 0) continue;
                var kept = bindings.Where(b => !(b is string s) || !Drop(name, s, taken)).ToArray();
                if (kept.Length == bindings.Length) continue;
                try
                {
                    Late.Set(command, "Bindings", kept);
                    changed++;
                    foreach (var b in bindings.Except(kept)) Log.Write($"Shortcuts: removed {b} from {name}");
                }
                catch (Exception ex)
                {
                    Log.Write($"Shortcuts: could not change {name}: {ex.Message}");
                }
            }
            foreach (var (name, binding) in Assign)
            {
                try
                {
                    var command = Late.Call(commands, "Item", name, -1);
                    var bindings = (Late.Get(command, "Bindings") as object[]) ?? new object[0];
                    if (bindings.OfType<string>().Any(b => string.Equals(Normalize(b), Normalize(binding), StringComparison.OrdinalIgnoreCase))) continue;
                    Late.Set(command, "Bindings", bindings.Concat(new object[] { binding }).ToArray());
                    changed++;
                    Log.Write($"Shortcuts: added {binding} to {name}");
                }
                catch (Exception ex)
                {
                    Log.Write($"Shortcuts: could not add {binding} to {name}: {ex.Message}");
                }
            }
            Log.Write($"Shortcuts: SSMS 17-style shortcuts applied to {install} ({changed} commands changed, {count} looked at, {watch.ElapsedMilliseconds} ms)");
            QuillHost.SetStatus("Quill set your shortcuts: Alt+R results pane, Ctrl+Shift+N new query, Ctrl+R left to Vim");

            pending.RemoveAll(l => string.Equals(l.TrimEnd('\\'), install, StringComparison.OrdinalIgnoreCase));
            if (pending.Count == 0) File.Delete(request);
            else File.WriteAllLines(request, pending);
        }

        private static bool Drop(string command, string binding, HashSet<string> taken)
        {
            string keys = Keys(binding);
            if (keys == "CTRL+R" || keys.StartsWith("CTRL+R,", StringComparison.Ordinal)) return true;
            if (taken.Contains(keys) && !Assign.Any(a => a.Command == command && Keys(a.Binding) == keys)) return true;
            return Remove.Any(r => string.Equals(r.Command, command, StringComparison.OrdinalIgnoreCase) && Keys(r.Keys) == keys);
        }

        /// <summary>"Text Editor::Ctrl+R, Ctrl+W" -> "CTRL+R,CTRL+W".</summary>
        private static string Keys(string binding)
        {
            int scope = binding.IndexOf("::", StringComparison.Ordinal);
            return Normalize(scope >= 0 ? binding.Substring(scope + 2) : binding);
        }

        private static string Normalize(string s) => s.Replace(" ", "").ToUpperInvariant();

        /// <summary>The SSMS install this runs in: the folder of Ssms.exe.</summary>
        private static string InstallKey()
        {
            using (var p = Process.GetCurrentProcess())
                return Path.GetDirectoryName(p.MainModule.FileName).TrimEnd('\\');
        }
    }
}
