using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Quill.Ssms.Features.Compare
{
    /// <summary>
    /// Where the changed lines are, drawn on a vertical scroll bar: a mark for each run of them, at its place in
    /// the whole text. Clicking a mark goes to that change; the rest of the bar works as before.
    /// </summary>
    internal sealed class ChangeMarks : Adorner
    {
        /// <summary>The scroll bar's track margin (ThemeStyles: the Track's Margin).</summary>
        private const double Inset = 2;

        private readonly ScrollBar _bar;
        private readonly Brush _brush;
        private readonly Action<int> _goTo;
        private IList<KeyValuePair<int, int>> _runs;
        private int _rows;

        private ChangeMarks(ScrollBar bar, Brush brush, Action<int> goTo) : base(bar)
        {
            _bar = bar;
            _brush = brush;
            _goTo = goTo;
            Cursor = Cursors.Hand;
            ToolTip = "Go to this change";
            bar.IsVisibleChanged += (s, e) => InvalidateVisual();
        }

        /// <summary>
        /// Marks on the vertical scroll bar of <paramref name="box"/>'s scroll viewer (once its template is applied);
        /// null when it has none. <paramref name="goTo"/> gets the first row of a clicked mark.
        /// </summary>
        public static ChangeMarks On(Control box, Brush brush, Action<int> goTo)
        {
            var bar = VerticalBar(box);
            if (bar == null) return null;
            var layer = AdornerLayer.GetAdornerLayer(bar);
            if (layer == null) return null;
            var marks = new ChangeMarks(bar, brush, goTo);
            layer.Add(marks);
            return marks;
        }

        /// <summary>The runs of changed rows (first row, rows) out of <paramref name="rows"/>; null for none.</summary>
        public void Show(IList<KeyValuePair<int, int>> runs, int rows)
        {
            _runs = runs;
            _rows = rows;
            InvalidateVisual();
        }

        private static ScrollBar VerticalBar(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is ScrollBar bar && bar.Orientation == Orientation.Vertical) return bar;
                var found = VerticalBar(child);
                if (found != null) return found;
            }
            return null;
        }

        private Rect MarkRect(KeyValuePair<int, int> run)
        {
            double track = Math.Max(0, _bar.ActualHeight - 2 * Inset);
            double top = Inset + track * run.Key / _rows;
            double height = Math.Max(3, track * run.Value / _rows);
            return new Rect(1, Math.Min(top, Inset + track - 3), Math.Max(0, _bar.ActualWidth - 2), height);
        }

        private bool Showing => _runs != null && _rows > 0 && _bar.IsVisible && _bar.ActualHeight > 2 * Inset;

        protected override void OnRender(DrawingContext dc)
        {
            if (!Showing) return;
            foreach (var run in _runs) dc.DrawRectangle(_brush, null, MarkRect(run));
        }

        /// <summary>Only the marks take the mouse; the bar gets every other click.</summary>
        protected override HitTestResult HitTestCore(PointHitTestParameters hit)
        {
            return RunAt(hit.HitPoint) >= 0 ? new PointHitTestResult(this, hit.HitPoint) : null;
        }

        private int RunAt(Point point)
        {
            if (!Showing) return -1;
            for (int i = 0; i < _runs.Count; i++)
            {
                var r = MarkRect(_runs[i]);
                r.Inflate(1, 2);
                if (r.Contains(point)) return i;
            }
            return -1;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            int i = RunAt(e.GetPosition(this));
            if (i < 0) return;
            e.Handled = true;
            _goTo?.Invoke(_runs[i].Key);
        }
    }
}
