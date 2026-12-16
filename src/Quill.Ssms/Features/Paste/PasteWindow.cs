using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Quill.Core.Completion;
using Quill.Core.Results;
using Quill.Ssms.Features.Tabs;

namespace Quill.Ssms.Features.Paste
{
    /// <summary>
    /// Paste as INSERT's window: the table (suggested from the query window's database, a table with every copied
    /// column picked or listed first; a #name is a temp table, created for the rows), and for each column whether it
    /// goes in, its name and its type, over the first rows. Edits the plan; true when Paste was pressed.
    /// </summary>
    internal sealed class PasteWindow : Window
    {
        private const int PreviewRows = 8;
        private const int MaxSuggestions = 100;
        /// <summary>How wide the columns start, at most: more scroll sideways (the window can be made wider).</summary>
        private const double ColumnsWidth = 940;

        private const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <ControlTemplate x:Key='ComboToggle' TargetType='ToggleButton'>
    <Border x:Name='Bd' Background='{DynamicResource Bg.Input}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='1' CornerRadius='3' SnapsToDevicePixels='True'>
      <Path Data='M 0,0 L 4,4 L 8,0' Stroke='{DynamicResource Fg.Muted}' StrokeThickness='1.4' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,1,8,0' />
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Faint}' /></Trigger>
      <Trigger Property='IsChecked' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>
  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid SnapsToDevicePixels='True'>
            <ToggleButton Template='{StaticResource ComboToggle}' Focusable='False' ClickMode='Press'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}' />
            <TextBox x:Name='PART_EditableTextBox' Margin='1,1,22,1' Padding='4,0,0,0' VerticalContentAlignment='Center' Background='Transparent'
                     BorderThickness='0' Foreground='{TemplateBinding Foreground}' CaretBrush='{TemplateBinding Foreground}'
                     SelectionBrush='{DynamicResource Bg.Selected}' />
            <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
              <Border Background='{DynamicResource Bg.Popup}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='1' CornerRadius='3'
                      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='{TemplateBinding MaxDropDownHeight}' Margin='0,2,0,0' Padding='2'>
                <ScrollViewer CanContentScroll='True'><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained' /></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Padding' Value='7,4' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='2' Padding='{TemplateBinding Padding}'><ContentPresenter /></Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' /></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ListBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Padding' Value='8,4' />
    <Setter Property='Focusable' Value='False' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ListBoxItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='2' Padding='{TemplateBinding Padding}'><ContentPresenter /></Border>
          <ControlTemplate.Triggers>
            <MultiTrigger>
              <MultiTrigger.Conditions>
                <Condition Property='IsMouseOver' Value='True' />
                <Condition Property='IsEnabled' Value='True' />
              </MultiTrigger.Conditions>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' />
            </MultiTrigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='ScrollThumb' TargetType='Thumb'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Border x:Name='T' CornerRadius='4' Background='{DynamicResource Scroll.Thumb}' />
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='T' Property='Background' Value='{DynamicResource Scroll.ThumbHover}' /></Trigger>
            <Trigger Property='IsDragging' Value='True'><Setter TargetName='T' Property='Background' Value='{DynamicResource Scroll.ThumbHover}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='ScrollPage' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False' />
    <Setter Property='Template'>
      <Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent' /></ControlTemplate></Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='Width' Value='10' />
    <Setter Property='MinWidth' Value='10' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='Transparent'>
            <Track x:Name='PART_Track' IsDirectionReversed='True' Margin='2'>
              <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageUpCommand' /></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource ScrollThumb}' /></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageDownCommand' /></Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto' />
        <Setter Property='MinWidth' Value='0' />
        <Setter Property='Height' Value='10' />
        <Setter Property='MinHeight' Value='10' />
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='ScrollBar'>
              <Grid Background='Transparent'>
                <Track x:Name='PART_Track' IsDirectionReversed='False' Margin='2'>
                  <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageLeftCommand' /></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Style='{StaticResource ScrollThumb}' /></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageRightCommand' /></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>
