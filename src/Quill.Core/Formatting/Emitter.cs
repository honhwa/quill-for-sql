using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Formatting.Layout;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// Turns one parsed batch into a layout Doc. A cursor walks the token stream from left to right and
    /// every token (comments included) is emitted exactly once, in order. Layout methods only decide what
    /// goes between tokens: they request a separator ("soft line here", "space here") and the request is
    /// materialised when the next token is emitted. Fragments without a dedicated layout are emitted
    /// token by token with normal spacing, so nothing the formatter does not understand is ever lost.
    ///
    /// This file holds the machinery; the Emitter.*.cs partials hold the layouts.
    /// </summary>
    internal sealed partial class Emitter
    {
        private readonly IList<TSqlParserToken> T;
        private readonly FormatProfile P;
        private readonly BatchAnalysis A;
        private readonly Spacing S;
        private readonly DocBuilder B = new DocBuilder();
        private readonly List<(int startToken, int endToken)> _noFormat;
        private readonly HashSet<int> _consumed = new HashSet<int>();
        private readonly HashSet<TSqlFragment> _active = new HashSet<TSqlFragment>();
        private readonly Dictionary<int, int> _noFormatAt = new Dictionary<int, int>();

        private int _cursor;
        private int _last = -1;
        private bool _lastEndsLine;
        private Pending _pending;
        private bool _allowBlank;
        private FromOptions _from;

        private struct Pending
        {
            public BreakLevel Level;
            public bool ForceSpace;
            public bool Suppress;
        }

        public Emitter(IList<TSqlParserToken> tokens, FormatProfile profile, BatchAnalysis analysis, List<(int, int)> noFormat)
        {
            T = tokens;
            P = profile;
            A = analysis;
            S = new Spacing(tokens, profile.Spacing, analysis);
            _noFormat = noFormat ?? new List<(int, int)>();
            foreach (var r in _noFormat) _noFormatAt[r.startToken] = r.endToken;
        }

        private int I => P.Text.IndentSize;

        public Doc EmitBatch(IList<TSqlStatement> statements)
        {
            EmitStatementList(statements);
            EmitTo(T.Count);
            return B.Root;
        }

        // ------------------------------------------------------------------ separators

        private void Soft() { if (_pending.Level < BreakLevel.Soft) _pending.Level = BreakLevel.Soft; }
        private void Hard() { if (_pending.Level < BreakLevel.Hard) _pending.Level = BreakLevel.Hard; }
        private void Blank() { _pending.Level = BreakLevel.Blank; }
        private void ForceSpace() { _pending.ForceSpace = true; }
        private void NoSpace() { _pending.Suppress = true; }

        private static readonly TextDoc SpaceDoc = new TextDoc(" ");

        private void Materialize(int next)
        {
            var p = _pending;
            _pending = default;
            var level = p.Level;
            if (_lastEndsLine && level < BreakLevel.Hard) level = BreakLevel.Hard;
            _lastEndsLine = false;
            if (_last < 0) return;
            bool space = p.ForceSpace || (!p.Suppress && S.NeedsSpace(_last, next));
            if (level >= BreakLevel.Soft) B.Add(new LineDoc(level, space));
            else if (space) B.Add(SpaceDoc);
        }

        /// <summary>Writes the pending separator now (before a fill or table) and suppresses the next default space.</summary>
        private void MaterializeBefore(int next)
        {
            Materialize(next);
            _pending.Suppress = true;
        }

        // ------------------------------------------------------------------ token cursor

        private void EmitTo(int end)
        {
            end = Math.Min(end, T.Count);
            while (_cursor < end)
            {
                int i = _cursor;
                var t = T[i];
                if (_consumed.Contains(i) || t.TokenType == TSqlTokenType.WhiteSpace || t.TokenType == TSqlTokenType.EndOfFile)
                {
                    _cursor++;
                    continue;
                }
                if (_noFormatAt.TryGetValue(i, out int rawEnd))
                {
                    EmitRaw(i, rawEnd);
                    _cursor = rawEnd + 1;
                    continue;
                }
                if (IsComment(t))
                {
                    EmitComment(i);
                    _cursor++;
                    continue;
                }
                var f = A.HandlerAt(i, end, _active);
                if (f != null)
                {
                    Emit(f);
                    continue;
                }
                EmitToken(i);
                _cursor++;
            }
        }

        private void EmitToken(int i)
        {
            Materialize(i);
            B.Add(new TextDoc(A.CaseFor(i), i));
            _last = i;
        }

        /// <summary>Emits a fragment, using its dedicated layout if it has one.</summary>
        private void Emit(TSqlFragment f)
        {
            if (f == null || f.FirstTokenIndex < 0) return;
            if (_cursor > f.LastTokenIndex) return;
            EmitTo(f.FirstTokenIndex);
            if (_active.Contains(f))
            {
                EmitTo(f.LastTokenIndex + 1);
                return;
            }
            _active.Add(f);
            try
            {
                Layout(f);
                EmitTo(f.LastTokenIndex + 1);
            }
            finally
            {
                _active.Remove(f);
            }
        }

        /// <summary>Runs a layout for a fragment the caller handles directly (so the cursor does not re-dispatch it).</summary>
        private void EmitWith(TSqlFragment f, Action layout)
        {
            EmitTo(f.FirstTokenIndex);
            bool added = _active.Add(f);
            try
            {
                layout();
                EmitTo(f.LastTokenIndex + 1);
            }
            finally
            {
                if (added) _active.Remove(f);
            }
        }

        private static bool IsComment(TSqlParserToken t) =>
            t.TokenType == TSqlTokenType.SingleLineComment || t.TokenType == TSqlTokenType.MultilineComment;

        private void EmitComment(int i)
        {
            var t = T[i];
            bool line = t.TokenType == TSqlTokenType.SingleLineComment;
            var text = line ? t.Text.TrimEnd('\r', '\n') : t.Text;
            int nl = NewlinesBefore(i);
            if (nl > 0 || _last < 0)
            {
                var level = nl >= 2 && _allowBlank && P.Misc.MaxBlankLinesBetweenStatements > 0 ? BreakLevel.Blank : BreakLevel.Hard;
                if (_pending.Level < level) _pending.Level = level;
                Materialize(i);
                B.Add(new TextDoc(text, i, line));
            }
            else
            {
                // Trailing comment: stays on the line it was on, ahead of any pending break.
                B.Add(SpaceDoc);
                B.Add(new TextDoc(text, i, line));
            }
            _last = i;
            if (line) _lastEndsLine = true;
            else if (NewlinesAfter(i) > 0 && nl > 0) Hard();
        }

        /// <summary>A "noformat" region: everything from the start marker to the end marker, verbatim.</summary>
        private void EmitRaw(int start, int end)
        {
            while (end > start && (T[end].TokenType == TSqlTokenType.EndOfFile || T[end].TokenType == TSqlTokenType.WhiteSpace)) end--;
            int nl = NewlinesBefore(start);
            if (nl > 0 || _last < 0)
            {
                var level = nl >= 2 && P.Misc.MaxBlankLinesBetweenStatements > 0 ? BreakLevel.Blank : BreakLevel.Hard;
                if (_pending.Level < level) _pending.Level = level;
            }
            Materialize(start);
            bool line = T[end].TokenType == TSqlTokenType.SingleLineComment;
            var text = RawText(start, end);
            if (line) text = text.TrimEnd('\r', '\n');
            B.Add(new TextDoc(text, start, line));
            _last = end;
            if (line) _lastEndsLine = true;
            else if (NewlinesAfter(end) > 0) Hard();
        }

        /// <summary>
        /// Emits comments that sat on the same line as token <paramref name="prevLast"/>, before
        /// anything else in the gap up to <paramref name="limit"/>. Used for leading-comma lists so
        /// "a, -- note" becomes "a -- note" / ",b" instead of stranding the comment after the comma.
        /// </summary>
        private void PullTrailingComments(int prevLast, int limit)
        {
            for (int k = prevLast + 1; k < limit && k < T.Count; k++)
            {
                var t = T[k];
                if (t.TokenType == TSqlTokenType.WhiteSpace)
                {
                    if (t.Text.IndexOf('\n') >= 0) return;
                    continue;
                }
                if (t.TokenType == TSqlTokenType.Comma) continue;
                if (!IsComment(t) || _consumed.Contains(k)) return;
                bool line = t.TokenType == TSqlTokenType.SingleLineComment;
                B.Add(SpaceDoc);
                B.Add(new TextDoc(line ? t.Text.TrimEnd('\r', '\n') : t.Text, k, line));
                _consumed.Add(k);
                if (line)
                {
                    _lastEndsLine = true;
                    return;
                }
            }
        }

        private int NewlinesBefore(int i)
        {
            int n = 0;
            for (int k = i - 1; k >= 0 && T[k].TokenType == TSqlTokenType.WhiteSpace; k--)
                n += Count(T[k].Text, '\n');
            return n;
        }

        private int NewlinesAfter(int i)
        {
            int n = 0;
            for (int k = i + 1; k < T.Count && T[k].TokenType == TSqlTokenType.WhiteSpace; k++)
                n += Count(T[k].Text, '\n');
            return n;
        }

        private static int Count(string s, char c)
        {
            int n = 0;
            foreach (var ch in s) if (ch == c) n++;
            return n;
        }

        // ------------------------------------------------------------------ token search

        /// <summary>First significant token of a type in [from, to), or -1.</summary>
        private int Find(int from, int to, TSqlTokenType type)
        {
            for (int k = Math.Max(0, from); k < to && k < T.Count; k++)
                if (T[k].TokenType == type) return k;
            return -1;
        }

        /// <summary>First significant token spelled <paramref name="word"/> in [from, to), or -1.</summary>
        private int FindWord(int from, int to, string word)
        {
            for (int k = Math.Max(0, from); k < to && k < T.Count; k++)
            {
                var t = T[k];
                if (Spacing.IsTrivia(t.TokenType)) continue;
                if (string.Equals(t.Text, word, StringComparison.OrdinalIgnoreCase)) return k;
            }
            return -1;
        }

        private int Next(int i) => S.NextSignificant(i);
        private int Prev(int i) => S.PrevSignificant(i);

        // ------------------------------------------------------------------ scopes

        private DocBuilder.Scope Ind(Indent opt) => B.Indent(opt?.Columns(P.Text) ?? 0);
        private DocBuilder.Scope Ind(int columns) => B.Indent(columns);
        private DocBuilder.Scope Group(SingleLineRule rule) => B.Group(FlatPolicy.From(rule));

        // ------------------------------------------------------------------ lists

        private void EmitList<TItem>(IList<TItem> items, StackMode mode, Func<TItem, IEnumerable<int>> cells = null) where TItem : TSqlFragment
        {
            if (items == null || items.Count == 0) return;
            if (mode == StackMode.Table && cells != null && items.Count > 1)
            {
                EmitTableList(items, cells);
                return;
            }
            if (mode == StackMode.None || mode == StackMode.SingleLine)
            {
                EmitFillList(items);
                return;
            }
            for (int k = 0; k < items.Count; k++)
            {
                if (k > 0) ListSeparator(items[k - 1], items[k]);
                else if (PadsFirstItem(items))
                {
                    // Lists.AlignFirstItem: only when the list breaks, as its leading commas then start the lines.
                    MaterializeBefore(items[0].FirstTokenIndex);
                    B.Add(new IfBreakDoc(new TextDoc(P.Lists.FirstItemPad(), lead: true), null));
                }
                Emit(items[k]);
            }
        }

        /// <summary>
        /// Lists.AlignFirstItem: a list with leading commas whose first item may start a line (a break is pending
        /// before it). Emits what comes before that item.
        /// </summary>
        private bool PadsFirstItem<TItem>(IList<TItem> items) where TItem : TSqlFragment
        {
            if (P.Lists.FirstItemPad().Length == 0 || items.Count < 2) return false;
            if (Find(items[0].LastTokenIndex + 1, items[1].FirstTokenIndex, TSqlTokenType.Comma) < 0) return false;
            EmitTo(items[0].FirstTokenIndex);
            return _pending.Level >= BreakLevel.Soft || _lastEndsLine;
        }

        private void ListSeparator(TSqlFragment prev, TSqlFragment next)
        {
            int comma = Find(prev.LastTokenIndex + 1, next.FirstTokenIndex, TSqlTokenType.Comma);
            if (comma < 0)
            {
                EmitTo(next.FirstTokenIndex);
                Soft();
                return;
            }
            if (P.Lists.CommaBeforeItem)
            {
                PullTrailingComments(prev.LastTokenIndex, next.FirstTokenIndex);
                EmitTo(comma);
                // Comments on their own lines after the comma go before it, so the comma stays with its item.
                for (int k = comma + 1; k < next.FirstTokenIndex; k++)
                {
                    if (!IsComment(T[k]) || _consumed.Contains(k)) continue;
                    EmitComment(k);
                    _consumed.Add(k);
                }
                Soft();
                EmitTo(comma + 1);
                B.Add(new IfBreakDoc(P.Lists.NoSpaceAfterLeadingComma ? null : SpaceDoc, P.Spacing.SpaceAfterComma ? SpaceDoc : null));
                NoSpace();
            }
            else
            {
                EmitTo(comma + 1);
                Soft();
            }
        }

        private void EmitFillList<TItem>(IList<TItem> items) where TItem : TSqlFragment
        {
            EmitTo(items[0].FirstTokenIndex);
            MaterializeBefore(items[0].FirstTokenIndex);
            var fill = new FillDoc();
            for (int k = 0; k < items.Count; k++)
            {
                var doc = new ConcatDoc();
                using (B.Capture(doc))
                {
                    if (k > 0) NoSpace();
                    Emit(items[k]);
                    if (k < items.Count - 1)
                    {
                        int comma = Find(items[k].LastTokenIndex + 1, items[k + 1].FirstTokenIndex, TSqlTokenType.Comma);
                        EmitTo(comma >= 0 ? comma + 1 : items[k + 1].FirstTokenIndex);
                    }
                }
                fill.Items.Add(doc);
                if (k > 0) fill.Separators.Add(P.Spacing.SpaceAfterComma ? LineDoc.Soft : LineDoc.SoftNoSpace);
            }
            B.Add(fill);
        }

        /// <summary>Token ranges (inclusive) laid out like a fill list, separated by spaces instead of commas.</summary>
        private void EmitFillRanges(IList<(int start, int end)> ranges)
        {
            EmitTo(ranges[0].start);
            MaterializeBefore(ranges[0].start);
            var fill = new FillDoc();
            for (int k = 0; k < ranges.Count; k++)
            {
                var doc = new ConcatDoc();
                using (B.Capture(doc))
                {
                    if (k > 0) NoSpace();
                    EmitTo(ranges[k].end + 1);
                }
                fill.Items.Add(doc);
                if (k > 0) fill.Separators.Add(LineDoc.Soft);
            }
            B.Add(fill);
        }

        private void EmitTableList<TItem>(IList<TItem> items, Func<TItem, IEnumerable<int>> cells) where TItem : TSqlFragment
        {
            bool pad = PadsFirstItem(items);
            EmitTo(items[0].FirstTokenIndex);
            MaterializeBefore(items[0].FirstTokenIndex);
            var table = new TableDoc { FirstRowPad = pad ? P.Lists.FirstItemPad() : "" };
            bool leading = P.Lists.CommaBeforeItem;
            for (int k = 0; k < items.Count; k++)
            {
                var item = items[k];
                var breaks = (cells(item) ?? Enumerable.Empty<int>())
                    .Where(b => b > item.FirstTokenIndex && b <= item.LastTokenIndex).Distinct().OrderBy(b => b).ToList();
                var row = new List<Doc>();
                bool added = _active.Add(item);
                for (int c = 0; c <= breaks.Count; c++)
                {
                    var cell = new ConcatDoc();
                    using (B.Capture(cell))
                    {
                        NoSpace();
                        if (c == 0 && k > 0 && leading)
                        {
                            int comma = Find(items[k - 1].LastTokenIndex + 1, item.FirstTokenIndex, TSqlTokenType.Comma);
                            if (comma >= 0)
                            {
                                EmitTo(comma + 1);
                                if (P.Lists.NoSpaceAfterLeadingComma) NoSpace(); else ForceSpace();
                            }
                        }
                        int end = c < breaks.Count ? breaks[c] : item.LastTokenIndex + 1;
                        EmitTo(end);
                        if (c == breaks.Count && !leading && k < items.Count - 1)
                        {
                            int comma = Find(item.LastTokenIndex + 1, items[k + 1].FirstTokenIndex, TSqlTokenType.Comma);
                            if (comma >= 0) EmitTo(comma + 1);
                        }
                    }
                    row.Add(cell);
                }
                if (added) _active.Remove(item);
                table.Rows.Add(row);
                if (k > 0) table.Separators.Add(leading ? LineDoc.SoftNoSpace : LineDoc.Soft);
            }
            B.Add(table);
        }

        /// <summary>A parenthesised list: ( item, item ). The cursor should be at or before the open paren.</summary>
        private void BraceList<TItem>(int open, int close, IList<TItem> items, BraceListOptions o, Func<TItem, IEnumerable<int>> cells = null) where TItem : TSqlFragment
        {
            if (open < 0 || close < 0) return;
            EmitTo(open);
            using (Ind(o.IndentBraces))
            {
                if (o.BreakBeforeOpenBrace) Soft();
                else if (o.SpaceBeforeList) ForceSpace();
                else NoSpace();
                EmitTo(open + 1);
                using (Ind(o.IndentList))
                {
                    if (items.Count > 0)
                    {
                        EmitTo(items[0].FirstTokenIndex);
                        if (o.BreakAfterOpenBrace) Soft();
                        else if (o.SpacesWithinBraces) ForceSpace();
                        else NoSpace();
                        EmitList(items, o.Stack, cells);
                    }
                    EmitTo(close);
                }
                if (items.Count > 0)
                {
                    if (o.BreakBeforeCloseBrace) Soft();
                    else if (o.SpacesWithinBraces) ForceSpace();
                    else NoSpace();
                }
                EmitTo(close + 1);
            }
        }

        // ------------------------------------------------------------------ clauses

        /// <summary>
        /// A keyword-led clause. Emits the keyword tokens from <paramref name="keywordStart"/> up to
        /// <paramref name="bodyStart"/>, then runs <paramref name="body"/>.
        /// </summary>
        private void Clause(ClauseOptions o, int keywordStart, int bodyStart, Action body)
        {
            EmitTo(keywordStart);
            using (Ind(o.IndentKeyword))
            {
                if (o.BreakBefore) Soft();
                EmitTo(bodyStart);
                using (Ind(o.IndentBody))
                {
                    if (o.BreakAfter) Soft();
                    body();
                }
            }
        }

        private void ListClause<TItem>(ListClauseOptions o, TSqlFragment clause, IList<TItem> items) where TItem : TSqlFragment
        {
            if (items == null || items.Count == 0)
            {
                Soft();
                Emit(clause);
                return;
            }
            EmitWith(clause, () => Clause(o, clause.FirstTokenIndex, items[0].FirstTokenIndex, () => EmitList(items, o.Stack)));
        }

        private void ConditionClause(ConditionClauseOptions o, TSqlFragment clause, BooleanExpression condition)
        {
            if (condition == null)
            {
                Soft();
                Emit(clause);
                return;
            }
            EmitWith(clause, () => Clause(o, clause.FirstTokenIndex, condition.FirstTokenIndex, () => EmitCondition(condition, o.Wrap)));
        }

        /// <summary>A clause like OPTION (...) or FOR XML ... whose body is emitted with normal spacing.</summary>
        private void SimpleClause(ClauseOptions o, int keyword, int bodyStart, int bodyEnd)
        {
            if (keyword < 0) return;
            Clause(o, keyword, bodyStart > keyword ? bodyStart : keyword + 1, () => EmitTo(bodyEnd + 1));
        }

        // ------------------------------------------------------------------ conditions

        private void EmitCondition(BooleanExpression e, WrapCondition w)
        {
            if (w == null || w.Placement == WrapPlacement.None)
            {
                Emit(e);
                return;
            }
            if (w.OnlyWhenExceedsMargin)
            {
                using (B.Group(FlatPolicy.Fits)) EmitBoolChain(e, w, 0);
            }
            else
            {
                EmitBoolChain(e, w, 0);
            }
        }

        private void EmitBoolChain(BooleanExpression e, WrapCondition w, int depth)
        {
            if (!(e is BooleanBinaryExpression b))
            {
                EmitBoolOperand(e, w, depth);
                return;
            }
            var items = new List<BooleanExpression>();
            Collect(b, b.BinaryExpressionType, items);
            bool wrap = depth == 0 || w.Scope == WrapScope.AnyOperator;
            for (int k = 0; k < items.Count; k++)
            {
                if (k > 0)
                {
                    int op = FindOperator(items[k - 1].LastTokenIndex + 1, items[k].FirstTokenIndex);
                    if (op < 0) op = items[k].FirstTokenIndex - 1;
                    if (wrap && w.Placement == WrapPlacement.BeforeOperator)
                    {
                        EmitTo(op);
                        Soft();
                        EmitTo(op + 1);
                    }
                    else if (wrap && w.Placement == WrapPlacement.AfterOperator)
                    {
                        EmitTo(op + 1);
                        Soft();
                    }
                    else
                    {
                        EmitTo(op + 1);
                    }
                }
                EmitBoolOperand(items[k], w, depth);
            }
        }

        private int FindOperator(int from, int to)
        {
            for (int k = from; k < to; k++)
                if (T[k].TokenType == TSqlTokenType.And || T[k].TokenType == TSqlTokenType.Or) return k;
            return -1;
        }

        private static void Collect(BooleanExpression e, BooleanBinaryExpressionType op, List<BooleanExpression> items)
        {
            if (e is BooleanBinaryExpression b && b.BinaryExpressionType == op)
            {
                Collect(b.FirstExpression, op, items);
                Collect(b.SecondExpression, op, items);
            }
            else
            {
                items.Add(e);
            }
        }

        private void EmitBoolOperand(BooleanExpression e, WrapCondition w, int depth)
        {
            switch (e)
            {
                case BooleanParenthesisExpression p:
                    EmitWith(p, () =>
                    {
                        EmitTo(p.Expression.FirstTokenIndex);
                        using (Ind(w.IndentNested)) EmitBoolChain(p.Expression, w, depth + 1);
                    });
                    break;
                case BooleanBinaryExpression b:
                    EmitBoolChain(b, w, depth);
                    break;
                case BooleanNotExpression n when n.Expression is BooleanParenthesisExpression:
                    EmitWith(n, () =>
                    {
                        EmitTo(n.Expression.FirstTokenIndex);
                        EmitBoolOperand(n.Expression, w, depth);
                    });
                    break;
                default:
                    Emit(e);
                    break;
            }
        }

        // ------------------------------------------------------------------ helpers

        private string RawText(int from, int to)
        {
            var sb = new StringBuilder();
            for (int k = from; k <= to && k < T.Count; k++)
                if (T[k].TokenType != TSqlTokenType.EndOfFile) sb.Append(T[k].Text);
            return sb.ToString();
        }
    }

    internal sealed class DocBuilder
    {
        private readonly Stack<ConcatDoc> _stack = new Stack<ConcatDoc>();

        public DocBuilder()
        {
            Root = new ConcatDoc();
            _stack.Push(Root);
        }

        public ConcatDoc Root { get; }

        public void Add(Doc d)
        {
            if (d != null) _stack.Peek().Parts.Add(d);
        }

        public Scope Indent(int columns, bool align = false)
        {
            if (columns == 0) return default;
            var d = new IndentDoc(columns, align);
            Add(d);
            _stack.Push(d.Content);
            return new Scope(this);
        }

        /// <summary>Line breaks inside the scope go to an absolute column (0 = the first column).</summary>
        public Scope Column(int column)
        {
            var d = new IndentDoc(column, absolute: true);
            Add(d);
            _stack.Push(d.Content);
            return new Scope(this);
        }

        public Scope Group(FlatPolicy policy)
        {
            if (policy == null || policy.IsNever) return default;
            var g = new GroupDoc(policy);
            Add(g);
            _stack.Push(g.Content);
            return new Scope(this);
        }

        /// <summary>Redirects output into a detached container (for fill items and table cells).</summary>
        public Scope Capture(ConcatDoc target)
        {
            _stack.Push(target);
            return new Scope(this);
        }

        public struct Scope : IDisposable
        {
            private DocBuilder _b;
            public Scope(DocBuilder b) { _b = b; }

            public void Dispose()
            {
                if (_b != null && _b._stack.Count > 1) _b._stack.Pop();
                _b = null;
            }
        }
    }
}
