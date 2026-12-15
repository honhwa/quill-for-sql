using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Completion;

/// <summary>
/// Draws each frame as an SSMS-like dark query window (an illustration, not a screenshot): tab strip, editor with
/// T-SQL colors from ScriptDom's tokens, the completion list, SSMS's "Press Tab" hint and a caption bar with the
/// keys pressed. 960x540, rendered at 2x.
/// </summary>
static class Renderer
{
    const double W = 960, H = 540, Scale = 2;
    const double TabH = 36, BarH = 50, Gutter = 48, TextLeft = 60, TopPad = 10;
    const double FontSize = 14, LineH = 19;

    static readonly Typeface Mono = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface Ui = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface UiSemi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface UiBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    static Brush B(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }

    static readonly Brush EditorBg = B("#1E1E1E"), StripBg = B("#2B2B2B"), BarBg = B("#171717"), Border = B("#3A3A3A");
    static readonly Brush Plain = B("#DCDCDC"), Keyword = B("#569CD6"), Str = B("#D69D85"), Comment = B("#57A64A"),
        Number = B("#B5CEA8"), Func = B("#DCDCAA"), Op = B("#B4B4B4"), LineNo = B("#2B91AF"), Dim = B("#8B8B8B"), White = B("#F1F1F1");
    static readonly Brush EnvGreen = B("#32CD32"), PopBg = B("#252526"), PopBorder = B("#454545"), PopSel = B("#04395E"), PopSelBorder = B("#0E639C");
    static readonly Brush HintBg = B("#424245"), HintBorder = B("#5A5A5E"), ChipBg = B("#2D2D30"), ChipBorder = B("#4A4A4F"), ChipHot = B("#3794FF"), CurLine = B("#262626");
    // Quill for SSMS's occurrence highlight and rename hint colors (dark theme)
    static readonly Brush Occurrence = B("#607F9FBF"), RenameDim = B("#B4B4B4"), RenameText = B("#F1F1F1");
    static readonly Typeface UiName = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    static readonly HashSet<string> Functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    { "COUNT", "SUM", "AVG", "MIN", "MAX", "GETDATE", "DATEADD", "DATEDIFF", "ISNULL", "COALESCE", "CAST", "CONVERT", "LEN", "UPPER", "LOWER" };
    static readonly HashSet<string> SoftKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    { "NOCOUNT", "INT", "DATE", "BIT", "VARCHAR", "NVARCHAR", "DECIMAL", "DATETIME2", "TINYINT", "MONEY", "BIGINT" };

    static BitmapSource Logo;
    static double CharW;

    public static int Run(List<Frame> frames, string outDir)
    {
        Directory.CreateDirectory(outDir);
        foreach (var f in Directory.GetFiles(outDir, "*.png")) File.Delete(f);
        Logo = new BitmapImage(new Uri(Path.Combine(RepoRoot(), "src", "Quill.Setup", "QuillLogo.png")));
        CharW = Text("0", Mono, FontSize, Plain).WidthIncludingTrailingWhitespace;

        var list = new StringBuilder();
        for (int i = 0; i < frames.Count; i++)
        {
            string name = $"f{i:0000}.png";
            Save(Draw(frames[i], frames), Path.Combine(outDir, name));
            list.Append("file '").Append(name).Append("'\nduration ").Append(frames[i].Seconds.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
        }
        // ffmpeg ignores the last entry's duration, and a GIF repeats the one before it: end on a short copy.
        string lastName = $"f{frames.Count - 1:0000}.png";
        list.Append("file '").Append(lastName).Append("'\nduration 0.04\nfile '").Append(lastName).Append("'\n");
        File.WriteAllText(Path.Combine(outDir, "frames.txt"), list.ToString());
        Console.WriteLine(frames.Count + " frames to " + outDir + ", " + frames.Sum(f => f.Seconds).ToString("0.0", CultureInfo.InvariantCulture) + "s");
        return 0;
    }

    internal static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Quill.slnx"))) return d.FullName;
        throw new InvalidOperationException("Quill.slnx not found above " + AppContext.BaseDirectory);
    }

