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
    ///   Ctrl+[ chords) and the ones given to VsVim on the machine this was set up from (D, U, O, W, A, X).
    ///   Execute stays on F5 and Alt+X.
    /// - Alt+R toggles the results pane, Alt+D moves to the database list, Ctrl+Shift+N also opens a new query.
    /// - Ctrl+Shift+L (lowercase) and Ctrl+K, Ctrl+S (surround with) go, as in SSMS 17.
    /// Bindings change one command at a time through DTE, so every other shortcut stays (importing a whole
    /// .vssettings file would replace them all). The database list command has no name and DTE cannot rebind
    /// it, so that one goes through a keyboard settings import made from an export of the current shortcuts.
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

        /// <summary>First keys given to VsVim in the Global and Text Editor scopes, as VsVim itself would.</summary>
        private static readonly string[] VimKeys = { "Ctrl+D", "Ctrl+U", "Ctrl+O", "Ctrl+W", "Ctrl+A", "Ctrl+X" };

        private static readonly (string Command, string Binding)[] Assign =
        {
            ("Window.ShowResultsPane", "Global::Alt+R"),
            ("File.NewQuery", "Global::Ctrl+Shift+N"),
        };

        /// <summary>"Move to the Available Databases list" (SQLEditors), unnamed: Ctrl+U becomes Alt+D.</summary>
        private const string DatabaseListGuid = "{52692960-56BC-4989-B5D3-94C47A513E8D}";
        private const int DatabaseListId = 4;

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
            try
            {
                if (MoveDatabaseList(dte, commands)) changed++;
            }
            catch (Exception ex)
            {
                Log.Error("Shortcuts: database list Ctrl+U to Alt+D", ex);
            }
            Log.Write($"Shortcuts: applied to {install} ({changed} commands changed, {count} looked at, {watch.ElapsedMilliseconds} ms)");
            QuillHost.SetStatus("Quill gave the editor's Ctrl keys to Vim: F5 or Alt+X executes, Alt+R results pane, Alt+D databases, Ctrl+Shift+N new query");

            pending.RemoveAll(l => string.Equals(l.TrimEnd('\\'), install, StringComparison.OrdinalIgnoreCase));
            if (pending.Count == 0) File.Delete(request);
            else File.WriteAllLines(request, pending);
        }

        private static bool Drop(string command, string binding)
        {
            var (scope, keys) = Split(binding);
            if (RemoveExact.Any(r => string.Equals(r.Command, command, StringComparison.OrdinalIgnoreCase) && Same(r.Binding, binding))) return true;
            if (RemoveFrom.Any(r => string.Equals(r.Command, command, StringComparison.OrdinalIgnoreCase) && Normalize(r.Keys) == Normalize(keys))) return true;
            string first = Normalize(keys.Split(new[] { ", " }, StringSplitOptions.None)[0]);
            bool editorScope = EditorScopes.Any(s => string.Equals(s, scope, StringComparison.OrdinalIgnoreCase));
            if (editorScope && FreeEverywhere.Any(k => Normalize(k) == first)) return true;
            bool vimScope = string.Equals(scope, "Global", StringComparison.OrdinalIgnoreCase) || string.Equals(scope, "Text Editor", StringComparison.OrdinalIgnoreCase);
            if (vimScope && VimKeys.Any(k => Normalize(k) == first)) return true;
            // A key assigned below is taken off whatever else has it in the editor scopes.
            if (editorScope && Assign.Any(a => Normalize(Split(a.Binding).Keys) == Normalize(keys) && !string.Equals(a.Command, command, StringComparison.OrdinalIgnoreCase))) return true;
            return false;
        }

        /// <summary>
        /// Ctrl+U to Alt+D on the unnamed database list command. Setting its Bindings through DTE fails
        /// (E_FAIL), but a keyboard settings import works. An import replaces every keyboard customization,
        /// so the current ones are exported first (after the DTE changes above), only this command is changed
        /// in the export, and that is imported. The first export is kept in Quill's backups folder.
        /// </summary>
        private static bool MoveDatabaseList(object dte, object commands)
        {
            var command = Late.Call(commands, "Item", DatabaseListGuid, DatabaseListId);
            var now = ((Late.Get(command, "Bindings") as object[]) ?? new object[0]).OfType<string>().ToList();
            string want = QueryEditor + "::Alt+D";
            if (now.Any(b => Same(b, want)) && !now.Any(b => Same(b, QueryEditor + "::Ctrl+U"))) return false;

            string temp = Path.Combine(Path.GetTempPath(), "quill-shortcuts");
            Directory.CreateDirectory(temp);
            string export = Path.Combine(temp, "export.vssettings");
            string import = Path.Combine(temp, "keyboard.vssettings");
            Late.Call(dte, "ExecuteCommand", "Tools.ImportandExportSettings", $"/export:\"{export}\"");
            string backups = Path.Combine(QuillHost.Store.Directory, "backups");
            Directory.CreateDirectory(backups);
            string backup = Path.Combine(backups, "ssms-settings-before-vim-keys.vssettings");
            if (!File.Exists(backup)) File.Copy(export, backup);

            var doc = XDocument.Load(export);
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
            doc.Save(import);
            Late.Call(dte, "ExecuteCommand", "Tools.ImportandExportSettings", $"/import:\"{import}\"");
            try
            {
                File.Delete(export);
                File.Delete(import);
            }
            catch (Exception)
            {
                // Temp files.
            }
            var after = ((Late.Get(Late.Call(commands, "Item", DatabaseListGuid, DatabaseListId), "Bindings") as object[]) ?? new object[0]).OfType<string>();
            Log.Write($"Shortcuts: database list is now {string.Join("; ", after)} (was {string.Join("; ", now)})");
            return true;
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
