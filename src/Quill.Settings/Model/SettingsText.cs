using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>
    /// Words for settings.json: its pages, and labels and descriptions where a doc comment is missing or reads
    /// like code. Keys are "Type.Property" (by name, so settings Quill.Core adds later can be described here
    /// before they land) or a bare property name.
    /// </summary>
    public static class SettingsText
    {
        public sealed class Page
        {
            public Page(string key, string label, string description, params string[] properties)
            {
                Key = key;
                Label = label;
                Description = description;
                Properties = properties;
            }

            public string Key { get; }
            public string Label { get; }
            public string Description { get; }
            /// <summary>QuillSettings properties shown on the page, the main one first.</summary>
            public string[] Properties { get; }
        }

        /// <summary>
        /// The pages of settings.json in the order the window lists them. Formatting is the formatter page's "When to
        /// format" part. A page lists top-level properties, or a nested group or a single option as "Parent.Child",
        /// which then leaves its parent's page.
        /// </summary>
        public static readonly Page[] Pages =
        {
            new Page("whenToFormat", "When to format", "When Quill formats, and how it reads your SQL. The layout itself comes from the formatting profile.", "Formatting"),
            new Page("completion", "Code completion", "The completion list and parameter info.", "Completion"),
            new Page("aliases", "Aliases", "The alias Quill adds after a table or view you pick from the list, and fixed aliases for the tables you name.", "Completion.Aliases"),
            new Page("environments", "Environments", "What each environment's query windows look like, so production never looks like a sandbox, and what asks before it runs there. Each server's environment is picked in My Servers.", "Environments", "TabColors"),
            new Page("executionWarnings", "Execution warnings", "Ask before running a DELETE or UPDATE without WHERE, a DROP or a TRUNCATE, on the environments set to warn.", "ExecutionWarnings"),
            new Page("tabs", "Tabs", "Quill's tab list, and getting closed windows back.", "Tabs"),
            new Page("caption", "Window and tab titles", "What SSMS's title bar and query tabs show, and names for untitled query windows.",
                "Caption", "Tabs.SmartNames", "Tabs.MaxNameLength", "Tabs.ConnectionOnTab"),
            new Page("history", "Query history", "Every query you run is kept, to search and run again.", "History"),
            new Page("notifications", "Notifications", "Tell you when a long query finishes, and remind you of open transactions.", "Notifications"),
            new Page("resultGrid", "Results grid", "The summary of selected cells, and row shading.", "ResultGrid"),
            new Page("csvExport", "CSV export", "Copy and save results as CSV.", "CsvExport"),
            new Page("servers", "My Servers", "The servers you use and their environments: connect from My Servers on the toolbar or at startup, and get a query window on your database when you connect.", "Servers", "EnvironmentRules"),
            new Page("objectExplorer", "Object Explorer", "The server tree.", "ObjectExplorer"),
            new Page("crud", "CRUD procedures", "Script select, insert, update and delete procedures for a table.", "Crud"),
            new Page("vim", "Vim", "Extras for VsVim in SSMS 21 and later.", "Vim"),
            new Page("updates", "Updates", "New versions of Quill, from GitHub.", "Updates"),
        };

        /// <summary>
        /// The groups of pages in the window's list, in its order (pages in no group stand alone). A group opens its
        /// first page and folds over the rest, as Formatting does over its sections; a group with one page left
        /// (Vim hidden) lists that page on its own. <see cref="FormattingPages"/> go under Formatting.
        /// </summary>
        public static readonly NavGroup[] NavGroups =
        {
            new NavGroup("Completion", "completion", "aliases", "snippets"),
            new NavGroup("Safety", "environments", "executionWarnings"),
            new NavGroup("Query windows", "tabs", "caption", "history", "notifications"),
            new NavGroup("Results", "resultGrid", "csvExport"),
            new NavGroup("Servers", "servers", "objectExplorer"),
            new NavGroup("Tools", "crud", "vim"),
        };

        /// <summary>Settings pages listed under Formatting, before Match my style and the profile's sections.</summary>
        public static readonly string[] FormattingPages = { "whenToFormat" };

        public sealed class NavGroup
        {
            public NavGroup(string label, params string[] pages)
            {
                Label = label;
                Pages = pages;
            }

            public string Label { get; }
            public string[] Pages { get; }
        }

        /// <summary>Not shown as an option: the formatter page's profile picker sets it.</summary>
        public static bool Hidden(PropertyInfo p) => p.DeclaringType == typeof(FormattingSettings) && p.Name == nameof(FormattingSettings.ActiveProfile);

        private static readonly Dictionary<string, string> Groups = new Dictionary<string, string>
        {
            ["Aliases"] = "Aliases",
            ["TabColors"] = "Where the color shows",
            ["Select"] = "Select procedure",
            ["Insert"] = "Insert procedure",
            ["Update"] = "Update procedure",
            ["Delete"] = "Delete procedure",
        };

        private static readonly Dictionary<string, string> GroupDescriptions = new Dictionary<string, string>
        {
            ["Aliases"] = "The alias Quill adds after a table or view you pick from the list.",
            ["TabColors"] = "The environment's color, in SSMS.",
        };

        public static string GroupLabel(PropertyInfo p) => Groups.TryGetValue(p.Name, out var g) ? g : Humanize(p.Name);

        public static string GroupDescription(PropertyInfo p) => GroupDescriptions.TryGetValue(p.Name, out var d) ? d : null;

        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            // When to format
            ["FormattingSettings.FormatOnPaste"] = "Format on paste",
            ["FormattingSettings.FormatOnSemicolon"] = "Format on semicolon",
            ["FormattingSettings.FormatWordsWhileTyping"] = "Fix letter case as you type",
            ["FormattingSettings.OnSyntaxError"] = "When a batch has a syntax error",
            ["FormattingSettings.RangeMode"] = "Format Selection",
            ["FormattingSettings.SqlVersion"] = "T-SQL version",
            ["FormattingSettings.ReportSyntaxErrors"] = "Report syntax errors",

            // Completion
            ["CompletionSettings.Enabled"] = "Code completion",
            ["CompletionSettings.AutoListMembers"] = "Show the list as you type",
            ["CompletionSettings.AutoParameterInfo"] = "Show parameter info",
            ["CompletionSettings.TurnOffSsmsLists"] = "Turn off SSMS's own lists",
            ["CompletionSettings.HighlightOccurrences"] = "Highlight occurrences",
            ["CompletionSettings.AliasRenameHint"] = "Offer to rename an alias's references",
            ["CompletionSettings.TriggerDelayMs"] = "Delay before the list shows (ms)",
            ["CompletionSettings.HoverPreviewDelayMs"] = "Hover preview delay (ms)",
            ["CompletionSettings.HoverDetails"] = "Details on hover",
            ["CompletionSettings.QualifyColumnsWithAlias"] = "Qualify columns with the alias",
            ["CompletionSettings.IncludeDefaultSchema"] = "Include the default schema",
            ["CompletionSettings.ReverseJoinCondition"] = "JOIN conditions: new table first",
            ["CompletionSettings.AddParenthesesToFunctions"] = "Add parentheses to functions",
            ["CompletionSettings.Bracketing"] = "Bracket names",
            ["CompletionSettings.SortByRelevance"] = "Sort by relevance",
            ["CompletionSettings.CyclicNavigation"] = "Wrap around at the ends of the list",
            ["CompletionSettings.CamelCaseFiltering"] = "Match capitals (CamelCase)",
            ["CompletionSettings.FuzzyFiltering"] = "Match letters in order",
            ["CompletionSettings.CommitOnTab"] = "Tab inserts the selected item",
            ["CompletionSettings.CommitOnSpace"] = "Space inserts the selected item",
            ["CompletionSettings.CommitCharacters"] = "Other keys that insert it",
            ["CompletionSettings.NewLineOnEnterAfterFullWord"] = "Enter after a whole word starts a new line",
            ["CompletionSettings.PreselectWhenInputExpected"] = "Preselect the first item",
            ["CompletionSettings.CommitSnippetsImmediately"] = "Tab expands a snippet right away",
            ["CompletionSettings.ExcludedDatabases"] = "Databases to skip",
            ["CompletionSettings.MetadataRefreshMinutes"] = "Check for schema changes every (minutes)",
            ["CompletionSettings.DetectSchemaChanges"] = "Detect schema changes",
            ["AliasSettings.GenerateOnCommit"] = "Add an alias",
            ["AliasSettings.UpperCase"] = "Upper case aliases",
            ["AliasSettings.UseAsKeyword"] = "Write AS before the alias",
            ["AliasSettings.IgnoredPrefixes"] = "Prefixes to skip",
            ["AliasSettings.Rules"] = "Your aliases",
            ["AliasRule.Mask"] = "Table or view",
            ["AliasRule.Alias"] = "Alias",

            // Environments
            ["QuillSettings.Environments"] = "Environments",
            ["QuillSettings.EnvironmentRules"] = "More rules",
            ["EnvironmentDefinition.Name"] = "Name",
            ["EnvironmentDefinition.Color"] = "Color",
            ["EnvironmentDefinition.Badge"] = "Badge",
            ["EnvironmentDefinition.WarnOnDelete"] = "Warn on DELETE",
            ["EnvironmentDefinition.WarnOnDrop"] = "Warn on DROP",
            ["EnvironmentDefinition.WarnOnTruncate"] = "Warn on TRUNCATE",
            ["EnvironmentDefinition.WarnOnUpdate"] = "Warn on UPDATE",
            ["EnvironmentRule.Server"] = "Server",
            ["EnvironmentRule.Database"] = "Database",
            ["EnvironmentRule.Environment"] = "Environment",
            ["TabColorSettings.ColorTabs"] = "Color the query tab",
            ["TabColorSettings.ColorStatusBar"] = "Color the query window's status bar",
            ["TabColorSettings.EditorBar"] = "Bar above the editor",
            ["TabColorSettings.EditorBarText"] = "Text on the bar",

            // Execution warnings
            ["ExecutionWarningSettings.Enabled"] = "Execution warnings",
            ["ExecutionWarningSettings.MaxScriptSizeKb"] = "Skip scripts bigger than (KB)",
            ["ExecutionWarningSettings.NoWarnStartTag"] = "No-warning region start tag",
            ["ExecutionWarningSettings.NoWarnEndTag"] = "No-warning region end tag",

            // Notifications
            ["NotificationSettings.LongQueryEnabled"] = "Tell me when a long query finishes",
            ["NotificationSettings.LongQuerySeconds"] = "A long query takes at least (seconds)",
            ["NotificationSettings.LongQueryAlways"] = "Even when I am watching it",
            ["NotificationSettings.OpenTransactionReminder"] = "Remind me of open transactions",
            ["NotificationSettings.DurationSeconds"] = "Notifications stay for (seconds)",

            // History
            ["UpdateSettings.CheckAutomatically"] = "Check for updates automatically",
            ["UpdateSettings.CheckOnStartup"] = "Check when SSMS starts",
            ["UpdateSettings.Frequency"] = "Check while SSMS is open",
            ["UpdateSettings.IncludePrereleases"] = "Include pre-releases",
            ["TabSettings.SmartNames"] = "Name untitled query windows from their SQL",
            ["TabSettings.MaxNameLength"] = "Longest name (characters)",
            ["TabSettings.ConnectionOnTab"] = "Show the connection on tabs",
            ["TabSettings.ReplaceListButton"] = "Use Quill's tab list for the list button",
            ["TabSettings.CtrlTabSwitcher"] = "Switch windows with Ctrl+Tab in Quill's tab list",
            ["TabSettings.CtrlTabOrder"] = "Ctrl+Tab order",
            ["TabSettings.KeepText"] = "Keep the text of query windows",
            ["TabSettings.OfferRecovered"] = "Tell me about windows from last time",
            ["TabSettings.SkipSavePromptOnClose"] = "Close query windows without asking to save",
            ["TabSettings.SkipSavePromptOnExit"] = "Close SSMS without asking to save query windows",
            ["TabSettings.KeepClosedDays"] = "Keep closed windows for (days)",
            ["TabSettings.MaxTextKb"] = "Skip windows bigger than (KB)",
            ["TabSettings.Folder"] = "Folder",
            ["HistorySettings.Enabled"] = "Keep query history",
            ["HistorySettings.RetentionDays"] = "Keep queries for (days)",
            ["HistorySettings.MaxScriptSizeKb"] = "Skip scripts bigger than (KB)",
            ["HistorySettings.Folder"] = "Folder",
            ["HistorySettings.DefaultFilter"] = "The history window opens on",

            // Titles
            ["CaptionSettings.ChangeMainWindowTitle"] = "Change SSMS's title",
            ["CaptionSettings.MainWindowTemplate"] = "Title",
            ["CaptionSettings.ChangeTabCaption"] = "Change query tab titles",
            ["CaptionSettings.TabTemplate"] = "Tab title",
            ["CaptionSettings.TabBadge"] = "Tab badge",
            ["CaptionSettings.AdjustTabWidth"] = "Fit the tab to its title",

            // Results grid
            ["ResultGridSettings.SummaryPanel"] = "Summary of the selected cells",
            ["ResultGridSettings.DecimalPlaces"] = "Decimal places",
            ["ResultGridSettings.MaxSummaryCells"] = "Most cells to sum up",
            ["ResultGridSettings.StripeRows"] = "Shade every other row",
            ["ResultGridSettings.StripeAmount"] = "Shading strength (percent)",

            // CSV
            ["CsvExportSettings.Unicode"] = "Unicode (UTF-8)",
            ["CsvExportSettings.Header"] = "Column names on the first line",
            ["CsvExportSettings.Quote"] = "Quote character",
            ["CsvExportSettings.ForceQuote"] = "Quote every value",
            ["CsvExportSettings.Separator"] = "Separator",

            // CRUD
            ["CrudSettings.ColumnOrder"] = "Column order",
            ["CrudProcedureSettings.Enabled"] = "Script this procedure",
            ["CrudProcedureSettings.Name"] = "Procedure name",
            ["CrudProcedureSettings.Template"] = "Template",
            ["CrudSelectSettings.ReturnAllIfParametersNull"] = "Return every row when the parameters are null",
            ["CrudInsertSettings.ReturnInsertedRow"] = "Return the inserted row",
            ["CrudUpdateSettings.ReturnUpdatedRow"] = "Return the updated row",

            // Object Explorer
            ["VimSettings.Surround"] = "Surround (vim-surround)",
            ["VimSettings.ChangeList"] = "g; and g, (change list)",
            ["ObjectExplorerSettings.DarkTree"] = "Dark tree in dark themes",

            // Servers
            ["QuillSettings.Servers"] = "Servers",
            ["ServerEntry.Server"] = "Server",
            ["ServerEntry.Database"] = "Database",
            ["ServerEntry.Name"] = "Friendly name",
            ["ServerEntry.Environment"] = "Environment",
            ["ServerEntry.EnvironmentDatabases"] = "Environment for",
            ["ServerEntry.Menu"] = "In menu",
            ["ServerEntry.ConnectAtStartup"] = "At startup",
            ["ServerEntry.OpenQuery"] = "New query",
            ["ServerEntry.SelectDatabase"] = "Select in tree",
        };

        private static readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>
        {
            ["FormattingSettings.FormatOnPaste"] = "Format the SQL you paste into a query window.",
            ["FormattingSettings.ReportSyntaxErrors"] = "Say which batch could not be formatted, and where its error is.",
            ["FormattingSettings.SqlVersion"] = "The SQL Server grammar Quill reads your SQL with.",
            ["FormattingSettings.RangeMode"] = "What Format Selection formats: just the selected part or lines, or the whole statements they touch.",

            ["CompletionSettings.Enabled"] = "Quill's completion list, parameter info and occurrence highlighting.",
            ["CompletionSettings.AutoListMembers"] = "Off: the list shows only when you ask for it (Ctrl+Space).",
            ["CompletionSettings.AutoParameterInfo"] = "Show a procedure's or function's parameters as you type its arguments.",
            ["CompletionSettings.HighlightOccurrences"] = "Mark the other places the name under the caret is used.",
            ["CompletionSettings.AliasRenameHint"] = "- **SSMS**: change an alias where it is declared (from Customer c to cu) and Tab renames c.Name and the rest of its references in the statement. Edit something else first and the offer comes back when the cursor returns to the alias.\n" +
                "- **VS Code**: F2 renames an alias.",
            ["CompletionSettings.TriggerDelayMs"] = "How long typing pauses before the list shows.",
            ["CompletionSettings.HoverPreviewDelayMs"] = "SSMS only: how long the mouse rests on a list item before its tooltip shows, without selecting it. 0 turns the preview off.",
            ["CompletionSettings.HoverDetails"] = "SSMS only: resting the mouse on the name of a table, view, procedure or function in a query shows its columns, keys and row count, in place of SSMS's one-line tooltip.",
            ["CompletionSettings.QualifyColumnsWithAlias"] = "Insert p.PlantName, not PlantName, when the table has an alias.",
            ["CompletionSettings.IncludeDefaultSchema"] = "Insert dbo.Plant, not Plant, for objects in your default schema.",
            ["CompletionSettings.ReverseJoinCondition"] = "Suggested JOINs read new.Id = old.Id. Off: old.Id = new.Id.",
            ["CompletionSettings.AddParenthesesToFunctions"] = "Insert GETDATE() with its parentheses.",
            ["CompletionSettings.Bracketing"] = "When an inserted name gets [brackets].",
            ["CompletionSettings.SortByRelevance"] = "Best matches first. Off: alphabetical.",
            ["CompletionSettings.CyclicNavigation"] = "Down on the last item goes to the first one.",
            ["CompletionSettings.CamelCaseFiltering"] = "Type the first letters of the words in a name:\n" +
                "- PN finds PlantName, ORN finds Order_ReferenceNumber.\n" +
                "- A word may give more than one letter: OrN also finds Order_Notes. A name where each letter starts a word comes first.\n" +
                "- From three letters on, the words may start anywhere in the name: filelog finds efile_data_file_log.",
            ["CompletionSettings.FuzzyFiltering"] = "Three or more letters also find names that hold them in order, with gaps: flelog finds efile_data_file_log.\n" +
                "These come after closer matches and are not selected, so Tab and Enter only take one you pick.",
            ["CompletionSettings.CommitCharacters"] = "Characters that insert the selected item and are typed after it, for example ( or .",
            ["CompletionSettings.NewLineOnEnterAfterFullWord"] = "When you typed the whole name, Enter also starts a new line.",
            ["CompletionSettings.PreselectWhenInputExpected"] = "Select the first item before you type anything, so Tab inserts it.",
            ["CompletionSettings.ExcludedDatabases"] = "Never read the objects of these databases. Separate them with commas.",
            ["CompletionSettings.MetadataRefreshMinutes"] = "How often Quill looks for new and changed tables, views and procedures.",
            ["CompletionSettings.DetectSchemaChanges"] = "Reload a database's objects when they change, not only on the timer.",
            ["AliasSettings.GenerateOnCommit"] = "Picking a table or view adds an alias after it: dbo.Plant p.",
            ["AliasSettings.UseAsKeyword"] = "dbo.Plant AS p, not dbo.Plant p.",
            ["AliasSettings.IgnoredPrefixes"] = "Skipped when building an alias (tblPlant gets p). Separate them with commas.",
            ["AliasSettings.Rules"] = "Always use this alias for a table or view.\n" +
                "- Give its name (Order_Notes) or a schema and name (Sales.Order); * and ? are wildcards (tbl_*).\n" +
                "- An exact name wins over a wildcard. Among wildcards, the highest row wins.",

            ["QuillSettings.Environments"] = "Click an environment to change it. Its color tints its query tabs, its badge starts them, and its warnings ask before a risky statement runs. The servers in each one are listed beside it. (Not specified) is for servers with none.",
            ["QuillSettings.EnvironmentRules"] = "Environment rules of older settings files, moved into My Servers when Quill Settings opens.",

            ["ExecutionWarningSettings.Enabled"] = "Ask before running a risky statement on an environment that warns about it.",
            ["ExecutionWarningSettings.MaxScriptSizeKb"] = "Bigger scripts run without being checked.",
            ["ExecutionWarningSettings.NoWarnStartTag"] = "SQL between --nowarn and --endnowarn comments runs without asking.",
            ["ExecutionWarningSettings.NoWarnEndTag"] = "Ends a no-warning region.",

            ["NotificationSettings.LongQueryEnabled"] = "A Windows notification when a query that ran a while is done.",
            ["NotificationSettings.OpenTransactionReminder"] = "When a query leaves a transaction open, say so.",

            ["UpdateSettings.CheckAutomatically"] = "Asks GitHub for Quill's latest release now and then. When there is a newer one, a notification shows what's new, and you choose: update, skip that version, or later.\n" +
                "Off: Quill checks only when you ask (Check now above, or Tools > Quill > Check for Updates in SSMS).",
            ["UpdateSettings.CheckOnStartup"] = "Checks a little after SSMS starts, however recently it last checked. A version you have not acted on is announced at most once a day.",
            ["UpdateSettings.Frequency"] = "How often to check again while SSMS stays open.",
            ["UpdateSettings.IncludePrereleases"] = "Also offer versions marked as pre-releases on GitHub.",
            ["TabSettings.SmartNames"] = "SQLQuery1.sql becomes \"Orders, Customers\", \"UPDATE Customers\", \"SP GetOrders\" for a procedure, or the comment the query starts with, and follows the SQL as you edit. Quill's tab list shows SP, EXEC, UPDATE and the like as colored tags.\n" +
                "- Double-click a tab to rename it (Enter keeps the name it shows). The name stays when you close and reopen it, after SSMS restarts too.\n" +
                "- Right-click it to rename it, or to go back to the automatic name.",
            ["TabSettings.MaxNameLength"] = "Longer names end in an ellipsis.",
            ["TabSettings.ConnectionOnTab"] = "SSMS puts the server, database and login after every tab's name (SQLQuery1.sql - SERVER.db (login)), which leaves little room for the name. Off: the tab shows just the name, and the connection shows when you point at the tab.\n" +
                "Only while \"Change query tab titles\" is off: when it is on, the tab title above decides.",
            ["TabSettings.ReplaceListButton"] = "The button at the end of the tabs opens Quill's list: sorted by when you last worked in each window, filtered as you type, with a preview.\n" +
                "Quill > Tabs (Ctrl+K, Ctrl+T) opens it either way.",
            ["TabSettings.CtrlTabSwitcher"] = "Ctrl+Tab opens the list of open windows with the next one picked and its SQL showing. Hold Ctrl:\n" +
                "- Tab and Shift+Tab (or Up and Down) move through the windows.\n" +
                "- Let go of Ctrl to switch to the one picked; Esc stays where you are.\n" +
                "A quick Ctrl+Tab switches straight to the next window. Off: SSMS's own window switcher.",
            ["TabSettings.CtrlTabOrder"] = "Tab order: the next tab to the right (Ctrl+Shift+Tab: to the left), around to the first. Most recently used: the window you were in before, as SSMS's own switcher does.",
            ["TabSettings.OfferRecovered"] = "When SSMS ended with query windows still open, a note at its next start offers them back. Off, they are still in Quill's tab list, marked \"SSMS ended\".",
            ["TabSettings.KeepText"] = "Saved as you type, on this computer only, so Quill's tab list can reopen a closed window (Ctrl+Shift+T reopens the last one) and windows come back after SSMS ends unexpectedly.",
            ["TabSettings.SkipSavePromptOnClose"] = "Closing an untitled query window doesn't ask \"Save changes?\", and neither do Close All and the other close commands. Quill keeps its SQL: Ctrl+Shift+T or the tab list (Ctrl+K, Ctrl+T) reopens it.\n" +
                "Windows saved to a file still ask, so the file gets your changes.",
            ["TabSettings.SkipSavePromptOnExit"] = "When SSMS closes, untitled query windows close without the \"Save changes?\" prompt. Quill keeps their SQL and offers them back the next time SSMS starts.\n" +
                "Windows saved to a file still ask, so the file gets your changes.",
            ["TabSettings.KeepClosedDays"] = "Closed windows older than this are removed. 0 keeps them forever.",
            ["TabSettings.MaxTextKb"] = "Bigger windows are listed, but their text is not kept.",
            ["TabSettings.Folder"] = "Where the windows are kept. Empty: the tabs folder next to settings.json.",
            ["HistorySettings.Enabled"] = "Save every query you run.",
            ["HistorySettings.RetentionDays"] = "Older queries are removed.",
            ["HistorySettings.MaxScriptSizeKb"] = "Bigger scripts are not kept.",
            ["HistorySettings.Folder"] = "Where the history is kept. Empty: the history folder next to settings.json.",
            ["HistorySettings.DefaultFilter"] = "The time range the history window shows first.",

            ["CaptionSettings.ChangeMainWindowTitle"] = "Show the file, server and database in SSMS's title bar.",
            ["CaptionSettings.MainWindowTemplate"] = "$File$, $Path$ (a saved file's folder and name), $Project$, $Server$, $Database$, $User$ and $Environment$ are filled in. A part in [brackets] is left out when its values are empty: $File$[ - $Server$] is just the file name when the window isn't connected.",
            ["CaptionSettings.ChangeTabCaption"] = "Show the server and database on each query tab.",
            ["CaptionSettings.TabTemplate"] = "The name on each query tab. Same placeholders as the title.",
            ["TabColorSettings.EditorBar"] = "A bar in the environment's color right above the SQL you are about to run, on every query window with an environment, with the connection written in it.",
            ["TabColorSettings.EditorBarText"] = "What the bar says: $Environment$, $Server$, $Database$, $User$, $File$ and $Path$ (a saved file's folder and name) are filled in, and a part in [brackets] is left out when its values are empty. What follows a | goes on the right: $Environment$ | $File$. Empty: a thin bar with no text.",
            ["CaptionSettings.TabBadge"] = "The tab badge of older settings files, moved into each environment's Badge when Quill Settings opens.",
            ["CaptionSettings.AdjustTabWidth"] = "Widen the tab so the whole title shows.",

            ["ResultGridSettings.SummaryPanel"] = "Count, sum, average, smallest and largest of the cells you select.",
            ["ResultGridSettings.DecimalPlaces"] = "Decimal places in the summary.",

            ["CsvExportSettings.Unicode"] = "Write UTF-8. Off: the Windows code page.",
            ["CsvExportSettings.Quote"] = "Values that hold the separator, a quote or a line break are quoted.",
            ["CsvExportSettings.ForceQuote"] = "Quote every value, not only the ones that need it. NULL stays unquoted.",

            ["CrudProcedureSettings.Enabled"] = "Off: this procedure is left out of the script.",

            ["VimSettings.Surround"] = "ys, yss, cs, ds and S in visual mode add, change and delete quotes and brackets around text:\n" +
                "- ysiw\" quotes a word.\n" +
                "- cs'( turns 'a' into ( a ).\n" +
                "- ds) unwraps.\n" +
                "The . command does not repeat them.",
            ["VimSettings.ChangeList"] = "g; goes back to where you last changed the text, again for the change before that; g, goes forward. A count goes further (3g;). " +
                "Each query window keeps its own list, as in Vim.",
            ["QuillSettings.Servers"] = "Click a server to change it. A row can also be there only for its environment (turn off In menu, New query and Select in tree):\n" +
                "- A wildcard server (*-prod, or * for every server).\n" +
                "- One database whose environment is not its server's (Environment for).\n" +
                "The closest match wins: a server's name beats a wildcard, then a named database beats any database. Among equals, the higher row wins.",
            ["EnvironmentDefinition.Name"] = "What My Servers calls it. Renaming it renames it there too.",
            ["EnvironmentDefinition.Color"] = "The color of its query tabs, their status bar and the bar above the editor. Blank: no color.",
            ["EnvironmentDefinition.Badge"] = "A short label at the start of its query tabs, in its color, like PROD or DEV. $Server$, $Database$ and $User$ are filled in ($Server$ without its domain: myserver, not myserver.database.windows.net). Blank: no badge.",
            ["EnvironmentDefinition.WarnOnDelete"] = "Ask before a DELETE without WHERE runs here.",
            ["EnvironmentDefinition.WarnOnUpdate"] = "Ask before an UPDATE without WHERE runs here.",
            ["EnvironmentDefinition.WarnOnDrop"] = "Ask before a DROP runs here.",
            ["EnvironmentDefinition.WarnOnTruncate"] = "Ask before a TRUNCATE runs here.",
            ["ServerEntry.Server"] = "A server registered in SSMS (View > Registered Servers) connects with the sign-in saved there; any other name with your Windows sign-in. * and ? match several servers.",
            ["ServerEntry.Database"] = "Where New query opens and what Select in tree selects. Blank: the login's default database.",
            ["ServerEntry.Name"] = "What the My Servers menu shows, such as Cloud Prod. Blank: the server and database.",
            ["ServerEntry.Environment"] = "The color, badge and warnings of the server's databases. None: another row decides. (Not specified): none, even where another row gives one.",
            ["ServerEntry.EnvironmentDatabases"] = "The databases it is for, separated by commas, with * and ? wildcards (Orders, Billing*). Blank: every database. Another row for the same server can give one database its own.",
            ["ServerEntry.Menu"] = "Listed under My Servers on the toolbar.",
            ["ServerEntry.ConnectAtStartup"] = "Connected when SSMS starts, instead of SSMS's own Connect dialog.",
            ["ServerEntry.OpenQuery"] = "Whenever Object Explorer connects to the server, open a query window on the database.",
            ["ServerEntry.SelectDatabase"] = "Whenever Object Explorer connects to the server, select the database in the tree.",
        };

        /// <summary>Strings and numbers with a fixed set of values, shown as a list.</summary>
        private static readonly Dictionary<string, EnumChoice[]> FixedChoices = new Dictionary<string, EnumChoice[]>
        {
            ["FormattingSettings.SqlVersion"] = new[]
            {
                new EnumChoice(100, "SQL Server 2008", null),
                new EnumChoice(110, "SQL Server 2012", null),
                new EnumChoice(120, "SQL Server 2014", null),
                new EnumChoice(130, "SQL Server 2016", null),
                new EnumChoice(140, "SQL Server 2017", null),
                new EnumChoice(150, "SQL Server 2019", null),
                new EnumChoice(160, "SQL Server 2022", null),
                new EnumChoice(170, "SQL Server 2025", null),
                new EnumChoice(180, "Next version", "The newest grammar ScriptDom has."),
            },
            ["CsvExportSettings.Separator"] = new[]
            {
                new EnumChoice(",", "Comma", null),
                new EnumChoice(";", "Semicolon", null),
                new EnumChoice("\t", "Tab", null),
                new EnumChoice(" ", "Space", null),
            },
            ["CsvExportSettings.Quote"] = new[]
            {
                new EnumChoice("\"", "Double quote \"", null),
                new EnumChoice("'", "Single quote '", null),
                new EnumChoice("", "None", "Never quote. A value with the separator in it breaks the line apart."),
            },
            ["HistorySettings.DefaultFilter"] = new[]
            {
                new EnumChoice("today", "Today", null),
                new EnumChoice("lastWeek", "The last week", null),
                new EnumChoice("lastMonth", "The last month", null),
                new EnumChoice("all", "Everything", null),
            },
        };

        private static readonly Dictionary<Type, Dictionary<string, string>> EnumLabels = new Dictionary<Type, Dictionary<string, string>>
        {
            [typeof(SyntaxErrorBehavior)] = new Dictionary<string, string> { ["SkipBatch"] = "Skip that batch", ["Abort"] = "Format nothing" },
            [typeof(RangeFormatMode)] = new Dictionary<string, string> { ["Statement"] = "Just what's selected", ["WholeStatements"] = "Whole statements", ["Reindent"] = "Re-indent only (not implemented)" },
            [typeof(IdentifierBracketing)] = new Dictionary<string, string> { ["Always"] = "Always", ["IfKeyword"] = "Keywords and odd names", ["IfRequired"] = "Only when required" },
            [typeof(SummaryPanelVisibility)] = new Dictionary<string, string> { ["Never"] = "Never", ["Always"] = "Always", ["WhenMultipleCellsSelected"] = "When several cells are selected" },
            [typeof(CrudColumnOrder)] = new Dictionary<string, string> { ["OrdinalNumber"] = "Table order", ["Alphabetical"] = "Alphabetical" },
            [typeof(UpdateFrequency)] = new Dictionary<string, string> { ["Daily"] = "Once a day", ["Weekly"] = "Once a week" },
            [typeof(TabSwitchOrder)] = new Dictionary<string, string> { ["TabOrder"] = "Tab order", ["RecentlyUsed"] = "Most recently used" },
        };

        /// <summary>
        /// No reset button: what is in these is the user's own (servers, rules, environments, databases, keys), so
        /// Quill's default is no use to go back to; a blank folder already means the default.
        /// </summary>
        private static readonly HashSet<string> NoReset = new HashSet<string>
        {
            "QuillSettings.Servers", "QuillSettings.Environments", "QuillSettings.EnvironmentRules", "AliasSettings.Rules",
            "CompletionSettings.ExcludedDatabases", "CompletionSettings.CommitCharacters", "TabSettings.Folder", "HistorySettings.Folder",
        };

        private static readonly HashSet<string> WideText = new HashSet<string> { "MainWindowTemplate", "TabTemplate", "EditorBarText", "Folder", "Name" };

        private static readonly Dictionary<string, (int Min, int Max)> Ranges = new Dictionary<string, (int, int)>
        {
            ["TriggerDelayMs"] = (0, 2000),
            ["HoverPreviewDelayMs"] = (0, 5000),
            ["MetadataRefreshMinutes"] = (1, 1440),
            ["LongQuerySeconds"] = (1, 86400),
            ["DurationSeconds"] = (0, 600),
            ["RetentionDays"] = (1, 36500),
            ["KeepClosedDays"] = (0, 36500),
            ["MaxTextKb"] = (16, 65536),
            ["MaxNameLength"] = (12, 120),
            ["MaxScriptSizeKb"] = (1, 1000000),
            ["DecimalPlaces"] = (0, 10),
            ["MaxSummaryCells"] = (100, 10000000),
            ["StripeAmount"] = (1, 40),
        };

        /// <summary>Options that do nothing while another one is off (its path): shown greyed out until it is on.</summary>
        private static readonly Dictionary<string, string> RequiresPaths = new Dictionary<string, string>
        {
            ["TabSettings.SkipSavePromptOnClose"] = "tabs.keepText",
            ["TabSettings.SkipSavePromptOnExit"] = "tabs.keepText",
        };

        internal static void Describe(OptionDef def, IDocSource docs)
        {
            var p = def.Property;
            var keys = Keys(p, def.Chain.Length >= 2 ? def.Chain[def.Chain.Length - 2].PropertyType : typeof(QuillSettings));
            def.Label = Lookup(Labels, keys) ?? Humanize(p.Name);
            def.Description = Lookup(Descriptions, keys) ?? docs.Property(p);
            var fixedChoices = Lookup(FixedChoices, keys);
            if (def.Kind == OptionKind.Int)
            {
                var r = Ranges.TryGetValue(p.Name, out var range) ? range : (0, 100000);
                def.Min = r.Item1;
                def.Max = r.Item2;
            }
            if (def.Kind == OptionKind.Enum) def.Choices = Choices(p.PropertyType, docs);
            def.Wide = def.Kind == OptionKind.Text && WideText.Contains(p.Name);
            def.CanReset = !NoReset.Contains(p.DeclaringType.Name + "." + p.Name);
            def.RequiresPath = Lookup(RequiresPaths, keys);
            // A string or number with a fixed set of values: a list like an enum's.
            if (fixedChoices != null) def.Choices = fixedChoices;
        }

        internal static void Describe(ColumnDef col, IDocSource docs)
        {
            var p = col.Property;
            var keys = Keys(p, p.ReflectedType);
            col.Label = Lookup(Labels, keys) ?? Humanize(p.Name);
            col.Description = Lookup(Descriptions, keys) ?? docs.Property(p);
            if (col.Kind == OptionKind.Int)
            {
                var r = Ranges.TryGetValue(p.Name, out var range) ? range : (0, 100000);
                col.Min = r.Item1;
                col.Max = r.Item2;
            }
            if (col.Kind == OptionKind.Enum) col.Choices = Choices(p.PropertyType, docs);
        }

        private static string[] Keys(PropertyInfo p, Type owner)
        {
            var list = new List<string> { owner.Name + "." + p.Name };
            for (var t = p.DeclaringType; t != null && t != typeof(object); t = t.BaseType) list.Add(t.Name + "." + p.Name);
            list.Add(p.Name);
            return list.Distinct().ToArray();
        }

        private static T Lookup<T>(Dictionary<string, T> map, string[] keys) where T : class
        {
            foreach (var k in keys)
                if (map.TryGetValue(k, out var v)) return v;
            return null;
        }

        /// <summary>Values Quill has but does not act on: left out of the list (a file that holds one still shows it).</summary>
        private static readonly HashSet<string> HiddenEnumValues = new HashSet<string> { "RangeFormatMode.Reindent" };

        public static IReadOnlyList<EnumChoice> Choices(Type enumType, IDocSource docs)
        {
            EnumLabels.TryGetValue(enumType, out var labels);
            return Enum.GetNames(enumType)
                .Where(n => !HiddenEnumValues.Contains(enumType.Name + "." + n))
                .Select(n => new EnumChoice(Enum.Parse(enumType, n), labels != null && labels.TryGetValue(n, out var l) ? l : Humanize(n), docs?.EnumValue(enumType, n)))
                .ToList();
        }

        /// <summary>"WarnOnDelete" to "Warn on delete": plain words, no SQL keywords in capitals.</summary>
        public static string Humanize(string name)
        {
            var words = new List<string>();
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool boundary = i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])));
                if (boundary && sb.Length > 0)
                {
                    words.Add(sb.ToString());
                    sb.Clear();
                }
                sb.Append(c);
            }
            if (sb.Length > 0) words.Add(sb.ToString());
            var text = string.Join(" ", words.Select((w, i) => i == 0 ? w : (w.Length > 1 && w.All(char.IsUpper) ? w : w.ToLowerInvariant())));
            return text.Length == 0 ? name : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }
    }
}
