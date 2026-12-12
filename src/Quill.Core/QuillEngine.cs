using System;
using System.Collections.Generic;
using Quill.Core.Analysis;
using Quill.Core.Completion;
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

        public QuillEngine(QuillSettings settings, FormatProfile profile)
        {
            Settings = settings ?? new QuillSettings();
            Profile = profile ?? new FormatProfile();
            _formatter = new SqlFormatter(Profile, Settings.Formatting);
            _completion = new CompletionEngine(Settings.Completion, Profile, Settings.Formatting.SqlVersion, Settings.Formatting);
        }

        public QuillSettings Settings { get; }
        public FormatProfile Profile { get; }

        /// <summary>Loads settings.json and the active profile from a settings store.</summary>
        public static QuillEngine Load(SettingsStore store = null)
        {
            store = store ?? new SettingsStore();
            var settings = store.LoadSettings();
            return new QuillEngine(settings, store.LoadActiveProfile(settings));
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
