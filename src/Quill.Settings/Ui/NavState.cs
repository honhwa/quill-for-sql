using System;
using System.IO;
using Microsoft.Win32;

namespace Quill.Settings.Ui
{
    /// <summary>
    /// How the window's section list was left, kept in %LocalAppData%\Quill\settings-window.txt (not the
    /// registry: Quill writes none). Earlier builds kept it in HKCU\Software\Quill\SettingsWindow; that value
    /// is read once and the key removed.
    /// </summary>
    internal static class NavState
    {
        private const string OldKey = @"Software\Quill";
        /// <summary>An earlier build's line: Formatting was folded.</summary>
        private const string OldCollapsed = "formattingCollapsed";
        private static System.Collections.Generic.Dictionary<string, bool> _cache;

        private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "settings-window.txt");

        /// <summary>Whether an entry with entries under it (Formatting, a group) was left unfolded; the default when never folded or unfolded.</summary>
        public static bool IsExpanded(string key, bool otherwise)
        {
            return Load().TryGetValue(key, out bool expanded) ? expanded : otherwise;
        }

        /// <summary>The entry was folded or unfolded before (its state is kept).</summary>
        public static bool Known(string key) => Load().ContainsKey(key);

        public static void SetExpanded(string key, bool expanded)
        {
            var state = Load();
            if (state.TryGetValue(key, out bool was) && was == expanded) return;
            state[key] = expanded;
            if (Detached) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var lines = new System.Text.StringBuilder();
                foreach (var pair in state) lines.Append(pair.Value ? "expanded:" : "collapsed:").Append(pair.Key).Append("\r\n");
                File.WriteAllText(FilePath, lines.ToString());
            }
            catch (Exception)
            {
                // Not remembered; the list still folds.
            }
        }

        /// <summary>Neither read nor written (--screenshot): the list opens as it does the first time.</summary>
        public static bool Detached { get; set; }

        private static System.Collections.Generic.Dictionary<string, bool> Load()
        {
            if (_cache != null) return _cache;
            _cache = new System.Collections.Generic.Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (Detached) return _cache;
            try
            {
                if (!File.Exists(FilePath))
                {
                    if (FromRegistry()) _cache["Formatting"] = false;
                    return _cache;
                }
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line == OldCollapsed) _cache["Formatting"] = false;
                    else if (line.StartsWith("expanded:", StringComparison.Ordinal)) _cache[line.Substring(9)] = true;
                    else if (line.StartsWith("collapsed:", StringComparison.Ordinal)) _cache[line.Substring(10)] = false;
                }
            }
            catch (Exception)
            {
                // Read as never folded.
            }
            return _cache;
        }

        /// <summary>The value an earlier build left in the registry, moved to the file; the key goes.</summary>
        private static bool FromRegistry()
        {
            bool collapsed;
            using (var key = Registry.CurrentUser.OpenSubKey(OldKey + @"\SettingsWindow"))
            {
                if (key == null) return false;
                collapsed = key.GetValue("FormattingCollapsed") is int v && v != 0;
            }
            Registry.CurrentUser.DeleteSubKeyTree(OldKey, false);
            if (collapsed) SetExpanded("Formatting", false);
            return collapsed;
        }
    }
}
