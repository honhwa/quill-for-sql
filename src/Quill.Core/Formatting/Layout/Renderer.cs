using System;
using System.Collections.Generic;
using System.Text;
using Quill.Core.Settings;

namespace Quill.Core.Formatting.Layout
{
    /// <summary>
    /// Lays out a Doc tree (Wadler/Prettier style stack machine). Indentation is written lazily when
    /// the first text of a line arrives, so blank lines carry no trailing whitespace and the last
    /// line break before a token decides its indentation.
    /// </summary>
    internal sealed class Renderer
    {
        private enum Mode { Break, Flat }

        private struct Cmd
        {
            public Cmd(int indent, int align, Mode mode, Doc doc)
            {
                Indent = indent;
                Align = align;
                Mode = mode;
                Doc = doc;
            }

            public readonly int Indent;
            /// <summary>Alignment spaces written after the indentation.</summary>
            public readonly int Align;
            public readonly Mode Mode;
            public readonly Doc Doc;
        }

        private readonly TextOptions _text;
        private readonly string _newline;
        private readonly StringBuilder _sb = new StringBuilder();
        private int _col;
        private bool _lineHasContent;
        private bool _blankEmitted;
        private int _pendingIndent;
        private int _pendingAlign;
        private int _protectedLength;

        public Renderer(TextOptions text, string newline)
        {
            _text = text;
            _newline = newline;
        }

        /// <summary>Output offset of each source token that was rendered.</summary>
        public Dictionary<int, int> TokenOffsets { get; } = new Dictionary<int, int>();

        public string Render(Doc root, int baseIndent = 0)
        {
            _pendingIndent = baseIndent;
            _pendingAlign = 0;
            Run(new Cmd(baseIndent, 0, Mode.Break, root));
            TrimTrailingSpaces();
            return _sb.ToString();
        }

        private void Run(Cmd start)
        {
            var stack = new List<Cmd> { start };
            while (stack.Count > 0)
            {
                var cmd = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                switch (cmd.Doc)
                {
                    case null:
                        break;
                    case TextDoc t:
                        Write(t.Text, t.TokenIndex, t.Lead);
                        break;
                    case ConcatDoc c:
                        for (int i = c.Parts.Count - 1; i >= 0; i--) stack.Add(new Cmd(cmd.Indent, cmd.Align, cmd.Mode, c.Parts[i]));
                        break;
                    case IndentDoc ind:
                        stack.Add(ind.Absolute ? new Cmd(ind.Columns, 0, cmd.Mode, ind.Content)
                            : ind.Align ? new Cmd(cmd.Indent, cmd.Align + ind.Columns, cmd.Mode, ind.Content)
                            : new Cmd(cmd.Indent + ind.Columns, cmd.Align, cmd.Mode, ind.Content));
                        break;
                    case GroupDoc g:
                        {
                            var mode = cmd.Mode == Mode.Flat || ShouldFlatten(g, stack) ? Mode.Flat : Mode.Break;
                            stack.Add(new Cmd(cmd.Indent, cmd.Align, mode, g.Content));
                            break;
                        }
                    case IfBreakDoc ib:
                        stack.Add(new Cmd(cmd.Indent, cmd.Align, cmd.Mode, cmd.Mode == Mode.Break ? ib.Broken : ib.Flat));
                        break;
                    case LineDoc l:
                        if (cmd.Mode == Mode.Flat && l.Level == BreakLevel.Soft)
                        {
                            if (l.SpaceWhenFlat) Space();
                        }
                        else
                        {
                            NewLine(l.Level, cmd.Indent, cmd.Align);
                        }
                        break;
                    case FillDoc f:
                        RunFill(f, cmd, stack);
                        break;
                    case TableDoc tb:
                        RunTable(tb, cmd, stack);
                        break;
                    case FillContinuation fc:
                        {
                            // Keep the separator flat only if it and the next item's first line fit on this line.
                            var sep = Flatten(fc.Separator);
                            bool fits = sep != null && CurrentColumn + sep.Text.Length + FirstLineWidth(fc.Rest.Items[0]) <= _text.RightMargin;
                            stack.Add(new Cmd(cmd.Indent, cmd.Align, Mode.Break, fc.Rest));
                            stack.Add(new Cmd(cmd.Indent, cmd.Align, fits ? Mode.Flat : Mode.Break, fc.Separator));
                            break;
                        }
                    case PreRendered pr:
                        {
                            int at = Write(pr.Value.Text, -1);
                            foreach (var kv in pr.Value.Tokens)
                                if (!TokenOffsets.ContainsKey(kv.Key)) TokenOffsets[kv.Key] = at + kv.Value;
                            break;
                        }
                    default:
                        throw new InvalidOperationException("Unknown doc " + cmd.Doc.GetType().Name);
                }
            }
        }

