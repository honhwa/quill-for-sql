using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Quill.LanguageServer.Documents;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Completion
{
    /// <summary>
    /// Turns Quill's <see cref="CompletionList"/> into LSP items. Every item replaces the word at the caret
    /// (a single-line range that contains the caret, as LSP requires), carries Quill's rank as sortText, and
    /// a filterText that matches what the client filters with (the text from the range start to the caret,
    /// including a leading [ or ").
    /// </summary>
    internal static class CompletionConverter
    {
        /// <summary>Client command that runs quill/expandAtCaret at the cursor and applies the result.</summary>
        public const string ExpandCommand = "quill.expandAtCursor";

        public const string StarExpansionLabel = "Expand * to columns";
        public const string AlterExpansionLabel = "Fill in the ALTER definition";
        public const string ParametersExpansionLabel = "Insert the parameters";

        /// <summary>The result of a conversion: the LSP list and each item's documentation (for completionItem/resolve).</summary>
        public sealed class Result
        {
            public LspCompletionList List { get; set; }
            /// <summary>A string, or <see cref="MarkupContent"/> for database objects.</summary>
            public object[] Documentation { get; set; }
        }

        /// <param name="listId">Stored in each item's data so completionItem/resolve can find its documentation.</param>
        /// <param name="expansion">A Tab expansion that applies at the caret: listed first, and run by <see cref="ExpandCommand"/>.</param>
        /// <param name="engine">Expands snippet items with their placeholders as tab stops (plain text when null).</param>
        public static Result Convert(TextDocument doc, int caret, CompletionList list, ExpansionEdit expansion, CompletionSettings settings, bool incomplete, int listId, QuillEngine engine = null)
        {
            string text = doc.Text;
            caret = Math.Max(0, Math.Min(caret, text.Length));
            var (start, end) = ReplaceSpan(doc, caret, list);
            var range = doc.Lines.ToRange(start, end);
            string typed = text.Substring(start, caret - start);
            string quote = typed.Length > 0 && (typed[0] == '[' || typed[0] == '"') ? typed.Substring(0, 1) : "";

            // Quill's ranking for what was typed so far. Items that do not match it are dropped: the client
            // asks again when the word gets shorter, and longer words only ever match fewer items.
            var ranked = CompletionMatcher.FilterAndSort(list.Items, list.Prefix ?? "", settings);
            int count = ranked.Count + (expansion != null ? 1 : 0);
            string sortFormat = "D" + Math.Max(5, count.ToString(CultureInfo.InvariantCulture).Length).ToString(CultureInfo.InvariantCulture);

            var items = new List<LspCompletionItem>(count);
            var docs = new object[count];
            if (expansion != null)
            {
                bool star = caret > 0 && text[caret - 1] == '*';
                var kind = expansion.Kind != ExpansionKind.None ? expansion.Kind : star ? ExpansionKind.Columns : ExpansionKind.Definition;
                string label = kind == ExpansionKind.Columns ? StarExpansionLabel : kind == ExpansionKind.Parameters ? ParametersExpansionLabel : AlterExpansionLabel;
                // The parameters' defaults come from the definition, which is only read when the item is accepted.
                docs[0] = kind == ExpansionKind.Columns ? "Replaces * with the column list:\n\n" + Preview(expansion.NewText)
                    : kind == ExpansionKind.Parameters ? "Adds the procedure's parameters, each set to its default (null when it has none)."
                    : "Replaces the statement with the object's stored definition, as ALTER.";
                // The item changes nothing itself (it rewrites the "*" or the name with the same text); the
                // command expands at the cursor once it is accepted. The span never is empty, so the client
                // always has text to insert and filters this item by exactly what it rewrites.
                int noOpStart = star && start == caret ? caret - 1 : start;
                int noOpEnd = star && start == caret ? caret : end;
                items.Add(new LspCompletionItem
                {
                    Label = label,
                    Kind = LspCompletionItemKind.Snippet,
                    Detail = "Quill (Tab in SSMS)",
                    Preselect = true,
                    SortText = 0.ToString(sortFormat, CultureInfo.InvariantCulture),
                    FilterText = text.Substring(noOpStart, caret - noOpStart),
                    TextEdit = new LspTextEdit { Range = doc.Lines.ToRange(noOpStart, noOpEnd), NewText = text.Substring(noOpStart, noOpEnd - noOpStart) },
                    Command = ExpandCommandFor(label),
                    Data = new[] { listId, 0 },
                });
            }

            foreach (var item in ranked)
            {
                int index = items.Count;
                var (detail, documentation) = SplitDescription(item.Description);
                var markdown = item.Object != null ? ObjectMarkdown(item.Object) : null;
                docs[index] = markdown != null ? new MarkupContent { Kind = MarkupContent.Markdown, Value = markdown } : (object)documentation;
                var lsp = new LspCompletionItem
                {
                    Label = item.Label,
                    Kind = KindOf(item.Kind),
                    Detail = detail,
                    SortText = index.ToString(sortFormat, CultureInfo.InvariantCulture),
                    FilterText = quote + item.Match,
                    TextEdit = new LspTextEdit { Range = range, NewText = item.InsertText ?? "" },
                    Data = docs[index] != null ? new[] { listId, index } : null,
                };
                string insert = item.InsertText ?? "";
                // A table picked after JOIN: the list comes back with its ON conditions.
                if (item.ThenList) lsp.Command = new LspCommand { Title = "Suggest", Command = "editor.action.triggerSuggest" };
                if (item.CaretOffset.HasValue && item.CaretOffset.Value >= 0 && item.CaretOffset.Value < insert.Length)
                {
                    lsp.InsertTextFormat = InsertTextFormat.Snippet;
                    lsp.TextEdit.NewText = EscapeSnippet(insert.Substring(0, item.CaretOffset.Value)) + "$0" + EscapeSnippet(insert.Substring(item.CaretOffset.Value));
                }
                if (item.Snippet != null && engine != null)
                {
                    var snippet = SnippetText(engine.ExpandSnippet(text, start, end - start, item.Snippet));
                    if (snippet != null)
                    {
                        lsp.InsertTextFormat = InsertTextFormat.Snippet;
                        lsp.TextEdit.NewText = snippet;
                        insert = snippet;
                    }
                }
                // Join suggestions and snippets span lines and are already indented: insert them as they are.
                if (insert.IndexOf('\n') >= 0 || insert.IndexOf('\r') >= 0) lsp.InsertTextMode = InsertTextMode.AsIs;
                if (item.ExpandsDefinition) lsp.Command = ExpandCommandFor(AlterExpansionLabel);
                items.Add(lsp);
            }

            return new Result
            {
                List = new LspCompletionList { IsIncomplete = incomplete, Items = items },
                Documentation = docs,
            };
        }

        /// <summary>
        /// The span the items replace: Quill's word at the caret, kept on the caret's line and made to contain
        /// the caret (both LSP requirements).
        /// </summary>
        internal static (int start, int end) ReplaceSpan(TextDocument doc, int caret, CompletionList list)
        {
            string text = doc.Text;
            int start = Math.Max(0, Math.Min(list.ReplaceStart, text.Length));
            int end = Math.Max(start, Math.Min(start + Math.Max(0, list.ReplaceLength), text.Length));
            if (start > caret) start = caret;
            if (end < caret) end = caret;

            var position = doc.Lines.ToPosition(caret);
            int lineStart = doc.Lines.ToOffset(new Position(position.Line, 0));
            int lineEnd = doc.Lines.ToOffset(new Position(position.Line, int.MaxValue));
            return (Math.Max(start, lineStart), Math.Min(end, Math.Max(caret, lineEnd)));
        }

        /// <summary>
        /// A table's or view's columns (or a procedure's parameters) as a Markdown table, with the estimated row
        /// count; null when the object has neither.
        /// </summary>
        internal static string ObjectMarkdown(DbObject o)
        {
            if (o.Columns.Count == 0 && o.Parameters.Count == 0) return null;
            var sb = new StringBuilder();
            if (o.Parameters.Count > 0)
            {
                sb.Append("| Parameter | Type | |\n|---|---|---|\n");
                foreach (var p in o.Parameters)
                    sb.Append("| ").Append(Md(p.Name)).Append(" | ").Append(Md(p.DataType)).Append(" | ").Append(p.IsOutput ? "output" : p.HasDefault ? "optional" : "").Append(" |\n");
            }
            if (o.ReturnType != null) sb.Append("\nreturns ").Append(Md(o.ReturnType)).Append("\n");
            if (o.Columns.Count > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("| | Column | Type | |\n|---|---|---|---|\n");
                foreach (var c in o.Columns)
                {
                    string mark = c.IsPrimaryKey ? "PK" : c.IsIndexed ? "IX" : "";
                    string flags = c.IsIdentity ? "identity" : c.IsComputed ? "computed" : c.Nullable ? "" : "not null";
                    sb.Append("| ").Append(mark).Append(" | ").Append(Md(c.Name)).Append(" | ").Append(Md(c.DataType)).Append(" | ").Append(flags).Append(" |\n");
                }
            }
            if (o.RowCount is long rows) sb.Append("\nEst. row count: **").Append(rows.ToString("N0", CultureInfo.InvariantCulture)).Append("**\n");
            return sb.ToString();
        }

        private static string Md(string s) => (s ?? "").Replace("\\", "\\\\").Replace("|", "\\|").Replace("*", "\\*").Replace("_", "\\_");

        /// <summary>First line of a Quill description for detail, the rest (if any) for documentation.</summary>
        internal static (string detail, string documentation) SplitDescription(string description)
        {
            if (string.IsNullOrWhiteSpace(description)) return (null, null);
            var text = description.Replace("\r\n", "\n").Trim('\n');
            int nl = text.IndexOf('\n');
            if (nl < 0) return (text.Trim(), null);
            var rest = text.Substring(nl + 1).Trim('\n');
            return (text.Substring(0, nl).Trim(), rest.Length == 0 ? null : rest);
        }

        internal static int KindOf(CompletionKind kind)
        {
            switch (kind)
            {
                case CompletionKind.Keyword: return LspCompletionItemKind.Keyword;
                case CompletionKind.Database: return LspCompletionItemKind.Module;
                case CompletionKind.Schema: return LspCompletionItemKind.Folder;
                case CompletionKind.Table:
                case CompletionKind.Cte:
                case CompletionKind.TempTable: return LspCompletionItemKind.Class;
                case CompletionKind.View: return LspCompletionItemKind.Interface;
                case CompletionKind.Procedure: return LspCompletionItemKind.Method;
                case CompletionKind.ScalarFunction:
                case CompletionKind.TableFunction:
                case CompletionKind.BuiltinFunction: return LspCompletionItemKind.Function;
                case CompletionKind.Synonym:
                case CompletionKind.Alias: return LspCompletionItemKind.Reference;
                case CompletionKind.TableType: return LspCompletionItemKind.Struct;
                case CompletionKind.Trigger: return LspCompletionItemKind.Event;
                case CompletionKind.Column: return LspCompletionItemKind.Field;
                case CompletionKind.Variable:
                case CompletionKind.Parameter: return LspCompletionItemKind.Variable;
                case CompletionKind.Join:
                case CompletionKind.Snippet: return LspCompletionItemKind.Snippet;
                case CompletionKind.Principal: return LspCompletionItemKind.Value;
                default: return LspCompletionItemKind.Text;
            }
        }

        /// <summary>
        /// An expanded Quill snippet in LSP snippet syntax: each placeholder becomes a tab stop (same-named ones are
        /// linked, numbered in order of first appearance) and $end$ becomes $0. Null when there is nothing to convert.
        /// </summary>
        internal static string SnippetText(SnippetExpansion e)
        {
            if (e == null) return null;
            string body = e.NewText ?? "";
            var marks = new List<(int at, int length, string stop)>();
            var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in e.Fields.OrderBy(f => f.Start))
            {
                int at = f.Start - e.Start;
                if (at < 0 || at + f.Length > body.Length) return null;
                bool first = !numbers.TryGetValue(f.Name, out int n);
                if (first) numbers[f.Name] = n = numbers.Count + 1;
                string value = body.Substring(at, f.Length);
                marks.Add((at, f.Length, first ? "${" + n.ToString(CultureInfo.InvariantCulture) + ":" + EscapeSnippet(value) + "}" : "$" + n.ToString(CultureInfo.InvariantCulture)));
            }
            int end = e.End - e.Start;
            if (end >= 0 && end <= body.Length && !marks.Any(m => end > m.at && end < m.at + m.length)) marks.Add((end, 0, "$0"));
            marks.Sort((a, b) => a.at != b.at ? a.at.CompareTo(b.at) : a.length.CompareTo(b.length));

            var sb = new StringBuilder(body.Length + 16);
            int pos = 0;
            foreach (var (at, length, stop) in marks)
            {
                if (at < pos) return null; // overlapping fields: leave the item as plain text
                sb.Append(EscapeSnippet(body.Substring(pos, at - pos))).Append(stop);
                pos = at + length;
            }
            sb.Append(EscapeSnippet(body.Substring(pos)));
            return sb.ToString();
        }

        /// <summary>Snippet syntax: $, } and \ are literal only when escaped.</summary>
        internal static string EscapeSnippet(string text)
        {
            var sb = new StringBuilder(text.Length + 8);
            foreach (char c in text)
            {
                if (c == '\\' || c == '$' || c == '}') sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static LspCommand ExpandCommandFor(string title) =>
            new LspCommand { Title = title, Command = ExpandCommand, Arguments = new object[] { new ExpandCommandArgs { Quiet = true } } };

        private static string Preview(string text)
        {
            const int MaxLines = 30;
            var lines = text.Replace("\r\n", "\n").Split('\n');
            return string.Join("\n", lines.Take(MaxLines)) + (lines.Length > MaxLines ? $"\n... {lines.Length - MaxLines} more lines" : "");
        }
    }

    /// <summary>Arguments of the quill.expandAtCursor client command.</summary>
    internal sealed class ExpandCommandArgs
    {
        /// <summary>Say nothing when nothing expands (accepting a list item); otherwise the client reports it.</summary>
        public bool Quiet { get; set; }
    }

    /// <summary>When a trigger character ("." or a space) should open a list. Mirrors the SSMS host.</summary>
    internal static class CompletionTriggers
    {
        private static readonly string[] ListAfterKeywords =
        {
            "FROM", "JOIN", "APPLY", "ON", "EXEC", "EXECUTE", "UPDATE", "INTO", "PROC", "PROCEDURE", "FUNCTION", "VIEW",
            "TRIGGER", "USE", "TABLE", "TO", "MEMBER", "TRANSFER", "AUTHORIZATION", "DATABASE", "REFERENCES",
        };

        /// <summary>Clauses worth opening the list for right after "keyword + space" (not "set nocount on ").</summary>
        private static readonly string[] KeywordTriggerClauses = { "TableName", "JoinCondition", "ExecTarget", "AlterTarget", "Database", "ObjectName", "SchemaName", "Principal" };

        /// <summary>"alias." / "schema." / "[name]." just typed (the caret is after the dot), but not "1.".</summary>
        public static bool AfterDot(string text, int caret)
        {
            if (caret < 2 || caret > text.Length || text[caret - 1] != '.') return false;
            int b = caret - 2;
            if (text[b] != ']' && !IsWordChar(text[b])) return false;
            if (text[b] == ']') return true;
            int w = b;
            while (w > 0 && IsWordChar(text[w - 1])) w--;
            return !char.IsDigit(text[w]);
        }

        /// <summary>A space just typed after FROM, JOIN, ON, EXEC, ... (the caret is after the space).</summary>
        public static bool AfterKeyword(string text, int caret)
        {
            if (caret < 2 || caret > text.Length || text[caret - 1] != ' ') return false;
            int end = caret - 1;
            int start = end;
            while (start > 0 && IsWordChar(text[start - 1])) start--;
            if (start == end) return false;
            if (start > 0 && (text[start - 1] == '.' || text[start - 1] == '@' || text[start - 1] == '[')) return false;
            string word = text.Substring(start, end - start);
            if (!ListAfterKeywords.Any(k => string.Equals(k, word, StringComparison.OrdinalIgnoreCase))) return false;
            // "set nocount on ", "set identity_insert dbo.t on ": a SET option, not a join condition.
            if (string.Equals(word, "ON", StringComparison.OrdinalIgnoreCase))
            {
                int from = Math.Max(0, start - 200);
                if (SetOptionBefore.IsMatch(text.Substring(from, start - from))) return false;
            }
            return true;
        }

        private static readonly Regex SetOptionBefore = new Regex(@"\bset\s+[\w\s,.\[\]]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsKeywordClause(string clause) => Array.IndexOf(KeywordTriggerClauses, clause) >= 0;

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';
    }
}
