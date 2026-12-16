using System;
using System.Collections.Generic;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Quill.Core.Analysis;

namespace Quill.Ssms.Features.Highlight
{
    /// <summary>
    /// The colors a query editor really shows, learned from one: the formatting it drew on its visible lines (as
    /// drawn, whatever colored it: SSMS's T-SQL service, the theme, another extension), matched to Quill's own
    /// tokens. Keywords are kept word by word, since an editor can color SELECT and FROM apart from AS and WHERE;
    /// strings, numbers, comments and variables by kind. Words seen in one window stay as others are read.
    /// <see cref="SqlColors"/> uses them for previews on a like background.
    /// </summary>
    internal static class EditorPalette
    {
        private const int MaxChars = 20000;
        private static readonly TimeSpan Every = TimeSpan.FromSeconds(20);

        private static DateTime _learnedUtc;
        private static Dictionary<string, Color> _words = new Dictionary<string, Color>(StringComparer.Ordinal);
        private static Dictionary<SqlTokenKind, Color> _kinds = new Dictionary<SqlTokenKind, Color>();

        /// <summary>The background of the editor the colors came from; null until learned.</summary>
        public static Color? Background { get; private set; }
        /// <summary>Upper-cased keyword, operator, function and type words, with the editor's color for each.</summary>
        public static IReadOnlyDictionary<string, Color> Words => _words;
        public static IReadOnlyDictionary<SqlTokenKind, Color> Kinds => _kinds;

        /// <summary>Learns from the active query editor, at most every few seconds (UI thread).</summary>
        public static void Refresh() => Refresh(QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView);

        /// <summary>Learns from <paramref name="view"/> (one being typed in), at most every few seconds (UI thread).</summary>
        public static void Refresh(IWpfTextView view)
        {
            if (view == null || view.IsClosed || DateTime.UtcNow - _learnedUtc < Every) return;
            try
            {
                if (Learn(view)) _learnedUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("editor-palette", "SQL preview colors: reading the editor's colors failed: " + ex.Message);
            }
        }

        /// <summary>False when the view has no lines on screen to read.</summary>
        private static bool Learn(IWpfTextView view)
        {
            if (view.InLayout || !view.VisualElement.IsVisible) return false;
            var lines = view.TextViewLines;
            if (lines == null || !lines.IsValid || lines.Count == 0) return false;
            var formatted = lines.FormattedSpan;
            if (formatted.Length == 0) return false;
            if (formatted.Length > MaxChars) formatted = new SnapshotSpan(formatted.Start, MaxChars);
            string text = formatted.GetText();
            var words = new Dictionary<string, Color>(StringComparer.Ordinal);
            var kinds = new Dictionary<SqlTokenKind, Color>();
            foreach (var token in SqlHighlighter.Spans(text))
            {
                if (token.Length <= 0) continue;
                var point = formatted.Start + token.Start;
                if (!(lines.GetTextViewLineContainingBufferPosition(point) is IWpfTextViewLine line)) continue;
                var props = line.GetCharacterFormatting(point);
                if (!(props?.ForegroundBrush is SolidColorBrush brush)) continue;
                switch (token.Kind)
                {
                    case SqlTokenKind.Keyword:
                    case SqlTokenKind.Operator:
                    case SqlTokenKind.Function:
                    case SqlTokenKind.Type:
                        words[text.Substring(token.Start, token.Length).ToUpperInvariant()] = brush.Color;
                        break;
                    case SqlTokenKind.String:
                    case SqlTokenKind.Number:
                    case SqlTokenKind.Comment:
                    case SqlTokenKind.Variable:
                        kinds[token.Kind] = brush.Color;
                        break;
                }
            }
            if (words.Count == 0 && kinds.Count == 0) return true;
            var background = ViewBackground(view);
            bool same = Background != null && SameShade(Background.Value, background);
            var allWords = same ? new Dictionary<string, Color>(_words, StringComparer.Ordinal) : new Dictionary<string, Color>(StringComparer.Ordinal);
            foreach (var w in words) allWords[w.Key] = w.Value;
            var allKinds = same ? new Dictionary<SqlTokenKind, Color>(_kinds) : new Dictionary<SqlTokenKind, Color>();
            foreach (var k in kinds) allKinds[k.Key] = k.Value;
            _words = allWords;
            _kinds = allKinds;
            Background = background;
            return true;
        }

        private static Color ViewBackground(IWpfTextView view) =>
            view.Background is SolidColorBrush b && b.Color.A > 0 ? b.Color : Colors.White;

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