        private void RunFill(FillDoc f, Cmd cmd, List<Cmd> stack)
        {
            if (f.Items.Count == 0) return;
            if (cmd.Mode == Mode.Flat)
            {
                var all = new ConcatDoc();
                for (int i = 0; i < f.Items.Count; i++)
                {
                    if (i > 0) all.Parts.Add(f.Separators[i - 1]);
                    all.Parts.Add(f.Items[i]);
                }
                stack.Add(new Cmd(cmd.Indent, cmd.Align, Mode.Flat, all));
                return;
            }

            // Render the first item now, then decide the separator before the next one. Items keep the
            // enclosing (broken) mode: line breaks inside an item are layout decisions, not wrap points.
            var first = f.Items[0];
            var firstMode = cmd.Mode;
            if (f.Items.Count > 1)
            {
                var rest = new FillDoc();
                rest.Items.AddRange(f.Items.GetRange(1, f.Items.Count - 1));
                rest.Separators.AddRange(f.Separators.GetRange(1, f.Separators.Count - 1));
                stack.Add(new Cmd(cmd.Indent, cmd.Align, Mode.Break, new FillContinuation(rest, f.Separators[0])));
            }
            stack.Add(new Cmd(cmd.Indent, cmd.Align, firstMode, first));
        }

        /// <summary>Internal marker: "decide separator, then continue the fill".</summary>
        private sealed class FillContinuation : Doc
        {
            public FillContinuation(FillDoc rest, Doc separator)
            {
                Rest = rest;
                Separator = separator;
            }

            public FillDoc Rest { get; }
            public Doc Separator { get; }
        }

        private void RunTable(TableDoc tb, Cmd cmd, List<Cmd> stack)
        {
            var plain = new ConcatDoc();
            for (int r = 0; r < tb.Rows.Count; r++)
            {
                if (r > 0) plain.Parts.Add(tb.Separators[r - 1]);
                for (int c = 0; c < tb.Rows[r].Count; c++)
                {
                    if (c > 0) plain.Parts.Add(new TextDoc(" "));
                    plain.Parts.Add(tb.Rows[r][c]);
                }
            }
            if (cmd.Mode == Mode.Flat)
            {
                stack.Add(new Cmd(cmd.Indent, cmd.Align, Mode.Flat, plain));
                return;
            }
            Doc broken = plain;
            if (tb.FirstRowPad.Length > 0)
            {
                var padded = new ConcatDoc();
                padded.Parts.Add(new TextDoc(tb.FirstRowPad, lead: true));
                padded.Parts.Add(plain);
                broken = padded;
            }

            // Flatten every cell; give up on alignment if any cell needs more than one line.
            var cells = new List<List<FlatText>>();
            foreach (var row in tb.Rows)
            {
                var flatRow = new List<FlatText>();
                foreach (var cell in row)
                {
                    var ft = Flatten(cell);
                    if (ft == null)
                    {
                        stack.Add(new Cmd(cmd.Indent, cmd.Align, Mode.Break, broken));
                        return;
                    }
                    flatRow.Add(ft);
                }
                cells.Add(flatRow);
            }
            if (tb.FirstRowPad.Length > 0 && cells.Count > 0 && cells[0].Count > 0)
            {
                // The pad is part of the first cell, so the columns after it still line up.
                var first = cells[0][0];
                var paddedCell = new FlatText { Text = tb.FirstRowPad + first.Text };
                foreach (var t in first.Tokens) paddedCell.Tokens.Add(new KeyValuePair<int, int>(t.Key, t.Value + tb.FirstRowPad.Length));
                cells[0][0] = paddedCell;
            }

            var widths = new List<int>();
            foreach (var row in cells)
            {
                for (int c = 0; c < row.Count - 1; c++)
                {
                    while (widths.Count <= c) widths.Add(0);
                    widths[c] = Math.Max(widths[c], row[c].Text.Length);
                }
            }

            var aligned = new ConcatDoc();
            for (int r = 0; r < cells.Count; r++)
            {
                if (r > 0) aligned.Parts.Add(tb.Separators[r - 1]);
                var row = cells[r];
                for (int c = 0; c < row.Count; c++)
                {
                    aligned.Parts.Add(new PreRendered(row[c]));
                    if (c < row.Count - 1)
                        aligned.Parts.Add(new TextDoc(new string(' ', widths[c] - row[c].Text.Length + 1)));
                }
            }
            stack.Add(new Cmd(cmd.Indent, cmd.Align, Mode.Break, aligned));
        }

