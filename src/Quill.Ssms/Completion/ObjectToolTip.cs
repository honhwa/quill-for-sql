using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Utilities;
using Quill.Core.Completion;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// The tooltip next to a selected table, view, procedure or function in the completion list: its columns
    /// (or parameters) one per row with their type and key/index marks, and the table's estimated row count.
    /// Other items keep the editor's plain text tooltip.
    /// </summary>
    [Export(typeof(IUIElementProvider<Completion, ICompletionSession>))]
    [Name("Quill object tooltip")]
    [ContentType("text")]
    [Order(Before = "Default")]
    internal sealed class ObjectToolTipProvider : IUIElementProvider<Completion, ICompletionSession>
    {
        public UIElement GetUIElement(Completion itemToRender, ICompletionSession context, UIElementType elementType)
        {
            if (elementType != UIElementType.Tooltip || !(itemToRender is QuillCompletion qc) || qc.Item.Object == null) return null;
            try
            {
                return ObjectToolTip.Create(qc.Item.Object, qc.Item.Kind, StarExpansionHint.IsDark(context?.TextView), copyable: true);
            }
            catch (Exception ex)
            {
                Log.Error("object tooltip", ex);
                return null;
            }
        }
    }

    internal static class ObjectToolTip
    {
        /// <summary>Past this many rows the rest is summed up in one line; the tooltip has to fit on the screen.</summary>
        private const int MaxRows = 100;

        private static readonly Geometry KeyShape = Freeze(Geometry.Parse("M1,6 A2.6,2.6 0 1 1 6.2,6 A2.6,2.6 0 1 1 1,6 Z M6.2,6 H12 M9.6,6 V8.6 M11.4,6 V8"));
        private static readonly Geometry ForeignKeyShape = Freeze(Geometry.Parse("M1,6.5 H10.5 M7.5,3.5 L10.5,6.5 L7.5,9.5 M1,4 V9"));
        private static readonly Geometry IndexShape = Freeze(Geometry.Parse("M1.5,1 H5 V4 H1.5 Z M3.2,4 V10.5 M3.2,6.5 H7.5 M3.2,10.5 H7.5 M7.5,5 H11 V8 H7.5 Z M7.5,9 H11 V12 H7.5 Z"));
        private static readonly Geometry CopyShape = Freeze(Geometry.Parse("M1.5,4.5 H8.5 V11.5 H1.5 Z M4.5,4.5 V1.5 H11.5 V8.5 H8.5"));
        private static readonly Geometry CheckShape = Freeze(Geometry.Parse("M2,6.5 L5,9.5 L11,3"));

        /// <summary>The colors of one theme. The tooltip's own text color cannot be trusted (it is gray), so all are set here.</summary>
        private sealed class Palette
        {
            public Brush Text, Dim, Type, Key, Link, Hover;

            public static Palette For(bool dark) => dark
                ? new Palette { Text = Solid(0xF1, 0xF1, 0xF1), Dim = Solid(0xA0, 0xA0, 0xA0), Type = Solid(0x56, 0x9C, 0xD6), Key = Solid(0xE2, 0xC0, 0x8D), Link = Solid(0x4E, 0xC9, 0xB0), Hover = Solid(0x33, 0xFF, 0xFF, 0xFF) }
                : new Palette { Text = Solid(0x1E, 0x1E, 0x1E), Dim = Solid(0x6D, 0x6D, 0x6D), Type = Solid(0x1A, 0x50, 0xB8), Key = Solid(0xB8, 0x86, 0x0B), Link = Solid(0x26, 0x7F, 0x99), Hover = Solid(0x1A, 0x00, 0x00, 0x00) };

            private static Brush Solid(byte r, byte g, byte b) => Solid(0xFF, r, g, b);

            private static Brush Solid(byte a, byte r, byte g, byte b)
            {
                var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
                brush.Freeze();
                return brush;
            }
        }

        /// <summary>
        /// The panel for one object. <paramref name="copyable"/> adds the button that copies its columns, where the
        /// panel can be clicked (the list's tooltip, Quick Info; not the hover preview, which the mouse never reaches).
        /// </summary>
        public static UIElement Create(DbObject o, CompletionKind kind, bool dark, bool copyable = false)
        {
            var colors = Palette.For(dark);
            var root = new StackPanel { Margin = new Thickness(1, 1, 1, 2) };
            TextElement.SetForeground(root, colors.Text);
            LiftWidthLimit(root);

            var header = Header(o, kind, colors);
            if (copyable && o.Columns.Count > 0)
            {
                LetClicksIn(root);
                var bar = new DockPanel();
                var button = CopyButton(o, colors);
                DockPanel.SetDock(button, Dock.Right);
                bar.Children.Add(button);
                bar.Children.Add(header);
                header = bar;
            }
            root.Children.Add(header);

            if (o.Parameters.Count > 0)
            {
                var grid = NewGrid();
                foreach (var p in o.Parameters)
                    AddRow(grid, null, p.Name, p.DataType, p.IsOutput ? "output" : p.HasDefault ? "optional" : "", colors);
                root.Children.Add(grid);
            }
            if (o.ReturnType != null)
                root.Children.Add(Line(new Run("returns "), new Run(o.ReturnType) { Foreground = colors.Type }));

            if (o.Columns.Count > 0)
            {
                var grid = NewGrid();
                bool anyKey = false, anyLink = false, anyIndex = false;
                foreach (var c in o.Columns.Take(MaxRows))
                {
                    // One mark per column: the primary key first, then a foreign key, then an index.
                    var mark = c.IsPrimaryKey ? Icon(KeyShape, colors.Key, "primary key")
                        : c.References != null ? Icon(ForeignKeyShape, colors.Link, "foreign key")
                        : c.IsIndexed ? Icon(IndexShape, colors.Dim, "in an index")
                        : null;
                    anyKey |= c.IsPrimaryKey;
                    anyLink |= !c.IsPrimaryKey && c.References != null;
                    anyIndex |= !c.IsPrimaryKey && c.References == null && c.IsIndexed;
                    string flags = c.IsIdentity ? "identity" : c.IsComputed ? "computed" : c.Nullable ? "" : "not null";
                    AddRow(grid, mark, c.Name, c.DataType, flags, colors);
                    if (c.References != null)
                        Place(grid, new TextBlock { Text = "\u2192 " + c.References, Foreground = colors.Link, Margin = new Thickness(12, 0, 0, 0) }, grid.RowDefinitions.Count - 1, 4);
                }
                root.Children.Add(grid);
                if (o.Columns.Count > MaxRows)
                    root.Children.Add(Line(new Run($"... {o.Columns.Count - MaxRows} more columns") { Foreground = colors.Dim }));
                if (anyKey || anyLink || anyIndex)
                    root.Children.Add(Legend(colors, anyKey, anyLink, anyIndex));
            }

            if (o.BaseObjectName != null)
                root.Children.Add(Line(new Run("synonym for ") { Foreground = colors.Dim }, new Run(o.BaseObjectName) { FontWeight = FontWeights.SemiBold }));

            if (o.RowCount is long rows)
            {
                var footer = Line(new Run("Est. row count: ") { Foreground = colors.Dim }, new Run(rows.ToString("N0", CultureInfo.CurrentCulture)) { FontWeight = FontWeights.Bold });
                footer.Margin = new Thickness(0, 4, 0, 0);
                root.Children.Add(footer);
            }
            return root;
        }

        /// <summary>
        /// The editor's tooltip container caps its width for wrapped text, which cut the last column off. While
        /// this tooltip is shown the cap is lifted on its containers, and put back when it closes.
        /// </summary>
        private static void LiftWidthLimit(FrameworkElement root)
        {
            var lifted = new List<KeyValuePair<FrameworkElement, double>>();
            root.Loaded += (s, e) =>
            {
                try
                {
                    DependencyObject node = root;
                    for (int depth = 0; depth < 10 && node != null; depth++)
                    {
                        node = (node is Visual || node is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : null) ?? LogicalTreeHelper.GetParent(node);
                        if (node is FrameworkElement fe && !double.IsInfinity(fe.MaxWidth))
                        {
                            lifted.Add(new KeyValuePair<FrameworkElement, double>(fe, fe.MaxWidth));
                            fe.MaxWidth = double.PositiveInfinity;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("object tooltip width", ex);
                }
            };
            root.Unloaded += (s, e) =>
            {
                foreach (var kv in lifted) kv.Key.MaxWidth = kv.Value;
                lifted.Clear();
            };
        }

        private static UIElement Header(DbObject o, CompletionKind kind, Palette colors)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            var icon = Icons.For(kind);
            if (icon != null) header.Children.Add(new Image { Source = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            text.Inlines.Add(new Run(o.Schema + "."));
            text.Inlines.Add(new Run(o.Name) { FontWeight = FontWeights.Bold });
            text.Inlines.Add(new Run(" (" + KindName(o.Kind) + ")") { Foreground = colors.Dim });
            header.Children.Add(text);
            return header;
        }

        /// <summary>
        /// The button at the top right that copies the columns as T-SQL definitions; a check mark shows for a moment
        /// once they are on the clipboard. Not focusable: taking the keyboard from the editor would close the list.
        /// </summary>
        private static FrameworkElement CopyButton(DbObject o, Palette colors)
        {
            var icon = new Path { Data = CopyShape, Stroke = colors.Dim, StrokeThickness = 1.1, Width = 13, Height = 13, Stretch = Stretch.None, SnapsToDevicePixels = true };
            var button = new Border
            {
                Child = icon,
                Background = Brushes.Transparent,
                Padding = new Thickness(3),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(16, -3, -3, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = "Copy column definitions",
            };
            AutomationProperties.SetName(button, "Copy column definitions");
            DispatcherTimer done = null;
            button.MouseEnter += (s, e) =>
            {
                button.Background = colors.Hover;
                if (done == null) icon.Stroke = colors.Text;
            };
            button.MouseLeave += (s, e) =>
            {
                button.Background = Brushes.Transparent;
                if (done == null) icon.Stroke = colors.Dim;
            };
            button.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (!CopyColumns(o)) return;
                icon.Data = CheckShape;
                icon.Stroke = colors.Link;
                done?.Stop();
                done = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                done.Tick += (s2, e2) =>
                {
                    done.Stop();
                    done = null;
                    icon.Data = CopyShape;
                    icon.Stroke = button.IsMouseOver ? colors.Text : colors.Dim;
                };
                done.Start();
            };
            return button;
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        /// <summary>
        /// The list's tooltip is a WPF ToolTip, which lets the mouse through twice over: its window has
        /// WS_EX_TRANSPARENT, and the tooltip (or what holds it) is not hit-test visible, so nothing inside sees a
        /// click. Once the panel is in that window both come off, from the top down (a child's IsHitTestVisible is
        /// coerced to false under a parent that is not). Quick Info's popup is clickable already.
        /// </summary>
        private static void LetClicksIn(FrameworkElement root)
        {
            root.Loaded += (s, e) =>
            {
                try
                {
                    if (!(PresentationSource.FromVisual(root) is HwndSource source) || source.Handle == IntPtr.Zero) return;
                    int style = GetWindowLong(source.Handle, GWL_EXSTYLE);
                    if ((style & WS_EX_TRANSPARENT) != 0) SetWindowLong(source.Handle, GWL_EXSTYLE, style & ~WS_EX_TRANSPARENT);

                    var chain = new List<UIElement>();
                    for (DependencyObject node = root; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : null)
                        if (node is UIElement element) chain.Add(element);
                    var changed = new List<string>();
                    for (int i = chain.Count - 1; i >= 0; i--)
                    {
                        if (chain[i].IsHitTestVisible) continue;
                        chain[i].IsHitTestVisible = true;
                        changed.Add(chain[i].GetType().Name);
                    }
                    if (changed.Count > 0)
                        QuillHost.LogOnce("object-tooltip-hit-test", "Object tooltip: clicks let in through " + string.Join(", ", changed));
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("object-tooltip-clicks", "Object tooltip: could not let clicks in: " + ex.Message);
                }
            };
        }

        private static bool CopyColumns(DbObject o)
        {
            try
            {
                string text = QuillHost.Engine?.ColumnDefinitions(o);
                if (string.IsNullOrEmpty(text)) return false;
                System.Windows.Forms.Clipboard.SetDataObject(text, true, 5, 100);
                int n = o.Columns.Count;
                QuillHost.SetStatus($"Quill: copied {n} column definition{(n == 1 ? "" : "s")}");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("copy column definitions", ex);
                QuillHost.SetStatus("Quill: could not copy the column definitions - " + ex.Message);
                return false;
            }
        }

        private static Grid NewGrid()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            return grid;
        }

        /// <summary>What the marks shown mean, as one line under the columns (only the marks that appear).</summary>
        private static UIElement Legend(Palette colors, bool key, bool link, bool index)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            void Add(Geometry shape, Brush brush, string text)
            {
                var icon = Icon(shape, brush, null);
                ((FrameworkElement)icon).Margin = new Thickness(0, 0, 4, 0);
                line.Children.Add(icon);
                line.Children.Add(new TextBlock { Text = text, Foreground = colors.Dim, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
            }
            if (key) Add(KeyShape, colors.Key, "primary key");
            if (link) Add(ForeignKeyShape, colors.Link, "foreign key");
            if (index) Add(IndexShape, colors.Dim, "indexed");
            return line;
        }

        private static void AddRow(Grid grid, UIElement mark, string name, string type, string flags, Palette colors)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (mark != null) Place(grid, mark, row, 0);
            Place(grid, new TextBlock { Text = name, Margin = new Thickness(0, 0, 12, 0) }, row, 1);
            Place(grid, new TextBlock { Text = type ?? "", Foreground = colors.Type, Margin = new Thickness(0, 0, 12, 0) }, row, 2);
            if (!string.IsNullOrEmpty(flags)) Place(grid, new TextBlock { Text = flags, Foreground = colors.Type, Opacity = 0.8 }, row, 3);
        }

        private static void Place(Grid grid, UIElement e, int row, int column)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            grid.Children.Add(e);
        }

        private static TextBlock Line(params Inline[] inlines)
        {
            var t = new TextBlock();
            t.Inlines.AddRange(inlines);
            return t;
        }

        private static UIElement Icon(Geometry shape, Brush brush, string tip) =>
            new Path { Data = shape, Stroke = brush, StrokeThickness = 1.2, Width = 13, Height = 13, Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };

        private static string KindName(DbObjectKind k)
        {
            switch (k)
            {
                case DbObjectKind.Table: return "Table";
                case DbObjectKind.View: return "View";
                case DbObjectKind.Procedure: return "Procedure";
                case DbObjectKind.ScalarFunction: return "Scalar function";
                case DbObjectKind.TableFunction: return "Table-valued function";
                case DbObjectKind.Synonym: return "Synonym";
                case DbObjectKind.TableType: return "Table type";
                case DbObjectKind.Trigger: return "Trigger";
                default: return k.ToString();
            }
        }

        private static Geometry Freeze(Geometry g)
        {
            g.Freeze();
            return g;
        }
    }
}
