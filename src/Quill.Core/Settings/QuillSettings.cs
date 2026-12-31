using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Json;

namespace Quill.Core.Settings
{
    // Global settings shared by every host. Stored as settings.json in the Quill settings directory
    // (see SettingsStore). Formatting profiles live next to it in profiles/<name>.json.
    // Sections for features that are not built yet are kept here so the file shape is stable; hosts
    // simply ignore what they do not implement.

    public sealed class QuillSettings
    {
        public FormattingSettings Formatting { get; set; } = new FormattingSettings();
        public CompletionSettings Completion { get; set; } = new CompletionSettings();
        public ExecutionWarningSettings ExecutionWarnings { get; set; } = new ExecutionWarningSettings();
        public List<EnvironmentDefinition> Environments { get; set; } = EnvironmentDefinition.Defaults();
        public List<EnvironmentRule> EnvironmentRules { get; set; } = new List<EnvironmentRule>();
        public NotificationSettings Notifications { get; set; } = new NotificationSettings();
        public HistorySettings History { get; set; } = new HistorySettings();
        public CaptionSettings Caption { get; set; } = new CaptionSettings();
        public TabSettings Tabs { get; set; } = new TabSettings();
        public TabColorSettings TabColors { get; set; } = new TabColorSettings();
        public ResultGridSettings ResultGrid { get; set; } = new ResultGridSettings();
        public CsvExportSettings CsvExport { get; set; } = new CsvExportSettings();
        public CrudSettings Crud { get; set; } = new CrudSettings();
        public ObjectExplorerSettings ObjectExplorer { get; set; } = new ObjectExplorerSettings();
        /// <summary>Servers you use often: the My Servers menu, connecting at startup, a query window on connect.</summary>
        public List<ServerEntry> Servers { get; set; } = new List<ServerEntry>();
        public VimSettings Vim { get; set; } = new VimSettings();
        public UpdateSettings Updates { get; set; } = new UpdateSettings();

        /// <summary>
        /// settings.json read into settings, carrying older settings over. A file without "servers" gets one row
        /// per open-query rule (objectExplorer.openQueryRules, with the two switches that went with them), so the
        /// rules keep working; once "servers" is saved, the old rules are left alone, even when the list is empty.
        /// tabColors.editorBar was a choice of three: "Always" is on, the others off.
        /// </summary>
        public static QuillSettings FromJson(string json)
        {
            var node = JsonNode.Parse(json);
            var settings = (QuillSettings)JsonBinder.Bind(node, typeof(QuillSettings), new QuillSettings());
            if (!(node is JsonObject obj) || obj["Servers"] == null) settings.Servers = ServerEntry.FromOpenQueryRules(settings.ObjectExplorer);
            if ((node as JsonObject)?["TabColors"] is JsonObject colors && colors["EditorBar"] is JsonString mode && settings.TabColors != null)
                settings.TabColors.EditorBar = string.Equals(mode.Value, "Always", StringComparison.OrdinalIgnoreCase);
            return settings;
        }
    }

    /// <summary>A row of <see cref="QuillSettings.Servers"/>.</summary>
    public sealed class ServerEntry
    {
        /// <summary>
        /// A server registered in SSMS (its name in View > Registered Servers), which connects with the sign-in
        /// saved there; or a server name as Object Explorer shows it, which connects with Windows sign-in. * and ?
        /// wildcards match several servers for <see cref="OpenQuery"/> and <see cref="SelectDatabase"/>.
        /// </summary>
        public string Server { get; set; } = "";
        /// <summary>The database the query window opens on and the tree selects; blank: the login's default.</summary>
        public string Database { get; set; } = "";
        /// <summary>What the My Servers menu calls it, such as Cloud Prod; blank: the server and database.</summary>
        public string Name { get; set; } = "";
        /// <summary>
        /// The environment of the server's databases (all of them, or those in <see cref="EnvironmentDatabases"/>), as
        /// an <see cref="EnvironmentRule"/> naming the server would give; blank: none from this row
        /// (<see cref="QuillSettings.EnvironmentRules"/>).
        /// </summary>
        public string Environment { get; set; } = "";
        /// <summary>
        /// The databases the environment is for, separated by commas, with * and ? wildcards (Orders, Billing*);
        /// blank: every database on the server.
        /// </summary>
        public string EnvironmentDatabases { get; set; } = "";
        /// <summary>Listed in the My Servers menu (toolbar and Tools > Quill).</summary>
        public bool Menu { get; set; } = true;
        /// <summary>Connect Object Explorer to it when SSMS starts.</summary>
        public bool ConnectAtStartup { get; set; }
        /// <summary>When Object Explorer connects to it, open a query window on <see cref="Database"/>.</summary>
        public bool OpenQuery { get; set; } = true;
        /// <summary>When Object Explorer connects to it, expand its Databases folder and select <see cref="Database"/>.</summary>
        public bool SelectDatabase { get; set; } = true;

