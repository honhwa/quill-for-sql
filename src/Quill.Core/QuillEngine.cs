using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Analysis;
using Quill.Core.Completion;
using Quill.Core.Crud;
using Quill.Core.Formatting;
using Quill.Core.Settings;

namespace Quill.Core
{
    /// <summary>
    /// The one entry point hosts use. Immutable and thread-safe: when settings change, create a new
    /// engine (see <see cref="Load"/>) and swap it in.
    /// </summary>
    public sealed class QuillEngine
    {
        private readonly SqlFormatter _formatter;
        private readonly CompletionEngine _completion;
        private readonly TypingCase _typingCase;

        /// <summary>An engine with the built-in snippets.</summary>
        public QuillEngine(QuillSettings settings, FormatProfile profile)
            : this(settings, profile, null)
        {
        }

        /// <param name="snippets">The snippets for completion (snippets.json); null means the built-in set.</param>
        public QuillEngine(QuillSettings settings, FormatProfile profile, IReadOnlyList<Snippet> snippets)
        {
            Settings = settings ?? new QuillSettings();
            Profile = profile ?? new FormatProfile();
            Snippets = (snippets ?? SnippetLibrary.CreateDefaults()).Where(s => s != null).ToList().AsReadOnly();
            _formatter = new SqlFormatter(Profile, Settings.Formatting);
            _completion = new CompletionEngine(Settings.Completion, Profile, Settings.Formatting.SqlVersion, Settings.Formatting, Snippets);
            _typingCase = new TypingCase(Profile, Settings.Formatting.SqlVersion);
        }

        public QuillSettings Settings { get; }
        public FormatProfile Profile { get; }
        /// <summary>The snippets completion offers.</summary>
        public IReadOnlyList<Snippet> Snippets { get; }

        /// <summary>Loads settings.json and the active profile from a settings store.</summary>
        public static QuillEngine Load(SettingsStore store = null)
        {
            store = store ?? new SettingsStore();
            var settings = store.LoadSettings();
            var profile = store.LoadActiveProfile(settings);
            return new QuillEngine(settings, profile, store.LoadSnippets());
        }

        /// <summary>Format Document (Ctrl+K, Ctrl+D; vim gg=G).</summary>
        public FormatResult FormatDocument(string text) => Guard(() => _formatter.FormatDocument(text ?? ""));

        /// <summary>
        /// Format Selection (Ctrl+K, Ctrl+F; the vim = operator). The range is widened to the whole
        /// statements it touches; an empty range means the statement at <paramref name="start"/>.
        /// </summary>
        public FormatResult FormatRange(string text, int start, int length) =>
            Guard(() => _formatter.FormatRange(text ?? "", Clamp(text, start), Clamp(text, start + Math.Max(0, length))));

        /// <summary>Format Current Statement (Ctrl+K, Ctrl+J): the innermost statement at the caret.</summary>
        public FormatResult FormatStatementAt(string text, int offset) =>
            Guard(() => _formatter.FormatRange(text ?? "", Clamp(text, offset), Clamp(text, offset)));

        /// <summary>
        /// Called after a ';' was typed at <paramref name="semicolonOffset"/>. Formats the statement it
        /// terminates. Returns an unchanged result when the statement does not parse yet.
        /// </summary>
        public FormatResult FormatCompletedStatement(string text, int semicolonOffset) =>
            Guard(() => _formatter.FormatRange(text ?? "", Clamp(text, semicolonOffset), Clamp(text, semicolonOffset), quiet: true));

        // Overloads taking database spellings for the text case option "Identifier case: as in database".
        // Hosts pass names only from metadata they already have loaded; null behaves like the overloads above.

        /// <summary>Format Document, spelling known identifiers as the database does.</summary>
        public FormatResult FormatDocument(string text, IdentifierCatalog names) => Guard(() => _formatter.FormatDocument(text ?? "", names));

        /// <summary>Format Selection, spelling known identifiers as the database does.</summary>
        public FormatResult FormatRange(string text, int start, int length, IdentifierCatalog names) =>
            Guard(() => _formatter.FormatRange(text ?? "", Clamp(text, start), Clamp(text, start + Math.Max(0, length)), names: names));

        /// <summary>Format Current Statement, spelling known identifiers as the database does.</summary>
        public FormatResult FormatStatementAt(string text, int offset, IdentifierCatalog names) =>
            Guard(() => _formatter.FormatRange(text ?? "", Clamp(text, offset), Clamp(text, offset), names: names));

