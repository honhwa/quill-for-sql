using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Quill.Core.Analysis;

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

    /// <summary>Colors T-SQL by its tokens (<see cref="SqlHighlighter"/>): keywords, strings, numbers, comments, variables, types and functions.</summary>
    internal sealed class SqlColorizer : DocumentColorizingTransformer
    {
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
            foreach (var span in SqlHighlighter.Spans(text))
            {
                string brush = BrushOf(span.Kind);
                if (brush != null) _spans.Add((span.Start, span.End, brush));
            }
        }

        private static string BrushOf(SqlTokenKind kind)
        {
            switch (kind)
            {
                case SqlTokenKind.Keyword:
                case SqlTokenKind.Operator: return "Syn.Keyword";
                case SqlTokenKind.String: return "Syn.String";
                case SqlTokenKind.Number: return "Syn.Number";
                case SqlTokenKind.Comment: return "Syn.Comment";
                case SqlTokenKind.Variable: return "Syn.Variable";
                case SqlTokenKind.Function: return "Syn.Function";
                case SqlTokenKind.Type: return "Syn.Type";
                default: return null;
            }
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