        private sealed class FlatText
        {
            public string Text;
            public List<KeyValuePair<int, int>> Tokens = new List<KeyValuePair<int, int>>();
        }

        private sealed class PreRendered : Doc
        {
            public PreRendered(FlatText t) { Value = t; }
            public FlatText Value { get; }
        }

        /// <summary>Renders a doc on one line, or returns null if it cannot be flat.</summary>
        private FlatText Flatten(Doc doc)
        {
            var ft = new FlatText();
            var sb = new StringBuilder();
            var stack = new Stack<Doc>();
            stack.Push(doc);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                switch (d)
                {
                    case null: break;
                    case TextDoc t:
                        if (t.EndsLine || t.Text.IndexOf('\n') >= 0) return null;
                        if (t.TokenIndex >= 0) ft.Tokens.Add(new KeyValuePair<int, int>(t.TokenIndex, sb.Length));
                        sb.Append(t.Text);
                        break;
                    case ConcatDoc c:
                        for (int i = c.Parts.Count - 1; i >= 0; i--) stack.Push(c.Parts[i]);
                        break;
                    case IndentDoc ind: stack.Push(ind.Content); break;
                    case GroupDoc g: stack.Push(g.Content); break;
                    case IfBreakDoc ib: stack.Push(ib.Flat); break;
                    case LineDoc l:
                        if (l.Level != BreakLevel.Soft) return null;
                        if (l.SpaceWhenFlat && sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
                        break;
                    case FillDoc f:
                        for (int i = f.Items.Count - 1; i >= 0; i--)
                        {
                            stack.Push(f.Items[i]);
                            if (i > 0) stack.Push(f.Separators[i - 1]);
                        }
                        break;
                    case TableDoc tb:
                        for (int r = tb.Rows.Count - 1; r >= 0; r--)
                        {
                            for (int c = tb.Rows[r].Count - 1; c >= 0; c--)
                            {
                                stack.Push(tb.Rows[r][c]);
                                if (c > 0) stack.Push(new TextDoc(" "));
                            }
                            if (r > 0) stack.Push(tb.Separators[r - 1]);
                        }
                        break;
                    case PreRendered p:
                        foreach (var kv in p.Value.Tokens) ft.Tokens.Add(new KeyValuePair<int, int>(kv.Key, sb.Length + kv.Value));
                        sb.Append(p.Value.Text);
                        break;
                    case FillContinuation fc:
                        stack.Push(fc.Rest);
                        stack.Push(fc.Separator);
                        break;
                }
            }
            ft.Text = sb.ToString();
            return ft;
        }

        /// <summary>Width of a doc up to its first line break when rendered broken.</summary>
        private static int FirstLineWidth(Doc doc)
        {
            int width = 0;
            var stack = new Stack<Doc>();
            stack.Push(doc);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                switch (d)
                {
                    case TextDoc t:
                        int nl = t.Text.IndexOf('\n');
                        if (nl >= 0) return width + nl;
                        width += t.Text.Length;
                        if (t.EndsLine) return width;
                        break;
                    case ConcatDoc c:
                        for (int i = c.Parts.Count - 1; i >= 0; i--) stack.Push(c.Parts[i]);
                        break;
                    case IndentDoc ind: stack.Push(ind.Content); break;
                    case GroupDoc g: stack.Push(g.Content); break;
                    case IfBreakDoc ib: stack.Push(ib.Broken); break;
                    case LineDoc _: return width;
                    case FillDoc f:
                        if (f.Items.Count > 0) stack.Push(f.Items[0]);
                        break;
                    default:
                        return width;
                }
            }
            return width;
        }

        private bool FitsFlat(Doc doc, int width)
        {
            var ft = Flatten(doc);
            return ft != null && ft.Text.Length <= width;
        }

        private bool ShouldFlatten(GroupDoc g, List<Cmd> rest)
        {
            var p = g.Policy;
            if (p.IsNever) return false;
            var ft = Flatten(g.Content);
            if (ft == null) return false;
            if (p.AlwaysFlat) return true;
            if (p.ShorterThan > 0 && ft.Text.Length < p.ShorterThan) return true;
            if (p.FewerWordsThan > 0 && CountWords(ft.Text) < p.FewerWordsThan) return true;
            if (p.WhenFits)
            {
                int width = CurrentColumn + ft.Text.Length + TrailingWidth(rest);
                if (width <= _text.RightMargin) return true;
            }
            return false;
        }

