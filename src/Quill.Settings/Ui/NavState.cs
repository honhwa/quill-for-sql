using System;
using Microsoft.Win32;

namespace Quill.Settings.Ui
{
    /// <summary>How the window's section list was left, kept in HKCU\Software\Quill\SettingsWindow.</summary>
    internal static class NavState
    {
        private const string Key = @"Software\Quill\SettingsWindow";

        /// <summary>Formatting's sections were folded away.</summary>
        public static bool FormattingCollapsed
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(Key))
                        return key?.GetValue("FormattingCollapsed") is int v && v != 0;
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
                    using (var key = Registry.CurrentUser.CreateSubKey(Key))
                        key?.SetValue("FormattingCollapsed", value ? 1 : 0, RegistryValueKind.DWord);
                }
                catch (Exception)
                {
                    // Not remembered; the list still folds.
                }
            }
        }
    }
}
