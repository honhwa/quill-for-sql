using System;
using System.Collections.Generic;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Core.Analysis;

namespace Quill.Ssms.Features.Highlight
{
    /// <summary>
    /// Colors for the SQL in Quill's previews (the tab list, execution history, warnings, snippet bodies). They are
    /// the editor's own Fonts and Colors (Keyword, SQL String, SQL Operator, SQL System Function...) when those were
    /// made for a background like the preview's; otherwise, or for a color that would not read on it, SSMS's
    /// defaults for a light or dark background.
    /// </summary>
    internal sealed class SqlColors
    {
        /// <summary>
        /// <see cref="AddRuns(InlineCollection, string, IList{KeyValuePair{int, int}}, Brush, Brush, bool)"/> shows text past
        /// this many characters plain: WPF lays out every colored run. Long SQL goes in a <see cref="SqlPreview"/>, which
        /// colors only what is in view.
        /// </summary>
        public const int MaxColoredChars = 5000;

        private static readonly Guid TextEditorCategory = new Guid("A27B4E24-A735-4D1D-B8E7-9716E1E3D8E0");

        private static readonly string[] ItemNames =
        {
            "Keyword", "SQL Operator", "SQL Operator", "SQL String", "Number", "Comment", null, "SQL System Function", "Keyword",
        };

        private static readonly string[] DarkDefaults =
        {
            "#569CD6", "#9B9B9B", "#9B9B9B", "#D69D85", "#B5CEA8", "#57A64A", null, "#DA70D6", "#569CD6",
        };

        private static readonly string[] LightDefaults =
        {
            "#0000FF", "#808080", "#808080", "#FF0000", null, "#008000", null, "#FF00FF", "#0000FF",
        };

        private static Dictionary<string, Color> _stored;
        private static Color? _storedBackground;
        private static Color? _storedText;
        private static DateTime _readUtc;

        private readonly Brush[] _brushes;

        private SqlColors(Brush[] brushes, Brush text)
        {
            _brushes = brushes;
            Text = text;
        }

        /// <summary>The editor's plain text color, when it suits the background; null to keep the caller's.</summary>
        public Brush Text { get; }

        /// <summary>The color for a kind of token; null for plain text.</summary>
        public Brush BrushOf(SqlTokenKind kind)
        {
            int i = (int)kind;
            return i >= 0 && i < _brushes.Length ? _brushes[i] : null;
        }

        /// <summary>Colors for SQL shown on <paramref name="background"/>. Call on the UI thread.</summary>
        public static SqlColors For(Color background)
        {
            ReadStored();
            bool dark = Luminance(background) < 0.25;
            // The editor's colors only when they were picked for the same kind of background.
            bool useStored = _storedBackground.HasValue && (Luminance(_storedBackground.Value) < 0.25) == dark;
            var defaults = dark ? DarkDefaults : LightDefaults;
            var brushes = new Brush[ItemNames.Length];
            for (int i = 0; i < ItemNames.Length; i++)
            {
                Color? color = null;
                if (useStored && ItemNames[i] != null && _stored.TryGetValue(ItemNames[i], out var c) && Contrast(c, background) >= 2.2) color = c;
                if (color == null && defaults[i] != null) color = (Color)ColorConverter.ConvertFromString(defaults[i]);
                if (color != null) brushes[i] = Freeze(new SolidColorBrush(color.Value));
            }
            Brush text = null;
            if (useStored && _storedText.HasValue && Contrast(_storedText.Value, background) >= 4) text = Freeze(new SolidColorBrush(_storedText.Value));
            return new SqlColors(brushes, text);
        }

        /// <summary>
        /// Adds <paramref name="text"/> to <paramref name="inlines"/> as colored runs. Stretches in
        /// <paramref name="marks"/> (start, length) also get <paramref name="markBackground"/>, and plain text in them
        /// <paramref name="markText"/>. With <paramref name="lineBreaks"/>, each \n becomes a LineBreak (a FlowDocument
        /// needs them; a TextBlock breaks lines at \n by itself).
        /// </summary>
        public void AddRuns(InlineCollection inlines, string text, IList<KeyValuePair<int, int>> marks = null, Brush markBackground = null, Brush markText = null, bool lineBreaks = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            List<SqlSpan> spans = null;
            try
            {
                spans = SqlHighlighter.Spans(text.Length > MaxColoredChars ? text.Substring(0, MaxColoredChars) : text);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("sql-colors", "SQL preview colors: " + ex.Message);
            }
            AddRuns(inlines, text, spans, 0, Math.Min(text.Length, MaxColoredChars), marks, markBackground, markText, lineBreaks);
        }