        /// <summary>Format on ';', spelling known identifiers as the database does.</summary>
        public FormatResult FormatCompletedStatement(string text, int semicolonOffset, IdentifierCatalog names) =>
            Guard(() => _formatter.FormatRange(text ?? "", Clamp(text, semicolonOffset), Clamp(text, semicolonOffset), quiet: true, names: names));

        /// <summary>
        /// Keyword case while typing (formatting.formatWordsWhileTyping). Call after a space, tab, line break,
        /// '(', ')', ',' or ';' was typed, with <paramref name="caret"/> just after it: returns the edit that gives
        /// the word before it the profile's keyword, function or data type case, or null (setting off, not a
        /// keyword in this context, already cased, or inside a comment, string or quoted name). Only the text
        /// before the caret is read. The edit never changes the text's length.
        /// </summary>
        public TextEdit? CaseWordBeforeCaret(string text, int caret)
        {
            if (!Settings.Formatting.FormatWordsWhileTyping || string.IsNullOrEmpty(text)) return null;
            try
            {
                return _typingCase.WordBeforeCaret(text, Clamp(text, caret));
            }
            catch (Exception)
            {
                return null; // never let a typing helper disturb the editor
            }
        }

        /// <summary>
        /// Cheap pre-check for <see cref="CaseWordBeforeCaret"/> that hosts can run on every keystroke before
        /// fetching the document text: false when the setting is off or no case style would change the word.
        /// </summary>
        public bool MayRecaseWord(string word)
        {
            if (!Settings.Formatting.FormatWordsWhileTyping) return false;
            try
            {
                return _typingCase.MayRecase(word);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The characters that finish a word for <see cref="CaseWordBeforeCaret"/>.</summary>
        public static bool IsWordDelimiter(char c) => TypingCase.IsDelimiter(c);

        /// <summary>Span of the innermost statement at an offset, or null.</summary>
        public TextSpan? FindStatementAt(string text, int offset) => _formatter.FindStatementAt(text ?? "", Clamp(text, offset));

        /// <summary>Destructive statements (UPDATE/DELETE without WHERE, TRUNCATE, DROP) in a script about to run.</summary>
        public IReadOnlyList<ExecutionWarning> FindDestructiveStatements(string sql) =>
            new ExecutionWarningAnalyzer(Settings.ExecutionWarnings, Settings.Formatting.SqlVersion).Analyze(sql ?? "");

        /// <summary>
        /// The warnings that should block execution on this connection, after applying the
        /// environment's DELETE/DROP/TRUNCATE/UPDATE switches. Empty means run without asking.
        /// </summary>
        public IReadOnlyList<ExecutionWarning> CheckExecution(string sql, string server, string database)
        {
            if (!Settings.ExecutionWarnings.Enabled) return Array.Empty<ExecutionWarning>();
            if (sql != null && sql.Length > Settings.ExecutionWarnings.MaxScriptSizeKb * 1024) return Array.Empty<ExecutionWarning>();
            var env = ResolveEnvironment(server, database);
            var result = new List<ExecutionWarning>();
            foreach (var w in FindDestructiveStatements(sql))
                if (env.Warns(w.Kind)) result.Add(w);
            return result;
        }

        /// <summary>The environment (Production, Sandbox, ...) a server/database belongs to, for tab colors and warnings.</summary>
        public EnvironmentDefinition ResolveEnvironment(string server, string database) =>
            EnvironmentResolver.Resolve(Settings, server, database);

        /// <summary>Transactions a script opens (BEGIN TRAN) and leaves open, for the open transaction reminder.</summary>
        public OpenTransactionInfo FindOpenTransactions(string sql) =>
            OpenTransactionAnalyzer.Analyze(sql ?? "", Settings.Formatting.SqlVersion);

        /// <summary>
        /// The query tab caption from Caption.TabTemplate, or null when tab captions are off or the template
        /// renders empty (the host then keeps its own caption).
        /// </summary>
        public string TabCaption(CaptionValues values) =>
            Settings.Caption?.ChangeTabCaption == true ? NullIfEmpty(CaptionTemplate.Render(Settings.Caption.TabTemplate, values)) : null;

        /// <summary>The main window title from Caption.MainWindowTemplate, or null when it is off or renders empty.</summary>
        public string MainWindowCaption(CaptionValues values) =>
            Settings.Caption?.ChangeMainWindowTitle == true ? NullIfEmpty(CaptionTemplate.Render(Settings.Caption.MainWindowTemplate, values)) : null;

        /// <summary>The longest tab badge; a longer one ends in an ellipsis.</summary>
        public const int MaxTabBadgeLength = 30;

        /// <summary>
        /// The query tab badge: the connection's environment's (EnvironmentDefinition.Badge; (Not specified)'s for a
        /// server without one), with the caption placeholders filled in, else the Caption.TabBadge of an older file;
        /// null for none, and for a window that is not connected. $Server$ is the short name there
        /// (<see cref="CaptionValues.ShortServer"/>): a badge has little room.
        /// </summary>
        public string TabBadge(CaptionValues values)
        {
            if (string.IsNullOrEmpty(values?.Server)) return null;
            var template = EnvironmentBadge(values.Environment) ?? Settings.Caption?.TabBadge;
            if (string.IsNullOrWhiteSpace(template)) return null;
            var shown = values.Copy();
            shown.Server = CaptionValues.ShortServer(shown.Server);
            var text = NullIfEmpty(CaptionTemplate.Render(template.Trim(), shown)?.Trim());
            if (text != null && text.Length > MaxTabBadgeLength) text = text.Substring(0, MaxTabBadgeLength - 1).TrimEnd() + "\u2026";
            return text;
        }

        /// <summary>The badge set on an environment, by its name ("" is (Not specified)); null for none.</summary>
        private string EnvironmentBadge(string environment)
        {
            if (Settings.Environments == null) return null;
            string name = string.IsNullOrEmpty(environment) ? EnvironmentDefinition.NotSpecified : environment;
            var badge = Settings.Environments.FirstOrDefault(e => string.Equals(e?.Name, name, StringComparison.OrdinalIgnoreCase))?.Badge;
            return string.IsNullOrWhiteSpace(badge) ? null : badge;
        }

        /// <summary>
        /// The text of the bar above the editor from TabColors.EditorBarText: what comes before its first | on the
        /// left, and what follows it in <paramref name="right"/>, right-aligned (\| is a | in the text). The template
        /// is split before its values are filled in, so a | in a name does not split it. Null for none.
        /// </summary>
        public string EditorBarText(CaptionValues values, out string right)
        {
            right = null;
            var template = Settings.TabColors?.EditorBarText;
            if (string.IsNullOrWhiteSpace(template)) return null;
            int split = -1;
            for (int i = 0; i < template.Length; i++)
            {
                if (template[i] == '\\') i++;
                else if (template[i] == '|') { split = i; break; }
            }
            string Part(string t) => NullIfEmpty(CaptionTemplate.Render(t.Replace("\\|", "|"), values));
            if (split < 0) return Part(template);
            right = Part(template.Substring(split + 1));
            return Part(template.Substring(0, split));
        }

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        /// <summary>The completion list at the caret. Never throws; an analysis error gives an empty list.</summary>
        public CompletionList Complete(string text, int caret, ICompletionMetadata metadata)
        {
            try
            {
                return _completion.Complete(text ?? "", Clamp(text, caret), metadata);
            }
            catch (Exception)
            {
                return CompletionList.Empty;
            }
        }

        /// <summary>
        /// Tab expansion at the caret: "*" to the column list, "alter procedure name" to the definition.
        /// Null when there is nothing to expand (the host then lets Tab through).
        /// </summary>
        public ExpansionEdit ExpandAtCaret(string text, int caret, ICompletionMetadata metadata)
        {
            try
            {
                return _completion.TryExpand(text ?? "", Clamp(text, caret), metadata);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>What Tab would expand at the caret, without fetching anything: for the "Press Tab" hint.</summary>
        public ExpansionKind ExpansionAt(string text, int caret, ICompletionMetadata metadata)
        {
            try
            {
                return _completion.ExpansionAt(text ?? "", Clamp(text, caret), metadata);
            }
            catch (Exception)
            {
                return ExpansionKind.None;
            }
        }

        /// <summary>Above this many rows a paste is not formatted (the formatter would hold the editor up).</summary>
        public const int MaxFormattedPasteRows = 2000;

        /// <summary>
        /// Paste as INSERT: rows copied from a results grid (<paramref name="clipboard"/>, with or without the column
        /// names) as INSERT statements, or into a temp table created for them, formatted with the profile. Replaces
        /// [start, start + length) as a snippet whose first placeholder is the table's name. Null when the clipboard
        /// does not hold rows.
        /// </summary>
        public SnippetExpansion PasteAsInsert(string clipboard, bool tempTable, string text, int start, int length, System.Globalization.CultureInfo culture = null) =>
            PasteAsInsert(PlanPaste(clipboard, culture), tempTable, text, start, length);

        /// <summary>The rows in <paramref name="clipboard"/> with Quill's guesses for their columns, or null when it holds no rows.</summary>
        public Results.PastePlan PlanPaste(string clipboard, System.Globalization.CultureInfo culture = null)
        {
            try
            {
                return Results.PastePlan.From(Results.CopiedRows.Parse(clipboard, culture), culture);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Paste as INSERT for a plan, into a temp table created for the rows when the plan names one (#name).</summary>
        public SnippetExpansion PasteAsInsert(Results.PastePlan plan, string text, int start, int length) =>
            plan == null ? null : PasteAsInsert(plan, plan.TempTable, text, start, length);

        /// <summary>
        /// Paste as INSERT for a plan (its table, names, types and the columns left out), formatted with the profile.
        /// Replaces [start, start + length); the table's name is a placeholder while the plan names none. Null on failure.
        /// </summary>
        public SnippetExpansion PasteAsInsert(Results.PastePlan plan, bool tempTable, string text, int start, int length)
        {
            if (plan == null) return null;
            try
            {
                bool format = plan.Rows.Rows.Count <= MaxFormattedPasteRows;
                var textCase = Profile.TextCase ?? new TextCaseOptions();
                string sql = Results.RowsAsInsert.Sql(plan, tempTable, Settings.Completion.Bracketing, Settings.Formatting.SqlVersion,
                    format ? null : (Func<string, string>)(k => CaseOf(k, textCase.Keyword)), format ? null : (Func<string, string>)(t => CaseOf(t, textCase.DataType)));
                if (format)
                {
                    var formatted = new Formatting.SqlFormatter(PasteProfile(), Settings.Formatting).FormatDocument(sql);
                    if (formatted.Success) sql = formatted.ApplyTo(sql);
                }
                var body = Results.RowsAsInsert.SnippetBody(sql.TrimEnd(), tempTable, plan.Table);
                return SnippetExpander.Expand(new Snippet { Body = body }, text ?? "", Clamp(text, start), Math.Max(0, length), Profile, null, false, Settings.Formatting.SqlVersion);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// An object's columns as T-SQL column definitions, one per line ("Id BIGINT NOT NULL,"), with names bracketed
        /// and keywords and types cased as the settings say: to declare a temp table or a table variable shaped like it.
        /// Identity and computed columns come as plain columns of their type. Null when it has no columns.
        /// </summary>
        public string ColumnDefinitions(DbObject o)
        {
            if (o?.Columns == null || o.Columns.Count == 0) return null;
            var textCase = Profile.TextCase ?? new TextCaseOptions();
            var lines = o.Columns.Select(c =>
            {
                var line = new System.Text.StringBuilder(Identifiers.Format(c.Name, Settings.Completion.Bracketing));
                if (!string.IsNullOrEmpty(c.DataType)) line.Append(' ').Append(BatchAnalysis.ApplyCase(textCase.DataType, c.DataType));
                line.Append(' ').Append(BatchAnalysis.ApplyCase(textCase.Keyword, c.Nullable && !c.IsIdentity ? "NULL" : "NOT NULL"));
                return line.ToString();
            });
            return string.Join("," + Environment.NewLine, lines);
        }

        private static string CaseOf(string word, CaseStyle style)
        {
            switch (style)
            {
                case CaseStyle.Upper: return word.ToUpperInvariant();
                case CaseStyle.InitialCaps:
                case CaseStyle.InitialCapsEachWord:
                    return string.Join(" ", word.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w.Substring(1)));
                default: return word;
            }
        }

        /// <summary>The profile with each VALUES row on one line, however wide: pasted rows read as a table.</summary>
        private FormatProfile PasteProfile()
        {
            var p = Profile.Clone();
            var v = p.Insert.Values;
            v.StackRows = true;
            v.Stack = StackMode.SingleLine;
            v.BreakAfterOpenBrace = v.BreakBeforeCloseBrace = false;
            p.Text.RightMargin = Math.Max(p.Text.RightMargin, 100000);
            return p;
        }

        /// <summary>
        /// A snippet committed from the completion list: replaces [start, start + length) (the typed shortcut) with
        /// the expanded body, following the document's newlines, the line's indentation and the profile's indent
        /// unit. Null on failure.
        /// </summary>
        public SnippetExpansion ExpandSnippet(string text, int start, int length, Snippet snippet, string selectedText = null)
        {
            if (snippet == null) return null;
            try
            {
                return SnippetExpander.Expand(snippet, text ?? "", Clamp(text, start), Math.Max(0, length), Profile, selectedText, Settings.Formatting.FormatWordsWhileTyping, Settings.Formatting.SqlVersion);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Parameter info: the procedure or function call around the caret (EXEC arguments, user functions,
        /// common built-ins) and the argument the caret is in. Null when there is none. Never throws.
        /// </summary>
        public SignatureHelpResult SignatureAt(string text, int caret, ICompletionMetadata metadata)
        {
            try
            {
                return SignatureHelpAnalyzer.Analyze(text ?? "", Clamp(text, caret), metadata, SqlVersion);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// "Commit snippets immediately" (completion.commitSnippetsImmediately): the expansion of the snippet whose
        /// shortcut ends at the caret, where a snippet fits. Null when there is none (the host then lets Tab through).
        /// </summary>
        public SnippetExpansion ExpandSnippetAtCaret(string text, int caret)
        {
            try
            {
                return SnippetCompletion.ExpandAtCaret(text ?? "", Clamp(text, caret), Snippets, Profile, Settings.Formatting.SqlVersion, Settings.Formatting.FormatWordsWhileTyping);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Highlight occurrences: spans of every reference to the identifier at the caret, in its scope (the
        /// caret's own one included). Empty on keywords, literals and comments. Metadata, when given, tells
        /// which table an unqualified column belongs to. Never throws.
        /// </summary>
        public IReadOnlyList<TextSpan> OccurrencesAt(string text, int caret, ICompletionMetadata metadata = null)
        {
            try
            {
                return Occurrences.Find(text ?? "", Clamp(text, caret), metadata, SqlVersion);
            }
            catch (Exception)
            {
                return Array.Empty<TextSpan>();
            }
        }

        /// <summary>
        /// The table alias at <paramref name="offset"/>, declared there or referenced there (c.Col, update c), with
        /// every reference that binds to it, for renaming it (<see cref="AliasRename.RenameTo"/>). Null when the
        /// token is not an alias. Never throws.
        /// </summary>
        public AliasRename AliasAt(string text, int offset)
        {
            try
            {
                return AliasRename.Find(text ?? "", Clamp(text, offset), SqlVersion, declarationOnly: false);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// A rename typed over an alias's declaration and not applied yet, checked against the text as it is now
        /// (with any other edits made since): at <paramref name="start"/> the declaration reads a new name where it
        /// read <paramref name="oldDeclaration"/> ("c", "[c]"). The references still naming the old alias, and the
        /// edits that rename them (offsets in <paramref name="text"/>). Null when it reads the old name again, is no
        /// longer an alias declared there, or nothing refers to the old name. Never throws.
        /// </summary>
        public PendingAliasRename PendingAliasRename(string text, int start, string oldDeclaration)
        {
            try
            {
                return Completion.PendingAliasRename.Find(text, start, oldDeclaration, SqlVersion);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Like <see cref="AliasAt"/>, but only where the alias is declared ("from Customer c|"): what an editor
        /// checks when the user starts typing over an alias, to offer renaming its references. Never throws.
        /// </summary>
        public AliasRename AliasDeclarationAt(string text, int offset)
        {
            try
            {
                return AliasRename.Find(text ?? "", Clamp(text, offset), SqlVersion, declarationOnly: true);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private int SqlVersion => Settings.Formatting.SqlVersion <= 0 ? 170 : Settings.Formatting.SqlVersion;

        /// <summary>The database a USE before the caret switched to, or null.</summary>
        public string DatabaseInUse(string text, int caret)
        {
            try
            {
                return _completion.DatabaseInUse(text, caret);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Generate CRUD Procedures for a table (settings.crud), formatted with the active profile. A non-empty
        /// <paramref name="database"/> adds a USE at the top. Never throws.
        /// </summary>
        public CrudResult GenerateCrud(DbObject table, string database = null)
        {
            try
            {
                return new CrudGenerator(Settings.Crud, Settings.Completion.Bracketing).Generate(table, database, FormatDocument);
            }
            catch (Exception ex)
            {
                return CrudResult.Failed("Quill CRUD generation error: " + ex.Message);
            }
        }

        private static int Clamp(string text, int offset) => Math.Max(0, Math.Min(offset, text?.Length ?? 0));

        private static FormatResult Guard(Func<FormatResult> f)
        {
            try
            {
                return f();
            }
            catch (Exception ex)
            {
                // A formatter bug must never take the host down or touch the document.
                return FormatResult.Failed("Quill formatter error: " + ex.Message);
            }
        }
    }
}