        /// <summary>The server is a pattern (* or ?): it can match connections but not be connected to.</summary>
        public bool IsPattern => (Server ?? "").IndexOfAny(new[] { '*', '?' }) >= 0;

        internal static List<ServerEntry> FromOpenQueryRules(ObjectExplorerSettings oe)
        {
            var rows = new List<ServerEntry>();
            foreach (var rule in oe?.OpenQueryRules ?? Enumerable.Empty<OpenQueryRule>())
            {
                if (rule == null || string.IsNullOrWhiteSpace(rule.Server)) continue;
                var row = new ServerEntry
                {
                    Server = rule.Server.Trim(),
                    Database = (rule.Database ?? "").Trim(),
                    OpenQuery = rule.Enabled && oe.OpenQueryOnConnect,
                    SelectDatabase = oe.OpenQuerySelectsDatabase,
                };
                row.Menu = !row.IsPattern;
                rows.Add(row);
            }
            return rows;
        }
    }

    /// <summary>
    /// Read from settings.json but left out of Quill Settings: an older setting kept only so it can be carried
    /// over (see <see cref="QuillSettings.FromJson"/>).
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class HiddenSettingAttribute : Attribute
    {
    }

    public enum SyntaxErrorBehavior
    {
        /// <summary>Format every batch that parses; leave batches with errors untouched and report them.</summary>
        SkipBatch,
        /// <summary>Leave the whole document untouched if any batch has an error.</summary>
        Abort,
    }

    public enum RangeFormatMode
    {
        /// <summary>
        /// A selection that is exactly one unit inside a statement (a subquery, a UNION member, a CTE body, a CASE
        /// expression, a clause, a select list) formats just that unit; other selections format just the lines they
        /// touch (vim: == formats the current line), or the statements when those lines are whole statements.
        /// </summary>
        Statement,
        /// <summary>Only re-indent the selected lines to where the formatter would put them (vim-like =).</summary>
        Reindent,
        /// <summary>Always format the whole statements the selection touches, even when it is one unit inside one.</summary>
        WholeStatements,
    }

    public sealed class FormattingSettings
    {
        /// <summary>Name of the active profile (profiles/&lt;name&gt;.json). "Default" uses the built-in profile.</summary>
        public string ActiveProfile { get; set; } = "Default";
        public bool FormatOnPaste { get; set; }
        /// <summary>Format a statement as soon as its terminating ; is typed.</summary>
        public bool FormatOnSemicolon { get; set; }
        /// <summary>Fix keyword case as you type.</summary>
        public bool FormatWordsWhileTyping { get; set; } = true;
        public SyntaxErrorBehavior OnSyntaxError { get; set; } = SyntaxErrorBehavior.SkipBatch;
        /// <summary>What Format Selection (and therefore vim's = operator) does with a partial selection.</summary>
        public RangeFormatMode RangeMode { get; set; } = RangeFormatMode.Statement;
        /// <summary>T-SQL grammar version: 100 (2008) .. 170 (2025), 180 (next).</summary>
        public int SqlVersion { get; set; } = 170;
        public bool ReportSyntaxErrors { get; set; } = true;
    }

    public enum IdentifierBracketing { Always, IfKeyword, IfRequired }

