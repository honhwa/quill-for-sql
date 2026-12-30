using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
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
        /// Rows as cards (My Servers): each one line until clicked, then a form with each field's help beside it.
        /// Asked with a null row to learn whether the table is shown so (its Title: the add button's text); null: a
        /// plain table.
        /// </summary>
        CardFace Card(OptionDef table, object row);
    }

    /// <summary>A card's line while it is closed: what it is, where, its color, and what it does.</summary>
    internal sealed class CardFace
    {
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        /// <summary>The dot's color (#RRGGBB), or null for an empty dot.</summary>
        public string Color { get; set; }
        public string ColorTip { get; set; }
        public string Summary { get; set; } = "";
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
        private readonly Border _frame;
        private readonly Grid _grid = new Grid();
        private IList _list;
        private string _snapshot;
        // Cards (ITablePolicy.Card): the one open, the lines to update as its fields change, its first text box.
        private readonly StackPanel _cards = new StackPanel();
        private object _open;
        /// <summary>Screenshot mode (--open-card table:n): the card to show open, once, as "environments:0".</summary>
        internal static string OpenAtStart;
        private readonly List<Action> _faces = new List<Action>();
        private TextBox _openFirst;

        public TableEditor(OptionRow row, ITablePolicy policy)
        {
            _row = row;
            _policy = policy;
            _frame = new Border { Child = _grid, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(0, 2, 0, 2) };
            _frame.SetResourceReference(Border.BorderBrushProperty, "Border.Default");
            _frame.SetResourceReference(Border.BackgroundProperty, "Bg.Window");
            Children.Add(_frame);
            var add = new Button { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 12, 4) };
            string adds = _policy?.Card(row.Def, null)?.Title;
            add.Content = new TextBlock { Text = "+  " + (string.IsNullOrEmpty(adds) ? "Add a row" : adds) };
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
            foreach (var face in _faces) face();
        }

        private bool Cards => _policy?.Card(Def, null) != null;

        private void Rebuild()
        {
            _list = Current;
            _snapshot = Snapshot(_list);
            _grid.Children.Clear();
            _grid.RowDefinitions.Clear();
            _grid.ColumnDefinitions.Clear();
            _cards.Children.Clear();
            _faces.Clear();
            _openFirst = null;
            if (_list == null) return;
            if (Cards)
            {
                _frame.Child = _cards;
                BuildCards();
                return;
            }
            _frame.Child = _grid;
            var columns = Def.Columns;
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
                _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int gridRow = r + 1;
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
            }
        }

        // ---------------------------------------------------------------- cards

        private void BuildCards()
        {
            if (_list.Count == 0)
            {
                var none = new TextBlock { Text = "None yet.", Margin = new Thickness(12, 8, 8, 8) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
                _cards.Children.Add(none);
                return;
            }
            if (_open != null && !_list.Contains(_open)) _open = null;
            int colon = OpenAtStart?.LastIndexOf(':') ?? -1;
            if (colon > 0 && string.Equals(OpenAtStart.Substring(0, colon), Def.Path, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(OpenAtStart.Substring(colon + 1), out int at) && at >= 0 && at < _list.Count)
            {
                _open = _list[at];
                OpenAtStart = null;
            }
            for (int r = 0; r < _list.Count; r++)
            {
                if (r > 0)
                {
                    var rule = new Border { Height = 1, Margin = new Thickness(10, 0, 10, 0) };
                    rule.SetResourceReference(Border.BackgroundProperty, "Border.Default");
                    _cards.Children.Add(rule);
                }
                _cards.Children.Add(Card(_list[r], r));
            }
        }

        /// <summary>One row as a card: its line (click to open or close), and while open its form.</summary>
        private FrameworkElement Card(object item, int index)
        {
            bool open = ReferenceEquals(item, _open);
            var card = new StackPanel();

            var line = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            foreach (var w in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var chevron = new TextBlock
            {
                Text = open ? "\uE70D" : "\uE76C",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 9,
                Width = 12,
                Margin = new Thickness(12, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            chevron.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Muted");
            var dot = new Ellipse { Width = 10, Height = 10, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, StrokeThickness = 1 };
            var title = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Strong");
            var detail = new TextBlock { Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Muted");
            var summary = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            summary.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(Action("\uE74A", "Move up", index > 0, () => Move(item, -1)));
            actions.Children.Add(Action("\uE74B", "Move down", index < _list.Count - 1, () => Move(item, 1)));
            actions.Children.Add(Action("\uE74D", "Remove", _policy?.CanRemove(Def, item) ?? true, () => Remove(item)));
            // The buttons only on the open card and the one under the pointer.
            actions.Visibility = open ? Visibility.Visible : Visibility.Hidden;
            int col = 0;
            foreach (var part in new FrameworkElement[] { chevron, dot, title, detail, summary, actions })
            {
                Grid.SetColumn(part, col++);
                line.Children.Add(part);
            }

            void Face()
            {
                var face = _policy?.Card(Def, item) ?? new CardFace();
                title.Text = face.Title;
                detail.Text = face.Detail;
                summary.Text = face.Summary;
                var fill = ColorField.Brush(face.Color);
                dot.Fill = fill ?? Brushes.Transparent;
                if (fill == null) dot.SetResourceReference(Shape.StrokeProperty, "Fg.Faint");
                else dot.Stroke = null;
                dot.ToolTip = string.IsNullOrEmpty(face.ColorTip) ? null : face.ColorTip;
            }
            Face();
            _faces.Add(Face);

            var bar = new Border { Child = line, Padding = new Thickness(0, 9, 0, 9), Background = Brushes.Transparent };
            bar.MouseEnter += (s, e) =>
            {
                bar.SetResourceReference(Border.BackgroundProperty, "Bg.Hover");
                actions.Visibility = Visibility.Visible;
            };
            bar.MouseLeave += (s, e) =>
            {
                bar.Background = Brushes.Transparent;
                if (!ReferenceEquals(item, _open)) actions.Visibility = Visibility.Hidden;
            };
            bar.MouseLeftButtonUp += (s, e) =>
            {
                _open = open ? null : item;
                Rebuild();
                if (_open != null) FocusOpen(select: false);
            };
            card.Children.Add(bar);
            if (open) card.Children.Add(Form(item));
            return card;
        }

        /// <summary>
        /// The open card's fields, one a line, then the check boxes together, then one line of help: what the field
        /// under the pointer does, else the one being typed in (blank for neither).
        /// </summary>
        private FrameworkElement Form(object item)
        {
            var grid = new Grid { Margin = new Thickness(42, 2, 16, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 110 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var help = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, MinHeight = 32, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
            help.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
            ColumnDef pointed = null, typing = null;
            void ShowHelp()
            {
                var c = pointed ?? typing;
                help.Inlines.Clear();
                if (c == null || string.IsNullOrEmpty(c.Description)) return;
                var name = new Run(c.Label + ": ") { FontWeight = FontWeights.SemiBold };
                name.SetResourceReference(TextElement.ForegroundProperty, "Fg.Muted");
                help.Inlines.Add(name);
                help.Inlines.Add(new Run(c.Description));
            }
            void Explains(FrameworkElement e, ColumnDef c)
            {
                e.MouseEnter += (s, a) => { pointed = c; ShowHelp(); };
                e.MouseLeave += (s, a) => { if (pointed == c) pointed = null; ShowHelp(); };
                e.IsKeyboardFocusWithinChanged += (s, a) =>
                {
                    if (e.IsKeyboardFocusWithin) typing = c;
                    else if (typing == c) typing = null;
                    ShowHelp();
                };
            }

            int row = 0;
            foreach (var c in Def.Columns.Where(x => x.Kind != OptionKind.Bool))
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock { Text = c.Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 16, 4) };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Muted");
                var cell = Cell(item, c);
                cell.Width = cell is ComboBox ? 220 : 340;
                cell.HorizontalAlignment = HorizontalAlignment.Left;
                cell.Margin = new Thickness(0, 3, 0, 3);
                cell.VerticalAlignment = VerticalAlignment.Center;
                if (_openFirst == null) _openFirst = cell as TextBox ?? (cell as SuggestBox)?.Box;
                Explains(label, c);
                Explains(cell, c);
                Grid.SetRow(label, row);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, 1);
                grid.Children.Add(label);
                grid.Children.Add(cell);
                row++;
            }
            var flags = Def.Columns.Where(x => x.Kind == OptionKind.Bool).ToList();
            if (flags.Count > 0)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var boxes = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var c in flags)
                {
                    var cell = Cell(item, c);
                    if (cell is CheckBox box)
                    {
                        box.Content = c.Label;
                        box.HorizontalAlignment = HorizontalAlignment.Left;
                        box.ToolTip = null; // the help line says it
                    }
                    cell.Margin = new Thickness(0, 2, 24, 2);
                    Explains(cell, c);
                    boxes.Children.Add(cell);
                }
                Grid.SetRow(boxes, row++);
                Grid.SetColumn(boxes, 1);
                grid.Children.Add(boxes);
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(help, row);
            Grid.SetColumn(help, 1);
            grid.Children.Add(help);
            return grid;
        }

        private void FocusOpen(bool select)
        {
            var first = _openFirst;
            if (first == null) return;
            // Once laid out: focus before that does not take.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                Keyboard.Focus(first);
                if (select) first.SelectAll();
                else first.CaretIndex = first.Text.Length;
                first.BringIntoView();
            }));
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
            if (Cards) _open = item;
            Changed();
            Rebuild();
            if (Cards)
            {
                FocusOpen(select: true);
                return;
            }
            // Start typing in the new row's first text cell: its text (a default like *) selected, so typing replaces it.
            var first = _grid.Children.OfType<FrameworkElement>()
                .Where(e => Grid.GetRow(e) == _list.Count)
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
