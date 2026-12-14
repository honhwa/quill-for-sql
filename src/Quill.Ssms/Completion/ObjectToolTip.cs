using System;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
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
                return ObjectToolTip.Create(qc.Item.Object, qc.Item.Kind);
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
        private static readonly Geometry IndexShape = Freeze(Geometry.Parse("M1.5,1 H5 V4 H1.5 Z M3.2,4 V10.5 M3.2,6.5 H7.5 M3.2,10.5 H7.5 M7.5,5 H11 V8 H7.5 Z M7.5,9 H11 V12 H7.5 Z"));

        public static UIElement Create(DbObject o, CompletionKind kind)
        {
            // Colors are picked once the tooltip knows its own text color (light text = dark theme).
            var typeBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0x50, 0xB8));
            var keyBrush = new SolidColorBrush(Color.FromRgb(0xB8, 0x86, 0x0B));

            var root = new StackPanel { Margin = new Thickness(1, 1, 1, 2) };
            root.Loaded += (s, e) =>
            {
                if (!(TextElement.GetForeground(root) is SolidColorBrush fg)) return;
                bool dark = (0.299 * fg.Color.R + 0.587 * fg.Color.G + 0.114 * fg.Color.B) > 128;
                if (!dark) return;
                typeBrush.Color = Color.FromRgb(0x56, 0x9C, 0xD6);
                keyBrush.Color = Color.FromRgb(0xE2, 0xC0, 0x8D);
            };

            root.Children.Add(Header(o, kind));

            if (o.Parameters.Count > 0)
            {
                var grid = NewGrid();
                foreach (var p in o.Parameters)
                    AddRow(grid, null, p.Name, p.DataType, p.IsOutput ? "output" : p.HasDefault ? "optional" : "", typeBrush);
                root.Children.Add(grid);
            }
            if (o.ReturnType != null)
                root.Children.Add(Line(new Run("returns "), new Run(o.ReturnType) { Foreground = typeBrush }));

            if (o.Columns.Count > 0)
            {
                var grid = NewGrid();
                foreach (var c in o.Columns.Take(MaxRows))
                {
                    var mark = c.IsPrimaryKey ? Icon(KeyShape, keyBrush, "primary key")
                        : c.IsIndexed ? Icon(IndexShape, null, "in an index")
                        : null;
                    string flags = c.IsIdentity ? "identity" : c.IsComputed ? "computed" : c.Nullable ? "" : "not null";
                    AddRow(grid, mark, c.Name, c.DataType, flags, typeBrush);
                }
                root.Children.Add(grid);
                if (o.Columns.Count > MaxRows)
                    root.Children.Add(Line(new Run($"... {o.Columns.Count - MaxRows} more columns")));
            }

            if (o.BaseObjectName != null)
                root.Children.Add(Line(new Run("synonym for "), new Run(o.BaseObjectName) { FontWeight = FontWeights.SemiBold }));

            if (o.RowCount is long rows)
            {
                var footer = Line(new Run("Est. row count: "), new Run(rows.ToString("N0", CultureInfo.CurrentCulture)) { FontWeight = FontWeights.Bold });
                footer.Margin = new Thickness(0, 4, 0, 0);
                root.Children.Add(footer);
            }
            return root;
        }

        private static UIElement Header(DbObject o, CompletionKind kind)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            var icon = Icons.For(kind);
            if (icon != null) header.Children.Add(new Image { Source = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            text.Inlines.Add(new Run(o.Schema + "."));
            text.Inlines.Add(new Run(o.Name) { FontWeight = FontWeights.Bold });
            text.Inlines.Add(new Run(" (" + KindName(o.Kind) + ")") { Foreground = Dim() });
            header.Children.Add(text);
            return header;
        }

        private static Grid NewGrid()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            return grid;
        }

        private static void AddRow(Grid grid, UIElement mark, string name, string type, string flags, Brush typeBrush)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (mark != null) Place(grid, mark, row, 0);
            Place(grid, new TextBlock { Text = name, Margin = new Thickness(0, 0, 16, 0) }, row, 1);
            Place(grid, new TextBlock { Text = type ?? "", Foreground = typeBrush, Margin = new Thickness(0, 0, 16, 0) }, row, 2);
            if (!string.IsNullOrEmpty(flags)) Place(grid, new TextBlock { Text = flags, Foreground = typeBrush, Opacity = 0.75 }, row, 3);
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

        /// <summary>A small outline glyph; no brush means the tooltip's text color, dimmed.</summary>
        private static UIElement Icon(Geometry shape, Brush brush, string tip)
        {
            var path = new Path { Data = shape, StrokeThickness = 1.2, Width = 13, Height = 13, Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            if (brush != null) path.Stroke = brush;
            else
            {
                path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Panel), 1) });
                path.Opacity = 0.6;
            }
            return path;
        }

        /// <summary>Mid gray: readable on the light and the dark tooltip background.</summary>
        private static Brush Dim()
        {
            var b = new SolidColorBrush(Colors.Gray);
            b.Freeze();
            return b;
        }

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