    public sealed class CompletionSettings
    {
        public bool Enabled { get; set; } = true;
        public bool AutoListMembers { get; set; } = true;
        public bool AutoParameterInfo { get; set; } = true;
        /// <summary>
        /// SSMS only: the first time Quill runs in an SSMS install, switch off SSMS's own "Auto list members" and
        /// "Parameter information" (they would show next to Quill's). Once per install; turning them back on sticks.
        /// </summary>
        public bool TurnOffSsmsLists { get; set; } = true;
        public bool HighlightOccurrences { get; set; } = true;
        /// <summary>
        /// SSMS: after you type over a table alias where it is declared, "Tab: rename c to cu" renames the
        /// references to it in the statement. VS Code renames aliases with F2 (Rename Symbol) whatever this says.
        /// </summary>
        public bool AliasRenameHint { get; set; } = true;
        public int TriggerDelayMs { get; set; } = 100;
        /// <summary>
        /// SSMS only: milliseconds the mouse rests on an item in the completion list before that item's tooltip
        /// shows (without selecting it); 0 turns the hover preview off.
        /// </summary>
        public int HoverPreviewDelayMs { get; set; } = 400;
        /// <summary>
        /// SSMS only: the mouse resting on the name of a table, view, procedure or function in a query shows its
        /// details (columns, keys, row count) in place of SSMS's one-line tooltip.
        /// </summary>
        public bool HoverDetails { get; set; } = true;
        public bool QualifyColumnsWithAlias { get; set; } = true;
        public bool IncludeDefaultSchema { get; set; }
        public bool ReverseJoinCondition { get; set; } = true;
        public bool AddParenthesesToFunctions { get; set; } = true;
        public IdentifierBracketing Bracketing { get; set; } = IdentifierBracketing.IfRequired;
        public bool SortByRelevance { get; set; } = true;
        public bool CyclicNavigation { get; set; } = true;
        public bool CamelCaseFiltering { get; set; } = true;
        /// <summary>Names that hold the typed letters in order, with gaps, are listed after closer matches.</summary>
        public bool FuzzyFiltering { get; set; } = true;
        public bool CommitOnTab { get; set; } = true;
        public bool CommitOnSpace { get; set; }
        public string CommitCharacters { get; set; } = "";
        public bool NewLineOnEnterAfterFullWord { get; set; } = true;
        public bool PreselectWhenInputExpected { get; set; }
        /// <summary>Tab right after a complete snippet shortcut expands it without waiting for the list.</summary>
        public bool CommitSnippetsImmediately { get; set; }
        public AliasSettings Aliases { get; set; } = new AliasSettings();
        public List<string> ExcludedDatabases { get; set; } = new List<string> { "tempdb" };
        public int MetadataRefreshMinutes { get; set; } = 3;
        public bool DetectSchemaChanges { get; set; } = true;
    }

    public sealed class AliasSettings
    {
        public bool GenerateOnCommit { get; set; } = true;
        public bool UpperCase { get; set; }
        public bool UseAsKeyword { get; set; } = true;
        /// <summary>Prefixes ignored when building an alias (tblCustomer -> c).</summary>
        public List<string> IgnoredPrefixes { get; set; } = new List<string> { "tbl", "vw", "v", "fn", "fnc", "prc", "usp", "sp", "tmp" };
        /// <summary>
        /// Fixed aliases: a name mask ("Order_Notes", "Sales.tbl_*"; * and ? wildcards) and the alias to use. Exact
        /// names win over wildcards, then the first match in the list (see AliasGenerator.FromRules).
        /// </summary>
        public List<AliasRule> Rules { get; set; } = new List<AliasRule>();
    }

    public sealed class AliasRule
    {
        public string Mask { get; set; } = "";
        public string Alias { get; set; } = "";
    }

    public sealed class ExecutionWarningSettings
    {
        public bool Enabled { get; set; } = true;
        public int MaxScriptSizeKb { get; set; } = 5000;
        public string NoWarnStartTag { get; set; } = "nowarn";
        public string NoWarnEndTag { get; set; } = "endnowarn";
    }

    public sealed class EnvironmentDefinition
    {
        public string Name { get; set; } = "";
        /// <summary>CSS color name or #rrggbb.</summary>
        public string Color { get; set; } = "";
        /// <summary>
        /// A short label at the start of this environment's query tabs (PROD, DEV ...), drawn in its color. The
        /// caption placeholders are filled in ($Server$ is the short name); empty: no badge.
        /// </summary>
        public string Badge { get; set; } = "";
        // Every warning is on until turned off, also for an environment the user adds.
        public bool WarnOnDelete { get; set; } = true;
        public bool WarnOnDrop { get; set; } = true;
        public bool WarnOnTruncate { get; set; } = true;
        public bool WarnOnUpdate { get; set; } = true;

        /// <summary>Name used for servers that no rule matches.</summary>
        public const string NotSpecified = "(Not specified)";

        public static List<EnvironmentDefinition> Defaults() => new List<EnvironmentDefinition>
        {
            new EnvironmentDefinition { Name = "Production", Color = "Tomato" },
            new EnvironmentDefinition { Name = "Sandbox", Color = "DodgerBlue" },
            new EnvironmentDefinition { Name = "Development", Color = "LimeGreen" },
            new EnvironmentDefinition { Name = "Test", Color = "Orange" },
            new EnvironmentDefinition { Name = NotSpecified, Color = "" },
        };
    }

    public sealed class EnvironmentRule
    {
        /// <summary>Server name, or * for any.</summary>
        public string Server { get; set; } = "*";
        /// <summary>Database name, or * for any.</summary>
        public string Database { get; set; } = "*";
        public string Environment { get; set; } = "";
    }

