using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Quill.Ssms.Features.ResultGrid
{
    /// <summary>
    /// The aggregates bar under the results grids (SQL Complete's summary panel): "MAX 55  MIN 2  AVG 24.56 ...",
    /// labels dimmed, values in the normal text color. One bar per results tab page, docked to its bottom so the
    /// grids keep the rest of the page. Right-click copies the text.
    /// </summary>
    internal sealed class SummaryBar : Control
    {
        private const int Gap = 18;
        private const int Inset = 6;
        private IReadOnlyList<KeyValuePair<string, string>> _parts = Array.Empty<KeyValuePair<string, string>>();
        private string _note = "";

        public SummaryBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Dock = DockStyle.Bottom;
            Name = "QuillSummaryBar";
            AccessibleName = "Quill selection summary";
            BackColor = SystemColors.Control;
            ForeColor = SystemColors.ControlText;
            var menu = new ContextMenuStrip();
            menu.Items.Add("Copy", null, (s, e) => CopyText());
            menu.Opening += (s, e) => ColorMenu(menu);
            ContextMenuStrip = menu;
            UpdateHeight();
        }

        /// <summary>The grid whose selection the bar shows, so a cleared grid can blank it.</summary>
        public Control Grid { get; set; }

        /// <summary>The bar's text as one line ("MAX 55     MIN 2 ..."), for copying and accessibility.</summary>
        public string PlainText =>
            string.Join(Quill.Core.Results.SummaryFormatter.Separator, _parts.Select(p => p.Key + " " + p.Value).Concat(_note.Length > 0 ? new[] { _note } : new string[0]));

        public void SetSummary(IReadOnlyList<KeyValuePair<string, string>> parts, string note)
        {
            _parts = parts ?? Array.Empty<KeyValuePair<string, string>>();
            _note = note ?? "";
            AccessibleDescription = PlainText;
            TakeTabColors(); // the theme may have changed since
            if (!Visible) Visible = true;
            Invalidate();
        }

        public void Clear() => SetSummary(null, null);

        /// <summary>The bar of a results tab page, if Quill added one.</summary>
        public static SummaryBar Find(Control page) => page?.Controls.OfType<SummaryBar>().FirstOrDefault();

        /// <summary>The bar of a results tab page, added (docked to the bottom) on first use.</summary>
        public static SummaryBar Ensure(Control page)
        {
            var bar = Find(page);
            if (bar != null) return bar;
            bar = new SummaryBar { Font = page.Font, Visible = false };
            page.Controls.Add(bar);
            // Last in z-order is docked first: the bar takes the bottom strip, then the grid panel (Dock = Fill) the rest.
            bar.SendToBack();
            return bar;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            UpdateHeight();
        }

        private void UpdateHeight() => Height = Font.Height + 8;

        // ---------------------------------------------------------------- colors

        private static bool IsDark(Color c) => c.GetBrightness() < 0.5f;

        private static Color Mix(Color a, Color b, double part) => Color.FromArgb(
            (int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part));

        /// <summary>
        /// SSMS 21 and later give the results' tab control the shell theme's colors: the bar takes those when they are
        /// dark. Anywhere else it keeps the system colors.
        /// </summary>
        private void TakeTabColors()
        {
            Color back = SystemColors.Control, fore = SystemColors.ControlText;
            try
            {
                Control tabs = Parent;
                while (tabs != null && !(tabs is TabControl)) tabs = tabs.Parent;
                if (tabs != null && CodeCompletion.SsmsConnection.Prop(tabs, "BackColor") is Color b && IsDark(b))
                {
                    back = b;
                    fore = CodeCompletion.SsmsConnection.Prop(tabs, "ForeColor") is Color f && !IsDark(f) ? f : Color.FromArgb(0xE6, 0xE6, 0xE6);
                }
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("summary-bar-colors", "Results grid: reading the results tab's colors failed: " + ex.Message);
            }
            if (BackColor != back) BackColor = back;
            if (ForeColor != fore) ForeColor = fore;
        }

        private void ColorMenu(ContextMenuStrip menu)
        {
            bool dark = IsDark(BackColor);
            menu.Renderer = dark ? new ToolStripProfessionalRenderer(new DarkMenu(BackColor, ForeColor)) : new ToolStripProfessionalRenderer();
            menu.BackColor = dark ? Mix(BackColor, ForeColor, 0.06) : SystemColors.Menu;
            foreach (ToolStripItem item in menu.Items) item.ForeColor = dark ? ForeColor : SystemColors.MenuText;
        }

        private sealed class DarkMenu : ProfessionalColorTable
        {
            private readonly Color _back;
            private readonly Color _hover;
            private readonly Color _line;

            public DarkMenu(Color back, Color fore)
            {
                _back = Mix(back, fore, 0.06);
                _hover = Mix(back, fore, 0.2);
                _line = Mix(back, fore, 0.3);
            }

            public override Color ToolStripDropDownBackground => _back;
            public override Color ImageMarginGradientBegin => _back;
            public override Color ImageMarginGradientMiddle => _back;
            public override Color ImageMarginGradientEnd => _back;
            public override Color MenuBorder => _line;
            public override Color MenuItemBorder => _hover;
            public override Color MenuItemSelected => _hover;
            public override Color MenuItemSelectedGradientBegin => _hover;
            public override Color MenuItemSelectedGradientEnd => _hover;
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            TakeTabColors();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            bool dark = IsDark(BackColor);
            var dim = dark ? Mix(ForeColor, BackColor, 0.35) : SystemColors.GrayText;
            using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, ClientRectangle);
            using (var line = new Pen(dark ? Mix(BackColor, ForeColor, 0.2) : SystemColors.ControlDark)) g.DrawLine(line, 0, 0, Width, 0);

            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            int x = Inset;
            var area = new Rectangle(0, 1, Width, Height - 1);
            foreach (var part in _parts)
            {
                x = Draw(g, part.Key + " ", x, area, dim, flags);
                x = Draw(g, part.Value, x, area, ForeColor, flags) + Gap;
                if (x >= Width) return;
            }
            if (_note.Length > 0) Draw(g, _note, x, area, dim, flags);
        }

        private int Draw(Graphics g, string text, int x, Rectangle area, Color color, TextFormatFlags flags)
        {
            var size = TextRenderer.MeasureText(g, text, Font, new Size(int.MaxValue, area.Height), flags);
            var rect = new Rectangle(x, area.Y, Math.Max(0, Math.Min(size.Width, Width - x)), area.Height);
            TextRenderer.DrawText(g, text, Font, rect, color, flags | TextFormatFlags.EndEllipsis);
            return x + size.Width;
        }

        private void CopyText()
        {
            try
            {
                string text = PlainText;
                if (text.Length > 0) Clipboard.SetText(text, TextDataFormat.UnicodeText);
            }
            catch (Exception ex)
            {
                Log.Error("summary bar copy", ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ContextMenuStrip?.Dispose();
            base.Dispose(disposing);
        }
    }
}
