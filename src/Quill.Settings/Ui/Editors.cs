using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Data;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Quill.Core.Json;
using Quill.Settings.Model;

namespace Quill.Settings.Ui
{
    /// <summary>A color as a name or #rrggbb: a swatch that opens a palette, and the text itself.</summary>
    internal sealed class ColorField : StackPanel
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(ColorField),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((ColorField)d).OnTextChanged()));

        private static readonly string[] Palette =
        {
            "Tomato", "Crimson", "OrangeRed", "Orange", "Gold", "Khaki", "YellowGreen", "LimeGreen", "MediumSeaGreen", "SeaGreen",
            "Teal", "DarkTurquoise", "DeepSkyBlue", "DodgerBlue", "RoyalBlue", "SlateBlue", "MediumPurple", "Orchid", "HotPink", "Sienna",
            "Peru", "Gray", "SlateGray", "Silver",
        };

        private readonly Border _swatch;
        private readonly TextBox _box;
        private readonly Popup _popup;
        private bool _syncing;

        public ColorField()
        {
            Orientation = Orientation.Horizontal;
            var button = new Button { Padding = new Thickness(3), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Pick a color", Focusable = true };
            button.SetResourceReference(StyleProperty, "GhostButton");
            _swatch = new Border { Width = 22, Height = 16, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
            _swatch.SetResourceReference(Border.BorderBrushProperty, "Border.Input");
            button.Content = _swatch;
            button.Click += (s, e) => _popup.IsOpen = true;
            Children.Add(button);

            _box = new TextBox { Width = 112, VerticalAlignment = VerticalAlignment.Center };
            _box.TextChanged += (s, e) =>
            {
                if (_syncing) return;
                _syncing = true;
                Text = _box.Text.Trim();
                _syncing = false;
                UpdateSwatch();
            };
            Children.Add(_box);

            var grid = new UniformGrid { Columns = 8, Margin = new Thickness(8) };
            foreach (var name in Palette)
            {
                var b = new Button { Width = 26, Height = 22, Margin = new Thickness(2), Padding = new Thickness(0), ToolTip = name, Tag = name };
                b.SetResourceReference(StyleProperty, "GhostButton");
                b.Content = new Border { Width = 20, Height = 16, CornerRadius = new CornerRadius(3), Background = Brush(name) };
                b.Click += (s, e) =>
                {
                    Text = (string)((Button)s).Tag;
                    _popup.IsOpen = false;
                };
                grid.Children.Add(b);
            }
            var none = new Button { Content = "No color", Margin = new Thickness(8, 0, 8, 8), HorizontalAlignment = HorizontalAlignment.Left };
            none.SetResourceReference(StyleProperty, "GhostButton");
            none.Click += (s, e) =>
            {
                Text = "";
                _popup.IsOpen = false;
            };
            var panel = new StackPanel();
            panel.Children.Add(grid);
            panel.Children.Add(none);
            var frame = new Border { Child = panel, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
            frame.SetResourceReference(Border.BackgroundProperty, "Bg.Popup");
            frame.SetResourceReference(Border.BorderBrushProperty, "Border.Default");
            _popup = new Popup { Child = frame, PlacementTarget = button, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            UpdateSwatch();
        }

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value ?? "");
        }

        public event Action TextChanged;

        private void OnTextChanged()
        {
            TextChanged?.Invoke();
            if (!_syncing && _box.Text.Trim() != (Text ?? ""))
            {
                _syncing = true;
                _box.Text = Text ?? "";
                _syncing = false;
            }
            UpdateSwatch();
        }

        private void UpdateSwatch()
        {
            var b = Brush(Text);
            if (b != null) _swatch.Background = b;
            else _swatch.SetResourceReference(Border.BackgroundProperty, "Bg.Input");
            _swatch.ToolTip = b == null && !string.IsNullOrWhiteSpace(Text) ? "Not a color name or #rrggbb" : null;
        }

        public static Brush Brush(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(text.Trim());
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>What a table may do with particular rows and columns (the environments' "(Not specified)" row, say).</summary>
    internal interface ITablePolicy
    {
        /// <summary>Values to pick a text cell from (the environment of a rule), or null for free text.</summary>
        IEnumerable<string> Suggestions(OptionDef table, ColumnDef column);
        /// <summary>A color shown beside one of those values (an environment's), or null for none.</summary>
        string SuggestionColor(OptionDef table, ColumnDef column, string value);
        bool CanEdit(OptionDef table, object row, ColumnDef column);
        bool CanRemove(OptionDef table, object row);
        object NewRow(OptionDef table);
        /// <summary>A cell was edited (before the session hears of it).</summary>
        void CellChanged(OptionDef table, object row, ColumnDef column, object oldValue, object newValue);
        /// <summary>
        /// Values to offer while typing in a free-text cell (servers and databases), asked for each time the list
        /// opens; null for a plain text box.
        /// </summary>
        Func<IReadOnlyList<Suggestion>> Autocomplete(OptionDef table, object row, ColumnDef column);
        /// <summary>Faint text an empty free-text cell shows, saying what blank means ("any server"); null for none.</summary>
        string Placeholder(OptionDef table, ColumnDef column);
        /// <summary>
        /// A wide table: its check boxes go on a second line under each row, each with its name, so the fields get
        /// the width (My Servers).
        /// </summary>
        bool FlagsBelow(OptionDef table);
    }

    /// <summary>A value to pick in a table cell, with the color shown beside it.</summary>
    internal sealed class SuggestionChoice
    {
        public SuggestionChoice(string value, string label, Brush swatch)
        {
            Value = value;
            Label = label;
            Swatch = swatch;
        }

        public string Value { get; }
        public string Label { get; }
        public Brush Swatch { get; }
        public Visibility SwatchVisibility => Swatch == null ? Visibility.Hidden : Visibility.Visible;
        public override string ToString() => Label;
    }

    /// <summary>Puts a <see cref="TableEditor"/> in a row template: <c>&lt;ui:TableHost Row="{Binding}" /&gt;</c>.</summary>
    internal sealed class TableHost : Decorator
    {
        public static ITablePolicy Policy { get; set; }

        public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
            nameof(Row), typeof(OptionRow), typeof(TableHost), new PropertyMetadata(null, (d, e) => ((TableHost)d).Child = e.NewValue is OptionRow r ? new TableEditor(r, Policy) : null));

        public OptionRow Row
        {
            get => (OptionRow)GetValue(RowProperty);
            set => SetValue(RowProperty, value);
        }
    }

    /// <summary>
    /// A list of objects as a table: one row per item, one cell per property, with buttons to move and remove a row
    /// and one to add a row. Edits go straight into the session's list.
    /// </summary>
    internal sealed class TableEditor : StackPanel
    {
        /// <summary>A choice with its color in a square before the name (an environment's); the square keeps its place when there is none, so names line up.</summary>
        private static readonly DataTemplate SwatchTemplate = MakeSwatchTemplate();

        private readonly OptionRow _row;
        private readonly ITablePolicy _policy;
        private readonly Grid _grid = new Grid();
        private IList _list;
        private string _snapshot;
        /// <summary>The grid row each item's fields are on (an item can take more than one).</summary>
        private readonly List<int> _itemRows = new List<int>();

        public TableEditor(OptionRow row, ITablePolicy policy)
        {
            _row = row;
            _policy = policy;
            Children.Add(new Border { Child = _grid, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(0, 2, 0, 2) });
            ((Border)Children[0]).SetResourceReference(Border.BorderBrushProperty, "Border.Default");
            ((Border)Children[0]).SetResourceReference(Border.BackgroundProperty, "Bg.Window");
            var add = new Button { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 12, 4) };
            add.Content = new TextBlock { Text = "+  Add a row" };
            add.Click += (s, e) => AddRow();
            Children.Add(add);
            row.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == "Table" || !ReferenceEquals(Current, _list) || Snapshot(Current) != _snapshot) Rebuild();
            };
            Rebuild();
        }

        private static readonly Thickness CellPadding = new Thickness(6, 1, 6, 1);

        private OptionDef Def => _row.Def;
        private IList Current => _row.Session?.Get(Def) as IList;

        private static string Snapshot(IList list) => list == null ? "" : JsonBinder.ToNode(list).ToJson(false);

        private void Changed()
        {
            _snapshot = Snapshot(_list);
            _row.Session.Touch(Def);
        }

        private void Rebuild()
        {
            _list = Current;
            _snapshot = Snapshot(_list);
            _grid.Children.Clear();
            _grid.RowDefinitions.Clear();
            _grid.ColumnDefinitions.Clear();
            _itemRows.Clear();
            if (_list == null) return;
            bool below = _policy?.FlagsBelow(Def) ?? false;
            var columns = below ? Def.Columns.Where(c => c.Kind != OptionKind.Bool).ToList() : Def.Columns.ToList();
            var flags = below ? Def.Columns.Where(c => c.Kind == OptionKind.Bool).ToList() : new List<ColumnDef>();
            foreach (var c in columns)
            {
                GridLength w;
                switch (c.Kind)
                {
                    case OptionKind.Bool: w = GridLength.Auto; break;
                    case OptionKind.Int: w = new GridLength(80); break;
                    case OptionKind.Enum: w = new GridLength(170); break;
                    case OptionKind.Color: w = GridLength.Auto; break;
                    // The first column (a server's name, usually the longest) a little wider.
                    default: w = new GridLength(ReferenceEquals(c, columns[0]) ? 1.4 : 1, GridUnitType.Star); break;
                }
                _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w, MinWidth = c.Kind == OptionKind.Text ? 110 : 0 });
            }
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < columns.Count; i++)
            {
                var head = new TextBlock { Text = columns[i].Label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 6, 8, 4), ToolTip = columns[i].Description };
                head.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Muted");
                Grid.SetColumn(head, i);
                _grid.Children.Add(head);
            }

            if (_list.Count == 0)
            {
                _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var none = new TextBlock { Text = "None yet.", Margin = new Thickness(10, 4, 8, 8) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
                Grid.SetRow(none, 1);
                Grid.SetColumnSpan(none, columns.Count + 1);
                _grid.Children.Add(none);
                return;
            }

            for (int r = 0; r < _list.Count; r++)
            {
                var item = _list[r];
                if (flags.Count > 0 && r > 0)
                {
                    // Two lines an item: a rule between items, so each one's lines read together.
                    _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var rule = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
                    rule.SetResourceReference(Border.BackgroundProperty, "Border.Default");
                    Grid.SetRow(rule, _grid.RowDefinitions.Count - 1);
                    Grid.SetColumnSpan(rule, columns.Count + 1);
                    _grid.Children.Add(rule);
                }
                _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int gridRow = _grid.RowDefinitions.Count - 1;
                _itemRows.Add(gridRow);
                for (int i = 0; i < columns.Count; i++)
                {
                    var cell = Cell(item, columns[i]);
                    cell.Margin = new Thickness(i == 0 ? 8 : 4, 2, 4, 2);
                    cell.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetRow(cell, gridRow);
                    Grid.SetColumn(cell, i);
                    _grid.Children.Add(cell);
                }
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                actions.Children.Add(Action("", "Move up", r > 0, () => Move(item, -1)));
                actions.Children.Add(Action("", "Move down", r < _list.Count - 1, () => Move(item, 1)));
                actions.Children.Add(Action("", "Remove", _policy?.CanRemove(Def, item) ?? true, () => Remove(item)));
                Grid.SetRow(actions, gridRow);
                Grid.SetColumn(actions, columns.Count);
                _grid.Children.Add(actions);
                if (flags.Count == 0) continue;

                // The check boxes, each with its name, on the line below the fields.
                _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var line = new WrapPanel { Margin = new Thickness(10, 4, 8, 4) };
                foreach (var c in flags)
                {
                    var cell = Cell(item, c);
                    if (cell is CheckBox box)
                    {
                        box.Content = c.Label;
                        box.HorizontalAlignment = HorizontalAlignment.Left;
                    }
                    cell.Margin = new Thickness(0, 2, 22, 2);
                    line.Children.Add(cell);
                }
                Grid.SetRow(line, _grid.RowDefinitions.Count - 1);
                Grid.SetColumnSpan(line, columns.Count);
                _grid.Children.Add(line);
            }
        }

        private static Button Action(string glyph, string tip, bool enabled, Action click)
        {
            var b = new Button { Padding = new Thickness(6, 4, 6, 4), ToolTip = tip, IsEnabled = enabled };
            b.SetResourceReference(StyleProperty, "GhostButton");
            var t = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11 };
            t.SetResourceReference(TextBlock.ForegroundProperty, enabled ? "Fg.Muted" : "Fg.Faint");
            b.Content = t;
            ToolTipService.SetShowOnDisabled(b, false);
            b.Click += (s, e) => click();
            return b;
        }

        private FrameworkElement Cell(object item, ColumnDef c)
        {
            bool editable = _policy?.CanEdit(Def, item, c) ?? true;
            var value = c.Get(item);
            void Set(object v)
            {
                var old = c.Get(item);
                if (Equals(old, v)) return;
                c.Set(item, v);
                _policy?.CellChanged(Def, item, c, old, v);
                Changed();
            }

            switch (c.Kind)
            {
                case OptionKind.Bool:
                {
                    var box = new CheckBox { IsChecked = value is bool b && b, IsEnabled = editable, ToolTip = c.Description, HorizontalAlignment = HorizontalAlignment.Center };
                    box.Checked += (s, e) => Set(true);
                    box.Unchecked += (s, e) => Set(false);
                    return box;
                }
                case OptionKind.Enum:
                {
                    var combo = new ComboBox { ItemsSource = c.Choices, DisplayMemberPath = nameof(EnumChoice.Label), IsEnabled = editable };
                    combo.SelectedItem = c.Choices.FirstOrDefault(x => Equals(x.Value, value));
                    combo.SelectionChanged += (s, e) =>
                    {
                        if (combo.SelectedItem is EnumChoice ch) Set(ch.Value);
                    };
                    return combo;
                }
                case OptionKind.Int:
                {
                    var box = new TextBox { Text = Convert.ToString(value, CultureInfo.InvariantCulture), IsEnabled = editable, TextAlignment = TextAlignment.Right, Padding = CellPadding };
                    box.TextChanged += (s, e) =>
                    {
                        bool ok = int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= c.Min && n <= c.Max;
                        if (ok) Set(n);
                        if (ok) box.ClearValue(Control.BorderBrushProperty);
                        else box.SetResourceReference(Control.BorderBrushProperty, "Fg.Error");
                    };
                    return box;
                }
                case OptionKind.Color:
                {
                    var field = new ColorField { Text = value as string ?? "", IsEnabled = editable };
                    field.TextChanged += () => Set(field.Text);
                    return field;
                }
                default:
                {
                    var suggestions = _policy?.Suggestions(Def, c)?.ToList();
                    if (suggestions != null)
                    {
                        string current = value as string ?? "";
                        if (!suggestions.Contains(current)) suggestions.Insert(0, current);
                        // A blank choice shows the column's placeholder ("None").
                        string blank = _policy?.Placeholder(Def, c) ?? "";
                        var items = suggestions.Select(v => new SuggestionChoice(v, v.Length == 0 ? blank : v, ColorField.Brush(_policy?.SuggestionColor(Def, c, v)))).ToList();
                        var combo = new ComboBox { ItemsSource = items, SelectedItem = items.First(i => i.Value == current), IsEnabled = editable };
                        TextSearch.SetTextPath(combo, nameof(SuggestionChoice.Label));
                        if (items.Any(i => i.Swatch != null)) combo.ItemTemplate = SwatchTemplate;
                        else combo.DisplayMemberPath = nameof(SuggestionChoice.Label);
                        combo.SelectionChanged += (s, e) =>
                        {
                            if (combo.SelectedItem is SuggestionChoice i) Set(i.Value);
                        };
                        return combo;
                    }
                    var offer = editable ? _policy?.Autocomplete(Def, item, c) : null;
                    // A placeholder needs the SuggestBox: one with nothing to offer never opens its list.
                    if (offer == null && editable && !string.IsNullOrEmpty(_policy?.Placeholder(Def, c)))
                        offer = () => Array.Empty<Suggestion>();
                    if (offer != null)
                    {
                        var field = new SuggestBox(offer);
                        field.Box.Text = value as string ?? "";
                        field.Box.ToolTip = c.Description;
                        field.Box.Padding = CellPadding;
                        field.Placeholder = _policy?.Placeholder(Def, c);
                        field.Box.TextChanged += (s, e) => Set(field.Box.Text);
                        return field;
                    }
                    var box = new TextBox { Text = value as string ?? "", IsEnabled = editable, ToolTip = c.Description, Padding = CellPadding };
                    if (!editable) box.SetResourceReference(Control.ForegroundProperty, "Fg.Muted");
                    box.TextChanged += (s, e) => Set(box.Text);
                    return box;
                }
            }
        }

        private void AddRow()
        {
            if (_list == null) return;
            var item = _policy?.NewRow(Def) ?? Activator.CreateInstance(Def.ElementType);
            _list.Add(item);
            Changed();
            Rebuild();
            // Start typing in the new row's first text cell: its text (a default like *) selected, so typing replaces it.
            int newRow = _itemRows.Count > 0 ? _itemRows[_itemRows.Count - 1] : -1;
            var first = _grid.Children.OfType<FrameworkElement>()
                .Where(e => Grid.GetRow(e) == newRow)
                .Select(e => e as TextBox ?? (e as SuggestBox)?.Box)
                .FirstOrDefault(t => t != null);
            if (first == null) return;
            // Once the new row is laid out: focus before that does not take.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                Keyboard.Focus(first);
                first.SelectAll();
                first.BringIntoView();
            }));
        }

        private void Move(object item, int delta)
        {
            int i = _list.IndexOf(item);
            int j = i + delta;
            if (i < 0 || j < 0 || j >= _list.Count) return;
            _list.RemoveAt(i);
            _list.Insert(j, item);
            Changed();
            Rebuild();
        }

        private void Remove(object item)
        {
            _list.Remove(item);
            Changed();
            Rebuild();
        }

        private static DataTemplate MakeSwatchTemplate()
        {
            var swatch = new FrameworkElementFactory(typeof(Border));
            swatch.SetValue(WidthProperty, 12.0);
            swatch.SetValue(HeightProperty, 12.0);
            swatch.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            swatch.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            swatch.SetResourceReference(Border.BorderBrushProperty, "Border.Input");
            swatch.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
            swatch.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            swatch.SetBinding(Border.BackgroundProperty, new Binding(nameof(SuggestionChoice.Swatch)));
            swatch.SetBinding(VisibilityProperty, new Binding(nameof(SuggestionChoice.SwatchVisibility)));
            var label = new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, new Binding(nameof(SuggestionChoice.Label)));
            label.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            panel.AppendChild(swatch);
            panel.AppendChild(label);
            var template = new DataTemplate { VisualTree = panel };
            template.Seal();
            return template;
        }
    }
}
