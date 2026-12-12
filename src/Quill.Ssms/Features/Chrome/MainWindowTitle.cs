using System;
using System.Windows;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// The SSMS main window title. The shell's main window style binds Window.Title to its data source's
    /// "Caption" (EnvDTE's MainWindow.Caption cannot be set), so Quill sets a local value, which wins over the
    /// style binding, and clears it to hand the title back to the shell. The application name the shell puts
    /// at the end ("... - Microsoft SQL Server Management Studio") is kept.
    /// </summary>
    internal static class MainWindowTitle
    {
        private static string _appName;
        private static bool _overridden;

        public static void Apply(string caption)
        {
            var window = Application.Current?.MainWindow;
            if (window == null) return;
            if (!_overridden) _appName = AppName(window.Title) ?? _appName;
            string title = string.IsNullOrEmpty(_appName) ? caption : caption + " - " + _appName;
            if (!string.Equals(window.Title, title, StringComparison.Ordinal)) window.Title = title;
            _overridden = true;
        }

        /// <summary>Gives the title back to the shell (its style binding takes over again).</summary>
        public static void Restore()
        {
            if (!_overridden) return;
            _overridden = false;
            Application.Current?.MainWindow?.ClearValue(Window.TitleProperty);
        }

        /// <summary>"a - b - Microsoft SQL Server Management Studio" -> "Microsoft SQL Server Management Studio".</summary>
        internal static string AppName(string shellTitle)
        {
            if (string.IsNullOrWhiteSpace(shellTitle)) return null;
            int at = shellTitle.LastIndexOf(" - ", StringComparison.Ordinal);
            return (at >= 0 ? shellTitle.Substring(at + 3) : shellTitle).Trim();
        }
    }
}
