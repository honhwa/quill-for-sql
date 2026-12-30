using System;
using System.Globalization;

namespace Quill.Settings
{
    /// <summary>
    /// Command line of QuillSettings.exe:
    ///   --sample PATH        SQL to preview as "Your SQL" (the host's selection or document); the file is deleted after reading
    ///                        when it is in the temp folder
    ///   --connections PATH   the host's open connections, one "server TAB database" per line, and its registered
    ///                        servers ("#registered TAB name TAB server"), offered in the tables' Server and Database
    ///                        cells; deleted after reading when it is in the temp folder
    ///   --new-snippet PATH   open the snippets page with a new snippet of this body (New Snippet from Selection);
    ///                        the file is deleted after reading
    ///   --page NAME          open this page: formatting (the default), whenToFormat, completion, snippets, environments,
    ///                        executionWarnings, notifications, history, caption, resultGrid, csvExport, crud, servers, objectExplorer,
    ///                        matchStyle
    ///   --profile NAME       open this profile instead of the active one
    ///   --theme dark|light|auto
    ///   --font FAMILY        the preview's font (hosts pass their editor font), --font-size N
    ///   --host NAME          who started it ("SSMS 22", "VS Code"), shown in the status bar
    ///   --settings-dir DIR   another Quill settings directory (as QUILL_HOME)
    ///   --screenshot PNG     render the window to a PNG without showing it, then exit; with --width, --height,
    ///                        --select OPTION.PATH, --search TEXT, --sample-id ID, --changed (simulate an edit of --select),
    ///                        --edit-settings (simulate edits: two servers and the editor bar), --open-card TABLE:N
    ///                        (show that row's card open, as environments:0), --match SQLFILE (paste it into Match my
    ///                        style and find the settings), --match-view layout (show it formatted with them)
    /// </summary>
    internal sealed class AppOptions
    {
        public string SamplePath;
        public string ConnectionsPath;
        public string NewSnippetPath;
        public string Page;
        public string Profile;
        public string Theme = "auto";
        public string Font;
        public double FontSize = 13;
        public string Host;
        public string SettingsDir;
        public string Screenshot;
        public int Width = 1440;
        public int Height = 880;
        public string Select;
        public string Search;
        public string SampleId;
        public bool SimulateChange;
        public bool SimulateSettingsEdits;
        public string OpenCard;
        public string MatchPath;
        public string MatchView;

        public static AppOptions Parse(string[] args)
        {
            var o = new AppOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : null;
                switch (a.ToLowerInvariant())
                {
                    case "--sample": o.SamplePath = Next(); break;
                    case "--connections": o.ConnectionsPath = Next(); break;
                    case "--new-snippet": o.NewSnippetPath = Next(); break;
                    case "--page": o.Page = Next(); break;
                    case "--profile": o.Profile = Next(); break;
                    case "--theme": o.Theme = (Next() ?? "auto").ToLowerInvariant(); break;
                    case "--font": o.Font = Next(); break;
                    case "--font-size":
                        if (double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fs) && fs >= 6 && fs <= 40) o.FontSize = fs;
                        break;
                    case "--host": o.Host = Next(); break;
                    case "--settings-dir": o.SettingsDir = Next(); break;
                    case "--screenshot": o.Screenshot = Next(); break;
                    case "--width": int.TryParse(Next(), out o.Width); break;
                    case "--height": int.TryParse(Next(), out o.Height); break;
                    case "--select": o.Select = Next(); break;
                    case "--search": o.Search = Next(); break;
                    case "--sample-id": o.SampleId = Next(); break;
                    case "--changed": o.SimulateChange = true; break;
                    case "--edit-settings": o.SimulateSettingsEdits = true; break;
                    case "--open-card": o.OpenCard = Next(); break;
                    case "--match": o.MatchPath = Next(); break;
                    case "--match-view": o.MatchView = (Next() ?? "").ToLowerInvariant(); break;
                }
            }
            return o;
        }

        public bool Dark(bool windowsDark) =>
            Theme == "dark" ? true : Theme == "light" ? false : windowsDark;
    }
}