    public sealed class NotificationSettings
    {
        public bool LongQueryEnabled { get; set; } = true;
        public int LongQuerySeconds { get; set; } = 10;
        /// <summary>
        /// Show the long-query notification even when SSMS and the query's window are in front. Off: only when
        /// you have switched to another application or another query window while it ran.
        /// </summary>
        public bool LongQueryAlways { get; set; }
        public bool OpenTransactionReminder { get; set; } = true;
        /// <summary>Seconds a notification stays on screen; 0 keeps it until it is clicked or closed.</summary>
        public int DurationSeconds { get; set; } = 7;
    }

    public sealed class HistorySettings
    {
        public bool Enabled { get; set; } = true;
        public int RetentionDays { get; set; } = 365;
        public int MaxScriptSizeKb { get; set; } = 2048;
        /// <summary>Empty = &lt;settings dir&gt;/history.</summary>
        public string Folder { get; set; } = "";
        public string DefaultFilter { get; set; } = "lastWeek";
    }

    /// <summary>Checking GitHub for new Quill releases (Quill > Check for Updates checks whenever asked).</summary>
    public sealed class UpdateSettings
    {
        public bool CheckAutomatically { get; set; } = true;
        /// <summary>Check each time SSMS starts, however recently the last check was.</summary>
        public bool CheckOnStartup { get; set; } = true;
        /// <summary>How often to check while SSMS stays open (and at its start when CheckOnStartup is off).</summary>
        public UpdateFrequency Frequency { get; set; } = UpdateFrequency.Daily;
        public bool IncludePrereleases { get; set; }
    }

    public enum UpdateFrequency
    {
        Daily,
        Weekly,
    }

    /// <summary>Names for untitled query windows, Quill's tab list, and getting closed windows back.</summary>
    public sealed class TabSettings
    {
        /// <summary>Name untitled query windows (SQLQuery1.sql ...) from the SQL in them.</summary>
        public bool SmartNames { get; set; } = true;
        /// <summary>Longer names end in an ellipsis.</summary>
        public int MaxNameLength { get; set; } = 40;
        /// <summary>
        /// Tabs show SSMS's server, database and login after the name; off, the name alone (the connection is in the
        /// tab's tooltip).
        /// </summary>
        public bool ConnectionOnTab { get; set; }
        /// <summary>The tab well's list button (at the end of the tabs) opens Quill's tab list instead of SSMS's.</summary>
        public bool ReplaceListButton { get; set; } = true;
        /// <summary>
        /// Ctrl+Tab and Ctrl+Shift+Tab go through the open windows in Quill's tab list, with each one's SQL, instead
        /// of SSMS's window switcher.
        /// </summary>
        public bool CtrlTabSwitcher { get; set; } = true;
        /// <summary>The order Ctrl+Tab goes through the windows in.</summary>
        public TabSwitchOrder CtrlTabOrder { get; set; } = TabSwitchOrder.TabOrder;
        /// <summary>Keep each query window's text as you work, to reopen closed windows and get them back after SSMS ends.</summary>
        public bool KeepText { get; set; } = true;
        /// <summary>
        /// When SSMS ended with query windows still open, a note at the next start offers them back. They are in
        /// Quill's tab list either way.
        /// </summary>
        public bool OfferRecovered { get; set; } = true;
        /// <summary>
        /// Closing an untitled query window (or Close All and the like) doesn't ask to save it: Quill keeps its SQL
        /// (KeepText), so the tab list and Ctrl+Shift+T reopen it. Windows with a file of their own still ask.
        /// </summary>
        public bool SkipSavePromptOnClose { get; set; }
        /// <summary>
        /// Closing SSMS doesn't ask to save untitled query windows: Quill keeps their SQL (KeepText) and offers them
        /// back at the next start. Windows with a file of their own still ask.
        /// </summary>
        public bool SkipSavePromptOnExit { get; set; }
        /// <summary>Days to keep closed windows; 0 keeps them forever.</summary>
        public int KeepClosedDays { get; set; } = 365;
        /// <summary>Bigger windows are listed, but their text is not kept.</summary>
        public int MaxTextKb { get; set; } = 4096;
        /// <summary>Empty = &lt;settings dir&gt;/tabs.</summary>
        public string Folder { get; set; } = "";
    }

    /// <summary>The order Ctrl+Tab goes through the open windows in (<see cref="TabSettings.CtrlTabOrder"/>).</summary>
    public enum TabSwitchOrder
    {
        /// <summary>The order of the tabs, left to right.</summary>
        TabOrder,
        /// <summary>The window you were in last comes next, as SSMS's own switcher does.</summary>
        RecentlyUsed,
    }