        /// <summary>
        /// As above with the colors worked out already: only <paramref name="colorFrom"/> to <paramref name="colorTo"/>
        /// is colored (the rest plain, a few long runs); the marks apply throughout. Add to inlines that are not on
        /// screen yet: each run added to a shown TextBlock or document costs WPF a pass over everything in it.
        /// </summary>
        public void AddRuns(InlineCollection inlines, string text, IList<SqlSpan> spans, int colorFrom, int colorTo,
            IList<KeyValuePair<int, int>> marks = null, Brush markBackground = null, Brush markText = null, bool lineBreaks = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            int n = text.Length;
            var fore = new Brush[n];
            if (spans != null)
            {
                foreach (var s in spans)
                {
                    if (s.End <= colorFrom || s.Start >= colorTo) continue;
                    var brush = BrushOf(s.Kind);
                    if (brush == null) continue;
                    for (int k = Math.Max(s.Start, colorFrom); k < s.End && k < colorTo && k < n; k++) fore[k] = brush;
                }
            }
            bool[] marked = null;
            if (marks != null && marks.Count > 0)
            {
                marked = new bool[n];
                foreach (var m in marks)
                    for (int k = Math.Max(0, m.Key); k < m.Key + m.Value && k < n; k++) marked[k] = true;
            }
            int at = 0;
            while (at < n)
            {
                bool mark = marked != null && marked[at];
                int end = at + 1;
                while (end < n && ReferenceEquals(fore[end], fore[at]) && (marked != null && marked[end]) == mark) end++;
                var piece = text.Substring(at, end - at);
                var lines = lineBreaks ? piece.Split('\n') : new[] { piece };
                for (int l = 0; l < lines.Length; l++)
                {
                    if (l > 0) inlines.Add(new LineBreak());
                    if (lines[l].Length == 0) continue;
                    var run = new Run(lines[l]);
                    if (fore[at] != null) run.Foreground = fore[at];
                    if (mark)
                    {
                        if (markBackground != null) run.Background = markBackground;
                        if (fore[at] == null && markText != null) run.Foreground = markText;
                    }
                    inlines.Add(run);
                }
                at = end;
            }
        }

        // ---------------------------------------------------------------- the editor's Fonts and Colors

        private static void ReadStored()
        {
            if (_stored != null && (DateTime.UtcNow - _readUtc).TotalSeconds < 30) return;
            _readUtc = DateTime.UtcNow;
            var stored = new Dictionary<string, Color>(StringComparer.Ordinal);
            Color? background = null, text = null;
            try
            {
                var storage = QuillHost.Services?.Get<IVsFontAndColorStorage>(typeof(SVsFontAndColorStorage));
                var category = TextEditorCategory;
                const uint flags = (uint)(__FCSTORAGEFLAGS.FCSF_READONLY | __FCSTORAGEFLAGS.FCSF_LOADDEFAULTS | __FCSTORAGEFLAGS.FCSF_NOAUTOCOLORS);
                if (storage != null && storage.OpenCategory(ref category, flags) == 0)
                {
                    try
                    {
                        var info = new ColorableItemInfo[1];
                        foreach (var name in ItemNames)
                        {
                            if (name == null || stored.ContainsKey(name)) continue;
                            if (storage.GetItem(name, info) == 0 && info[0].bForegroundValid != 0 && Raw(info[0].crForeground, out var c)) stored[name] = c;
                        }
                        if (storage.GetItem("Plain Text", info) == 0)
                        {
                            if (info[0].bBackgroundValid != 0 && Raw(info[0].crBackground, out var b)) background = b;
                            if (info[0].bForegroundValid != 0 && Raw(info[0].crForeground, out var f)) text = f;
                        }
                    }
                    finally
                    {
                        storage.CloseCategory();
                    }
                }
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("sql-colors-read", "SQL preview colors: the editor's Fonts and Colors are unavailable: " + ex.Message);
            }
            _stored = stored;
            _storedBackground = background;
            _storedText = text;
        }

        /// <summary>A plain COLORREF (0x00BBGGRR); system, indexed and automatic colors are left to the defaults.</summary>
        private static bool Raw(uint colorRef, out Color color)
        {
            color = default(Color);
            if ((colorRef & 0xFF000000) != 0) return false;
            color = Color.FromRgb((byte)(colorRef & 0xFF), (byte)((colorRef >> 8) & 0xFF), (byte)((colorRef >> 16) & 0xFF));
            return true;
        }

        private static double Luminance(Color c)
        {
            double Channel(byte v)
            {
                double s = v / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        private static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static Brush Freeze(SolidColorBrush b)
        {
            b.Freeze();
            return b;
        }
    }
}
