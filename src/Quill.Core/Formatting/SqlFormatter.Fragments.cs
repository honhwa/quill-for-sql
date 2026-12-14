using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// Partial formatting: a selection that covers exactly one syntactic unit inside a larger statement (a
    /// UNION member, a subquery, a CTE body, a CASE expression, a WHERE clause, a select list, ...) is
    /// formatted on its own, and the rest of the statement stays exactly as it was.
    ///
    /// The unit is found in the parsed statement: a fragment whose first and last tokens are the selection's
    /// first and last code tokens (comments and whitespace at its edges do not count). Text that only parses
    /// when taken out of its statement is not a unit. The unit's text is taken from the formatted batch (so it
    /// reads exactly as Format Document would lay it out, and it passed the same token check). Its lines after
    /// the first keep their indentation relative to its first line, measured from the column the unit starts
    /// at, so it stays where it was. A single whole line (vim's ==) only counts when it is a query, subquery,
    /// CASE expression or CTE by itself. Any other selection inside statements formats just the lines it
    /// touches (<see cref="FormatLines"/>).
    /// </summary>
    internal sealed partial class SqlFormatter
    {
        /// <summary>
        /// The replacement for a selection [s, e) (batch-relative, trimmed) that is one unit inside
        /// <paramref name="statement"/>, or null when it is not (the caller then formats whole statements).
        /// </summary>
        private Replacement FormatFragment(ParsedBatch batch, int segStart, int s, int e, TSqlStatement statement, BatchOutput output)
        {
            if (_s.RangeMode == RangeFormatMode.WholeStatements) return null;
            var tokens = batch.Tokens;
            if (!CodeTokens(tokens, s, e, out int first, out int last)) return null;

            // The whole statement (with or without its semicolon) is not a fragment: the statement path does it.
            int stmtLast = statement.LastTokenIndex;
            if (stmtLast > statement.FirstTokenIndex && tokens[stmtLast].TokenType == TSqlTokenType.Semicolon) stmtLast = PreviousCode(tokens, stmtLast);
            if (first <= statement.FirstTokenIndex && (last >= stmtLast)) return null;

            bool wholeLine = IsWholeSingleLine(batch.Text, s, e);
            if (!IsUnit(statement, first, last, wholeLine)) return null;

            if (!output.Offsets.TryGetValue(first, out int outStart) || !output.Offsets.TryGetValue(last, out int outLast)) return null;
            int outEnd = outLast + tokens[last].Text.Length;
            int origStart = tokens[first].Offset;
            int origEnd = tokens[last].Offset + tokens[last].Text.Length;

            // In the formatted batch the unit's lines are indented from the line it starts on; in place they
            // are indented the same distance from the column the unit starts at, so it sits where it was.
            string formatted = output.Text.Substring(outStart, outEnd - outStart);
            int outBase = Columns(LeadingWhitespace(output.Text, outStart));
            int origLine = SqlScript.LineStart(batch.Text, origStart);
            int origBase = Columns(batch.Text.Substring(origLine, origStart - origLine));
            var moved = Reindent(formatted, outBase, origBase, out var lineShift);

            var r = new Replacement(segStart + origStart, origEnd - origStart, moved);
            for (int i = first; i <= last; i++)
            {
                if (!output.Offsets.TryGetValue(i, out int o)) continue;
                int rel = o - outStart;
                r.Anchors.Add(new Anchor(segStart + tokens[i].Offset, rel + lineShift(rel), tokens[i].Text.Length));
            }
            return r;
        }

        /// <summary>
        /// Statement mode, a selection that is not one unit: the lines it touches, formatted, and nothing else.
        /// Their code is cut out of the formatted batch (Format Document's layout, which passed the token check),
        /// from the first code token on those lines to the last; the first line is re-indented when it starts a
        /// line in both texts. Null (format whole statements) when the lines are exactly whole statements, when
        /// a token crosses their edge (a string or comment running on), or when the comments in the span would
        /// not come out the same.
        /// </summary>
        private Replacement FormatLines(ParsedBatch batch, int segStart, int s, int e, BatchOutput output)
        {
            if (_s.RangeMode == RangeFormatMode.WholeStatements) return null;
            var text = batch.Text;
            var tokens = batch.Tokens;
            int lineStart = SqlScript.LineStart(text, s);
            int lineEnd = SqlScript.LineEnd(text, e);
            if (!CodeTokens(tokens, lineStart, lineEnd, out int first, out int last)) return null;
            if (CoversWholeStatements(batch.Statements, tokens, first, last)) return null;
            if (!output.Offsets.TryGetValue(first, out int outStart) || !output.Offsets.TryGetValue(last, out int outLast)) return null;

            int outEnd = outLast + tokens[last].Text.Length;
            int origStart = tokens[first].Offset;
            int origEnd = tokens[last].Offset + tokens[last].Text.Length;
            int origLine = BackOverIndent(text, origStart);
            int outLine = BackOverIndent(output.Text, outStart);
            if (origLine >= 0 && outLine >= 0)
            {
                origStart = origLine;
                outStart = outLine;
            }
            string formatted = output.Text.Substring(outStart, outEnd - outStart);
            if (!SameComments(tokens, first, last, formatted)) return null;

            var r = new Replacement(segStart + origStart, origEnd - origStart, formatted);
            for (int i = first; i <= last; i++)
            {
                if (!output.Offsets.TryGetValue(i, out int o)) continue;
                r.Anchors.Add(new Anchor(segStart + tokens[i].Offset, o - outStart, tokens[i].Text.Length));
            }
            return r;
        }

        /// <summary>
        /// Tokens first..last start a statement and end one (at any depth: a top-level run, or statements inside
        /// a block), so they are whole statements, which the statement path formats.
        /// </summary>
        private static bool CoversWholeStatements(IList<TSqlStatement> statements, IList<TSqlParserToken> tokens, int first, int last)
        {
            var edges = new StatementEdges(tokens, first, last);
            foreach (var statement in statements) statement.Accept(edges);
            return edges.Starts && edges.Ends;
        }

        private static int LastCodeOf(IList<TSqlParserToken> tokens, TSqlFragment fragment)
        {
            int i = fragment.LastTokenIndex;
            if (i > fragment.FirstTokenIndex && tokens[i].TokenType == TSqlTokenType.Semicolon) i = PreviousCode(tokens, i);
            return i;
        }

        /// <summary>Whether some statement (at any depth) starts at <c>first</c>, and some ends at <c>last</c>.</summary>
        private sealed class StatementEdges : TSqlFragmentVisitor
        {
            private readonly IList<TSqlParserToken> _tokens;
            private readonly int _first, _last;
            public bool Starts, Ends;

            public StatementEdges(IList<TSqlParserToken> tokens, int first, int last)
            {
                _tokens = tokens;
                _first = first;
                _last = last;
            }

            public override void Visit(TSqlStatement node)
            {
                if (node.FirstTokenIndex == _first) Starts = true;
                if (node.LastTokenIndex == _last || LastCodeOf(_tokens, node) == _last) Ends = true;
            }
        }

        /// <summary>The span's comments, in order, all appear in its formatted text (so none is lost or moved out).</summary>
        private static bool SameComments(IList<TSqlParserToken> tokens, int first, int last, string formatted)
        {
            int at = 0;
            for (int i = first; i <= last; i++)
            {
                var t = tokens[i];
                if (t.TokenType != TSqlTokenType.SingleLineComment && t.TokenType != TSqlTokenType.MultilineComment) continue;
                int found = formatted.IndexOf(t.Text.TrimEnd(), at, StringComparison.Ordinal);
                if (found < 0) return false;
                at = found + t.Text.TrimEnd().Length;
            }
            return true;
        }

        /// <summary>
        /// First and last code tokens of [s, e). False when the range cuts a token in two or holds no code.
        /// Comments and whitespace at either edge are allowed and left outside the unit.
        /// </summary>
        private static bool CodeTokens(IList<TSqlParserToken> tokens, int s, int e, out int first, out int last)
        {
            first = last = -1;
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.TokenType == TSqlTokenType.EndOfFile) break;
                int ts = t.Offset, te = t.Offset + t.Text.Length;
                if (te <= s || ts >= e) continue;
                bool trivia = IsTrivia(t);
                if (!trivia && (ts < s || te > e)) return false;
                if (trivia) continue;
                if (first < 0) first = i;
                last = i;
            }
            return first >= 0;
        }

        private static bool IsTrivia(TSqlParserToken t) =>
            t.TokenType == TSqlTokenType.WhiteSpace || t.TokenType == TSqlTokenType.SingleLineComment || t.TokenType == TSqlTokenType.MultilineComment;

        private static int PreviousCode(IList<TSqlParserToken> tokens, int i)
        {
            for (int j = i - 1; j >= 0; j--)
                if (!IsTrivia(tokens[j])) return j;
            return i;
        }

        /// <summary>The (trimmed) range is all of one line's text, as when vim's == hands a line to Format Selection.</summary>
        private static bool IsWholeSingleLine(string text, int start, int end)
        {
            for (int i = start; i < end; i++)
                if (text[i] == '\n' || text[i] == '\r') return false;
            int ls = SqlScript.LineStart(text, start);
            int le = SqlScript.LineEnd(text, end);
            return string.IsNullOrWhiteSpace(text.Substring(ls, start - ls)) && string.IsNullOrWhiteSpace(text.Substring(end, le - end));
        }

        /// <summary>
        /// True when tokens first..last are exactly one unit of the statement: a fragment of a kind worth
        /// formatting alone, or a whole select list. A single whole line (vim's ==) only counts when it is a
        /// self-contained query, subquery, CASE expression or CTE; any other line is formatted by FormatLines.
        /// </summary>
        private static bool IsUnit(TSqlStatement statement, int first, int last, bool wholeLine)
        {
            var finder = new UnitFinder(first, last, wholeLine);
            statement.Accept(finder);
            return finder.Found;
        }

        private sealed class UnitFinder : TSqlFragmentVisitor
        {
            private readonly int _first;
            private readonly int _last;
            private readonly bool _wholeLine;
            // Left operands of a same-operator chain: "a and b" in "a and b and c" is a node only because the
            // parser nests chains to the left, not a piece anyone reads as a unit.
            private readonly HashSet<TSqlFragment> _chainPrefixes = new HashSet<TSqlFragment>();

            public UnitFinder(int first, int last, bool wholeLine)
            {
                _first = first;
                _last = last;
                _wholeLine = wholeLine;
            }

            public bool Found { get; private set; }

            public override void Visit(TSqlFragment node)
            {
                if (Found || node == null || node.FirstTokenIndex < 0) return;
                if (node.FirstTokenIndex == _first && node.LastTokenIndex == _last && !_chainPrefixes.Contains(node) && Qualifies(node)) Found = true;
            }

            public override void Visit(BinaryQueryExpression node)
            {
                base.Visit(node);
                if (node.FirstQueryExpression is BinaryQueryExpression left && left.BinaryQueryExpressionType == node.BinaryQueryExpressionType && left.All == node.All)
                    _chainPrefixes.Add(left);
            }

            public override void Visit(BooleanBinaryExpression node)
            {
                base.Visit(node);
                if (node.FirstExpression is BooleanBinaryExpression left && left.BinaryExpressionType == node.BinaryExpressionType)
                    _chainPrefixes.Add(left);
            }

            public override void Visit(BinaryExpression node)
            {
                base.Visit(node);
                if (node.FirstExpression is BinaryExpression left && left.BinaryExpressionType == node.BinaryExpressionType)
                    _chainPrefixes.Add(left);
            }

            public override void Visit(QuerySpecification node)
            {
                base.Visit(node);
                if (Found || _wholeLine || node.SelectElements == null || node.SelectElements.Count == 0) return;
                var list = node.SelectElements;
                if (list[0].FirstTokenIndex == _first && list[list.Count - 1].LastTokenIndex == _last) Found = true;
            }

            private bool Qualifies(TSqlFragment node)
            {
                // Self-contained pieces: also for a single whole line.
                if (node is QueryExpression || node is ScalarSubquery || node is QueryDerivedTable || node is CaseExpression
                    || node is CommonTableExpression || node is TSqlStatement)
                    return true;
                if (_wholeLine) return false;
                return node is ScalarExpression
                    || node is BooleanExpression
                    || node is SelectElement
                    || node is TableReference
                    || node is WhereClause
                    || node is FromClause
                    || node is GroupByClause
                    || node is HavingClause
                    || node is OrderByClause
                    || node is WithCtesAndXmlNamespaces;
            }
        }

        // ------------------------------------------------------------------ indentation

        /// <summary>Whitespace at the start of the line holding <paramref name="offset"/>.</summary>
        private static string LeadingWhitespace(string text, int offset)
        {
            int ls = SqlScript.LineStart(text, offset);
            int i = ls;
            while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
            return text.Substring(ls, i - ls);
        }

        /// <summary>Display width of a line prefix, with tabs expanded.</summary>
        private int Columns(string prefix)
        {
            int tab = Math.Max(1, _p.Text.TabSize);
            int c = 0;
            foreach (char ch in prefix) c = ch == '\t' ? (c / tab + 1) * tab : c + 1;
            return c;
        }

        private string Indent(int columns)
        {
            if (columns <= 0) return "";
            if (!_p.Text.UseTabs) return new string(' ', columns);
            int tab = Math.Max(1, _p.Text.TabSize);
            return new string('\t', columns / tab) + new string(' ', columns % tab);
        }

        /// <summary>
        /// Moves every line after the first from <paramref name="fromBase"/> to <paramref name="toBase"/> columns,
        /// keeping each line's indentation relative to the base. <paramref name="shift"/>
        /// maps an offset in <paramref name="text"/> to how far it moved.
        /// </summary>
        private string Reindent(string text, int fromBase, int toBase, out Func<int, int> shift)
        {
            if (fromBase == toBase || text.IndexOf('\n') < 0)
            {
                shift = _ => 0;
                return text;
            }
            var sb = new StringBuilder(text.Length + 64);
            var starts = new List<int>();   // where each moved line starts in the input
            var deltas = new List<int>();   // cumulative shift from that point on
            int delta = 0;
            int i = 0;
            bool firstLine = true;
            while (i < text.Length)
            {
                int end = text.IndexOf('\n', i);
                int next = end < 0 ? text.Length : end + 1;
                if (firstLine)
                {
                    sb.Append(text, i, next - i);
                    firstLine = false;
                    i = next;
                    continue;
                }
                int ws = i;
                while (ws < next && (text[ws] == ' ' || text[ws] == '\t')) ws++;
                bool blank = ws >= next || text[ws] == '\r' || text[ws] == '\n';
                string indent = blank ? "" : Indent(Math.Max(0, Columns(text.Substring(i, ws - i)) - fromBase + toBase));
                delta += indent.Length - (ws - i);
                starts.Add(ws);
                deltas.Add(delta);
                sb.Append(indent).Append(text, ws, next - ws);
                i = next;
            }
            shift = offset =>
            {
                int d = 0;
                for (int k = 0; k < starts.Count && starts[k] <= offset; k++) d = deltas[k];
                return d;
            };
            return sb.ToString();
        }
    }
}
