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
        private const string Collapsed = "formattingCollapsed";

        private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "settings-window.txt");

        /// <summary>Formatting's sections were folded away.</summary>
        public static bool FormattingCollapsed
        {
            get
            {
                try
                {
                    if (File.Exists(FilePath)) return File.ReadAllText(FilePath).IndexOf(Collapsed, StringComparison.Ordinal) >= 0;
                    return FromRegistry();
                }
                catch (Exception)
                {
                    return false;
                }
            }
            set
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.WriteAllText(FilePath, value ? Collapsed + "\r\n" : "");
                }
                catch (Exception)
                {
                    // Not remembered; the list still folds.
                }
            }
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
            FormattingCollapsed = collapsed;
            Registry.CurrentUser.DeleteSubKeyTree(OldKey, false);
            return collapsed;
        }
    }
}
