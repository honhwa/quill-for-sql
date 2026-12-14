using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq.Expressions;
using System.Reflection;
using System.Windows.Forms;

namespace Quill.Ssms.Features.ResultGrid
{
    /// <summary>
    /// Shades every other row of the results grid (resultGrid.stripeRows).
    ///
    /// SSMS's GridControl raises the public CustomizeCellGDIObjects event for every cell it paints, with the
    /// cell's row and storage column and the background brush it is about to use, and paints with whatever
    /// brush the handler leaves (same event in SSMS 17, 19 and 22). The results tab page subscribes first, to
    /// give NULL cells their own colors, before the grid is added to the window; Quill subscribes when the grid
    /// is added (EditorWatcher), so it runs after SSMS and shades the NULL color too. The selection highlight
    /// is applied after the event, so selected cells look as before. Nothing is drawn over SSMS's painting.
    /// </summary>
    internal static class RowStripes
    {
        private static Func<EventArgs, long> _row;
        private static Func<EventArgs, int> _column;
        private static Func<EventArgs, SolidBrush> _brush;
        private static Action<EventArgs, SolidBrush> _setBrush;
        private static Delegate _handler;
        private static bool _failed;
        private static readonly Dictionary<long, SolidBrush> Shades = new Dictionary<long, SolidBrush>();

        public static void Attach(Control grid)
        {
            if (_failed) return;
            try
            {
                var ev = grid.GetType().GetEvent("CustomizeCellGDIObjects", BindingFlags.Public | BindingFlags.Instance);
                if (ev == null)
                {
                    Fail("the grid has no CustomizeCellGDIObjects event");
                    return;
                }
                if (_handler == null && !Bind(ev.EventHandlerType)) return;
                ev.AddEventHandler(grid, _handler);
            }
            catch (Exception ex)
            {
                Fail(ex.ToString());
            }
        }

        private static bool Bind(Type handlerType)
        {
            var argsType = handlerType.GetMethod("Invoke")?.GetParameters() is ParameterInfo[] p && p.Length == 2 ? p[1].ParameterType : null;
            if (argsType == null || argsType.GetProperty("RowIndex") == null || argsType.GetProperty("ColumnIndex") == null ||
                argsType.GetProperty("BKBrush")?.PropertyType != typeof(SolidBrush))
            {
                Fail("CustomizeCellGDIObjectsEventArgs has changed");
                return false;
            }
            var e = Expression.Parameter(typeof(EventArgs), "e");
            var args = Expression.Convert(e, argsType);
            var value = Expression.Parameter(typeof(SolidBrush), "brush");
            _row = Expression.Lambda<Func<EventArgs, long>>(Expression.Convert(Expression.Property(args, "RowIndex"), typeof(long)), e).Compile();
            _column = Expression.Lambda<Func<EventArgs, int>>(Expression.Convert(Expression.Property(args, "ColumnIndex"), typeof(int)), e).Compile();
            _brush = Expression.Lambda<Func<EventArgs, SolidBrush>>(Expression.Property(args, "BKBrush"), e).Compile();
            _setBrush = Expression.Lambda<Action<EventArgs, SolidBrush>>(Expression.Assign(Expression.Property(args, "BKBrush"), value), e, value).Compile();
            // (object, EventArgs) binds to SSMS's (object, CustomizeCellGDIObjectsEventArgs) handler type.
            _handler = Delegate.CreateDelegate(handlerType, typeof(RowStripes).GetMethod(nameof(OnCustomizeCell), BindingFlags.NonPublic | BindingFlags.Static));
            Log.Write("Results grid: row stripes on");
            return true;
        }

        private static void OnCustomizeCell(object sender, EventArgs e)
        {
            try
            {
                var settings = QuillHost.Engine.Settings.ResultGrid;
                if (!settings.StripeRows || (_row(e) & 1) == 0) return;
                if (_column(e) == 0) return; // the row number column
                var brush = _brush(e);
                if (brush == null) return;
                _setBrush(e, Shade(brush.Color, Math.Max(1, Math.Min(40, settings.StripeAmount))));
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-stripes", "Results grid: row stripe failed: " + ex);
            }
        }

        /// <summary>The background moved <paramref name="percent"/>% toward white (dark colors) or black (light ones).</summary>
        private static SolidBrush Shade(Color color, int percent)
        {
            long key = ((long)color.ToArgb() << 8) | (uint)percent;
            if (Shades.TryGetValue(key, out var brush)) return brush;
            bool dark = (color.R * 299 + color.G * 587 + color.B * 114) / 1000 < 128;
            int target = dark ? 255 : 0;
            int Mix(int c) => c + (target - c) * percent / 100;
            brush = new SolidBrush(Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B)));
            Shades[key] = brush;
            return brush;
        }

        private static void Fail(string why)
        {
            _failed = true;
            Log.Write("Results grid: row stripes unavailable: " + why);
        }
    }
}