    public sealed class CaptionSettings
    {
        public bool ChangeMainWindowTitle { get; set; } = true;
        public string MainWindowTemplate { get; set; } = "[$Project$ - ]$File$[ - $Server$.$Database$ ($User$)]";
        public bool ChangeTabCaption { get; set; } = true;
        public string TabTemplate { get; set; } = "$File$[ - $Server$.$Database$ ($User$)]";
        /// <summary>
        /// Older files: the badge of every query tab whose environment has none of its own. Quill Settings moves it
        /// into those environments (EnvironmentResolver.MoveTabBadge); until then the hosts still show it.
        /// </summary>
        public string TabBadge { get; set; } = "";
        public bool AdjustTabWidth { get; set; }
    }

    /// <summary>When the editor shows a thin environment-colored bar above the text.</summary>
    /// <summary>Where an environment's color (Environments / EnvironmentRules) is shown in SSMS.</summary>
    public sealed class TabColorSettings
    {
        /// <summary>Tint the query window's document tab.</summary>
        public bool ColorTabs { get; set; } = true;
        /// <summary>Color the query window's own status bar (server, login, database).</summary>
        public bool ColorStatusBar { get; set; } = true;
        /// <summary>A bar in the environment's color above the editor of every query window with one.</summary>
        public bool EditorBar { get; set; }
        /// <summary>
        /// What the bar above the editor says, from the caption placeholders ($Environment$, $Server$ ...); empty:
        /// a thin bar with no text.
        /// </summary>
        public string EditorBarText { get; set; } = "$Environment$[ - $Server$[.$Database$]]";
    }

    public enum SummaryPanelVisibility { Never, Always, WhenMultipleCellsSelected }

    public sealed class ResultGridSettings
    {
        public SummaryPanelVisibility SummaryPanel { get; set; } = SummaryPanelVisibility.Always;
        public int DecimalPlaces { get; set; } = 2;
        /// <summary>Most cells read for the summary; a bigger selection shows the aggregates of its first N cells.</summary>
        public int MaxSummaryCells { get; set; } = 100000;
        /// <summary>Shade every other row of the results grid, so a wide row is easier to follow across the screen.</summary>
        public bool StripeRows { get; set; } = true;
        /// <summary>
        /// How far the shaded rows move from the cell background, in percent: toward white on a dark background,
        /// toward black on a light one. Clamped to 1-40.
        /// </summary>
        public int StripeAmount { get; set; } = 6;
    }

    /// <summary>Extras on top of VsVim (SSMS 21 and later, when VsVim is installed).</summary>
    public sealed class VimSettings
    {
        /// <summary>
        /// vim-surround's ys, yss, cs, ds and visual S, with quotes, brackets and other punctuation. . does not
        /// repeat them (VsVim's repeat only knows its own commands).
        /// </summary>
        public bool Surround { get; set; } = true;

        /// <summary>g; and g, go back and forward through the places the text was changed (Vim's change list, which VsVim lacks).</summary>
        public bool ChangeList { get; set; } = true;
    }

    public sealed class ObjectExplorerSettings
    {
        /// <summary>
        /// In a dark SSMS theme, draw Object Explorer's tree with Windows' dark tree style: arrows instead of
        /// the light [+]/[-] boxes, and a dark selection when the pane does not have focus.
        /// </summary>
        public bool DarkTree { get; set; } = true;

        // Before the Servers list: a query window on the database a rule named when Object Explorer connected,
        // with switches for all rules. Carried over into QuillSettings.Servers (FromJson).
        [HiddenSetting] public bool OpenQueryOnConnect { get; set; } = true;
        [HiddenSetting] public bool OpenQuerySelectsDatabase { get; set; } = true;
        [HiddenSetting] public List<OpenQueryRule> OpenQueryRules { get; set; } = new List<OpenQueryRule>();
    }

    public sealed class OpenQueryRule
    {
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Server name as shown in Object Explorer; * and ? wildcards. ".", "(local)" and "localhost" match a
        /// rule naming this machine, and the other way round.
        /// </summary>
        public string Server { get; set; } = "";

        /// <summary>Database the new query window opens on.</summary>
        public string Database { get; set; } = "";
    }

    public sealed class CsvExportSettings
    {
        public bool Unicode { get; set; } = true;
        public bool Header { get; set; } = true;
        public string Quote { get; set; } = "\"";
        public bool ForceQuote { get; set; }
        /// <summary>",", ";", "\t" or " ".</summary>
        public string Separator { get; set; } = ",";
    }
}
