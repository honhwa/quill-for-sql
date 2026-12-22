using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Quill.Core.Analysis;

namespace Quill.Ssms.Features.Highlight
{
    /// <summary>
    /// Colored SQL in a scrolling preview (the tab list's, execution history's) that stays quick however long the SQL
    /// is. The text shows plain at once; its colors are worked out on a background thread and kept a while, so going
    /// back to it is instant. Only the lines in view, and a margin either side, get colored runs, again whenever the
    /// preview scrolls near the edge of them: WPF lays out every run, and all of a long procedure took a while. Each
    /// fill is built off screen and placed in one step (a run added to a shown TextBlock costs a pass over all of it).
    /// </summary>
    internal sealed class SqlPreview
    {
        /// <summary>Lines colored above and below the ones in view.</summary>
        private const int Margin = 60;

        /// <summary>How near the edge of the colored lines the view gets before more are colored.</summary>
        private const int Slack = 20;

        private const int CacheSize = 24;
        private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(10);
        private static readonly LinkedList<Cached> Cache = new LinkedList<Cached>();

        private readonly double _lineHeight;
        private readonly Action<Span> _place;
        private readonly Func<bool> _canRecolor;
        private readonly Dispatcher _ui;
        private readonly DispatcherTimer _timer;
        private SqlColors _colors;
        private string _text;
        private int[] _lineStarts = new int[0];
        private List<SqlSpan> _spans;
        private IList<KeyValuePair<int, int>> _marks;
        private Brush _markBackground;
        private Brush _markText;
        private bool _lineBreaks;
        private int _from;
        private int _to;
        private int _top;
        private int _visible = 40;

        /// <param name="scrollHost">The ScrollViewer, or the control that has one inside (a RichTextBox).</param>
        /// <param name="lineHeight">The height of a line of the preview's font.</param>
        /// <param name="place">Puts a filled Span in the preview, in place of what it showed.</param>
        /// <param name="canRecolor">False while recoloring would get in the way (text selected in it).</param>
        public SqlPreview(FrameworkElement scrollHost, double lineHeight, Action<Span> place, Func<bool> canRecolor = null)
        {
            _lineHeight = lineHeight > 0 ? lineHeight : 16;
            _place = place;
            _canRecolor = canRecolor ?? (() => true);
            _ui = scrollHost.Dispatcher;
            _timer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(80) };
            _timer.Tick += (s, e) =>
            {
                _timer.Stop();
                if (_spans != null && !Covered() && _canRecolor()) Fill();
            };
            scrollHost.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrolled), true);
        }

        /// <summary>
        /// Shows <paramref name="text"/> (\n line ends), its <paramref name="topLine"/> at the top of the view (the
        /// caller scrolls there). Colored at once when its colors are known, otherwise as soon as they are.
        /// </summary>
        public void Show(SqlColors colors, string text, int topLine, IList<KeyValuePair<int, int>> marks = null, Brush markBackground = null, Brush markText = null, bool lineBreaks = false)
        {
            _timer.Stop();
            _colors = colors;
            _text = text ?? "";
            _lineStarts = LineStarts(_text);
            _marks = marks;
            _markBackground = markBackground;
            _markText = markText;
            _lineBreaks = lineBreaks;
            _top = Math.Max(0, topLine);
            _spans = Recall(_text);
            Fill();
            if (_spans != null || _text.Length == 0) return;

            string shown = _text;
            Task.Run(() => SqlHighlighter.Spans(shown)).ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    QuillHost.LogOnce("sql-colors", "SQL preview colors: " + t.Exception?.GetBaseException().Message);
                    return;
                }
                Remember(shown, t.Result);
                // Below input: a pointer moving on to the next row wins, and this one is then not shown any more.
                _ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (!ReferenceEquals(_text, shown) || _spans != null) return;
                    _spans = t.Result;
                    if (_canRecolor()) Fill();
                }));
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// How wide a FlowDocument page in <paramref name="box"/> has to be for no line of <paramref name="text"/> to
        /// wrap (the preview scrolls sideways instead), <paramref name="padding"/> (the page's left and right) included.
        /// </summary>
        public static double PageWidth(string text, Control box, double padding)
        {
            int columns = 0, column = 0;
            foreach (char c in text ?? "")
            {
                if (c == '\n') column = 0;
                else if (c == '\t') column += 4 - column % 4;
                else if (c != '\r') column++;
                if (column > columns) columns = column;
            }
            var typeface = new Typeface(box.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var sample = new FormattedText("MMMMMMMMMM", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, box.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(box).PixelsPerDip);
            return Math.Max(200, columns * sample.WidthIncludingTrailingWhitespace / 10 + padding + 40);
        }

        /// <summary>The preview shows something else now (a message): nothing more is placed in it.</summary>
        public void Clear()
        {
            _timer.Stop();
            _text = null;
            _spans = null;
            _lineStarts = new int[0];
        }

        private void OnScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (e.ViewportHeight <= 0) return;
            _top = (int)(e.VerticalOffset / _lineHeight);
            _visible = (int)Math.Ceiling(e.ViewportHeight / _lineHeight) + 1;
            if (_spans != null && !Covered() && !_timer.IsEnabled) _timer.Start();
        }

        /// <summary>The lines in view, and some either side, are colored.</summary>
        private bool Covered()
        {
            int lines = _lineStarts.Length;
            return (_from == 0 || _top - Slack >= _from) && (_to >= lines || Math.Min(lines, _top + _visible + Slack) <= _to);
        }

        private void Fill()
        {
            if (_text == null) return;
            int lines = _lineStarts.Length;
            _from = Math.Max(0, Math.Min(lines, _top - Margin));
            _to = Math.Min(lines, _top + _visible + Margin);
            int colorFrom = _from >= lines ? _text.Length : _lineStarts[_from];
            int colorTo = _to >= lines ? _text.Length : _lineStarts[_to];
            var span = new Span();
            if (_spans != null) _colors.AddRuns(span.Inlines, _text, _spans, colorFrom, colorTo, _marks, _markBackground, _markText, _lineBreaks);
            else _colors.AddRuns(span.Inlines, _text, null, 0, 0, _marks, _markBackground, _markText, _lineBreaks);
            _place(span);
        }

        private static int[] LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') starts.Add(i + 1);
            return starts.ToArray();
        }

        // ---------------------------------------------------------------- colors worked out already

        private sealed class Cached
        {
            public string Text;
            public List<SqlSpan> Spans;
            public DateTime Utc;
        }

        private static List<SqlSpan> Recall(string text)
        {
            lock (Cache)
            {
                for (var node = Cache.First; node != null; node = node.Next)
                {
                    if (DateTime.UtcNow - node.Value.Utc > CacheTime) break;
                    if (!string.Equals(node.Value.Text, text, StringComparison.Ordinal)) continue;
                    Cache.Remove(node);
                    node.Value.Utc = DateTime.UtcNow;
                    Cache.AddFirst(node);
                    return node.Value.Spans;
                }
                return null;
            }
        }

        private static void Remember(string text, List<SqlSpan> spans)
        {
            lock (Cache)
            {
                Cache.AddFirst(new Cached { Text = text, Spans = spans, Utc = DateTime.UtcNow });
                while (Cache.Count > CacheSize || (Cache.Last != null && DateTime.UtcNow - Cache.Last.Value.Utc > CacheTime)) Cache.RemoveLast();
            }
        }
    }
}
