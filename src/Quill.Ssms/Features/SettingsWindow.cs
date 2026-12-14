using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;

namespace Quill.Ssms.Features
{
    /// <summary>
    /// Quill > Settings...: starts Quill Settings (QuillSettings.exe, in this extension's folder) on its Formatting
    /// page, with the query window's selection (or the whole query when nothing is selected) as the preview's SQL,
    /// and the editor's font and light or dark look. The window saves to the settings files QuillHost watches, so
    /// SSMS picks the changes up on its own. A second start hands its SQL to the window already open.
    /// </summary>
    internal static class SettingsWindow
    {
        /// <summary>cmdidSettingsWindow in Quill.vsct.</summary>
        public const uint CommandId = 0x0208;

        private const int MaxSampleChars = 2_000_000;

        public static void Open()
        {
            string dir = Path.GetDirectoryName(typeof(SettingsWindow).Assembly.Location) ?? "";
            string exe = Path.Combine(dir, "QuillSettings.exe");
            if (!File.Exists(exe))
            {
                QuillHost.SetStatus("Quill: QuillSettings.exe is missing from " + dir + " - reinstall Quill");
                return;
            }

            var args = new List<string> { "--page", "formatting", "--host", "SSMS", "--settings-dir", QuillHost.Store.Directory };
            var view = QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView;
            if (view != null)
            {
                try
                {
                    string sql = view.Selection.IsEmpty
                        ? view.TextBuffer.CurrentSnapshot.GetText()
                        : string.Concat(view.Selection.SelectedSpans.Select(s => s.GetText()));
                    if (sql.Trim().Length > 0 && sql.Length <= MaxSampleChars)
                    {
                        // QuillSettings.exe deletes it once read (it is in the temp folder).
                        string folder = Path.Combine(Path.GetTempPath(), "Quill");
                        Directory.CreateDirectory(folder);
                        string path = Path.Combine(folder, "settings-sample-" + Guid.NewGuid().ToString("N") + ".sql");
                        File.WriteAllText(path, sql, new UTF8Encoding(false));
                        args.Add("--sample");
                        args.Add(path);
                    }

                    if (view.Background is SolidColorBrush background)
                    {
                        var c = background.Color;
                        double luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
                        args.Add("--theme");
                        args.Add(luminance < 0.5 ? "dark" : "light");
                    }

                    var text = view.FormattedLineSource?.DefaultTextProperties;
                    if (text != null)
                    {
                        args.Add("--font");
                        args.Add(text.Typeface.FontFamily.Source);
                        args.Add("--font-size");
                        args.Add(text.FontRenderingEmSize.ToString("0.##", CultureInfo.InvariantCulture));
                    }
                }
                catch (Exception ex)
                {
                    // The window opens without the editor's SQL or look.
                    Log.Error("Settings window: reading the editor", ex);
                }
            }

            using (Process.Start(new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote))) { UseShellExecute = false, WorkingDirectory = dir }))
            {
            }
            Log.Write("Opened Quill Settings");
        }

        /// <summary>One argument as CommandLineToArgvW reads it back (backslashes before a quote doubled).</summary>
        private static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }
    }
}