</ResourceDictionary>";

        private sealed class ColumnControls
        {
            public PasteColumn Column;
            public CheckBox Include;
            public TextBox Name;
            public ComboBox Type;
            public List<UIElement> Dimmed = new List<UIElement>();
        }

        private readonly PastePlan _plan;
        private readonly TabTheme _t;
        private readonly List<DbObject> _tables;
        private readonly List<DbObject> _matching;
        private readonly TextBox _table;
        private readonly Popup _popup;
        private readonly ListBox _list = new ListBox();
        private readonly TextBlock _tableHint;
        private readonly TextBlock _tempTip;
        private readonly Grid _grid = new Grid();
        private readonly List<ColumnControls> _columns = new List<ColumnControls>();
        private readonly Button _paste;
        private DbObject _applied;
        private bool _settingTable;
        private bool _ok;

        private PasteWindow(PastePlan plan, IList<DbObject> tables)
        {
            _plan = plan;
            _t = TabTheme.Current();
            _tables = (tables ?? new List<DbObject>()).Where(o => o.Kind == DbObjectKind.Table || o.Kind == DbObjectKind.View)
                .OrderBy(o => o.Kind).ThenBy(Label, StringComparer.OrdinalIgnoreCase).ToList();
            _matching = plan.TablesWithAllColumns(_tables);

            Title = "Quill: Paste as INSERT";
            SizeToContent = SizeToContent.WidthAndHeight;
            MinWidth = 520;
            MaxWidth = Math.Max(640, SystemParameters.WorkArea.Width * 0.95);
            MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height * 0.85);
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = _t.Window;
            Foreground = _t.Text;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;

            Resources["Bg.Input"] = _t.Input;
            Resources["Border.Input"] = _t.Border;
            Resources["Border.Focus"] = _t.Accent;
            Resources["Fg.Default"] = _t.Text;
            Resources["Fg.Muted"] = _t.Muted;
            Resources["Fg.Faint"] = _t.Faint;
            Resources["Bg.Hover"] = _t.Hover;
            Resources["Bg.Selected"] = _t.Selected;
            Resources["Bg.Popup"] = _t.Header;
            Resources["Scroll.Thumb"] = _t.Faint;
            Resources["Scroll.ThumbHover"] = _t.Muted;
            Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(StylesXaml));

            var root = new DockPanel { Margin = new Thickness(18, 14, 18, 14) };

            // The table
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(top, Dock.Top);
            var tableRow = new DockPanel();
            tableRow.Children.Add(Docked(new TextBlock { Text = "Table", Foreground = _t.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }, Dock.Left));
            _table = ThemedTextBox("");
            _table.Width = 340;
            tableRow.Children.Add(Docked(_table, Dock.Left));
            _tempTip = new TextBlock
            {
                Text = "or a #name, for a new temp table",
                Foreground = _t.Faint,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            tableRow.Children.Add(_tempTip);
            top.Children.Add(tableRow);
            _tableHint = new TextBlock { Foreground = _t.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), FontSize = 11.5 };
            top.Children.Add(_tableHint);
            root.Children.Add(top);

            _list.Background = _t.Header;
            _list.BorderThickness = new Thickness(0);
            _list.Focusable = false;
            _list.MaxHeight = 300;
            _list.MinWidth = 340;
            _list.MaxWidth = 560;
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.PreviewMouseLeftButtonUp += (s, e) =>
            {
                var item = ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (item?.Tag is DbObject t) Accept(t);
            };
            _popup = new Popup
            {
                PlacementTarget = _table,
                Placement = PlacementMode.Bottom,
                AllowsTransparency = true,
                StaysOpen = true,
                Child = new Border { Background = _t.Header, BorderBrush = _t.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(2), Margin = new Thickness(0, 2, 0, 0), Child = _list },
            };
            _table.TextChanged += (s, e) => OnTableTyped();
            _table.PreviewKeyDown += OnTableKey;
            _table.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (!_popup.IsOpen) ShowSuggestions();
            };
            _table.LostKeyboardFocus += (s, e) => _popup.IsOpen = false;
            Deactivated += (s, e) => _popup.IsOpen = false;
            LocationChanged += (s, e) => _popup.IsOpen = false;

            // The buttons
            var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            _paste = _t.Button("Paste", accent: true);
            _paste.IsDefault = true;
            _paste.Click += (s, e) =>
            {
                _ok = true;
                Close();
            };
            var cancel = _t.Button("Cancel");
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(8, 0, 0, 0);
            cancel.Click += (s, e) => Close();
            buttons.Children.Add(_paste);
            buttons.Children.Add(cancel);
            bottom.Children.Add(buttons);
            int count = plan.Rows.Rows.Count;
            bottom.Children.Add(new TextBlock
            {
                Text = (count == 1 ? "1 row" : count + " rows") + (count > PreviewRows ? $", the first {PreviewRows} shown" : "") +
                    ". Untick a column to leave it out; pick a type or type any other.",
                Foreground = _t.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 16, 0),
            });
            root.Children.Add(bottom);

            // The columns
            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _grid,
                Padding = new Thickness(0, 0, 0, 4),
                MaxWidth = ColumnsWidth,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            root.Children.Add(scroll);
            // Sized to the columns once, up to ColumnsWidth; after that the window's size is the user's.
            ContentRendered += (s, e) =>
            {
                SizeToContent = SizeToContent.Manual;
                scroll.MaxWidth = double.PositiveInfinity;
                scroll.HorizontalAlignment = HorizontalAlignment.Stretch;
            };
            Content = root;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && _popup.IsOpen)
                {
                    _popup.IsOpen = false;
                    e.Handled = true;
                }
            };

            if (_matching.Count == 1)
            {
                // The one table with every copied column: picked.
                SetTable(_matching[0]);
            }
            else
            {
                BuildColumns();
                UpdateTableHint();
            }
            Loaded += (s, e) =>
            {
                _table.Focus();
                _table.SelectAll();
                // Several tables have every copied column: show them, to pick one.
                if (_matching.Count > 1)
                    Dispatcher.BeginInvoke(new Action(ShowSuggestions), System.Windows.Threading.DispatcherPriority.ContextIdle);
            };
        }

        /// <summary>Shows the window for <paramref name="plan"/>; false when cancelled.</summary>
        public static bool Ask(PastePlan plan, IList<DbObject> tables)
        {
            var w = new PasteWindow(plan, tables);
            TabTheme.OwnBySsms(w);
            w.ShowDialog();
            if (!w._ok) return false;
            w.Collect();
            return true;
        }

        // ---------------------------------------------------------------- the table

        private static string Label(DbObject o) => o.Schema + "." + o.Name;

        /// <summary>The name typed is a temp table's (#name): created for the rows, nothing to suggest.</summary>
        private bool Temp => PastePlan.IsTempName(_table.Text);

        private static string Typed(DbObject o)
        {
            var bracketing = QuillHost.Engine.Settings.Completion.Bracketing;
            return Identifiers.Format(o.Schema, bracketing) + "." + Identifiers.Format(o.Name, bracketing);
        }

        /// <summary>The table the text names (schema.table or table), or null.</summary>
        private DbObject Named(string text)
        {
            var parts = (text ?? "").Split('.').Select(p => Identifiers.Unquote(p.Trim())).ToList();
            if (parts.Count == 2)
                return _tables.FirstOrDefault(o => string.Equals(o.Schema, parts[0], StringComparison.OrdinalIgnoreCase) && string.Equals(o.Name, parts[1], StringComparison.OrdinalIgnoreCase));
            if (parts.Count == 1 && parts[0].Length > 0)
                return _tables.Where(o => string.Equals(o.Name, parts[0], StringComparison.OrdinalIgnoreCase))
                    .OrderBy(o => !string.Equals(o.Schema, "dbo", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            return null;
        }

        private void SetTable(DbObject table)
        {
            _settingTable = true;
            try
            {
                _table.Text = Typed(table);
                _table.CaretIndex = _table.Text.Length;
            }
            finally
            {
                _settingTable = false;
            }
            Apply(table);
        }

        private void Apply(DbObject table)
        {
            if (ReferenceEquals(table, _applied)) return;
            _applied = table;
            if (table != null) _plan.UseTable(table);
            else _plan.ForgetTable();
            BuildColumns();
            UpdateTableHint();
        }

        private void Accept(DbObject table)
        {
            SetTable(table);
            _popup.IsOpen = false;
        }

        private void OnTableTyped()
        {
            if (_settingTable) return;
            if (Temp)
            {
                _popup.IsOpen = false;
                Apply(null);
            }
            else
            {
                Apply(Named(_table.Text));
                ShowSuggestions();
            }
            UpdateTableHint();
        }

        private void UpdateTableHint()
        {
            bool temp = Temp;
            _tempTip.Visibility = temp ? Visibility.Collapsed : Visibility.Visible;
            if (temp)
            {
                _tableHint.Text = "A new temp table for the rows: dropped first if it exists, then created with the columns ticked below.";
                return;
            }
            if (_tables.Count == 0)
                _tableHint.Text = "No table names to suggest (the query window isn't connected, or they are still loading). Type a name, or leave it empty to type it in the editor.";
            else if (_applied != null && _matching.Contains(_applied))
                _tableHint.Text = Label(_applied) + " has every column you copied" + (_matching.Count > 1 ? $" (so do {_matching.Count - 1} more, listed first)." : ".");
            else if (_applied != null)
                _tableHint.Text = "Types come from " + Label(_applied) + ".";
            else if (_matching.Count > 1)
                _tableHint.Text = _matching.Count + " tables have every column you copied: they are listed first.";
            else
                _tableHint.Text = "Leave it empty to type the name in the editor after pasting.";
        }

        private void ShowSuggestions()
        {
            if (Temp || _tables.Count == 0 || !_table.IsKeyboardFocused) return;
            string typed = _table.Text.Trim();
            int Score(DbObject o)
            {
                if (typed.Length == 0) return 5;
                int a = CompletionMatcher.Score(Label(o), typed), b = CompletionMatcher.Score(o.Name, typed);
                return a < 0 ? b : b < 0 ? a : Math.Min(a, b);
            }
            var matching = _matching.Select(o => (o, s: Score(o))).Where(x => x.s >= 0).Select(x => x.o).ToList();
            var others = _tables.Where(o => !_matching.Contains(o)).Select(o => (o, s: Score(o))).Where(x => x.s >= 0)
                .OrderBy(x => x.s).ThenBy(x => Label(x.o), StringComparer.OrdinalIgnoreCase).Select(x => x.o).Take(MaxSuggestions).ToList();

            _list.Items.Clear();
            if (matching.Count > 0)
            {
                _list.Items.Add(Header(matching.Count == 1 ? "Has every column you copied" : "Have every column you copied"));
                foreach (var o in matching) _list.Items.Add(Item(o));
                if (others.Count > 0) _list.Items.Add(Header("Other tables"));
            }
            foreach (var o in others) _list.Items.Add(Item(o));
            if (_list.Items.Count == 0 || (_applied != null && matching.Count + others.Count == 1 && Named(_table.Text) != null))
            {
                _popup.IsOpen = false;
                return;
            }
            _list.SelectedIndex = typed.Length > 0 ? FirstItem() : -1;
            _popup.IsOpen = true;
        }

        private ListBoxItem Header(string text) => new ListBoxItem
        {
            IsEnabled = false,
            Padding = new Thickness(8, 6, 8, 2),
            Content = new TextBlock { Text = text, Foreground = _t.Faint, FontSize = 11 },
        };

        private ListBoxItem Item(DbObject o)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text = Label(o), Foreground = _t.Text });
            line.Children.Add(new TextBlock
            {
                Text = (o.Kind == DbObjectKind.View ? "view, " : "") + (o.Columns.Count == 1 ? "1 column" : o.Columns.Count + " columns"),
                Foreground = _t.Faint,
                FontSize = 11,
                Margin = new Thickness(10, 1, 0, 0),
            });
            return new ListBoxItem { Content = line, Tag = o };
        }

        private int FirstItem()
        {
            for (int i = 0; i < _list.Items.Count; i++)
                if (((ListBoxItem)_list.Items[i]).IsEnabled) return i;
            return -1;
        }

        private void OnTableKey(object sender, KeyEventArgs e)
        {
            if (!_popup.IsOpen)
            {
                if (e.Key == Key.Down)
                {
                    ShowSuggestions();
                    e.Handled = _popup.IsOpen;
                }
                return;
            }
            switch (e.Key)
            {
                case Key.Down:
                case Key.Up:
                    int step = e.Key == Key.Down ? 1 : -1;
                    int i = _list.SelectedIndex;
                    do i += step; while (i >= 0 && i < _list.Items.Count && !((ListBoxItem)_list.Items[i]).IsEnabled);
                    if (i >= 0 && i < _list.Items.Count)
                    {
                        _list.SelectedIndex = i;
                        _list.ScrollIntoView(_list.Items[i]);
                    }
                    e.Handled = true;
                    break;
                case Key.Enter:
                case Key.Tab:
                    if ((_list.SelectedItem as ListBoxItem)?.Tag is DbObject t)
                    {
                        Accept(t);
                        e.Handled = e.Key == Key.Enter;
                    }
                    else _popup.IsOpen = false;
                    break;
            }
        }

        // ---------------------------------------------------------------- the columns

        private void BuildColumns()
        {
            _grid.Children.Clear();
            _grid.ColumnDefinitions.Clear();
            _grid.RowDefinitions.Clear();
            _columns.Clear();
            int shown = Math.Min(PreviewRows, _plan.Rows.Rows.Count);
            for (int r = 0; r < 4 + shown; r++) _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int c = 0; c < _plan.Columns.Count; c++)
            {
                var col = _plan.Columns[c];
                _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 130, MaxWidth = 280 });
                var cc = new ColumnControls { Column = col };

                cc.Include = new CheckBox { IsChecked = col.Include, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Insert this column" };
                cc.Name = ThemedTextBox(col.Name);
                cc.Name.MinWidth = 100;
                cc.Name.MaxWidth = 230;
                var head = new DockPanel { Margin = new Thickness(0, 0, 12, 5) };
                head.Children.Add(Docked(cc.Include, Dock.Left));
                head.Children.Add(cc.Name);
                Place(head, 0, c);

                var choices = col.Choices.ToList();
                if (!choices.Contains(col.Type, StringComparer.OrdinalIgnoreCase)) choices.Insert(0, col.Type);
                cc.Type = new ComboBox { IsEditable = true, ItemsSource = choices, Text = col.Type, Margin = new Thickness(0, 0, 12, 4), MaxDropDownHeight = 260 };
                bool question = col.Note == null && col.Question != null && !col.FromTable;
                if (question) cc.Type.Resources["Border.Input"] = _t.Warning;
                Place(cc.Type, 1, c);

                var noteText = new TextBlock
                {
                    Text = col.Note ?? (question ? col.Question : ""),
                    Foreground = question ? _t.Warning : _t.Muted,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 170,
                    FontSize = 11.5,
                    Margin = new Thickness(2, 0, 12, 6),
                };
                Place(noteText, 2, c);
                if (question)
                {
                    // Once a type is chosen (picked from the list, even the same one, or typed), the question is answered.
                    string initial = col.Type;
                    void Answered()
                    {
                        noteText.Visibility = Visibility.Hidden;
                        cc.Type.Resources.Remove("Border.Input");
                    }
                    cc.Type.DropDownClosed += (s, e) => Answered();
                    cc.Type.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) =>
                    {
                        if (!string.Equals(cc.Type.Text.Trim(), initial, StringComparison.OrdinalIgnoreCase)) Answered();
                    }));
                }

                var line = new Border { Height = 1, Background = _t.Border, Margin = new Thickness(0, 0, 12, 4) };
                Place(line, 3, c);
                cc.Dimmed.Add(cc.Name);
                cc.Dimmed.Add(cc.Type);
                for (int r = 0; r < shown; r++)
                {
                    string v = _plan.Rows.Rows[r][c];
                    bool isNull = v == "NULL";
                    var cell = new TextBlock
                    {
                        Text = (v ?? "").Replace("\r", " ").Replace("\n", " "),
                        FontFamily = _t.Mono,
                        FontSize = _t.MonoSize - 0.5,
                        Foreground = isNull ? _t.Faint : _t.Text,
                        FontStyle = isNull ? FontStyles.Italic : FontStyles.Normal,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 260,
                        Margin = new Thickness(2, 1, 12, 1),
                        ToolTip = v != null && v.Length > 30 ? v : null,
                    };
                    Place(cell, 4 + r, c);
                    cc.Dimmed.Add(cell);
                }

                cc.Include.Checked += (s, e) => Dim(cc);
                cc.Include.Unchecked += (s, e) => Dim(cc);
                Dim(cc);
                _columns.Add(cc);
            }
        }

        private void Dim(ColumnControls cc)
        {
            bool on = cc.Include.IsChecked == true;
            foreach (var e in cc.Dimmed) e.Opacity = on ? 1 : 0.4;
            _paste.IsEnabled = _columns.Concat(new[] { cc }).Distinct().Any(x => x.Include.IsChecked == true);
        }

        /// <summary>The window's choices into the plan.</summary>
        private void Collect()
        {
            _plan.Table = _table.Text.Trim();
            foreach (var cc in _columns)
            {
                cc.Column.Include = cc.Include.IsChecked == true;
                if (cc.Name.Text.Trim().Length > 0) cc.Column.Name = cc.Name.Text.Trim();
                if (cc.Type.Text.Trim().Length > 0) cc.Column.Type = cc.Type.Text.Trim();
            }
        }

        // ---------------------------------------------------------------- helpers

        private void Place(UIElement e, int row, int column)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            _grid.Children.Add(e);
        }

        private static UIElement Docked(UIElement e, Dock dock)
        {
            DockPanel.SetDock(e, dock);
            return e;
        }

        private TextBox ThemedTextBox(string text) => new TextBox
        {
            Text = text ?? "",
            Padding = new Thickness(4, 3, 4, 3),
            Background = _t.Input,
            Foreground = _t.Text,
            CaretBrush = _t.Text,
            BorderBrush = _t.Border,
            SelectionBrush = _t.Selected,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
    }
}
