using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Settings;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Decides where snippets are offered and builds their list items. Statement snippets go where a statement
    /// can start: the clause analysis says so (StatementStart), right after BEGIN (on a new line), BEGIN TRY /
    /// BEGIN CATCH / END TRY / END CATCH / ELSE, and at the start of a line that follows a complete-looking
    /// statement (<c>declare @x int</c>, <c>select 1</c>, <c>... where a = 1</c>). Expression snippets go where an
    /// expression can start (select list, conditions).
    /// </summary>
    internal static class SnippetCompletion
    {
        /// <summary>Statement snippets sort right after the statement keywords; elsewhere after every other item.</summary>
        private const int StatementGroup = 1;
        private const int LateGroup = 5;

        /// <summary>Reserved words a statement can end with (others, such as FROM or AND, need more after them).</summary>
        private static readonly HashSet<string> ReservedEnders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "END", "TRAN", "TRANSACTION", "TRY", "CATCH", "NULL", "DESC", "ASC", "BREAK", "CONTINUE",
            "RETURN", "COMMIT", "ROLLBACK", "DEFAULT", "CURRENT_TIMESTAMP", "CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "USER",
        };

        /// <summary>Non-reserved words that still need more after them.</summary>
        private static readonly HashSet<string> NonReservedContinuers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "APPLY", "MATCHED", "OUTPUT", "USING", "PARTITION", "ROWS", "RANGE",
        };

        /// <summary>Statement or Expression when snippets of that kind fit at the caret, else null.</summary>
        public static SnippetContext? PlaceOf(SqlContext c)
        {
            if (c == null || c.Suppressed || c.InString || c.HasQualifier) return null;
            if (c.WordIndex >= 0)
            {
                var w = c.T[c.WordIndex];
                // Variables, [quoted names] and #temp names are never shortcuts.
                if (w.Kind != TokKind.Word || w.Text.StartsWith("#", StringComparison.Ordinal)) return null;
            }
            if (c.Clause == Clause.StatementStart || StatementFollows(c)) return SnippetContext.Statement;
            switch (c.Clause)
            {
                case Clause.Expression:
                case Clause.SelectList:
                case Clause.JoinCondition:
                    return c.AfterOperand ? (SnippetContext?)null : SnippetContext.Expression;
                default:
                    return null;
            }
        }

        /// <summary>
        /// For a position the clause analysis has no list for (Clause.None): can a new statement start here? Used for
        /// statement keywords too, so "begin" + new line offers "select" as well as the snippets.
        /// </summary>
        public static bool StatementCanStart(SqlContext c)
        {
            if (c == null || c.Suppressed || c.InString || c.HasQualifier || c.Clause != Clause.None) return false;
            if (c.WordIndex >= 0 && c.T[c.WordIndex].Kind != TokKind.Word) return false;
            return StatementFollows(c);
        }

        /// <summary>
        /// Whatever the clause analysis says, can the next statement start at the word? True right after a statement-level
        /// ELSE or BEGIN TRY / BEGIN CATCH / END TRY / END CATCH, and at the start of a line after a token a statement
        /// can end with ("begin tran" and "end conversation" go on one line, so BEGIN and END need the line break).
        /// </summary>
        private static bool StatementFollows(SqlContext c)
        {
            int b = c.Before;
            if (b < 0) return true;
            if (InParens(c) || InRoutineHeader(c)) return false;
            var prev = c.T[b];
            if (prev.Is("ELSE") && b == c.StatementStart) return true;
            if ((prev.Is("TRY") || prev.Is("CATCH")) && b > 0 && (c.T[b - 1].Is("BEGIN") || c.T[b - 1].Is("END"))) return true;
            if (!AtLineStart(c) || InDdl(c) || AfterTop(c)) return false;
            return EndsStatement(c);
        }

        /// <summary>Adds the snippets that fit at the caret.</summary>
        public static void AddItems(SqlContext c, List<CompletionItem> items, IReadOnlyList<Snippet> snippets, FormatProfile profile, bool recase = false, int sqlVersion = 170)
        {
            if (snippets == null || snippets.Count == 0) return;
            var place = PlaceOf(c);
            if (place == null) return;
            int group = c.Clause == Clause.StatementStart || c.Clause == Clause.None ? StatementGroup : LateGroup;
            foreach (var s in snippets)
            {
                if (s == null || string.IsNullOrEmpty(s.Shortcut) || !s.FitsIn(place.Value)) continue;
                var e = SnippetExpander.Expand(s, c.Text, c.ReplaceStart, c.ReplaceLength, profile, null, recase, sqlVersion);
                items.Add(new CompletionItem
                {
                    Label = s.Shortcut,
                    FilterText = s.Shortcut,
                    InsertText = e.NewText,
                    CaretOffset = e.Caret - e.Start,
                    Kind = CompletionKind.Snippet,
                    Group = group,
                    Description = Describe(s, profile),
                    Snippet = s,
                });
            }
        }

        /// <summary>
        /// The snippet whose shortcut is the word right before the caret, where it fits ("commit snippets immediately":
        /// Tab expands without the list). Null when there is none.
        /// </summary>
        public static SnippetExpansion ExpandAtCaret(string text, int caret, IReadOnlyList<Snippet> snippets, FormatProfile profile, int sqlVersion, bool recase = false)
        {
            if (snippets == null || snippets.Count == 0 || string.IsNullOrEmpty(text)) return null;
            caret = Math.Max(0, Math.Min(caret, text.Length));
            if (caret == 0 || !IsShortcutChar(text[caret - 1]) || (caret < text.Length && IsShortcutChar(text[caret]))) return null;
            var c = SqlContext.Analyze(text, caret, null, sqlVersion <= 0 ? 170 : sqlVersion);
            if (c.Suppressed || c.WordIndex < 0) return null;
            var w = c.T[c.WordIndex];
            if (w.End != c.Caret) return null;
            var place = PlaceOf(c);
            if (place == null) return null;
            var fitting = snippets.Where(s => s != null && s.FitsIn(place.Value)).ToList();
            var match = fitting.FirstOrDefault(s => string.Equals(s.Shortcut, w.Text, StringComparison.Ordinal))
                ?? fitting.FirstOrDefault(s => string.Equals(s.Shortcut, w.Text, StringComparison.OrdinalIgnoreCase));
            if (match == null) return null;
            return SnippetExpander.Expand(match, text, w.Start, w.End - w.Start, profile, null, recase, sqlVersion);
        }

        /// <summary>The tooltip: the description, then the first lines of what gets inserted.</summary>
        internal static string Describe(Snippet s, FormatProfile profile)
        {
            const int MaxLines = 10;
            string description = string.IsNullOrWhiteSpace(s.Description) ? "snippet" : s.Description;
            var lines = SnippetExpander.Preview(s, profile).Split('\n');
            string preview = string.Join("\n", lines.Take(MaxLines)) + (lines.Length > MaxLines ? "\n..." : "");
            return description + "\n\n" + preview;
        }

        // ---------------------------------------------------------------- helpers

        private static bool IsShortcutChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

        /// <summary>Only spaces and tabs between the start of the line and the word (or the caret).</summary>
        private static bool AtLineStart(SqlContext c)
        {
            int at = c.WordIndex >= 0 ? c.T[c.WordIndex].Start : c.Caret;
            for (int i = at - 1; i >= 0; i--)
            {
                char ch = c.Text[i];
                if (ch == '\n' || ch == '\r') return true;
                if (ch != ' ' && ch != '\t') return false;
            }
            return true;
        }

        /// <summary>Can the token before the word be the last token of a statement?</summary>
        private static bool EndsStatement(SqlContext c)
        {
            int b = c.Before;
            if (b < 0) return true;
            var t = c.T[b];
            switch (t.Kind)
            {
                case TokKind.Semicolon:
                case TokKind.RParen:
                case TokKind.Number:
                case TokKind.String:
                case TokKind.Variable:
                case TokKind.Quoted:
                    return true;
                case TokKind.Word:
                    // A block BEGIN or an IF's ELSE that starts the statement the word is in.
                    if (t.Is("BEGIN") || t.Is("ELSE")) return b == c.StatementStart;
                    if ((t.Is("ON") || t.Is("OFF")) && c.Head == "SET") return true;
                    if (t.Reserved) return ReservedEnders.Contains(t.Upper);
                    return !NonReservedContinuers.Contains(t.Upper);
                default:
                    return false;
            }
        }

        /// <summary>An unclosed parenthesis before the word: inside a column list, an argument list or a subquery.</summary>
        private static bool InParens(SqlContext c)
        {
            for (int i = 0; i <= c.Before && i < c.T.Count; i++)
            {
                var t = c.T[i];
                if (t.Kind == TokKind.LParen && (t.Match < 0 || t.Match > c.Before)) return true;
            }
            return false;
        }

        /// <summary>"select top 10" + new line: the select list follows, not a new statement.</summary>
        private static bool AfterTop(SqlContext c)
        {
            int b = c.Before;
            if (b < 0) return false;
            var t = c.T[b];
            if (t.Kind == TokKind.Number) return b > 0 && c.T[b - 1].Is("TOP");
            if (t.Kind == TokKind.RParen && t.Match > 0) return c.T[t.Match - 1].Is("TOP");
            return t.Is("PERCENT") || t.Is("TIES");
        }

        /// <summary>
        /// CREATE / ALTER statements (other than one that just closed a parenthesis, like a CREATE TABLE): the next
        /// line usually continues them ("alter table t" + "add ...").
        /// </summary>
        private static bool InDdl(SqlContext c)
        {
            if (c.Head != "CREATE" && c.Head != "ALTER") return false;
            return !(c.Before >= 0 && c.T[c.Before].Kind == TokKind.RParen);
        }

        /// <summary>Between CREATE/ALTER PROCEDURE|FUNCTION|TRIGGER and the AS that starts the body.</summary>
        private static bool InRoutineHeader(SqlContext c)
        {
            if (c.Head != "CREATE" && c.Head != "ALTER") return false;
            int k = c.StatementStart + 1;
            if (k < c.T.Count && c.T[k].Is("OR")) k += 2;
            if (k >= c.T.Count) return false;
            var kind = c.T[k];
            return kind.Is("PROC") || kind.Is("PROCEDURE") || kind.Is("FUNCTION") || kind.Is("TRIGGER") || kind.Is("VIEW");
        }
    }
}
