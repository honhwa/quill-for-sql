using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features
{
    /// <summary>
    /// Vim keys and SSMS 17 shortcuts, applied once to an SSMS install when Quill Setup asked for it (its box
    /// writes the install's Ssms.exe folder into <see cref="RequestFile"/>). The aim is the editor ViEmu gave
    /// SSMS 17, for VsVim in SSMS 21+:
    /// - VsVim only removes conflicting bindings in the Global and Text Editor scopes, but SSMS binds
    ///   Ctrl+E, D, T, R, U in the "SQL Query Editor" scope, which wins in a query window. Those go, along with
    ///   the Global / Text Editor bindings on the other Ctrl keys ViEmu had (B, F, I, P, T, Y, ], Ctrl+R and
    ///   Ctrl+[ chords). The Global / Text Editor keys VsVim takes itself (Ctrl+D, U, O, W, A, X) are left to
    ///   VsVim's own prompt: it records what it removed, falls back to SSMS's command where Vim does not use
    ///   the key, and can restore them.
    ///   Execute stays on F5 and Alt+X.
    /// - Alt+R toggles the results pane, Alt+D moves to the database list, Ctrl+Shift+N also opens a new query.
    /// - Ctrl+Shift+L (lowercase) and Ctrl+K, Ctrl+S (surround with) go, as in SSMS 17.
    /// Bindings change one command at a time through DTE, so every other shortcut stays (importing a whole
    /// .vssettings file would replace them all). The database list command has no name and DTE cannot rebind
    /// it, so that one goes through a keyboard settings import made from an export of the current shortcuts.
    /// The export is read once SSMS (and a virus scanner) let go of it; the request stays until the database
    /// list has really moved, so a failed try is tried again on the next start (three times at most, unless
    /// Setup asks again).
    /// Ctrl+C, V, N and Q keep their SSMS meaning: they also work outside the editor (no visual block needed).
    /// </summary>
    internal static class SsmsShortcuts
    {
        public const string RequestFile = "ssms-shortcuts-pending.txt";

        private const string QueryEditor = "SQL Query Editor";

        /// <summary>Scopes the general rules touch; other designers (Query Designer's Ctrl+R) keep their keys.</summary>
        private static readonly string[] EditorScopes = { "Global", "Text Editor", QueryEditor };

        /// <summary>Exact bindings to remove.</summary>
        private static readonly (string Command, string Binding)[] RemoveExact =
        {
            ("Query.Execute", "SQL Query Editor::Ctrl+E"),
            ("Query.ResultstoGrid", "SQL Query Editor::Ctrl+D"),
            ("Query.ResultstoText", "SQL Query Editor::Ctrl+T"),
            ("Query.IntelliSenseEnabled", "SQL Query Editor::Ctrl+B, Ctrl+I"),
            ("Build.BuildSelection", "Global::Ctrl+B"),
            ("Edit.Find", "Global::Ctrl+F"),
            ("Edit.IncrementalSearch", "Text Editor::Ctrl+I"),
            ("Edit.NavigateTo", "Global::Ctrl+P"),
            ("Edit.NavigateTo", "Global::Ctrl+T"),
            ("Edit.CharTranspose", "Text Editor::Ctrl+T"),
            ("Edit.Redo", "Global::Ctrl+Y"),
            ("Edit.GotoBrace", "Text Editor::Ctrl+]"),
        };

        /// <summary>Keys taken off one command in any scope.</summary>
        private static readonly (string Command, string Keys)[] RemoveFrom =
        {
            ("Edit.MakeLowercase", "Ctrl+Shift+L"),
            ("Edit.SurroundWith", "Ctrl+K, Ctrl+S"),
        };

        /// <summary>First keys freed from every command in <see cref="EditorScopes"/>, alone or starting a chord.</summary>
        private static readonly string[] FreeEverywhere = { "Ctrl+R", "Ctrl+[" };

        private static readonly (string Command, string Binding)[] Assign =
        {
            ("Window.ShowResultsPane", "Global::Alt+R"),
            ("File.NewQuery", "Global::Ctrl+Shift+N"),
        };

        /// <summary>"Move to the Available Databases list" (SQLEditors), unnamed: Ctrl+U becomes Alt+D.</summary>
        private const string DatabaseListGuid = "{52692960-56BC-4989-B5D3-94C47A513E8D}";
        private const int DatabaseListId = 4;

        /// <summary>Tries at the database list before the request is dropped (a line "folder|tries" counts them).</summary>
        private const int MaxTries = 3;

        private static string RequestPath => Path.Combine(QuillHost.Store.Directory, RequestFile);

        public static void Run()
        {
            string request = RequestPath;
            if (!File.Exists(request)) return;
            string install = InstallKey();
            var pending = File.ReadAllLines(request).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (!pending.Any(l => IsFor(l, install))) return;

            var dte = Dte.Get();
            if (dte == null)
            {
                Log.Write("Shortcuts: DTE not available; trying again on the next start");
                return;
            }
            var watch = Stopwatch.StartNew();
            var commands = Late.Get(dte, "Commands");
            int count = Convert.ToInt32(Late.Get(commands, "Count"));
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
                // DTE wants plain strings; COM hands them back as such.
                var kept = bindings.Where(b => !(b is string s) || !Drop(name, s)).ToArray();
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
                    if (bindings.OfType<string>().Any(b => Same(b, binding))) continue;
                    Late.Set(command, "Bindings", bindings.Concat(new object[] { binding }).ToArray());
                    changed++;
                    Log.Write($"Shortcuts: added {binding} to {name}");
                }
                catch (Exception ex)
                {
                    Log.Write($"Shortcuts: could not add {binding} to {name}: {ex.Message}");
                }
            }
            Log.Write($"Shortcuts: applied to {install} ({changed} commands changed, {count} looked at, {watch.ElapsedMilliseconds} ms)");
            try
            {
                if (!DatabaseListNeedsMove(commands, out var before))
                {
                    Finish(install, true);
                    return;
                }
                string export = Export(dte);
                WhenReadable(export, text =>
                {
                    bool moved = false;
                    try
                    {
                        moved = text != null && MoveDatabaseList(dte, commands, text, export, before);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Shortcuts: database list Ctrl+U to Alt+D", ex);
                    }
                    Finish(install, moved);
                });
            }
            catch (Exception ex)
            {
                Log.Error("Shortcuts: database list Ctrl+U to Alt+D", ex);
                Finish(install, false);
            }
        }

        /// <summary>
        /// Done with this install's request: it leaves the request file, unless the database list still has Ctrl+U,
        /// which is tried again on the next start (the other changes are made already and stay as they are).
        /// </summary>
        private static void Finish(string install, bool databaseListMoved)
        {
            try
            {
                string request = RequestPath;
                var pending = File.Exists(request) ? File.ReadAllLines(request).Select(l => l.Trim()).Where(l => l.Length > 0).ToList() : new List<string>();
                int tries = pending.Where(l => IsFor(l, install)).Select(Tries).DefaultIfEmpty(0).Max() + 1;
                pending.RemoveAll(l => IsFor(l, install));
                bool again = !databaseListMoved && tries < MaxTries;
                if (again) pending.Add(install + "|" + tries);
                if (pending.Count == 0) File.Delete(request);
                else File.WriteAllLines(request, pending);
                if (!databaseListMoved)
                    Log.Write(again ? $"Shortcuts: Ctrl+U is still the database list; trying again when SSMS next starts (try {tries} of {MaxTries})"
                                    : "Shortcuts: Ctrl+U is still the database list; gave up after " + MaxTries + " tries");
            }
            catch (Exception ex)
            {
                Log.Error("Shortcuts: updating the request", ex);
            }
            QuillHost.SetStatus(databaseListMoved
                ? "Quill gave the editor's Ctrl keys to Vim: F5 or Alt+X executes, Alt+R results pane, Alt+D databases, Ctrl+Shift+N new query"
                : "Quill gave the editor's Ctrl keys to Vim, except Ctrl+U (the database list): Quill tries that again when SSMS next starts");
        }

        /// <summary>A request line for <paramref name="install"/>: its folder, maybe with "|tries".</summary>
        private static bool IsFor(string line, string install) =>
            string.Equals(line.Split('|')[0].Trim().TrimEnd('\\'), install, StringComparison.OrdinalIgnoreCase);

        private static int Tries(string line)
        {
            var parts = line.Split('|');
            return parts.Length > 1 && int.TryParse(parts[1].Trim(), out int n) ? n : 0;
        }

        private static bool Drop(string command, string binding)
        {
            var (scope, keys) = Split(binding);
            if (RemoveExact.Any(r => string.Equals(r.Command, command, StringComparison.OrdinalIgnoreCase) && Same(r.Binding, binding))) return true;
            if (RemoveFrom.Any(r => string.Equals(r.Command, command, StringComparison.OrdinalIgnoreCase) && Normalize(r.Keys) == Normalize(keys))) return true;
            string first = Normalize(keys.Split(new[] { ", " }, StringSplitOptions.None)[0]);
            bool editorScope = EditorScopes.Any(s => string.Equals(s, scope, StringComparison.OrdinalIgnoreCase));
            if (editorScope && FreeEverywhere.Any(k => Normalize(k) == first)) return true;
            // A key assigned below is taken off whatever else has it in the editor scopes (Ctrl+Shift+N off File.NewProject).
            if (editorScope && Assign.Any(a => Normalize(Split(a.Binding).Keys) == Normalize(keys) && !string.Equals(a.Command, command, StringComparison.OrdinalIgnoreCase))) return true;
            return false;
        }

        /// <summary>The database list command (its bindings in <paramref name="now"/>) is still on Ctrl+U in the query editor, or not on Alt+D yet.</summary>
        private static bool DatabaseListNeedsMove(object commands, out List<string> now)
        {
            now = Bindings(commands);
            return now.Any(b => Same(b, QueryEditor + "::Ctrl+U")) || !now.Any(b => Same(b, QueryEditor + "::Alt+D"));
        }

        private static List<string> Bindings(object commands) =>
            ((Late.Get(Late.Call(commands, "Item", DatabaseListGuid, DatabaseListId), "Bindings") as object[]) ?? new object[0]).OfType<string>().ToList();

        /// <summary>Exports the current settings to a new file in %TEMP%\quill-shortcuts (SSMS may still be writing it on return).</summary>
        private static string Export(object dte)
        {
            string temp = Path.Combine(Path.GetTempPath(), "quill-shortcuts");
            Directory.CreateDirectory(temp);
            foreach (var old in Directory.GetFiles(temp, "*.vssettings"))
            {
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > TimeSpan.FromHours(1)) File.Delete(old);
                }
                catch (Exception)
                {
                    // Still held: next time.
                }
            }
            string export = Path.Combine(temp, "export-" + Guid.NewGuid().ToString("N") + ".vssettings");
            Late.Call(dte, "ExecuteCommand", "Tools.ImportandExportSettings", $"/export:\"{export}\"");
            return export;
        }

        /// <summary>
        /// Hands <paramref name="path"/>'s text to <paramref name="then"/> once it reads as whole XML, polling without
        /// holding up SSMS: SSMS may not have closed the export yet, and a virus scanner may be reading it. Null
        /// when that took more than 20 seconds.
        /// </summary>
        private static void WhenReadable(string path, Action<string> then)
        {
            var watch = Stopwatch.StartNew();
            string last = "";
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            void Try()
            {
                try
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                    {
                        string text = reader.ReadToEnd();
                        XDocument.Parse(text);
                        timer.Stop();
                        if (watch.ElapsedMilliseconds > 300) Log.Write($"Shortcuts: the settings export could be read after {watch.ElapsedMilliseconds} ms");
                        then(text);
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException)
                {
                    last = ex.Message;
                }
                if (watch.Elapsed > TimeSpan.FromSeconds(20))
                {
                    timer.Stop();
                    Log.Write("Shortcuts: could not read the settings export: " + last);
                    then(null);
                }
            }
            timer.Tick += (s, e) => Try();
            timer.Start();
        }

        /// <summary>
        /// Ctrl+U to Alt+D on the unnamed database list command. Setting its Bindings through DTE fails
        /// (E_FAIL), but a keyboard settings import works. An import replaces every keyboard customization,
        /// so it is made from <paramref name="exported"/>, the current ones (after the DTE changes above),
        /// with only this command changed. The first export is kept in Quill's backups folder. True when
        /// Ctrl+U is off the database list afterwards.
        /// </summary>
        private static bool MoveDatabaseList(object dte, object commands, string exported, string exportPath, List<string> before)
        {
            string backups = Path.Combine(QuillHost.Store.Directory, "backups");
            Directory.CreateDirectory(backups);
            string backup = Path.Combine(backups, "ssms-settings-before-vim-keys.vssettings");
            if (!File.Exists(backup)) File.WriteAllText(backup, exported);

            var doc = XDocument.Parse(exported);
            var root = doc.Root;
            foreach (var n in root.Elements().ToList())
            {
                if (n.Name.LocalName == "ToolsOptions") n.RemoveNodes();
                else if (n.Name.LocalName == "Category" && (string)n.Attribute("name") != "Environment_Group") n.Remove();
                else if (n.Name.LocalName == "Category")
                {
                    foreach (var sub in n.Elements().ToList())
                        if (!(sub.Name.LocalName == "Category" && (string)sub.Attribute("name") == "Environment_KeyBindings")) sub.Remove();
                }
            }
            var keyboard = doc.Descendants("Category").FirstOrDefault(c => (string)c.Attribute("name") == "Environment_KeyBindings")?.Element("KeyboardShortcuts");
            if (keyboard == null) throw new InvalidDataException("the settings export has no keyboard section");
            var user = keyboard.Element("UserShortcuts");
            if (user == null) keyboard.Add(user = new XElement("UserShortcuts"));
            string commandText = DatabaseListGuid + "," + DatabaseListId;
            user.Elements().Where(e => (string)e.Attribute("Command") == commandText).Remove();
            user.Add(new XElement("RemoveShortcut", new XAttribute("Command", commandText), new XAttribute("Scope", QueryEditor), "Ctrl+U"));
            user.Add(new XElement("Shortcut", new XAttribute("Command", commandText), new XAttribute("Scope", QueryEditor), "Alt+D"));
            string import = Path.Combine(Path.GetDirectoryName(exportPath), "keyboard-" + Guid.NewGuid().ToString("N") + ".vssettings");
            doc.Save(import);
            Late.Call(dte, "ExecuteCommand", "Tools.ImportandExportSettings", $"/import:\"{import}\"");
            foreach (var file in new[] { exportPath, import })
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception)
                {
                    // Temp files, cleared on a later run.
                }
            }
            bool moved = !DatabaseListNeedsMove(commands, out var after);
            Log.Write($"Shortcuts: database list is now {string.Join("; ", after)} (was {string.Join("; ", before)})");
            return moved;
        }

        /// <summary>"SQL Query Editor::Ctrl+B, Ctrl+I" -> ("SQL Query Editor", "Ctrl+B, Ctrl+I").</summary>
        private static (string Scope, string Keys) Split(string binding)
        {
            int i = binding.IndexOf("::", StringComparison.Ordinal);
            return i >= 0 ? (binding.Substring(0, i), binding.Substring(i + 2)) : ("", binding);
        }

        private static bool Same(string a, string b)
        {
            var (sa, ka) = Split(a);
            var (sb, kb) = Split(b);
            return string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase) && Normalize(ka) == Normalize(kb);
        }

        private static string Normalize(string keys) => keys.Replace(" ", "").ToUpperInvariant();

        /// <summary>The SSMS install this runs in: the folder of Ssms.exe.</summary>
        private static string InstallKey()
        {
            using (var p = Process.GetCurrentProcess())
                return Path.GetDirectoryName(p.MainModule.FileName).TrimEnd('\\');
        }
    }
}