        /// <summary>Width of the text that would follow on the same line after a group (up to the next possible break).</summary>
        private int TrailingWidth(List<Cmd> rest)
        {
            int width = 0;
            var stack = new List<KeyValuePair<Mode, Doc>>();
            for (int i = 0; i < rest.Count; i++) stack.Add(new KeyValuePair<Mode, Doc>(rest[i].Mode, rest[i].Doc));
            int guard = 0;
            while (stack.Count > 0 && guard++ < 2000)
            {
                var kv = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                switch (kv.Value)
                {
                    case TextDoc t:
                        if (t.Text.IndexOf('\n') >= 0) return width;
                        width += t.Text.Length;
                        if (t.EndsLine) return width;
                        break;
                    case ConcatDoc c:
                        for (int i = c.Parts.Count - 1; i >= 0; i--) stack.Add(new KeyValuePair<Mode, Doc>(kv.Key, c.Parts[i]));
                        break;
                    case IndentDoc ind: stack.Add(new KeyValuePair<Mode, Doc>(kv.Key, ind.Content)); break;
                    case GroupDoc g: stack.Add(new KeyValuePair<Mode, Doc>(kv.Key, g.Content)); break;
                    case IfBreakDoc ib: stack.Add(new KeyValuePair<Mode, Doc>(kv.Key, kv.Key == Mode.Break ? ib.Broken : ib.Flat)); break;
                    case LineDoc l:
                        if (kv.Key == Mode.Break || l.Level != BreakLevel.Soft) return width;
                        if (l.SpaceWhenFlat) width++;
                        break;
                    default:
                        return width;
                }
            }
            return width;
        }

        private static int CountWords(string flat)
        {
            int words = 0;
            bool inWord = false;
            foreach (char c in flat)
            {
                bool w = char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '\'' || c == '[' || c == ']' || c == '.';
                if (w && !inWord) words++;
                inWord = w;
            }
            return words;
        }

        // ------------------------------------------------------------------ output primitives

        private int CurrentColumn => _lineHasContent ? _col : _pendingIndent + _pendingAlign;

        /// <summary>Appends text (writing the line's indentation first if needed); returns where the text starts.</summary>
        private int Write(string text, int tokenIndex, bool lead = false)
        {
            if (string.IsNullOrEmpty(text)) return _sb.Length;
            bool padding = tokenIndex < 0 && !lead && text.Trim(' ').Length == 0;
            if (padding)
            {
                // Synthetic spaces are never written at the start of a line and may be trimmed at its end.
                if (!_lineHasContent) return _sb.Length;
                _sb.Append(text);
                _col += text.Length;
                return _sb.Length - text.Length;
            }
            if (!_lineHasContent)
            {
                WriteIndent(_pendingIndent);
                if (_pendingAlign > 0)
                {
                    _sb.Append(' ', _pendingAlign);
                    _col += _pendingAlign;
                }
                _lineHasContent = true;
                _blankEmitted = false;
            }
            if (tokenIndex >= 0 && !TokenOffsets.ContainsKey(tokenIndex)) TokenOffsets[tokenIndex] = _sb.Length;
            int start = _sb.Length;
            _sb.Append(text);
            _protectedLength = _sb.Length;
            int nl = text.LastIndexOf('\n');
            _col = nl >= 0 ? text.Length - nl - 1 : _col + text.Length;
            return start;
        }

        private void WriteIndent(int columns)
        {
            if (columns <= 0) { _col = 0; return; }
            if (_text.UseTabs && _text.TabSize > 0)
            {
                _sb.Append('\t', columns / _text.TabSize);
                _sb.Append(' ', columns % _text.TabSize);
            }
            else
            {
                _sb.Append(' ', columns);
            }
            _col = columns;
        }

        private void Space()
        {
            if (!_lineHasContent) return;
            if (_sb.Length > 0 && _sb[_sb.Length - 1] == ' ') return;
            _sb.Append(' ');
            _col++;
        }

        private void NewLine(BreakLevel level, int indent, int align)
        {
            if (_sb.Length == 0)
            {
                _pendingIndent = indent;
                _pendingAlign = align;
                return;
            }
            if (_lineHasContent)
            {
                TrimTrailingSpaces();
                _sb.Append(_newline);
                _lineHasContent = false;
                _blankEmitted = false;
            }
            if (level == BreakLevel.Blank && !_blankEmitted)
            {
                _sb.Append(_newline);
                _blankEmitted = true;
            }
            _pendingIndent = indent;
            _pendingAlign = align;
            _col = 0;
        }

        private void TrimTrailingSpaces()
        {
            int n = _sb.Length;
            while (n > _protectedLength && (_sb[n - 1] == ' ' || _sb[n - 1] == '\t')) n--;
            _sb.Length = n;
        }
    }
}
