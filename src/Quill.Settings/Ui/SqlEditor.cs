using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Quill.Settings.Ui
{
    /// <summary>An AvalonEdit editor set up for T-SQL: ScriptDom token colors, theme colors, line highlights.</summary>
    internal static class SqlEditor
    {
        public static TextEditor Create(bool readOnly, string fontFamily, double fontSize)
        {
            var editor = new TextEditor
            {
                IsReadOnly = readOnly,
                ShowLineNumbers = true,
                FontFamily = new FontFamily(fontFamily),
                FontSize = fontSize,
                WordWrap = false,
                HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                Padding = new Thickness(6, 4, 0, 0),
            };
            editor.Options.EnableHyperlinks = false;
            editor.Options.EnableEmailHyperlinks = false;
            editor.Options.ConvertTabsToSpaces = false;
            editor.Options.HighlightCurrentLine = false;
            editor.Options.ShowTabs = false;
            var colorizer = new SqlColorizer();
            editor.TextArea.TextView.LineTransformers.Add(colorizer);
            editor.TextChanged += (s, e) => colorizer.Invalidate();
            var lines = new LineHighlighter();
            editor.TextArea.TextView.BackgroundRenderers.Add(lines);
            editor.Tag = lines;
            ApplyTheme(editor);
            Theme.Changed += () => ApplyTheme(editor);
            return editor;
        }

        public static LineHighlighter Highlights(TextEditor editor) => (LineHighlighter)editor.Tag;

        private static void ApplyTheme(TextEditor editor)
        {
            editor.Background = Theme.Brush("Bg.Editor");
            editor.Foreground = Theme.Brush("Syn.Text");
            editor.LineNumbersForeground = Theme.Brush("Editor.LineNumber");
            editor.TextArea.SelectionBrush = Theme.Brush("Editor.Selection");
            editor.TextArea.SelectionForeground = null;
            editor.TextArea.SelectionBorder = null;
            editor.TextArea.Caret.CaretBrush = Theme.Brush("Fg.Default");
            editor.TextArea.TextView.Redraw();
        }

        /// <summary>Puts new text in, keeping the scroll position (the preview changes in place as options change).</summary>
        public static void SetTextKeepingScroll(TextEditor editor, string text)
        {
            if (editor.Document.Text == text) return;
            double v = editor.VerticalOffset, h = editor.HorizontalOffset;
            editor.Document.Text = text;
            editor.ScrollToVerticalOffset(v);
            editor.ScrollToHorizontalOffset(h);
        }

        /// <summary>Scrolls a 0-based line into view when it is not already, with some lines of context above it.</summary>
        public static void Reveal(TextEditor editor, int line)
        {
            if (line < 0 || line >= editor.Document.LineCount) return;
            var view = editor.TextArea.TextView;
            double lineHeight = view.DefaultLineHeight;
            double top = line * lineHeight;
            double viewTop = editor.VerticalOffset;
            double viewHeight = editor.ViewportHeight > 0 ? editor.ViewportHeight : editor.ActualHeight;
            if (top >= viewTop && top + lineHeight <= viewTop + viewHeight) return;
            editor.ScrollToVerticalOffset(Math.Max(0, top - 3 * lineHeight));
        }
    }

    /// <summary>Colors T-SQL by ScriptDom's tokens: keywords, strings, numbers, comments, variables, types and functions.</summary>
    internal sealed class SqlColorizer : DocumentColorizingTransformer
    {
        private static readonly HashSet<string> Types = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bigint", "int", "smallint", "tinyint", "bit", "decimal", "numeric", "money", "smallmoney", "float", "real",
            "date", "datetime", "datetime2", "datetimeoffset", "smalldatetime", "time", "char", "varchar", "nchar",
            "nvarchar", "text", "ntext", "binary", "varbinary", "image", "uniqueidentifier", "xml", "sql_variant",
            "rowversion", "hierarchyid", "geography", "geometry", "sysname", "cursor",
        };

        private static readonly HashSet<string> Functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "getdate", "getutcdate", "sysdatetime", "dateadd", "datediff", "datepart", "datename", "eomonth", "isnull",
            "coalesce", "nullif", "cast", "convert", "try_cast", "try_convert", "count", "sum", "min", "max", "avg",
            "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "iif", "choose", "len", "datalength", "left",
            "right", "substring", "replace", "ltrim", "rtrim", "trim", "upper", "lower", "concat", "string_agg",
            "format", "abs", "round", "floor", "ceiling", "newid", "scope_identity", "error_message", "error_number",
            "suser_sname", "object_id", "db_name", "exists", "string_split", "json_value", "openjson",
        };

        private static readonly HashSet<string> SoftKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "returns", "output", "nocount", "try", "catch", "rows", "only", "offset", "fetch", "next", "partition", "over",
            "local", "fast_forward", "schemabinding", "recompile", "owner", "matched", "target", "source", "action",
            "maxdop", "page", "data_compression", "json", "path", "after", "instead", "inserted", "deleted", "holdlock",
        };

        private readonly List<(int Start, int End, string Brush)> _spans = new List<(int, int, string)>();
        private string _text;

        public void Invalidate() => _text = null;

        protected override void ColorizeLine(DocumentLine line)
        {
            var doc = CurrentContext.Document;
            if (_text == null) Tokenize(doc.Text);
            int lineStart = line.Offset, lineEnd = line.EndOffset;
            int i = FirstAtOrAfter(lineStart);
            for (; i < _spans.Count && _spans[i].Start < lineEnd; i++)
            {
                var s = _spans[i];
                int start = Math.Max(s.Start, lineStart), end = Math.Min(s.End, lineEnd);
                if (end <= start) continue;
                var brush = Theme.Brush(s.Brush);
                ChangeLinePart(start, end, el => el.TextRunProperties.SetForegroundBrush(brush));
            }
        }

        private int FirstAtOrAfter(int offset)
        {
            // Tokens that start before the line can still cover it (a block comment): step back from the search hit.
            int lo = 0, hi = _spans.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_spans[mid].End <= offset) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        private void Tokenize(string text)
        {
            _text = text;
            _spans.Clear();
            IList<TSqlParserToken> tokens;
            try
            {
                tokens = new TSql170Parser(true).GetTokenStream(new StringReader(text), out _);
            }
            catch (Exception)
            {
                return;
            }
            if (tokens == null) return;
            foreach (var t in tokens)
            {
                if (t.Offset < 0 || string.IsNullOrEmpty(t.Text)) continue;
                string brush = Classify(t);
                if (brush != null) _spans.Add((t.Offset, Math.Min(text.Length, t.Offset + t.Text.Length), brush));
            }
        }

        private static string Classify(TSqlParserToken t)
        {
            switch (t.TokenType)
            {
                case TSqlTokenType.SingleLineComment:
                case TSqlTokenType.MultilineComment:
                    return "Syn.Comment";
                case TSqlTokenType.AsciiStringLiteral:
                case TSqlTokenType.UnicodeStringLiteral:
                case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                    return "Syn.String";
                case TSqlTokenType.Integer:
                case TSqlTokenType.Numeric:
                case TSqlTokenType.Real:
                case TSqlTokenType.Money:
                case TSqlTokenType.HexLiteral:
                    return "Syn.Number";
                case TSqlTokenType.Variable:
                    return "Syn.Variable";
                case TSqlTokenType.Identifier:
                    if (Types.Contains(t.Text)) return "Syn.Type";
                    if (Functions.Contains(t.Text)) return "Syn.Function";
                    if (SoftKeywords.Contains(t.Text)) return "Syn.Keyword";
                    return null;
                case TSqlTokenType.QuotedIdentifier:
                case TSqlTokenType.WhiteSpace:
                    return null;
            }
            foreach (char c in t.Text)
                if (!char.IsLetter(c) && c != '_') return null;
            return "Syn.Keyword";
        }
    }

    /// <summary>
    /// Line backgrounds: lines the last change touched (blue, with a bar at the left) and lines the selected option
    /// affects (amber).
    /// </summary>
    internal sealed class LineHighlighter : IBackgroundRenderer
    {
        private HashSet<int> _changed = new HashSet<int>();
        private HashSet<int> _impact = new HashSet<int>();

        public KnownLayer Layer => KnownLayer.Background;

        public TextView View { get; set; }

        public void Set(HashSet<int> changed, HashSet<int> impact, TextView view)
        {
            if (changed != null) _changed = changed;
            if (impact != null) _impact = impact;
            view.InvalidateLayer(Layer);
        }

        public int ChangedCount => _changed.Count;
        public int ImpactCount => _impact.Count;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (_changed.Count == 0 && _impact.Count == 0) return;
            var changed = Theme.Brush("Line.Changed");
            var changedBar = Theme.Brush("Line.ChangedBar");
            var impact = Theme.Brush("Line.Impact");
            var impactBar = Theme.Brush("Line.ImpactBar");
            double width = textView.ActualWidth;
            foreach (var visual in textView.VisualLines)
            {
                int line = visual.FirstDocumentLine.LineNumber - 1;
                bool isChanged = _changed.Contains(line), isImpact = _impact.Contains(line);
                if (!isChanged && !isImpact) continue;
                double y = visual.VisualTop - textView.VerticalOffset;
                var rect = new Rect(0, y, width, visual.Height);
                drawingContext.DrawRectangle(isChanged ? changed : impact, null, rect);
                drawingContext.DrawRectangle(isChanged ? changedBar : impactBar, null, new Rect(0, y, 3, visual.Height));
            }
        }
    }
}
