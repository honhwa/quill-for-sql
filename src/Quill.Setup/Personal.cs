using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Quill.Setup
{
    internal enum VimrcState { Missing, Same, Different }

    /// <summary>
    /// The personal extras that tools\collect-personal.ps1 gathered when this Setup was built: VsVim, the vimrc,
    /// SSMS 21+ settings.json and the fonts it names. Each is optional; Setup only offers what is there.
    /// </summary>
    internal static class Personal
    {
        public static string About => Payload.ReadPersonalText("about.txt")?.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

        public static string VsVimFile => Payload.PersonalFiles.FirstOrDefault(f => f.StartsWith("vsvim/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".vsix", StringComparison.OrdinalIgnoreCase));

        /// <summary>"2.11.163" from "vsvim/VsVim-2.11.163.vsix".</summary>
        public static string VsVimVersion
        {
            get
            {
                var m = VsVimFile != null ? Regex.Match(VsVimFile, @"(\d+(\.\d+)+)\.vsix$", RegexOptions.IgnoreCase) : Match.Empty;
                return m.Success ? m.Groups[1].Value : null;
            }
        }

        public static string VimrcFile => Payload.PersonalFiles.FirstOrDefault(f => f.StartsWith("vimrc/", StringComparison.OrdinalIgnoreCase));

        public static string VimrcName => VimrcFile?.Substring("vimrc/".Length);

        public static string VimrcTarget => VimrcName == null ? null : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), VimrcName);

        public static VimrcState VimrcStateHere
        {
            get
            {
                string target = VimrcTarget;
                if (target == null || !File.Exists(target)) return VimrcState.Missing;
                return File.ReadAllBytes(target).SequenceEqual(Payload.ReadPersonal(VimrcFile)) ? VimrcState.Same : VimrcState.Different;
            }
        }

        // ---------------------------------------------------------------- Quill formatting profiles

        /// <summary>Profiles from %APPDATA%\Quill\profiles ("quill/profiles/Work.json"), the built-in Default excluded.</summary>
        public static List<string> ProfileFiles => Payload.PersonalFiles
            .Where(f => f.StartsWith("quill/profiles/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .ToList();

        public static List<string> ProfileNames => ProfileFiles.Select(Path.GetFileNameWithoutExtension).ToList();

        /// <summary>The profile that was active where this was collected, when it is one of <see cref="ProfileFiles"/>.</summary>
        public static string ActiveProfile
        {
            get
            {
                string name = Payload.ReadPersonalText("quill/active-profile.txt")?.Trim();
                return !string.IsNullOrEmpty(name) && ProfileNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? name : null;
            }
        }

        public static string ProfilesFolder => Path.Combine(Installer.SettingsFolder, "profiles");

        /// <summary>The bundled snippets.json (personal build only), or null.</summary>
        public static string SnippetsFile => Payload.PersonalFiles.FirstOrDefault(f => string.Equals(f, "quill/snippets.json", StringComparison.OrdinalIgnoreCase));

        public static int SnippetCount => SnippetsFile == null ? 0 : Regex.Matches(Payload.ReadPersonalText(SnippetsFile) ?? "", @"""shortcut""\s*:").Count;

        public static string SnippetsTarget => Path.Combine(Installer.SettingsFolder, "snippets.json");

        public static VimrcState SnippetsStateHere
        {
            get
            {
                if (SnippetsFile == null || !File.Exists(SnippetsTarget)) return VimrcState.Missing;
                return File.ReadAllBytes(SnippetsTarget).SequenceEqual(Payload.ReadPersonal(SnippetsFile)) ? VimrcState.Same : VimrcState.Different;
            }
        }

        public static string QuillSettingsFile => Path.Combine(Installer.SettingsFolder, "settings.json");

        /// <summary>Missing when any profile is not here yet, Different when one here differs, otherwise Same.</summary>
        public static VimrcState ProfilesStateHere
        {
            get
            {
                var state = VimrcState.Same;
                foreach (var f in ProfileFiles)
                {
                    string target = Path.Combine(ProfilesFolder, Path.GetFileName(f));
                    if (!File.Exists(target)) return VimrcState.Missing;
                    if (!File.ReadAllBytes(target).SequenceEqual(Payload.ReadPersonal(f))) state = VimrcState.Different;
                }
                return state;
            }
        }

        /// <summary>The active profile in this account's Quill settings ("Default" when none is set).</summary>
        public static string ActiveProfileHere
        {
            get
            {
                try
                {
                    if (!File.Exists(QuillSettingsFile)) return "Default";
                    var m = ActiveProfileKey.Match(File.ReadAllText(QuillSettingsFile));
                    return m.Success ? Regex.Unescape(m.Groups[2].Value) : "Default";
                }
                catch (IOException)
                {
                    return "Default";
                }
            }
        }

        /// <summary>"activeProfile": "Work" in Quill's settings.json (the only key by that name).</summary>
        public static readonly Regex ActiveProfileKey = new Regex(@"(""activeProfile""\s*:\s*"")((?:[^""\\]|\\.)*)("")");

        public static string SsmsSettingsText => Payload.ReadPersonalText("ssms/settings.json");

        /// <summary>The bundled settings, split into the look (theme, fonts and colors) and everything else.</summary>
        public static List<KeyValuePair<string, object>> SsmsSettings(bool look)
        {
            string text = SsmsSettingsText;
            if (text == null) return new List<KeyValuePair<string, object>>();
            return SettingsJson.Parse(text).Where(kv => IsLook(kv.Key) == look).ToList();
        }

        public static bool IsLook(string key) =>
            key.StartsWith("environment.visualExperience.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("environment.fontsAndColors.", StringComparison.OrdinalIgnoreCase);

        /// <summary>Short description of the look, e.g. "cool-slate theme, Hack Nerd Font Mono 13 in the editor".</summary>
        public static string LookSummary
        {
            get
            {
                var look = SsmsSettings(look: true).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                var parts = new List<string>();
                if (look.TryGetValue("environment.visualExperience.colorTheme", out var theme)) parts.Add(theme + " theme");
                if (look.TryGetValue("environment.fontsAndColors.textEditor.font", out var font))
                    parts.Add($"{font}{(look.TryGetValue("environment.fontsAndColors.textEditor.fontSize", out var size) ? " " + size : "")} in the editor");
                if (look.TryGetValue("environment.fontsAndColors.gridSqlResults.font", out var grid))
                    parts.Add($"{grid}{(look.TryGetValue("environment.fontsAndColors.gridSqlResults.fontSize", out var gsize) ? " " + gsize : "")} in the results grid");
                if (look.Keys.Any(k => k.EndsWith("ground", StringComparison.OrdinalIgnoreCase))) parts.Add("your colors");
                return string.Join(", ", parts);
            }
        }

        /// <summary>The bundled fonts: registry name ("Name (TrueType)") and file name.</summary>
        public static List<(string Name, string File)> Fonts
        {
            get
            {
                var list = new List<(string, string)>();
                string map = Payload.ReadPersonalText("fonts/fonts.txt");
                if (map == null) return list;
                foreach (var line in map.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split('\t');
                    if (parts.Length == 2 && Payload.ReadPersonal("fonts/" + parts[1]) != null) list.Add((parts[0], parts[1]));
                }
                return list;
            }
        }

        public static bool FontInstalled(string name, string file)
        {
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                using (var key = hive.OpenSubKey(FontsKey))
                    if (key?.GetValue(name) != null) return true;
            }
            return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file));
        }

        public const string FontsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
    }

    /// <summary>Applies the personal extras. Every method logs what it did and throws on failure.</summary>
    internal sealed class PersonalInstaller
    {
        private readonly Action<string> _log;

        public PersonalInstaller(Action<string> log)
        {
            _log = log ?? (_ => { });
        }

        // ---------------------------------------------------------------- VsVim

        /// <summary>Installs VsVim for this user into one SSMS 21+ with the Visual Studio installer's VSIXInstaller.</summary>
        public void InstallVsVim(SsmsTarget t)
        {
            string bundled = Personal.VsVimVersion;
            string installed = t.VsVimVersion;
            if (installed != null && bundled != null && CompareVersions(installed, bundled) >= 0)
            {
                _log($"{t.Title}: VsVim {installed} is already installed");
                return;
            }
            if (t.UserFolder == null || t.InstanceId == null)
                throw new InvalidOperationException($"{t.Title}: could not tell its Visual Studio instance, so VsVim cannot be installed");

            string exe = VsixInstaller(t);
            string vsix = Payload.ExtractPersonal(Personal.VsVimFile);
            string logName = "QuillSetup-VsVim.log";
            _log($"{t.Title}: installing VsVim {bundled} (VSIXInstaller, up to a few minutes)...");
            try
            {
                // Per user: the extension lands in this account's %LocalAppData%\Microsoft\SSMS\<ver>_<id>\Extensions.
                string output = Run.Capture(exe, $"/quiet /instanceIds:{t.InstanceId} /logFile:{logName} \"{vsix}\"", 600000, out int exit);
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) _log("  " + line.Trim());
                if (exit == 1001)
                {
                    _log("  VSIXInstaller says it is already installed");
                    return;
                }
                if (exit != 0)
                {
                    string why = exit == 212 ? " (SSMS is open)" : "";
                    throw new InvalidOperationException($"VSIXInstaller exited with code {exit}{why}; its log is {Path.Combine(Path.GetTempPath(), logName)}");
                }
                _log($"  done; VsVim {t.VsVimVersion ?? bundled} is installed");
            }
            finally
            {
                try { File.Delete(vsix); } catch (Exception) { }
            }
        }

        private static string VsixInstaller(SsmsTarget t)
        {
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            foreach (var candidate in new[]
            {
                Path.Combine(pf86, @"Microsoft Visual Studio\Installer\resources\app\ServiceHub\Services\Microsoft.VisualStudio.Setup.Service\VSIXInstaller.exe"),
                Path.Combine(t.Ide, "VSIXInstaller.exe"),
            })
            {
                if (File.Exists(candidate)) return candidate;
            }
            throw new FileNotFoundException("VSIXInstaller.exe was not found (Visual Studio Installer or the SSMS folder)");
        }

        private static int CompareVersions(string a, string b)
        {
            Version.TryParse(a, out var va);
            Version.TryParse(b, out var vb);
            return (va ?? new Version(0, 0)).CompareTo(vb ?? new Version(0, 0));
        }

        // ---------------------------------------------------------------- vimrc

        /// <summary>Writes the vimrc to the user profile. A different one already there is kept as name.before-quill.</summary>
        public void WriteVimrc()
        {
            string target = Personal.VimrcTarget;
            var bytes = Payload.ReadPersonal(Personal.VimrcFile);
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(target).SequenceEqual(bytes))
                {
                    _log($"{target} is already the same");
                    return;
                }
                string backup = target + ".before-quill";
                if (File.Exists(backup)) backup = target + ".before-quill-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Copy(target, backup);
                _log($"Saved the previous {Path.GetFileName(target)} as {Path.GetFileName(backup)}");
            }
            File.WriteAllBytes(target, bytes);
            _log($"Wrote {target}");
        }

        // ---------------------------------------------------------------- Quill formatting profiles

        /// <summary>
        /// Writes the bundled profiles to %APPDATA%\Quill\profiles (a different one already there is kept as
        /// name.json.before-quill) and makes the bundled active profile the active one here.
        /// </summary>
        public void WriteProfiles()
        {
            Directory.CreateDirectory(Personal.ProfilesFolder);
            foreach (var f in Personal.ProfileFiles)
            {
                string target = Path.Combine(Personal.ProfilesFolder, Path.GetFileName(f));
                var bytes = Payload.ReadPersonal(f);
                if (File.Exists(target))
                {
                    if (File.ReadAllBytes(target).SequenceEqual(bytes))
                    {
                        _log($"{target} is already the same");
                        continue;
                    }
                    string backup = target + ".before-quill";
                    if (File.Exists(backup)) backup = target + ".before-quill-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    File.Copy(target, backup);
                    _log($"Saved the previous {Path.GetFileName(target)} as {Path.GetFileName(backup)}");
                }
                File.WriteAllBytes(target, bytes);
                _log($"Wrote {target}");
            }

            string active = Personal.ActiveProfile;
            if (active == null || string.Equals(Personal.ActiveProfileHere, active, StringComparison.OrdinalIgnoreCase)) return;
            string file = Personal.QuillSettingsFile;
            string quoted = active.Replace("\\", "\\\\").Replace("\"", "\\\"");
            if (File.Exists(file))
            {
                string text = File.ReadAllText(file);
                if (!Personal.ActiveProfileKey.IsMatch(text))
                {
                    _log($"No activeProfile in {file}: pick {active} under Formatting in Quill's settings");
                    return;
                }
                File.Copy(file, file + ".before-quill-profile", true);
                File.WriteAllText(file, Personal.ActiveProfileKey.Replace(text, m => m.Groups[1].Value + quoted + m.Groups[3].Value, 1), new UTF8Encoding(false));
            }
            else
            {
                File.WriteAllText(file, "{\n  \"formatting\": {\n    \"activeProfile\": \"" + quoted + "\"\n  }\n}\n", new UTF8Encoding(false));
            }
            _log($"{active} is the active formatting profile");
        }

        // ---------------------------------------------------------------- snippets

        /// <summary>Writes the bundled snippets.json to %APPDATA%\Quill (a different one is kept as snippets.json.before-quill).</summary>
        public void WriteSnippets()
        {
            string target = Personal.SnippetsTarget;
            var bytes = Payload.ReadPersonal(Personal.SnippetsFile);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(target).SequenceEqual(bytes))
                {
                    _log($"{target} is already the same");
                    return;
                }
                string backup = target + ".before-quill";
                if (File.Exists(backup)) backup = target + ".before-quill-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Copy(target, backup);
                _log($"Saved the previous snippets.json as {Path.GetFileName(backup)}");
            }
            File.WriteAllBytes(target, bytes);
            _log($"Wrote {target}");
        }

        // ---------------------------------------------------------------- shortcuts

        /// <summary>
        /// Asks Quill to set the SSMS 17-style shortcuts in this SSMS the next time it starts (see
        /// Quill.Ssms SsmsShortcuts): DTE changes them one command at a time, which only works inside SSMS.
        /// </summary>
        public void RequestShortcuts(SsmsTarget t)
        {
            string file = Path.Combine(Installer.SettingsFolder, "ssms-shortcuts-pending.txt");
            Directory.CreateDirectory(Installer.SettingsFolder);
            var lines = File.Exists(file) ? File.ReadAllLines(file).Where(l => l.Trim().Length > 0).ToList() : new List<string>();
            // Asked again: a fresh line (Quill notes failed tries as "folder|tries" and gives up after a few).
            lines.RemoveAll(l => string.Equals(l.Split('|')[0].Trim().TrimEnd('\\'), t.Ide.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            lines.Add(t.Ide);
            File.WriteAllLines(file, lines);
            _log($"{t.Title}: Quill sets your shortcuts the next time it starts");
        }

        // ---------------------------------------------------------------- SSMS settings.json

        /// <summary>
        /// Merges the bundled settings into this SSMS's settings.json: the look (theme, fonts and colors), the
        /// other options, or both. Only those keys change; the rest of the file stays. The first time, the file
        /// is saved as settings.json.before-quill. False when SSMS was never started on this account (no folder
        /// yet), so it has no settings to merge into.
        /// </summary>
        public bool ApplySsmsSettings(SsmsTarget t, bool look, bool other)
        {
            string folder = t.UserFolder;
            if (folder == null || !Directory.Exists(folder))
            {
                _log($"{t.Title}: not started on this account yet, so its settings were left alone. Start it once, close it, and run Setup again.");
                return false;
            }
            var ours = new List<KeyValuePair<string, object>>();
            if (look) ours.AddRange(Personal.SsmsSettings(look: true));
            if (other) ours.AddRange(Personal.SsmsSettings(look: false));

            string path = Path.Combine(folder, "settings.json");
            var theirs = File.Exists(path) ? SettingsJson.Parse(File.ReadAllText(path)) : new List<KeyValuePair<string, object>>();
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            int changed = 0;
            foreach (var kv in ours)
            {
                object value = kv.Value is string s ? ToThisProfile(s, profile) : kv.Value;
                int i = theirs.FindIndex(x => string.Equals(x.Key, kv.Key, StringComparison.Ordinal));
                if (i >= 0)
                {
                    if (SettingsJson.Value(theirs[i].Value) == SettingsJson.Value(value)) continue;
                    theirs[i] = new KeyValuePair<string, object>(kv.Key, value);
                }
                else theirs.Add(new KeyValuePair<string, object>(kv.Key, value));
                changed++;
            }
            if (changed == 0)
            {
                _log($"{t.Title}: settings already match");
                return true;
            }
            string backup = path + ".before-quill";
            if (File.Exists(path) && !File.Exists(backup))
            {
                File.Copy(path, backup);
                _log($"  saved the previous settings as {backup}");
            }
            File.WriteAllText(path, SettingsJson.Write(theirs), new UTF8Encoding(false));
            _log($"{t.Title}: set {changed} setting{(changed == 1 ? "" : "s")} in {path}");
            return true;
        }

        /// <summary>A path in someone's profile (C:\Users\name\...) moved to this account's profile.</summary>
        private static string ToThisProfile(string value, string profile)
        {
            var m = Regex.Match(value, @"^[A-Za-z]:\\Users\\[^\\]+(?=\\|$)");
            return m.Success ? profile + value.Substring(m.Length) : value;
        }

        // ---------------------------------------------------------------- fonts

        /// <summary>Installs the bundled fonts that this computer does not have, for every account.</summary>
        public void InstallFonts()
        {
            string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            bool any = false;
            foreach (var (name, file) in Personal.Fonts)
            {
                if (Personal.FontInstalled(name, file))
                {
                    _log($"Font {file}: already installed");
                    continue;
                }
                string path = Path.Combine(fonts, file);
                File.WriteAllBytes(path, Payload.ReadPersonal("fonts/" + file));
                using (var key = Registry.LocalMachine.CreateSubKey(Personal.FontsKey))
                    key.SetValue(name, file);
                AddFontResource(path);
                any = true;
                _log($"Font {file}: installed");
            }
            if (any) SendMessageTimeout(new IntPtr(0xFFFF), 0x001D /* WM_FONTCHANGE */, IntPtr.Zero, IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, 1000, out _);
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern int AddFontResource(string file);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    }

    /// <summary>
    /// SSMS's settings.json: a "/* Visual Studio Settings File */" comment, then one flat JSON object. Read with
    /// comments and trailing commas allowed; written back the way SSMS writes it (two-space indent, CRLF, no
    /// final newline), keys in their original order.
    /// </summary>
    internal static class SettingsJson
    {
        private const string Header = "/* Visual Studio Settings File */";

        public static List<KeyValuePair<string, object>> Parse(string text)
        {
            string json = StripComments(text);
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            if (!(serializer.DeserializeObject(json) is IDictionary<string, object> dict))
                throw new InvalidDataException("settings.json is not a JSON object");
            // JavaScriptSerializer keeps the file's order (a Dictionary that only ever had additions).
            return dict.ToList();
        }

        public static string Write(List<KeyValuePair<string, object>> settings)
        {
            var sb = new StringBuilder();
            sb.Append(Header).Append("\r\n{\r\n");
            for (int i = 0; i < settings.Count; i++)
            {
                sb.Append("  ").Append(Value(settings[i].Key)).Append(": ").Append(Value(settings[i].Value));
                sb.Append(i < settings.Count - 1 ? ",\r\n" : "\r\n");
            }
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>One JSON value.</summary>
        public static string Value(object v)
        {
            switch (v)
            {
                case null: return "null";
                case string s: return Quote(s);
                case bool b: return b ? "true" : "false";
                case int _:
                case long _:
                case decimal _:
                case double _:
                case float _:
                    return Convert.ToString(v, CultureInfo.InvariantCulture);
                case IDictionary<string, object> obj:
                    return "{ " + string.Join(", ", obj.Select(kv => Quote(kv.Key) + ": " + Value(kv.Value))) + " }";
                case IEnumerable list:
                    return "[" + string.Join(", ", list.Cast<object>().Select(Value)) + "]";
                default:
                    return Quote(Convert.ToString(v, CultureInfo.InvariantCulture));
            }
        }

        private static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        /// <summary>Drops // and /* */ comments and trailing commas outside strings.</summary>
        private static string StripComments(string text)
        {
            var sb = new StringBuilder(text.Length);
            bool inString = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < text.Length) sb.Append(text[++i]);
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; sb.Append(c); continue; }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? text.Length : end + 1;
                    continue;
                }
                if (c == '}' || c == ']')
                {
                    // A trailing comma before the closing bracket.
                    int j = sb.Length - 1;
                    while (j >= 0 && char.IsWhiteSpace(sb[j])) j--;
                    if (j >= 0 && sb[j] == ',') sb.Remove(j, 1);
                }
                sb.Append(c);
            }
            return sb.ToString().TrimStart('\uFEFF');
        }
    }
}