    static FormattedText Text(string s, Typeface face, double size, Brush brush) =>
        new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, Scale);

    static void Save(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var s = File.Create(path)) enc.Save(s);
    }

    static (int line, int col) LineCol(string text, int offset)
    {
        int line = 0, col = 0;
        for (int i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n') { line++; col = 0; }
            else if (text[i] != '\r') col++;
        }
        return (line, col);
    }

    static RenderTargetBitmap Draw(Frame f, List<Frame> all)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRectangle(EditorBg, null, new Rect(0, 0, W, H));
            if (f.Ended)
            {
                DrawDesktop(dc);
            }
            else
            {
                if (f.Tabs != null) DrawTabs(dc, f); else DrawStrip(dc);
                if (f.Tabs != null && f.ActiveTab < 0) DrawEmptyWell(dc);
                else DrawEditor(dc, f);
                if (f.Toast != null) DrawWindow(dc, f.Toast, f.ToastRect, null);
                if (f.Overlay != null) DrawWindow(dc, f.Overlay, f.OverlayRect, f.OverlayTitle);
            }
            if (f.Pointer != null && f.Ring >= 0) DrawRing(dc, f.Pointer.Value, f.Ring);
            if (f.Pointer != null) DrawPointer(dc, f.Pointer.Value);
            DrawBar(dc, f, all);
        }
        var bmp = new RenderTargetBitmap((int)(W * Scale), (int)(H * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bmp.Render(v);
        bmp.Freeze();
        return bmp;
    }

    static void DrawStrip(DrawingContext dc)
    {
        dc.DrawRectangle(StripBg, null, new Rect(0, 0, W, TabH));
        var title = Text("Query 1", UiSemi, 12.5, White);
        double tw = title.Width + 52;
        var tab = new Rect(10, 7, tw, TabH - 7);
        dc.DrawRectangle(EditorBg, null, tab);
        dc.DrawRectangle(EnvGreen, null, new Rect(tab.X, tab.Y, tab.Width, 2.5));
        dc.DrawText(title, new Point(tab.X + 14, tab.Y + 7));
        var x = Text("×", Ui, 13, Dim);
        dc.DrawText(x, new Point(tab.Right - 20, tab.Y + 5));
        var where = Text("localhost  ·  Shop  ·  Development", Ui, 12, Dim);
        dc.DrawEllipse(EnvGreen, null, new Point(W - where.Width - 26, TabH / 2 + 1), 4, 4);
        dc.DrawText(where, new Point(W - where.Width - 14, TabH / 2 - where.Height / 2 + 1));
    }

    /// <summary>The query tabs, each with its environment's color as Quill for SSMS paints it (a tint and a stripe).</summary>
    static void DrawTabs(DrawingContext dc, Frame f)
    {
        dc.DrawRectangle(StripBg, null, new Rect(0, 0, W, TabH));
        double x = 10;
        for (int i = 0; i < f.Tabs.Count; i++)
        {
            var t = f.Tabs[i];
            bool active = i == f.ActiveTab;
            var title = Text(t.Name, active ? UiSemi : Ui, 12.5, active ? White : Dim);
            double tw = title.Width + 44;
            var tab = new Rect(x, 7, tw, TabH - 7);
            dc.DrawRectangle(active ? EditorBg : B("#2D2D30"), null, tab);
            var color = string.IsNullOrEmpty(t.Color) ? null : Quill.Ssms.Features.Chrome.ChromeGuard.ParseColor(t.Color);
            if (color != null)
            {
                var c = color.Value;
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x55, c.R, c.G, c.B)), null, tab);
                dc.DrawRectangle(new SolidColorBrush(c), null, new Rect(tab.X, tab.Y, tab.Width, 3));
            }
            dc.DrawText(title, new Point(tab.X + 12, tab.Y + 7));
            if (active)
            {
                var close = CloseRect(tab);
                bool hot = f.Pointer != null && close.Contains(f.Pointer.Value);
                if (hot) dc.DrawRoundedRectangle(B("#4A4A4F"), null, close, 3, 3);
                dc.DrawText(Text("×", Ui, 13, hot ? White : Dim), new Point(tab.Right - 19, tab.Y + 5));
            }
            x = tab.Right + 2;
        }
        if (f.ActiveTab < 0 || f.ActiveTab >= f.Tabs.Count) return;
        var a = f.Tabs[f.ActiveTab];
        if (string.IsNullOrEmpty(a.Server)) return;
        var where = Text(a.Server + "  ·  " + a.Database + (string.IsNullOrEmpty(a.Environment) ? "" : "  ·  " + a.Environment), Ui, 12, Dim);
        if (x + where.Width + 40 > W) return;
        var dot = string.IsNullOrEmpty(a.Color) ? null : Quill.Ssms.Features.Chrome.ChromeGuard.ParseColor(a.Color);
        if (dot != null) dc.DrawEllipse(new SolidColorBrush(dot.Value), null, new Point(W - where.Width - 26, TabH / 2 + 1), 4, 4);
        dc.DrawText(where, new Point(W - where.Width - 14, TabH / 2 - where.Height / 2 + 1));
    }

    /// <summary>The close button (×) on a tab, as DrawTabs draws it.</summary>
    static Rect CloseRect(Rect tab) => new Rect(tab.Right - 23, tab.Y + 6, 16, 16);

    /// <summary>The middle of the active tab's close button, for the pointer to click.</summary>
    public static Point CloseButton(List<DemoTab> tabs, int active)
    {
        double x = 10;
        for (int i = 0; i < tabs.Count; i++)
        {
            var title = Text(tabs[i].Name, i == active ? UiSemi : Ui, 12.5, White);
            var tab = new Rect(x, 7, title.Width + 44, TabH - 7);
            if (i == active)
            {
                var close = CloseRect(tab);
                return new Point(close.X + close.Width / 2, close.Y + close.Height / 2);
            }
            x = tab.Right + 2;
        }
        throw new ArgumentOutOfRangeException(nameof(active));
    }

    /// <summary>SSMS with no query window open.</summary>
    static void DrawEmptyWell(DrawingContext dc)
    {
        dc.DrawRectangle(B("#252526"), null, new Rect(0, TabH, W, H - TabH - BarH));
    }

    /// <summary>SSMS is not running: a plain desktop.</summary>
    static void DrawDesktop(DrawingContext dc)
    {
        var g = new LinearGradientBrush(Color.FromRgb(0x0E, 0x22, 0x38), Color.FromRgb(0x1B, 0x3B, 0x5A), 45);
        dc.DrawRectangle(g, null, new Rect(0, 0, W, H - BarH));
        var t = Text("SSMS is not running", Ui, 15, B("#8FA6BF"));
        dc.DrawText(t, new Point(W / 2 - t.Width / 2, (H - BarH) / 2 - t.Height / 2));
    }

    /// <summary>One of Quill's windows, rendered from its own code, with a shadow and (for normal chrome) a title bar.</summary>
    static void DrawWindow(DrawingContext dc, BitmapSource image, Rect r, string title)
    {
        var outer = title == null ? r : new Rect(r.X, r.Y - 30, r.Width, r.Height + 30);
        for (int i = 1; i <= 6; i++)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(26 - i * 3), 0, 0, 0)), null, new Rect(outer.X - i + 2, outer.Y - i + 5, outer.Width + 2 * i, outer.Height + 2 * i));
        if (title != null)
        {
            var bar = new Rect(outer.X, outer.Y, outer.Width, 30);
            dc.DrawRectangle(B("#F3F3F3"), null, bar);
            var t = Text(title, Ui, 12, B("#1A1A1A"));
            dc.DrawText(t, new Point(bar.X + 12, bar.Y + 15 - t.Height / 2));
            var close = Text("✕", Ui, 11, B("#1A1A1A"));
            dc.DrawText(close, new Point(bar.Right - 26, bar.Y + 15 - close.Height / 2));
            var min = new Rect(bar.Right - 120, bar.Y + 15, 10, 1);
            dc.DrawRectangle(B("#1A1A1A"), null, min);
            dc.DrawRectangle(null, new Pen(B("#1A1A1A"), 1), new Rect(bar.Right - 74, bar.Y + 10, 10, 10));
            dc.DrawRectangle(null, new Pen(B("#A0A0A0"), 1), outer);
        }
        dc.DrawImage(image, r);
    }

    /// <summary>A click: a ring spreading from the pointer's tip and fading, <paramref name="t"/> from 0 to 1.</summary>
    static void DrawRing(DrawingContext dc, Point p, double t)
    {
        double r = 5 + 17 * t;
        var fill = new SolidColorBrush(Color.FromArgb((byte)(110 * (1 - t)), 0xFF, 0xD5, 0x4F));
        var edge = new SolidColorBrush(Color.FromArgb((byte)(230 * (1 - t)), 0xFF, 0xC1, 0x07));
        dc.DrawEllipse(fill, new Pen(edge, 2), p, r, r);
    }

    /// <summary>The mouse pointer (an arrow), its tip at <paramref name="p"/>.</summary>
    static void DrawPointer(DrawingContext dc, Point p)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(p, true, true);
            c.PolyLineTo(new[]
            {
                new Point(p.X, p.Y + 17), new Point(p.X + 4.2, p.Y + 13.2), new Point(p.X + 7, p.Y + 19.5), new Point(p.X + 9.6, p.Y + 18.4),
                new Point(p.X + 6.9, p.Y + 12.2), new Point(p.X + 12.2, p.Y + 12.2),
            }, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.1), g);
    }

    static void DrawEditor(DrawingContext dc, Frame f)
    {
        string text = f.Text;
        var lines = text.Replace("\r", "").Split('\n');
        var (cl, cc) = LineCol(text, f.Caret);
        double top = TabH + TopPad;

        dc.DrawRectangle(CurLine, null, new Rect(Gutter + 2, top + cl * LineH, W - Gutter - 2, LineH));
        if (f.Highlights != null)
            foreach (var h in f.Highlights)
            {
                var (hl, hc) = LineCol(text, h.Start);
                dc.DrawRectangle(Occurrence, null, new Rect(TextLeft + hc * CharW, top + hl * LineH + 1, h.Length * CharW, LineH - 2));
            }

        // token colors over the whole text (offsets without \r)
        string flat = text.Replace("\r", "");
        var colors = new Brush[flat.Length];
        IList<ParseError> errors;
        var tokens = new TSql170Parser(true).GetTokenStream(new StringReader(flat), out errors);
        foreach (var t in tokens)
        {
            if (t.TokenType == TSqlTokenType.EndOfFile || t.Text == null) continue;
            var brush = Classify(t);
            for (int i = t.Offset; i < t.Offset + t.Text.Length && i < colors.Length; i++) colors[i] = brush;
        }

        int offset = 0;
        for (int l = 0; l < lines.Length; l++)
        {
            double y = top + l * LineH;
            var no = Text((l + 1).ToString(CultureInfo.InvariantCulture), Mono, 13, LineNo);
            dc.DrawText(no, new Point(Gutter - 8 - no.Width, y + 1.5));
            string s = lines[l];
            if (s.Length > 0)
            {
                var ft = Text(s, Mono, FontSize, Plain);
                for (int i = 0; i < s.Length; i++)
                    if (colors[offset + i] != null) ft.SetForegroundBrush(colors[offset + i], i, 1);
                dc.DrawText(ft, new Point(TextLeft, y + 1));
            }
            offset += s.Length + 1;
        }

        // caret (not while one of Quill's windows has the focus)
        double cx = TextLeft + cc * CharW, cy = top + cl * LineH;
        if (f.Overlay == null) dc.DrawRectangle(Plain, null, new Rect(cx - 0.5, cy + 1, 1.6, LineH - 2));

        if (f.Hint != ExpansionKind.None) DrawHint(dc, f, cx, cy);
        if (f.Rename != null) DrawRenameHint(dc, f, top);
        if (f.Popup != null) DrawPopup(dc, f, text, cy);
    }

    static Brush Classify(TSqlParserToken t)
    {
        switch (t.TokenType)
        {
            case TSqlTokenType.AsciiStringLiteral:
            case TSqlTokenType.UnicodeStringLiteral:
                return Str;
            case TSqlTokenType.Integer:
            case TSqlTokenType.Numeric:
            case TSqlTokenType.Real:
            case TSqlTokenType.Money:
                return Number;
            case TSqlTokenType.SingleLineComment:
            case TSqlTokenType.MultilineComment:
                return Comment;
            case TSqlTokenType.WhiteSpace:
                return null;
            case TSqlTokenType.Variable:
                return Plain;
            case TSqlTokenType.Identifier:
                if (Functions.Contains(t.Text)) return Func;
                if (SoftKeywords.Contains(t.Text)) return Keyword;
                return Plain;
            case TSqlTokenType.QuotedIdentifier:
                return Plain;
        }
        if (Regex.IsMatch(t.Text, "^[A-Za-z_]+$")) return Functions.Contains(t.Text) ? Func : Keyword;
        return Op;
    }

    static void DrawHint(DrawingContext dc, Frame f, double cx, double cy)
    {
        var a = Text("Press ", Ui, 11.5, White);
        var b = Text("Tab", UiBold, 11.5, White);
        var c = Text(f.Hint == ExpansionKind.Definition ? " to bring in the definition" : " to expand columns", Ui, 11.5, White);
        double w = a.WidthIncludingTrailingWhitespace + b.WidthIncludingTrailingWhitespace + c.Width + 10;
        var r = new Rect(cx + 2, cy + LineH + 1, w, a.Height + 3);
        dc.DrawRectangle(HintBg, new Pen(HintBorder, 1), r);
        double x = r.X + 5, y = r.Y + 1;
        dc.DrawText(a, new Point(x, y)); x += a.WidthIncludingTrailingWhitespace;
        dc.DrawText(b, new Point(x, y)); x += b.WidthIncludingTrailingWhitespace;
        dc.DrawText(c, new Point(x, y));
    }

    /// <summary>As AliasRenameHint draws it: right of the name, from just past the middle of its line.</summary>
    static void DrawRenameHint(DrawingContext dc, Frame f, double top)
    {
        var h = f.Rename;
        var parts = new List<FormattedText>();
        if (h.Error == null)
        {
            parts.Add(Text("Tab", UiBold, 11.5, RenameText));
            parts.Add(Text(": rename ", Ui, 11.5, RenameText));
            parts.Add(Text(h.Old, UiName, 11.5, RenameText));
            parts.Add(Text(" to ", Ui, 11.5, RenameText));
            parts.Add(Text(h.New, UiName, 11.5, RenameText));
            parts.Add(Text($" ({h.Count} {(h.Count == 1 ? "reference" : "references")})", Ui, 11.5, RenameDim));
        }
        else parts.Add(Text(h.Error, Ui, 11.5, RenameDim));
        double w = parts.Sum(p => p.WidthIncludingTrailingWhitespace);
        var (l, c) = LineCol(f.Text, h.End);
        var r = new Rect(TextLeft + c * CharW + 4, top + l * LineH + 1 + (LineH - 2) * 0.55, w + 10 + 2, parts[0].Height + 3 + 2);
        dc.DrawRectangle(B("#40000000"), null, new Rect(r.X + 2, r.Y + 3, r.Width, r.Height));
        dc.DrawRectangle(HintBg, new Pen(HintBorder, 1), r);
        double x = r.X + 6, y = r.Y + 1.5;
        foreach (var p in parts) { dc.DrawText(p, new Point(x, y)); x += p.WidthIncludingTrailingWhitespace; }
    }

    static (string letter, Brush color) Glyph(CompletionKind k)
    {
        switch (k)
        {
            case CompletionKind.Table: return ("T", B("#3DA5C4"));
            case CompletionKind.View: return ("V", B("#B180D7"));
            case CompletionKind.Procedure: return ("P", B("#D7A13C"));
            case CompletionKind.Snippet: return ("S", B("#E07A5F"));
            case CompletionKind.Keyword: return ("K", B("#4F8DD6"));
            case CompletionKind.Column: return ("C", B("#4EB37C"));
            default: return ("•", B("#7A7A7A"));
        }
    }

    static string Detail(CompletionItem i)
    {
        if (i.Kind == CompletionKind.Snippet) return (i.Description ?? "").Split('\n')[0].Trim();
        if (i.Kind == CompletionKind.Keyword) return "keyword";
        var d = (i.Description ?? "").Split('\n')[0];
        int p = d.IndexOf('(');
        if (i.Kind == CompletionKind.Procedure && p > 0) return d.Substring(p);
        if (i.Kind == CompletionKind.Table) return "table";
        if (i.Kind == CompletionKind.View) return "view";
        return d.Split(' ')[0];
    }

    static void DrawPopup(DrawingContext dc, Frame f, string text, double caretY)
    {
        var p = f.Popup;
        var (al, ac) = LineCol(text, p.Anchor);
        double x = TextLeft + ac * CharW - 24, y = caretY + LineH + 2;
        const double RowH = 22;
        var labels = p.Items.Select(i => Text(i.Label, Ui, 12.5, Plain)).ToList();
        var details = p.Items.Select(i => Text(Detail(i), Ui, 11.5, Dim)).ToList();
        double w = Math.Min(560, Math.Max(300, labels.Zip(details, (a, b) => a.Width + b.Width).Max() + 70));
        var box = new Rect(x, y, w, p.Items.Count * RowH + 4);
        dc.DrawRectangle(B("#40000000"), null, new Rect(box.X + 3, box.Y + 4, box.Width, box.Height));
        dc.DrawRectangle(PopBg, new Pen(PopBorder, 1), box);
        for (int i = 0; i < p.Items.Count; i++)
        {
            double ry = y + 2 + i * RowH;
            if (i == p.Selected) dc.DrawRectangle(PopSel, new Pen(PopSelBorder, 1), new Rect(x + 2, ry, w - 4, RowH));
            var (letter, color) = Glyph(p.Items[i].Kind);
            dc.DrawRoundedRectangle(color, null, new Rect(x + 8, ry + 4, 14, 14), 3, 3);
            var g = Text(letter, UiBold, 10, Brushes.White);
            dc.DrawText(g, new Point(x + 15 - g.Width / 2, ry + 11 - g.Height / 2));
            dc.DrawText(labels[i], new Point(x + 30, ry + RowH / 2 - labels[i].Height / 2));
            dc.DrawText(details[i], new Point(x + w - 10 - details[i].Width, ry + RowH / 2 - details[i].Height / 2));
        }
    }

    static void DrawBar(DrawingContext dc, Frame f, List<Frame> all)
    {
        double y = H - BarH;
        dc.DrawRectangle(BarBg, null, new Rect(0, y, W, BarH));
        dc.DrawRectangle(Border, null, new Rect(0, y, W, 1));
        dc.DrawImage(Logo, new Rect(16, y + 12, 26, 26));
        var cap = Text(f.Caption, UiSemi, 15.5, White);
        dc.DrawText(cap, new Point(54, y + BarH / 2 - cap.Height / 2));

        // scene dots
        int scenes = all.Max(a => a.Scene);
        if (f.Key == null)
        {
            for (int s = 1; s <= scenes; s++)
                dc.DrawEllipse(s == f.Scene ? White : B("#4A4A4A"), null, new Point(W - 20 - (scenes - s) * 14, y + BarH / 2), 3.5, 3.5);
            return;
        }
        // key chips, right-aligned
        var chords = f.Key.Split(new[] { ", " }, StringSplitOptions.None);
        double x = W - 16;
        for (int c = chords.Length - 1; c >= 0; c--)
        {
            var keys = chords[c].Split('+');
            for (int k = keys.Length - 1; k >= 0; k--)
            {
                var t = Text(keys[k], UiSemi, 13, White);
                double cw = Math.Max(30, t.Width + 18);
                var r = new Rect(x - cw, y + 11, cw, 28);
                dc.DrawRoundedRectangle(ChipBg, new Pen(ChipHot, 1.5), r, 5, 5);
                dc.DrawRectangle(B("#22FFFFFF"), null, new Rect(r.X + 3, r.Bottom - 4, r.Width - 6, 1.5));
                dc.DrawText(t, new Point(r.X + cw / 2 - t.Width / 2, r.Y + 14 - t.Height / 2));
                x -= cw;
                if (k > 0) { var plus = Text("+", Ui, 12, Dim); x -= 4; dc.DrawText(plus, new Point(x - plus.Width, y + 25 - plus.Height / 2)); x -= plus.Width + 4; }
            }
            if (c > 0) { var comma = Text(",", Ui, 13, Dim); x -= 6; dc.DrawText(comma, new Point(x - comma.Width, y + 25 - comma.Height / 2)); x -= comma.Width + 8; }
        }
    }
}
