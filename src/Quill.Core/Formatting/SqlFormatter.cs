using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Formatting.Layout;
using Quill.Core.Parsing;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// Formats whole documents or the statements under a range. The document is split into batches
    /// at GO / SQLCMD lines; each batch is parsed and laid out on its own, and the output is
    /// re-lexed and compared with the input so a formatter bug can never change what the SQL means.
    /// </summary>
    internal sealed partial class SqlFormatter
    {
        private readonly FormatProfile _p;
        private readonly FormattingSettings _s;

        public SqlFormatter(FormatProfile profile, FormattingSettings settings)
        {
            _p = profile ?? new FormatProfile();
            _s = settings ?? new FormattingSettings();
        }

        private int Version => _s.SqlVersion;

        // ------------------------------------------------------------------ whole document

        /// <param name="names">Optional database spellings for "Identifier case: as in database".</param>
        public FormatResult FormatDocument(string text, IdentifierCatalog names = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return FormatResult.Unchanged("Nothing to format");
            var nl = NewlineOf(text);
            var lines = new LineIndex(text);
            var segments = SqlScript.Split(text, Version);
            var diagnostics = new List<SqlDiagnostic>();
            var anchors = new List<Anchor>();
            var sb = new StringBuilder();
            int formatted = 0, skipped = 0;
            bool afterSeparator = false;

            foreach (var seg in segments)
            {
                if (seg.Kind == SegmentKind.Separator)
                {
                    var line = text.Substring(seg.Start, seg.Length).TrimEnd();
                    int lead = line.Length - line.TrimStart().Length;
                    line = line.TrimStart();
                    if (sb.Length > 0) sb.Append(nl);
                    anchors.Add(new Anchor(seg.Start + lead, sb.Length, line.Length));
                    sb.Append(line);
                    afterSeparator = true;
                    continue;
                }

                var raw = text.Substring(seg.Start, seg.Length);
                if (string.IsNullOrWhiteSpace(raw)) continue;

                var batch = SqlScript.Parse(text, seg, Version, lines);
                string piece;
                int pieceOrigin;
                Dictionary<int, int> offsets = null;
                if (!batch.Ok)
                {
                    diagnostics.AddRange(batch.Errors);
                    if (_s.OnSyntaxError == SyntaxErrorBehavior.Abort)
                        return FormatResult.Failed(FormatResult.Describe(diagnostics) ?? "Syntax error", diagnostics);
                    piece = TrimBlankLines(raw, out int cut);
                    pieceOrigin = seg.Start + cut;
                    skipped++;
                }
                else
                {
                    var output = FormatBatch(batch, nl, 0, names);
                    if (output == null)
                    {
                        piece = TrimBlankLines(raw, out int cut);
                        pieceOrigin = seg.Start + cut;
                        skipped++;
                        diagnostics.Add(VerifyFailure(seg.Start, lines));
                    }
                    else
                    {
                        piece = output.Text;
                        pieceOrigin = -1;
                        offsets = output.Offsets;
                        formatted++;
                    }
                }

                if (sb.Length > 0)
                {
                    sb.Append(nl);
                    if (afterSeparator && _p.Misc.BlankLineAfterGo) sb.Append(nl);
                }
                int pieceStart = sb.Length;
                sb.Append(piece);
                afterSeparator = false;

                if (offsets != null)
                {
                    foreach (var kv in offsets)
                    {
                        var tok = batch.Tokens[kv.Key];
                        anchors.Add(new Anchor(seg.Start + tok.Offset, pieceStart + kv.Value, tok.Text.Length));
                    }
                }
                else
                {
                    anchors.Add(new Anchor(pieceOrigin, pieceStart, piece.Length));
                }
            }

            if (EndsWithNewline(text)) sb.Append(nl);
            var result = sb.ToString();
            var edit = TextEdit.Minimal(text, 0, text.Length, result);
            string message;
            if (formatted == 0 && skipped > 0) message = FormatResult.Describe(diagnostics) ?? "Nothing formatted";
            else if (skipped > 0) message = $"Formatted {formatted} of {formatted + skipped} batches; {FormatResult.Describe(diagnostics)}";
            else message = edit == null ? "Already formatted" : "Formatted document";
            bool success = formatted > 0 || skipped == 0;
            return new FormatResult(success, edit, diagnostics, message, Mapper(anchors, text, result));
        }

        // ------------------------------------------------------------------ ranges

        public FormatResult FormatRange(string text, int start, int end, bool quiet = false, IdentifierCatalog names = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return FormatResult.Unchanged(quiet ? null : "Nothing to format");
            start = Clamp(start, 0, text.Length);
            end = Clamp(end, start, text.Length);

            // Trim the range to its non-blank content.
            int s = start, e = end;
            while (s < e && char.IsWhiteSpace(text[s])) s++;
            while (e > s && char.IsWhiteSpace(text[e - 1])) e--;
            if (s == e && end > start)
            {
                s = start;
                e = start;
            }
            if (s == 0 && e >= LastNonWhite(text)) return FormatDocument(text, names);

            var nl = NewlineOf(text);
            var lines = new LineIndex(text);
            var segments = SqlScript.Split(text, Version);
            var replacements = new List<Replacement>();
            var diagnostics = new List<SqlDiagnostic>();
            int statements = 0, fragments = 0;

            foreach (var seg in segments)
            {
                if (seg.Kind != SegmentKind.Batch) continue;
                bool cursor = s == e;
                if (cursor ? !(s >= seg.Start && s <= seg.End) : !(s < seg.End && e > seg.Start)) continue;
                if (cursor && s == seg.End && seg.End < text.Length && segments.Any(x => x.Kind == SegmentKind.Batch && x.Start == s)) continue;

                int ls = Math.Max(s, seg.Start) - seg.Start;
                int le = Math.Min(e, seg.End) - seg.Start;
                var batch = SqlScript.Parse(text, seg, Version, lines);
                if (!batch.Ok)
                {
                    var para = FormatParagraph(text, seg, ls, le, nl, lines, names);
                    if (para != null)
                    {
                        replacements.Add(para);
                        statements++;
                    }
                    else diagnostics.AddRange(batch.Errors);
                    continue;
                }

                var targets = Targets(batch, ls, le);
                if (targets == null) continue;

                var output = FormatBatch(batch, nl, 0, names);
                if (output == null)
                {
                    diagnostics.Add(VerifyFailure(seg.Start, lines));
                    continue;
                }

                // A selection that is exactly one unit inside a statement (a subquery, a UNION member, a CASE
                // expression, a clause): format just that piece.
                if (!cursor && targets.Item2 == targets.Item3)
                {
                    var piece = FormatFragment(batch, seg.Start, ls, le, targets.Item1[targets.Item2], output);
                    if (piece != null)
                    {
                        replacements.Add(piece);
                        fragments++;
                        continue;
                    }
                }

                // Any other selection inside statements (vim's == on one line, lines ending in "union all", ...):
                // format just the lines it touches.
                if (!cursor)
                {
                    var part = FormatLines(batch, seg.Start, ls, le, output);
                    if (part != null)
                    {
                        replacements.Add(part);
                        fragments++;
                        continue;
                    }
                }

                bool whole = targets.Item1 == batch.Statements && targets.Item2 == 0 && targets.Item3 == batch.Statements.Count - 1
                    && ls <= FirstTokenOffset(batch) && le >= LastTokenEnd(batch);
                if (whole)
                {
                    var raw = batch.Text;
                    int cut;
                    var trimmed = TrimBlankLines(raw, out cut);
                    var r = new Replacement(seg.Start + cut, trimmed.Length, output.Text);
                    foreach (var kv in output.Offsets)
                    {
                        var tok = batch.Tokens[kv.Key];
                        r.Anchors.Add(new Anchor(seg.Start + tok.Offset, kv.Value, tok.Text.Length));
                    }
                    replacements.Add(r);
                    statements += batch.Statements.Count;
                    continue;
                }

                var rep = Splice(batch, seg.Start, targets.Item1, targets.Item2, targets.Item3, output);
                if (rep != null)
                {
                    replacements.Add(rep);
                    statements += targets.Item3 - targets.Item2 + 1;
                }
            }

            if (replacements.Count == 0)
            {
                if (diagnostics.Count > 0)
                    return FormatResult.Failed(quiet ? null : FormatResult.Describe(diagnostics), diagnostics);
                return FormatResult.Unchanged(quiet ? null : "No statement at the cursor");
            }
            return Combine(text, replacements, diagnostics, statements, quiet, fragments);
        }

        /// <summary>The innermost statements covering a batch-relative range: (list, first index, last index).</summary>
        private Tuple<IList<TSqlStatement>, int, int> Targets(ParsedBatch batch, int s, int e)
        {
            var top = batch.Statements;
            if (top.Count == 0) return null;
            var tokens = batch.Tokens;
            var cache = new Dictionary<TSqlStatement, List<IList<TSqlStatement>>>();
            List<PathStep> PathAt(IList<TSqlStatement> list, IList<TSqlParserToken> toks, int offset) => FindPath(list, toks, offset, cache);

            if (s == e)
            {
                var path = PathAt(top, tokens, s);
                if (path.Count == 0)
                {
                    // Cursor in leading indentation or just past a statement on the same line.
                    int ls = SqlScript.LineStart(batch.Text, s);
                    int le = SqlScript.LineEnd(batch.Text, s);
                    int fnw = ls;
                    while (fnw < le && char.IsWhiteSpace(batch.Text[fnw])) fnw++;
                    if (fnw < le) path = PathAt(top, tokens, fnw);
                    if (path.Count == 0 && s > ls) path = PathAt(top, tokens, s - 1);
                }
                if (path.Count == 0) return null;
                var last = path[path.Count - 1];
                return Tuple.Create(last.List, last.Index, last.Index);
            }

            var ps = PathAt(top, tokens, s);
            var pe = PathAt(top, tokens, e - 1);
            if (ps.Count == 0 || pe.Count == 0)
            {
                // The range starts or ends between statements: take the top-level statements it touches.
                int first = -1, lastIdx = -1;
                for (int i = 0; i < top.Count; i++)
                {
                    var span = Span(tokens, top[i]);
                    if (span.start < e && span.end > s)
                    {
                        if (first < 0) first = i;
                        lastIdx = i;
                    }
                }
                return first < 0 ? null : Tuple.Create(top, first, lastIdx);
            }

            int d = 0;
            while (d < ps.Count && d < pe.Count && ReferenceEquals(ps[d].List, pe[d].List) && ps[d].Index == pe[d].Index) d++;
            if (d < ps.Count && d < pe.Count && ReferenceEquals(ps[d].List, pe[d].List))
                return Tuple.Create(ps[d].List, Math.Min(ps[d].Index, pe[d].Index), Math.Max(ps[d].Index, pe[d].Index));
            var common = ps[Math.Max(0, d - 1)];
            return Tuple.Create(common.List, common.Index, common.Index);
        }

        private struct PathStep
        {
            public PathStep(IList<TSqlStatement> list, int index) { List = list; Index = index; }
            public IList<TSqlStatement> List;
            public int Index;
        }

        private static List<PathStep> FindPath(IList<TSqlStatement> top, IList<TSqlParserToken> tokens, int offset,
            Dictionary<TSqlStatement, List<IList<TSqlStatement>>> cache)
        {
            var path = new List<PathStep>();
            var lists = new List<IList<TSqlStatement>> { top };
            while (true)
            {
                PathStep? hit = null;
                foreach (var list in lists)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var span = Span(tokens, list[i]);
                        if (offset >= span.start && offset < span.end)
                        {
                            hit = new PathStep(list, i);
                            break;
                        }
                    }
                    if (hit != null) break;
                }
                if (hit == null) return path;
                path.Add(hit.Value);
                var parent = hit.Value.List[hit.Value.Index];
                if (!cache.TryGetValue(parent, out lists)) cache[parent] = lists = ChildLists(parent);
                if (lists.Count == 0) return path;
            }
        }

        private static List<IList<TSqlStatement>> ChildLists(TSqlStatement s)
        {
            var r = new List<IList<TSqlStatement>>();
            switch (s)
            {
                case BeginEndBlockStatement b when b.StatementList != null: r.Add(b.StatementList.Statements); break;
                case BeginEndAtomicBlockStatement a when a.StatementList != null: r.Add(a.StatementList.Statements); break;
                case IfStatement i:
                    if (i.ThenStatement != null) r.Add(new[] { i.ThenStatement });
                    if (i.ElseStatement != null) r.Add(new[] { i.ElseStatement });
                    break;
                case WhileStatement w when w.Statement != null: r.Add(new[] { w.Statement }); break;
                case TryCatchStatement t:
                    if (t.TryStatements != null) r.Add(t.TryStatements.Statements);
                    if (t.CatchStatements != null) r.Add(t.CatchStatements.Statements);
                    break;
                case ProcedureStatementBodyBase p when p.StatementList != null: r.Add(p.StatementList.Statements); break;
                case TriggerStatementBody tr when tr.StatementList != null: r.Add(tr.StatementList.Statements); break;
            }
            return r;
        }

        private static (int start, int end) Span(IList<TSqlParserToken> tokens, TSqlFragment f)
        {
            var a = tokens[f.FirstTokenIndex];
            var b = tokens[f.LastTokenIndex];
            return (a.Offset, b.Offset + b.Text.Length);
        }

        /// <summary>Replaces the target statements' text with their text from the formatted batch.</summary>
        private Replacement Splice(ParsedBatch batch, int segStart, IList<TSqlStatement> list, int first, int last, BatchOutput output)
        {
            var tokens = batch.Tokens;
            int ft = list[first].FirstTokenIndex, lt = list[last].LastTokenIndex;
            if (!output.Offsets.TryGetValue(ft, out int outStart) || !output.Offsets.TryGetValue(lt, out int outLast)) return null;
            int outEnd = outLast + tokens[lt].Text.Length;
            int origStart = tokens[ft].Offset;
            int origEnd = tokens[lt].Offset + tokens[lt].Text.Length;

            // Re-indent the first line too when the statement starts its line in both texts.
            int origLine = BackOverIndent(batch.Text, origStart);
            int outLine = BackOverIndent(output.Text, outStart);
            if (origLine >= 0 && outLine >= 0)
            {
                origStart = origLine;
                outStart = outLine;
            }

            var r = new Replacement(segStart + origStart, origEnd - origStart, output.Text.Substring(outStart, outEnd - outStart));
            for (int i = ft; i <= lt; i++)
            {
                if (!output.Offsets.TryGetValue(i, out int o)) continue;
                r.Anchors.Add(new Anchor(segStart + tokens[i].Offset, o - outStart, tokens[i].Text.Length));
            }
            return r;
        }

        /// <summary>Start of the line if only spaces and tabs precede the offset on it, else -1.</summary>
        private static int BackOverIndent(string text, int offset)
        {
            int i = offset;
            while (i > 0 && (text[i - 1] == ' ' || text[i - 1] == '\t')) i--;
            return i == 0 || text[i - 1] == '\n' || text[i - 1] == '\r' ? i : -1;
        }

        /// <summary>For a batch that does not parse: format the blank-line separated paragraph under the range, if that parses alone.</summary>
        private Replacement FormatParagraph(string text, Segment seg, int ls, int le, string nl, LineIndex lines, IdentifierCatalog names)
        {
            int ps = seg.Start + ls, pe = seg.Start + le;
            ps = SqlScript.LineStart(text, ps);
            while (ps > seg.Start)
            {
                int prevLineStart = SqlScript.LineStart(text, ps - 1);
                if (string.IsNullOrWhiteSpace(text.Substring(prevLineStart, ps - prevLineStart))) break;
                ps = prevLineStart;
            }
            pe = SqlScript.LineEnd(text, pe);
            while (pe < seg.End)
            {
                int next = pe;
                if (next < text.Length && text[next] == '\r') next++;
                if (next < text.Length && text[next] == '\n') next++;
                int nextEnd = SqlScript.LineEnd(text, next);
                if (next >= seg.End || string.IsNullOrWhiteSpace(text.Substring(next, nextEnd - next))) break;
                pe = nextEnd;
            }
            pe = Math.Min(pe, seg.End);
            if (pe <= ps) return null;
            var para = new Segment(SegmentKind.Batch, ps, pe - ps);
            var batch = SqlScript.Parse(text, para, Version, lines);
            if (!batch.Ok || batch.Statements.Count == 0) return null;
            var raw = batch.Text;
            int indentChars = 0;
            while (indentChars < raw.Length && (raw[indentChars] == ' ' || raw[indentChars] == '\t')) indentChars++;
            int columns = 0;
            for (int i = 0; i < indentChars; i++) columns = raw[i] == '\t' ? (columns / _p.Text.TabSize + 1) * _p.Text.TabSize : columns + 1;
            var output = FormatBatch(batch, nl, columns, names);
            if (output == null) return null;
            var trimmed = raw.TrimEnd();
            var r = new Replacement(ps, trimmed.Length, output.Text);
            foreach (var kv in output.Offsets)
            {
                var tok = batch.Tokens[kv.Key];
                r.Anchors.Add(new Anchor(ps + tok.Offset, kv.Value, tok.Text.Length));
            }
            return r;
        }

        private FormatResult Combine(string text, List<Replacement> reps, List<SqlDiagnostic> diagnostics, int statements, bool quiet, int fragments = 0)
        {
            reps.Sort((a, b) => a.Start.CompareTo(b.Start));
            int start = reps[0].Start;
            int end = reps[reps.Count - 1].Start + reps[reps.Count - 1].Length;
            var sb = new StringBuilder();
            var anchors = new List<Anchor>();
            int pos = start;
            foreach (var r in reps)
            {
                if (r.Start < pos) continue;
                int gap = r.Start - pos;
                if (gap > 0)
                {
                    anchors.Add(new Anchor(pos, start + sb.Length, gap));
                    sb.Append(text, pos, gap);
                }
                int at = start + sb.Length;
                foreach (var a in r.Anchors) anchors.Add(new Anchor(a.Original, at + a.New, a.Length));
                sb.Append(r.NewText);
                pos = r.Start + r.Length;
            }
            var replacement = sb.ToString();
            var edit = TextEdit.Minimal(text, start, end - start, replacement);
            string message = quiet ? null
                : edit == null ? "Already formatted"
                : statements == 0 && fragments > 0 ? "Formatted the selection"
                : statements == 1 ? "Formatted 1 statement" : $"Formatted {statements} statements";
            if (!quiet && diagnostics.Count > 0) message += "; " + FormatResult.Describe(diagnostics);
            var newText = text.Substring(0, start) + replacement + text.Substring(end);
            return new FormatResult(true, edit, diagnostics, message, Mapper(anchors, text, newText));
        }

        // ------------------------------------------------------------------ statement lookup

        public TextSpan? FindStatementAt(string text, int offset)
        {
            if (string.IsNullOrEmpty(text)) return null;
            offset = Clamp(offset, 0, text.Length);
            var lines = new LineIndex(text);
            foreach (var seg in SqlScript.Split(text, Version))
            {
                if (seg.Kind != SegmentKind.Batch || offset < seg.Start || offset > seg.End) continue;
                var batch = SqlScript.Parse(text, seg, Version, lines);
                if (batch.Script == null) return null;
                var top = batch.Statements;
                int local = offset - seg.Start;
                foreach (var st in top)
                {
                    var span = Span(batch.Tokens, st);
                    if (local >= span.start && local <= span.end) return new TextSpan(seg.Start + span.start, span.end - span.start);
                }
                int ls = SqlScript.LineStart(batch.Text, Math.Min(local, batch.Text.Length));
                int le = SqlScript.LineEnd(batch.Text, Math.Min(local, batch.Text.Length));
                foreach (var st in top)
                {
                    var span = Span(batch.Tokens, st);
                    if (span.start <= le && span.end >= ls) return new TextSpan(seg.Start + span.start, span.end - span.start);
                }
                return null;
            }
            return null;
        }

        // ------------------------------------------------------------------ batch formatting

        internal sealed class BatchOutput
        {
            public string Text;
            public Dictionary<int, int> Offsets;
        }

        private BatchOutput FormatBatch(ParsedBatch batch, string nl, int baseIndent, IdentifierCatalog names)
        {
            var analysis = new BatchAnalysis(batch.Script, batch.Tokens, _p.TextCase, names);
            var noFormat = TagRegions.Find(batch.Tokens, _p.Misc.NoFormatStartTag, _p.Misc.NoFormatEndTag);
            var emitter = new Emitter(batch.Tokens, _p, analysis, noFormat);
            var doc = emitter.EmitBatch(batch.Statements);
            var renderer = new Renderer(_p.Text, nl);
            var text = renderer.Render(doc, baseIndent);
            var mismatch = Compare(batch.Tokens, text);
            if (mismatch != null)
            {
                _lastMismatch = mismatch;
                return null;
            }
            return new BatchOutput { Text = text, Offsets = renderer.TokenOffsets };
        }

        /// <summary>
        /// For <see cref="StyleLearner"/>: lays out an already parsed batch with this profile, "\n" line ends and
        /// no token check, and says where each source token went. The learner tries hundreds of profiles on one
        /// parse, and compares tokens itself.
        /// </summary>
        internal BatchOutput Layout(ParsedBatch batch)
        {
            var analysis = new BatchAnalysis(batch.Script, batch.Tokens, _p.TextCase, null);
            var noFormat = TagRegions.Find(batch.Tokens, _p.Misc.NoFormatStartTag, _p.Misc.NoFormatEndTag);
            var emitter = new Emitter(batch.Tokens, _p, analysis, noFormat);
            var doc = emitter.EmitBatch(batch.Statements);
            var renderer = new Renderer(_p.Text, "\n");
            return new BatchOutput { Text = renderer.Render(doc, 0), Offsets = renderer.TokenOffsets };
        }

        internal string FormatForTest(string sql)
        {
            var r = FormatDocument(sql);
            return r.ApplyTo(sql);
        }

        private string _lastMismatch;

        /// <summary>Null when the formatted text has the same tokens as the original, else a description of the first difference.</summary>
        private string Compare(IList<TSqlParserToken> original, string formatted)
        {
            // Code tokens and comments are compared as two separate sequences: leading-comma lists move a
            // trailing comment ahead of its comma, which is fine. A comment that swallowed code shows up
            // as missing code tokens.
            var after = SqlScript.Lex(formatted, Version);
            return CompareSequence(Significant(original, false), Significant(after, false))
                ?? CompareSequence(Significant(original, true), Significant(after, true));
        }

        private static string CompareSequence(List<TSqlParserToken> a, List<TSqlParserToken> b)
        {
            for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
            {
                if (i >= a.Count) return $"extra token '{b[i].Text}' at output line {b[i].Line}";
                if (i >= b.Count) return $"token '{a[i].Text}' (line {a[i].Line}) missing from output";
                if (!SameToken(a[i], b[i])) return $"'{a[i].Text}' (line {a[i].Line}) became '{b[i].Text}' (output line {b[i].Line})";
            }
            return null;
        }

        private static bool SameToken(TSqlParserToken x, TSqlParserToken y)
        {
            {
                if (x.TokenType != y.TokenType) return false;
                var tx = x.Text;
                var ty = y.Text;
                if (x.TokenType == TSqlTokenType.SingleLineComment || x.TokenType == TSqlTokenType.MultilineComment)
                {
                    if (!string.Equals(tx.TrimEnd(), ty.TrimEnd(), StringComparison.Ordinal)) return false;
                }
                else if (x.TokenType == TSqlTokenType.AsciiStringLiteral || x.TokenType == TSqlTokenType.UnicodeStringLiteral)
                {
                    if (!string.Equals(tx, ty, StringComparison.Ordinal)) return false;
                }
                else if (!string.Equals(tx, ty, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static List<TSqlParserToken> Significant(IList<TSqlParserToken> tokens, bool comments) =>
            tokens.Where(t => t.TokenType != TSqlTokenType.WhiteSpace && t.TokenType != TSqlTokenType.EndOfFile
                && (t.TokenType == TSqlTokenType.SingleLineComment || t.TokenType == TSqlTokenType.MultilineComment) == comments).ToList();

        private SqlDiagnostic VerifyFailure(int offset, LineIndex lines)
        {
            var (line, col) = lines.Position(offset);
            return new SqlDiagnostic(offset, line, col, "Formatter self-check failed, batch left unchanged (a Quill bug: " + (_lastMismatch ?? "token mismatch") + ")");
        }

        // ------------------------------------------------------------------ offsets

        private struct Anchor
        {
            public Anchor(int original, int @new, int length)
            {
                Original = original;
                New = @new;
                Length = length;
            }

            public int Original;
            public int New;
            public int Length;
        }

        private sealed class Replacement
        {
            public Replacement(int start, int length, string newText)
            {
                Start = start;
                Length = length;
                NewText = newText;
            }

            public int Start { get; }
            public int Length { get; }
            public string NewText { get; }
            /// <summary>Anchors with New relative to NewText.</summary>
            public List<Anchor> Anchors { get; } = new List<Anchor>();
        }

        private static Func<int, int> Mapper(List<Anchor> anchors, string oldText, string newText)
        {
            var sorted = anchors.OrderBy(a => a.Original).ToArray();
            return offset =>
            {
                int lo = 0, hi = sorted.Length - 1, best = -1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    if (sorted[mid].Original <= offset) { best = mid; lo = mid + 1; }
                    else hi = mid - 1;
                }
                if (best < 0) return Math.Min(offset, newText.Length);
                var a = sorted[best];
                int delta = offset - a.Original;
                int mapped = delta <= a.Length ? a.New + delta : a.New + a.Length;
                return Clamp(mapped, 0, newText.Length);
            };
        }

        // ------------------------------------------------------------------ text helpers

        private static string NewlineOf(string text)
        {
            int i = text.IndexOf('\n');
            return i > 0 && text[i - 1] == '\r' ? "\r\n" : "\n";
        }

        private static bool EndsWithNewline(string text) => text.Length > 0 && (text[text.Length - 1] == '\n' || text[text.Length - 1] == '\r');

        private static int LastNonWhite(string text)
        {
            int i = text.Length;
            while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
            return i;
        }

        /// <summary>Drops whole blank lines at the start and all whitespace at the end.</summary>
        private static string TrimBlankLines(string s, out int cut)
        {
            cut = 0;
            int i = 0;
            while (true)
            {
                int j = i;
                while (j < s.Length && (s[j] == ' ' || s[j] == '\t')) j++;
                if (j < s.Length && (s[j] == '\r' || s[j] == '\n'))
                {
                    if (s[j] == '\r' && j + 1 < s.Length && s[j + 1] == '\n') j++;
                    i = j + 1;
                    continue;
                }
                break;
            }
            cut = i;
            return s.Substring(i).TrimEnd();
        }

        private static int FirstTokenOffset(ParsedBatch b)
        {
            foreach (var t in b.Tokens)
                if (t.TokenType != TSqlTokenType.WhiteSpace && t.TokenType != TSqlTokenType.EndOfFile) return t.Offset;
            return 0;
        }

        private static int LastTokenEnd(ParsedBatch b)
        {
            for (int i = b.Tokens.Count - 1; i >= 0; i--)
            {
                var t = b.Tokens[i];
                if (t.TokenType != TSqlTokenType.WhiteSpace && t.TokenType != TSqlTokenType.EndOfFile) return t.Offset + t.Text.Length;
            }
            return b.Text.Length;
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
