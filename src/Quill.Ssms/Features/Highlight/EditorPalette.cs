using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core.Analysis;

namespace Quill.Ssms.Features.Highlight
{
    /// <summary>
    /// The colors a query editor really shows, learned from one: its classifications (whatever colors them: SSMS's
    /// T-SQL service, a theme, another extension) through its format map, matched to Quill's own tokens. Keywords
    /// are kept word by word, since an editor can color SELECT and FROM apart from AS and WHERE; strings, numbers,
    /// comments and variables by kind. <see cref="SqlColors"/> uses them for previews on a like background.
    /// </summary>
    internal static class EditorPalette
    {
        private const int MaxChars = 12000;
        private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

        private static DateTime _learnedUtc;
        private static Dictionary<string, Color> _words = new Dictionary<string, Color>(StringComparer.Ordinal);
        private static Dictionary<SqlTokenKind, Color> _kinds = new Dictionary<SqlTokenKind, Color>();

        /// <summary>The background of the editor the colors came from; null until learned.</summary>
        public static Color? Background { get; private set; }
        /// <summary>Upper-cased keyword, operator, function and type words, with the editor's color for each.</summary>
        public static IReadOnlyDictionary<string, Color> Words => _words;
        public static IReadOnlyDictionary<SqlTokenKind, Color> Kinds => _kinds;

        /// <summary>Learns from the active query editor, at most every half minute (UI thread).</summary>
        public static void Refresh()
        {
            if (DateTime.UtcNow - _learnedUtc < Every) return;
            try
            {
                var view = QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView;
                if (view == null || view.IsClosed) return;
                _learnedUtc = DateTime.UtcNow;
                Learn(view);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("editor-palette", "SQL preview colors: reading the editor's colors failed: " + ex.Message);
            }
        }

        private static void Learn(IWpfTextView view)
        {
            var aggregators = QuillHost.ClassifierAggregator;
            var maps = QuillHost.ClassificationFormatMaps;
            if (aggregators == null || maps == null) return;
            var snapshot = view.TextSnapshot;
            if (snapshot.Length == 0) return;
            var span = new SnapshotSpan(snapshot, 0, Math.Min(snapshot.Length, MaxChars));
            string text = span.GetText();
            var map = maps.GetClassificationFormatMap(view);
            var classifier = aggregators.GetClassifier(view.TextBuffer);
            IList<ClassificationSpan> classified;
            try
            {
                classified = classifier.GetClassificationSpans(span);
            }
            finally
            {
                (classifier as IDisposable)?.Dispose();
            }
            if (classified == null || classified.Count == 0) return;

            var order = map.CurrentPriorityOrder;
            var words = new Dictionary<string, Color>(StringComparer.Ordinal);
            var kinds = new Dictionary<SqlTokenKind, Color>();
            var byStart = classified.OrderBy(c => c.Span.Start.Position).ToList();
            int from = 0;
            foreach (var token in SqlHighlighter.Spans(text))
            {
                // The classification that wins on this token (the latest in the format map's priority order).
                while (from < byStart.Count && byStart[from].Span.End.Position <= token.Start) from++;
                Color? color = null;
                int best = -1;
                for (int k = from; k < byStart.Count && byStart[k].Span.Start.Position <= token.Start; k++)
                {
                    var c = byStart[k];
                    if (c.Span.End.Position < token.Start + token.Length) continue;
                    var props = map.GetTextProperties(c.ClassificationType);
                    if (props.ForegroundBrushEmpty || !(props.ForegroundBrush is SolidColorBrush brush)) continue;
                    int rank = order.IndexOf(c.ClassificationType);
                    if (rank < best) continue;
                    best = rank;
                    color = brush.Color;
                }
                if (color == null) continue;
                switch (token.Kind)
                {
                    case SqlTokenKind.Keyword:
                    case SqlTokenKind.Operator:
                    case SqlTokenKind.Function:
                    case SqlTokenKind.Type:
                        words[text.Substring(token.Start, token.Length).ToUpperInvariant()] = color.Value;
                        break;
                    case SqlTokenKind.String:
                    case SqlTokenKind.Number:
                    case SqlTokenKind.Comment:
                    case SqlTokenKind.Variable:
                        kinds[token.Kind] = color.Value;
                        break;
                }
            }
            if (words.Count == 0 && kinds.Count == 0) return;
            // Words learned before stay unless this editor colored them too (another window may have had more SQL).
            var known = Background != null && SameShade(Background.Value, ViewBackground(view)) ? new Dictionary<string, Color>(_words, StringComparer.Ordinal) : new Dictionary<string, Color>(StringComparer.Ordinal);
            foreach (var w in words) known[w.Key] = w.Value;
            _words = known;
            _kinds = kinds;
            Background = ViewBackground(view);
        }

        private static Color ViewBackground(IWpfTextView view) =>
            (view.Background as SolidColorBrush)?.Color ?? Colors.White;

        private static bool SameShade(Color a, Color b) => (Luminance(a) < 0.25) == (Luminance(b) < 0.25);

        internal static double Luminance(Color c)
        {
            double Channel(byte v)
            {
                double s = v / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }
    }
}
