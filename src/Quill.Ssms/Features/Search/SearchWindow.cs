using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Quill.Core.Completion;
using Quill.Core.Search;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Features.Highlight;
using Quill.Ssms.Features.History;
using Quill.Ssms.Features.Tabs;

namespace Quill.Ssms.Features.Search
{
    /// <summary>
    /// Quill > Find in Database: searches a server's objects (names, definitions, columns; jobs) as you type. The
    /// servers are those of the open query windows, with their sign-ins (Windows or SQL Server logins, as completion).
    /// Each database is searched on its own pooled connection, a few at a time, live (no index to build); results
    /// come in as each finishes, one row per object. The preview shows the SQL (or a script for a table, key,
    /// synonym...) with every match marked; Enter or Open in New Query opens it (procedures and the like as ALTER)
    /// on the same server and database with the match selected. One non-modal window, in the editor's colors.
    /// </summary>
    internal sealed class SearchWindow : Window
    {
        private const int MinChars = 2;
        private const int AtOnce = 4;

        private static SearchWindow _instance;

        // The choices, kept for the session.
        private static bool _wholeWord;
        private static bool _wildcards;
        private static bool _matchCase;
        private static SearchKinds _kinds = SearchKinds.All;
        private static SearchMatch _matchOn = SearchMatch.All;
        private static readonly Dictionary<string, HashSet<string>> Picked = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<DatabaseChoice>> KnownDatabases = new Dictionary<string, List<DatabaseChoice>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Servers whose Agent jobs could not be read (no msdb, no permission): not tried again this session.</summary>
        private static readonly HashSet<string> NoJobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='DropButton' TargetType='ToggleButton'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='Cursor' Value='Hand' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToggleButton'>
          <Border x:Name='Bd' Background='{DynamicResource Bg.Input}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='1' CornerRadius='3' Padding='8,0,8,0' SnapsToDevicePixels='True'>
            <DockPanel>
              <Path DockPanel.Dock='Right' Data='M 0,0 L 4,4 L 8,0' Stroke='{DynamicResource Fg.Muted}' StrokeThickness='1.4' VerticalAlignment='Center' Margin='10,1,0,0' />
              <ContentPresenter VerticalAlignment='Center' />
            </DockPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Faint}' /></Trigger>
            <Trigger Property='IsChecked' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Recent' TargetType='ListBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='HorizontalContentAlignment' Value='Stretch' />
    <Setter Property='Cursor' Value='Hand' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ListBoxItem'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='3' Padding='8,5,6,5' SnapsToDevicePixels='True'>
            <ContentPresenter />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' /></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Quiet' TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Muted}' />
    <Setter Property='Cursor' Value='Hand' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='3' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' />
              <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='QuietToggle' TargetType='ToggleButton'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Muted}' />
    <Setter Property='Cursor' Value='Hand' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToggleButton'>
          <Border x:Name='Bd' Background='Transparent' CornerRadius='3'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' />
              <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' />
              <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

        /// <summary>A server to search: an open query window's connection.</summary>
        private sealed class ServerChoice
        {
            public SsmsConnection Connection;
            /// <summary>The database the window is using.</summary>
            public string Database;
            public bool Supported => Connection.Supported;
            public string Label => Connection.Server + "  (" + (Connection.AuthenticationType == 0 ? "Windows" : Connection.AuthenticationType == 1 ? Connection.User : "sign-in not supported") + ")";
            public override string ToString() => Label;
        }

        private sealed class DatabaseChoice
        {
            public string Name;
            public bool System;
        }

        private readonly TabTheme _t = TabTheme.Current();
        private readonly TextBox _search = new TextBox { FontSize = 14, MinHeight = 30, Padding = new Thickness(6, 0, 34, 0) };
        private readonly TextBlock _placeholder;
        private readonly ToggleButton _matchCaseChip;
        private readonly ToggleButton _wholeWordChip;
        private readonly ToggleButton _wildcardsChip;
        private readonly ToggleButton _namesChip;
        private readonly ToggleButton _definitionsChip;
        private readonly ToggleButton _columnsChip;
        private readonly ComboBox _server = new ComboBox { MinWidth = 240 };
        private readonly ToggleButton _databasesButton = new ToggleButton { MinWidth = 170 };
        private readonly Popup _databasesPopup = new Popup();
        private readonly StackPanel _databasesList = new StackPanel();
        private readonly ToggleButton _typesButton = new ToggleButton { MinWidth = 150 };
        private readonly Popup _typesPopup = new Popup();
        private readonly Dictionary<SearchKinds, CheckBox> _typeBoxes = new Dictionary<SearchKinds, CheckBox>();
        private readonly ListView _list = new ListView();
        private readonly ObservableCollection<SearchHit> _rows = new ObservableCollection<SearchHit>();
        private readonly ListCollectionView _view;
        private readonly TextBlock _empty = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _previewTitle = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _previewWhere = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _matchPosition = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        private readonly Button _previous = MakeButton("‹");
        private readonly Button _next = MakeButton("›");
        private readonly Button _open = MakeButton("_Open in New Query");
        private readonly Button _copy = MakeButton("Copy _Name");
        private readonly RichTextBox _preview = new RichTextBox();
        private readonly TextBlock _previewEmpty = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, TextAlignment = TextAlignment.Center };
        private readonly SqlPreview _sqlPreview;
        private readonly double _lineHeight;
        private readonly DispatcherTimer _debounce;
        private SqlColors _sql;
        private KeyHook _keys;

        // Recent searches: in place of the results while the box is empty, and under the clock in the box.
        private static SearchHistory _history;
        private readonly ToggleButton _historyButton = new ToggleButton { Width = 26, Height = 24, Focusable = false, ToolTip = "Recent searches (Alt+Down)" };
        private readonly Popup _historyPopup = new Popup();
        private readonly ListBox _recentDrop = new ListBox();
        private readonly ListBox _recent = new ListBox();
        private readonly Border _recentPanel = new Border();
        private readonly DispatcherTimer _settle;
        private int _settleVersion;

        private List<ServerChoice> _servers = new List<ServerChoice>();
        private List<DatabaseChoice> _databases;
        private HashSet<string> _picked;
        private bool _searchWhenLoaded;
        private bool _building;
        private CancellationTokenSource _running;
        private int _version;
        private SearchPattern _shownPattern;
        private readonly Dictionary<string, string> _scripts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource _previewLoad;
        private SearchHit _previewHit;
        private string _previewText;
        private List<KeyValuePair<int, int>> _previewMarks = new List<KeyValuePair<int, int>>();
        private int _matchIndex;
        private string _sortBy;
        private bool _sortDescending;

        private SearchWindow()
        {
            Title = "Quill - Find in Database";
            var work = SystemParameters.WorkArea;
            Width = Math.Max(760, Math.Min(1180, work.Width * 0.9));
            Height = Math.Max(480, Math.Min(820, work.Height * 0.9));
            MinWidth = 680;
            MinHeight = 420;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ThemeStyles.Apply(this, _t);
            Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse(StylesXaml));
            HighlightBlock.Mark = _t.Match;

            _search.SetResourceReference(StyleProperty, "Field");
            _placeholder = new TextBlock
            {
                Text = "Find names, SQL and columns",
                Foreground = _t.Faint,
                FontSize = 14,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 0, 0),
            };
            _matchCaseChip = Chip("Match case", "Upper and lower case must match.", _matchCase);
            _wholeWordChip = Chip("Whole word", "Only whole words: Total finds o.Total and @Total, not SubTotal.", _wholeWord);
            _wildcardsChip = Chip("Wildcards", "* any characters (on one line)\n? one character\n[abc] one of these, [a-z] a range, [^0-9] anything but these\n[*] a * itself", _wildcards);
            _namesChip = Chip("Names", "Object names: tables, procedures, keys, jobs...", (_matchOn & SearchMatch.Name) != 0);
            _definitionsChip = Chip("SQL", "The SQL of procedures, views, functions and triggers; check and default constraints; job steps.", (_matchOn & SearchMatch.Definition) != 0);
            _columnsChip = Chip("Columns", "Column names of tables, views, table functions and table types, and computed columns.", (_matchOn & SearchMatch.Column) != 0);

            _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
            _view.CustomSort = new HitOrder(null, false);
            _lineHeight = _t.MonoSize * _t.Mono.LineSpacing;
            _sqlPreview = new SqlPreview(_preview, _lineHeight, span =>
            {
                _preview.Document.Blocks.Clear();
                _preview.Document.Blocks.Add(new Paragraph(span) { Margin = new Thickness(0) });
            }, () => _preview.Selection.IsEmpty);
            _debounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
            _debounce.Tick += (s, e) => Search(false);
            // A search whose results stay a few seconds is one to remember.
            _settle = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(3) };
            _settle.Tick += (s, e) =>
            {
                _settle.Stop();
                if (_settleVersion == _version) Remember();
            };
            if (_history == null) _history = LoadHistory();

            Content = BuildLayout();
            Wire();
            UpdateRecent();
            ShowPreviewMessage("");
            UpdateButtons();
        }

        // ------------------------------------------------------------------ showing

        /// <summary>Shows the window (or brings it to the front), searching for <paramref name="text"/> when given.</summary>
        public static void ShowOrActivate(string text)
        {
            var window = _instance;
            if (window == null)
            {
                window = new SearchWindow();
                TabTheme.OwnBySsms(window);
                _instance = window;
                window.Show();
            }
            else
            {
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }
            window.Start(text);
        }

        private void Start(string text)
        {
            LoadServers();
            if (!string.IsNullOrEmpty(text) && text != _search.Text)
            {
                _search.Text = text;
                Search(true);
            }
            _search.Focus();
            _search.SelectAll();
        }

        // ------------------------------------------------------------------ layout

        private UIElement BuildLayout()
        {
            var root = new Grid { Margin = new Thickness(12, 12, 12, 10) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Star), MinHeight = 100 });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4, GridUnitType.Star), MinHeight = 80 });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // The search box and how to match.
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var options = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            options.Children.Add(Spaced(_matchCaseChip, 8));
            options.Children.Add(Spaced(_wholeWordChip, 6));
            options.Children.Add(Spaced(_wildcardsChip, 6));
            DockPanel.SetDock(options, Dock.Right);
            top.Children.Add(options);
            var box = new Grid();
            box.Children.Add(_search);
            box.Children.Add(_placeholder);
            _historyButton.SetResourceReference(StyleProperty, "QuietToggle");
            _historyButton.Content = new TextBlock { Text = "\uE81C", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13 };
            _historyButton.HorizontalAlignment = HorizontalAlignment.Right;
            _historyButton.VerticalAlignment = VerticalAlignment.Center;
            _historyButton.Margin = new Thickness(0, 0, 4, 0);
            box.Children.Add(_historyButton);
            top.Children.Add(box);
            BuildHistoryPopup(box);
            root.Children.Add(_historyPopup);
            Grid.SetRow(top, 0);
            root.Children.Add(top);

            // Where to look.
            var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            filters.Children.Add(Label("Server"));
            filters.Children.Add(_server);
            filters.Children.Add(Label("Databases", 14));
            filters.Children.Add(_databasesButton);
            filters.Children.Add(Label("Types", 14));
            filters.Children.Add(_typesButton);
            filters.Children.Add(Label("Look in", 14));
            filters.Children.Add(_namesChip);
            filters.Children.Add(Spaced(_definitionsChip, 6));
            filters.Children.Add(Spaced(_columnsChip, 6));
            Grid.SetRow(filters, 1);
            root.Children.Add(filters);
            BuildDatabasesPopup();
            BuildTypesPopup();
            // In the window's tree (they take no room), so the drop-downs get its styles and colors.
            root.Children.Add(_databasesPopup);
            root.Children.Add(_typesPopup);

            // Results.
            BuildList();
            var listArea = new Grid();
            listArea.Children.Add(_list);
            _empty.Foreground = _t.Muted;
            listArea.Children.Add(_empty);
            BuildRecentPanel();
            listArea.Children.Add(_recentPanel);
            Grid.SetRow(listArea, 2);
            root.Children.Add(listArea);

            var splitter = new GridSplitter
            {
                Height = 8,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                Background = Brushes.Transparent,
            };
            Grid.SetRow(splitter, 3);
            root.Children.Add(splitter);

            // The preview.
            var preview = new DockPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            _previous.MinWidth = 30;
            _next.MinWidth = 30;
            _previous.Content = ThemeStyles.Chevron(true, _previous);
            _next.Content = ThemeStyles.Chevron(false, _next);
            _previous.ToolTip = "Previous match (Shift+F3)";
            _next.ToolTip = "Next match (F3)";
            _open.ToolTip = "Opens it in a new query window on the same server and database, with this match selected (Enter). Procedures, views, functions and triggers open as ALTER.";
            _copy.ToolTip = "Copies the schema and name (Ctrl+C in the list).";
            _matchPosition.Foreground = _t.Muted;
            actions.Children.Add(_previous);
            actions.Children.Add(_matchPosition);
            actions.Children.Add(_next);
            actions.Children.Add(Spaced(_copy, 12));
            actions.Children.Add(Spaced(_open, 6));
            DockPanel.SetDock(actions, Dock.Right);
            head.Children.Add(actions);
            _previewWhere.Foreground = _t.Muted;
            head.Children.Add(_previewTitle);
            head.Children.Add(_previewWhere);
            DockPanel.SetDock(head, Dock.Top);
            preview.Children.Add(head);

            _preview.IsReadOnly = true;
            _preview.IsReadOnlyCaretVisible = true;
            _preview.AcceptsReturn = true;
            _preview.FontFamily = _t.Mono;
            _preview.FontSize = _t.MonoSize;
            _preview.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _preview.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _preview.Background = _t.Editor;
            _preview.Foreground = _t.Text;
            _preview.BorderBrush = _t.Border;
            _preview.CaretBrush = _t.Text;
            _preview.SelectionBrush = _t.Accent;
            _preview.Document = new FlowDocument { PagePadding = new Thickness(4) };
            _previewEmpty.Foreground = _t.Muted;
            var previewBox = new Grid();
            previewBox.Children.Add(_preview);
            previewBox.Children.Add(_previewEmpty);
            preview.Children.Add(previewBox);
            Grid.SetRow(preview, 4);
            root.Children.Add(preview);

            _status.Foreground = _t.Muted;
            _status.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(_status, 5);
            root.Children.Add(_status);
            return root;
        }

        private void BuildList()
        {
            var grid = new GridView();
            grid.Columns.Add(Column("Name", "DisplayName", 240, "name"));
            grid.Columns.Add(Column("Type", "TypeName", 120, "type"));
            grid.Columns.Add(Column("Database", "Database", 130, "database"));
            grid.Columns.Add(Column("Matched", "MatchSummary", 180, "matched"));
            var found = new FrameworkElementFactory(typeof(HighlightBlock));
            found.SetBinding(HighlightBlock.HitProperty, new Binding("."));
            found.SetValue(TextBlock.FontFamilyProperty, _t.Mono);
            found.SetValue(TextBlock.FontSizeProperty, Math.Max(11, _t.MonoSize - 0.5));
            found.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            grid.Columns.Add(new GridViewColumn { Header = Header("Found", "found"), CellTemplate = new DataTemplate { VisualTree = found }, Width = 440 });
            _list.View = grid;
            _list.ItemsSource = _view;
            _list.SelectionMode = SelectionMode.Single;
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
            var style = new Style(typeof(ListViewItem), (Style)Resources["Row"]);
            style.Setters.Add(new EventSetter(MouseDoubleClickEvent, new MouseButtonEventHandler((s, e) => OpenSelected())));
            _list.ItemContainerStyle = style;
        }

        private GridViewColumn Column(string header, string path, double width, string key) =>
            new GridViewColumn { Header = Header(header, key), DisplayMemberBinding = new Binding(path), Width = width };

        private GridViewColumnHeader Header(string text, string key)
        {
            var h = new GridViewColumnHeader { Content = text, Tag = key };
            h.Click += (s, e) => SortBy(key);
            return h;
        }

        private TextBlock Label(string text, double left = 0) =>
            new TextBlock { Text = text, Foreground = _t.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left, 0, 6, 0) };

        private ToggleButton Chip(string text, string tip, bool on)
        {
            var chip = new ToggleButton { Content = text, ToolTip = tip, IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
            chip.SetResourceReference(StyleProperty, "Chip");
            return chip;
        }

        private static FrameworkElement Spaced(FrameworkElement e, double left)
        {
            e.Margin = new Thickness(left, 0, 0, 0);
            return e;
        }

        private static Button MakeButton(string text) =>
            new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), MinWidth = 60 };

        private void BuildDatabasesPopup()
        {
            _databasesButton.SetResourceReference(StyleProperty, "DropButton");
            _databasesButton.Content = "Loading...";
            var scroll = new ScrollViewer { Content = _databasesList, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10, 8, 14, 8) };
            DropDown(_databasesButton, _databasesPopup, scroll);
        }

        private void BuildTypesPopup()
        {
            _typesButton.SetResourceReference(StyleProperty, "DropButton");
            var panel = new StackPanel { Margin = new Thickness(10, 8, 14, 8) };
            var all = new CheckBox { Content = "All types", Margin = new Thickness(0, 0, 0, 6) };
            panel.Children.Add(all);
            var kinds = new[]
            {
                (SearchKinds.Tables, "Tables"), (SearchKinds.Views, "Views"), (SearchKinds.Procedures, "Procedures"), (SearchKinds.Functions, "Functions"),
                (SearchKinds.Triggers, "Triggers"), (SearchKinds.Constraints, "Keys and constraints"), (SearchKinds.Other, "Synonyms, sequences and types"),
                (SearchKinds.Jobs, "Agent jobs"),
            };
            foreach (var (kind, text) in kinds)
            {
                var box = new CheckBox { Content = text, IsChecked = (_kinds & kind) != 0, Margin = new Thickness(0, 3, 0, 3) };
                box.Click += (s, e) =>
                {
                    _kinds = box.IsChecked == true ? _kinds | kind : _kinds & ~kind;
                    UpdateTypes(all);
                    Search(true);
                };
                _typeBoxes[kind] = box;
                panel.Children.Add(box);
            }
            all.Click += (s, e) =>
            {
                _kinds = _kinds == SearchKinds.All ? SearchKinds.None : SearchKinds.All;
                UpdateTypes(all);
                Search(true);
            };
            UpdateTypes(all);
            DropDown(_typesButton, _typesPopup, panel);
        }

        private void UpdateTypes(CheckBox all)
        {
            foreach (var pair in _typeBoxes) pair.Value.IsChecked = (_kinds & pair.Key) != 0;
            all.IsChecked = _kinds == SearchKinds.All ? true : _kinds == SearchKinds.None ? (bool?)false : null;
            var on = _typeBoxes.Where(p => (_kinds & p.Key) != 0).Select(p => (string)p.Value.Content).ToList();
            _typesButton.Content = _kinds == SearchKinds.All ? "All types" : on.Count == 0 ? "No types" : on.Count <= 2 ? string.Join(", ", on.Select(Short)) : on.Count + " types";
        }

        private static string Short(string type) => type.StartsWith("Keys", StringComparison.Ordinal) ? "Constraints" : type.StartsWith("Synonyms", StringComparison.Ordinal) ? "Other" : type;

        /// <summary>A drop-down: the button opens the popup below it; a click elsewhere closes it.</summary>
        private void DropDown(ToggleButton button, Popup popup, UIElement content)
        {
            popup.Child = new Border
            {
                Background = _t.Header,
                BorderBrush = _t.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 2, 0, 0),
                Child = content,
            };
            popup.PlacementTarget = button;
            popup.Placement = PlacementMode.Bottom;
            popup.StaysOpen = false;
            popup.AllowsTransparency = true;
            popup.SetBinding(Popup.IsOpenProperty, new Binding("IsChecked") { Source = button, Mode = BindingMode.TwoWay });
            // While it is open, a click on the button only closes it (and does not open it again).
            popup.Opened += (s, e) => button.IsHitTestVisible = false;
            popup.Closed += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => button.IsHitTestVisible = true));
        }

        // ------------------------------------------------------------------ recent searches

        private static string _historyPath;

        /// <summary>%LocalAppData%\Quill\search-history.txt (a demo sets its own).</summary>
        internal static string HistoryPath
        {
            get => _historyPath ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "search-history.txt");
            set => _historyPath = value;
        }

        private static SearchHistory LoadHistory()
        {
            try
            {
                return SearchHistory.Load(HistoryPath);
            }
            catch (Exception ex)
            {
                Log.Write("Find in Database: could not read the recent searches - " + ex.Message);
                return new SearchHistory();
            }
        }

        private static void SaveHistory()
        {
            try
            {
                _history.Save(HistoryPath);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("search-history-save", "Find in Database: could not save the recent searches - " + ex.Message);
            }
        }

        /// <summary>Remembers the search the results are for (when there were results to look at).</summary>
        private void Remember()
        {
            var pattern = _shownPattern;
            if (pattern == null || !pattern.IsValid || _rows.Count == 0) return;
            if (_history.Add(new RecentSearch { Text = pattern.Text, MatchCase = _matchCase, WholeWord = _wholeWord, Wildcards = _wildcards, WhenUtc = DateTime.UtcNow }))
            {
                SaveHistory();
                FillRecent(_recent);
            }
        }

        private void BuildRecentPanel()
        {
            var head = new DockPanel { Margin = new Thickness(10, 8, 8, 4) };
            var clear = new Button { Content = "Clear", Padding = new Thickness(8, 2, 8, 2), ToolTip = "Forget all recent searches" };
            clear.SetResourceReference(StyleProperty, "Quiet");
            clear.Click += (s, e) =>
            {
                _history.Clear();
                SaveHistory();
                FillRecent(_recent);
                UpdateRecent();
            };
            DockPanel.SetDock(clear, Dock.Right);
            head.Children.Add(clear);
            head.Children.Add(new TextBlock { Text = "Recent searches", Foreground = _t.Muted, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var panel = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            panel.Children.Add(head);
            RecentList(_recent);
            _recent.Margin = new Thickness(4, 0, 4, 6);
            panel.Children.Add(_recent);
            _recentPanel.Child = panel;
            _recentPanel.Background = _t.Input;
            _recentPanel.BorderBrush = _t.Border;
            _recentPanel.BorderThickness = new Thickness(1);
            _recentPanel.CornerRadius = new CornerRadius(3);
            _recentPanel.VerticalAlignment = VerticalAlignment.Top;
            FillRecent(_recent);
        }

        private void BuildHistoryPopup(FrameworkElement box)
        {
            RecentList(_recentDrop);
            _recentDrop.MaxHeight = 380;
            _recentDrop.Margin = new Thickness(4);
            DropDown(_historyButton, _historyPopup, _recentDrop);
            _historyPopup.PlacementTarget = box;
            _historyPopup.Opened += (s, e) =>
            {
                FillRecent(_recentDrop);
                if (_historyPopup.Child is FrameworkElement child) child.Width = box.ActualWidth;
                if (_recentDrop.Items.Count > 0 && Keyboard.IsKeyDown(Key.Down)) FocusRecent(_recentDrop, 0);
            };
        }

        /// <summary>The look and keys of both recent lists: Enter or a click searches again, Delete forgets one.</summary>
        private void RecentList(ListBox list)
        {
            list.Background = Brushes.Transparent;
            list.BorderThickness = new Thickness(0);
            list.Padding = new Thickness(0);
            list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            list.ItemContainerStyle = (Style)Resources["Recent"];
            list.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;
                if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem item && item.Tag is RecentSearch r) Pick(r);
            };
            list.PreviewKeyDown += (s, e) =>
            {
                var r = (list.SelectedItem as ListBoxItem)?.Tag as RecentSearch;
                if (e.Key == Key.Enter && r != null)
                {
                    e.Handled = true;
                    Pick(r);
                }
                else if (e.Key == Key.Delete && r != null)
                {
                    e.Handled = true;
                    int at = list.SelectedIndex;
                    Forget(r);
                    if (list.Items.Count > 0) FocusRecent(list, Math.Min(at, list.Items.Count - 1));
                    else _search.Focus();
                }
                else if (e.Key == Key.Up && list.SelectedIndex <= 0)
                {
                    e.Handled = true;
                    _historyPopup.IsOpen = false;
                    _search.Focus();
                }
            };
        }

        private void FillRecent(ListBox list)
        {
            list.Items.Clear();
            var now = DateTime.UtcNow;
            foreach (var r in _history.Entries.Take(ReferenceEquals(list, _recentDrop) ? 15 : 25))
                list.Items.Add(RecentItem(r, now));
        }

        private ListBoxItem RecentItem(RecentSearch r, DateTime now)
        {
            var row = new DockPanel();
            var forget = new Button { Content = "\u2715", FontSize = 10, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Forget this search (Delete)", Visibility = Visibility.Hidden };
            forget.SetResourceReference(StyleProperty, "Quiet");
            forget.Click += (s, e) => Forget(r);
            DockPanel.SetDock(forget, Dock.Right);
            row.Children.Add(forget);
            var ago = new TextBlock { Text = SearchHistory.Ago(r.WhenUtc, now), Foreground = _t.Faint, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(ago, Dock.Right);
            row.Children.Add(ago);
            if (r.OptionsText.Length > 0)
            {
                var options = new TextBlock { Text = r.OptionsText, Foreground = _t.Muted, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(options, Dock.Right);
                row.Children.Add(options);
            }
            row.Children.Add(new TextBlock { Text = r.Text, FontFamily = _t.Mono, FontSize = _t.MonoSize, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row, Tag = r };
            item.MouseEnter += (s, e) => forget.Visibility = Visibility.Visible;
            item.MouseLeave += (s, e) => forget.Visibility = Visibility.Hidden;
            return item;
        }

        private void FocusRecent(ListBox list, int index)
        {
            list.SelectedIndex = index;
            list.UpdateLayout();
            (list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
        }

        /// <summary>Searches again as it was: its text and how it matched.</summary>
        private void Pick(RecentSearch r)
        {
            _historyPopup.IsOpen = false;
            _matchCase = r.MatchCase;
            _wholeWord = r.WholeWord;
            _wildcards = r.Wildcards;
            _matchCaseChip.IsChecked = r.MatchCase;
            _wholeWordChip.IsChecked = r.WholeWord;
            _wildcardsChip.IsChecked = r.Wildcards;
            _search.Text = r.Text;
            _search.CaretIndex = _search.Text.Length;
            _search.Focus();
            Search(true);
        }

        private void Forget(RecentSearch r)
        {
            if (!_history.Remove(r)) return;
            SaveHistory();
            FillRecent(_recent);
            if (_historyPopup.IsOpen) FillRecent(_recentDrop);
            UpdateRecent();
        }

        /// <summary>The recent searches show while the box is empty (and there are some); the results otherwise.</summary>
        private void UpdateRecent()
        {
            bool recent = _search.Text.Trim().Length == 0 && _history.Entries.Count > 0;
            _recentPanel.Visibility = recent ? Visibility.Visible : Visibility.Collapsed;
            _list.Visibility = recent ? Visibility.Hidden : Visibility.Visible;
            if (recent) ShowEmpty(null);
        }

        /// <summary>The placeholder exactly where typed text starts (the caret's place in the empty box).</summary>
        private void AlignPlaceholder()
        {
            var at = _search.GetRectFromCharacterIndex(0);
            if (at.IsEmpty || double.IsNaN(at.X) || double.IsInfinity(at.X) || double.IsNaN(at.Y)) return;
            _placeholder.VerticalAlignment = VerticalAlignment.Top;
            _placeholder.Margin = new Thickness(at.X, at.Y, 0, 0);
        }

        private static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T)) d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        // ------------------------------------------------------------------ events

        private void Wire()
        {
            _search.TextChanged += (s, e) =>
            {
                _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateRecent();
                _debounce.Stop();
                _debounce.Start();
            };
            _search.Loaded += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(AlignPlaceholder));
            _search.SizeChanged += (s, e) => AlignPlaceholder();
            _search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (_rows.Count > 0 && _shownPattern != null && _shownPattern.Text == _search.Text.Trim() && _list.SelectedItem != null) OpenSelected();
                    else Search(true);
                }
                else if ((e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt) || (e.SystemKey == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt))
                {
                    e.Handled = true;
                    _historyPopup.IsOpen = !_historyPopup.IsOpen;
                    if (_historyPopup.IsOpen && _recentDrop.Items.Count > 0) FocusRecent(_recentDrop, 0);
                }
                else if (e.Key == Key.Down && _recentPanel.Visibility == Visibility.Visible && _recent.Items.Count > 0)
                {
                    e.Handled = true;
                    FocusRecent(_recent, 0);
                }
                else if (e.Key == Key.Down && _rows.Count > 0)
                {
                    e.Handled = true;
                    FocusList();
                }
            };
            foreach (var chip in new[] { _matchCaseChip, _wholeWordChip, _wildcardsChip, _namesChip, _definitionsChip, _columnsChip })
                chip.Click += (s, e) => OptionsChanged();
            _server.SelectionChanged += (s, e) =>
            {
                if (_building) return;
                ServerChanged();
            };
            _list.SelectionChanged += (s, e) => ShowSelected();
            // Looking through the results: a search worth remembering.
            _list.PreviewMouseLeftButtonDown += (s, e) => Remember();
            _list.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down || e.Key == Key.Up || e.Key == Key.PageDown || e.Key == Key.PageUp) Remember();
            };
            BuildContextMenu();
            _list.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    OpenSelected();
                }
                else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    CopyName();
                }
            };
            _previous.Click += (s, e) => MoveMatch(-1);
            _next.Click += (s, e) => MoveMatch(1);
            _open.Click += (s, e) => OpenSelected();
            _copy.Click += (s, e) => CopyName();
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    _search.Focus();
                    _search.SelectAll();
                }
                else if (e.Key == Key.F3)
                {
                    e.Handled = true;
                    MoveMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                }
                else if (e.Key == Key.F5)
                {
                    e.Handled = true;
                    _scripts.Clear();
                    ServerChanged();
                }
            };
            // Without the hook SSMS runs its own shortcuts first and Esc never arrives.
            SourceInitialized += (s, e) => _keys = new KeyHook(this, OnEscape);
            Closed += (s, e) =>
            {
                _keys?.Dispose();
                _keys = null;
                if (_settle.IsEnabled && _settleVersion == _version) Remember();
                _settle.Stop();
                _debounce.Stop();
                _running?.Cancel();
                _previewLoad?.Cancel();
                if (ReferenceEquals(_instance, this)) _instance = null;
            };
        }

        private void OnEscape()
        {
            if (_historyPopup.IsOpen)
            {
                _historyPopup.IsOpen = false;
                _search.Focus();
            }
            else if (_list.ContextMenu?.IsOpen == true) _list.ContextMenu.IsOpen = false;
            else if (_databasesPopup.IsOpen) _databasesPopup.IsOpen = false;
            else if (_typesPopup.IsOpen) _typesPopup.IsOpen = false;
            else if (_server.IsDropDownOpen) _server.IsDropDownOpen = false;
            else Close();
        }

        private void OptionsChanged()
        {
            _matchCase = _matchCaseChip.IsChecked == true;
            _wholeWord = _wholeWordChip.IsChecked == true;
            _wildcards = _wildcardsChip.IsChecked == true;
            _matchOn = (_namesChip.IsChecked == true ? SearchMatch.Name : 0) | (_definitionsChip.IsChecked == true ? SearchMatch.Definition : 0) | (_columnsChip.IsChecked == true ? SearchMatch.Column : 0);
            Search(true);
        }

        private void FocusList()
        {
            if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
            _list.UpdateLayout();
            (_list.ItemContainerGenerator.ContainerFromIndex(_list.SelectedIndex) as ListViewItem)?.Focus();
        }

        // ------------------------------------------------------------------ servers and databases

        /// <summary>The servers of the open query windows; the active window's is picked, else the one picked before.</summary>
        private void LoadServers()
        {
            var before = SelectedServer?.Connection.Key;
            var current = before;
            var servers = new List<ServerChoice>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var windows = ChromeFeature.QueryWindows();
                var active = ChromeFeature.ActiveQueryWindow();
                if (active != null && windows.Remove(active)) windows.Insert(0, active);
                foreach (var w in windows)
                {
                    if (w.DocView == null || !w.Connection.Connected) continue;
                    if (!(Reflect.Get(w.DocView, "m_connectionInfoList") is IList infos) || infos.Count == 0) continue;
                    var c = SsmsConnection.FromUi(infos[0]);
                    if (c == null || !seen.Add(c.Key)) continue;
                    servers.Add(new ServerChoice { Connection = c, Database = w.Connection.Database });
                    if (ReferenceEquals(w, active) && c.Supported) current = c.Key;
                }
                if (servers.Count == 0 && SsmsConnection.Current() is SsmsConnection only)
                    servers.Add(new ServerChoice { Connection = only });
            }
            catch (Exception ex)
            {
                Log.Error("Find in Database: servers", ex);
            }
            _servers = servers;
            _building = true;
            _server.Items.Clear();
            foreach (var s in servers) _server.Items.Add(new ComboBoxItem { Content = s.Label, Tag = s, IsEnabled = s.Supported });
            int pick = servers.FindIndex(s => s.Connection.Key == current);
            if (pick < 0) pick = servers.FindIndex(s => s.Supported);
            _server.SelectedIndex = pick;
            _building = false;
            if (before == null || SelectedServer?.Connection.Key != before) ServerChanged();
        }

        private ServerChoice SelectedServer => (_server.SelectedItem as ComboBoxItem)?.Tag as ServerChoice;

        private void ServerChanged()
        {
            _searchWhenLoaded = false;
            _databases = null;
            _picked = null;
            _databasesList.Children.Clear();
            var server = SelectedServer;
            if (server == null || !server.Supported)
            {
                _databasesButton.Content = "No databases";
                Search(true);
                return;
            }
            _databasesButton.Content = "Loading...";
            // What was listed before searches at once; the list is read again meanwhile.
            if (KnownDatabases.TryGetValue(server.Connection.Key, out var known)) DatabasesLoaded(server, known);
            Search(true);
            var c = server.Connection;
            Task.Run(() =>
            {
                using (var conn = new SqlConnection(c.ConnectionString("master")))
                {
                    conn.Open();
                    return ObjectSearch.LoadDatabases(conn).Select(d => new DatabaseChoice { Name = d.Name, System = d.System }).ToList();
                }
            }).ContinueWith(t =>
            {
                if (!ReferenceEquals(SelectedServer, server)) return;
                if (t.IsFaulted)
                {
                    string message = t.Exception?.GetBaseException().Message ?? "";
                    Log.Write("Find in Database: listing databases on " + c + " failed: " + message);
                    if (_databases == null)
                    {
                        _databasesButton.Content = "No databases";
                        ShowEmpty("Could not list the databases on " + c.Server + ": " + message);
                    }
                    return;
                }
                KnownDatabases[c.Key] = t.Result;
                DatabasesLoaded(server, t.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void DatabasesLoaded(ServerChoice server, List<DatabaseChoice> databases)
        {
            bool first = _databases == null;
            _databases = databases;
            if (_picked == null)
            {
                if (Picked.TryGetValue(server.Connection.Key, out var remembered)) _picked = new HashSet<string>(remembered, StringComparer.OrdinalIgnoreCase);
                else if (!string.IsNullOrEmpty(server.Database) && databases.Any(d => !d.System && string.Equals(d.Name, server.Database, StringComparison.OrdinalIgnoreCase)))
                    _picked = new HashSet<string>(new[] { server.Database }, StringComparer.OrdinalIgnoreCase);
                else _picked = new HashSet<string>(databases.Where(d => !d.System).Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
            }
            _picked.IntersectWith(databases.Select(d => d.Name));
            BuildDatabaseList();
            if (first && _searchWhenLoaded)
            {
                _searchWhenLoaded = false;
                Search(true);
            }
        }

        private void BuildDatabaseList()
        {
            _databasesList.Children.Clear();
            var all = new CheckBox { Content = "All databases", Margin = new Thickness(0, 0, 0, 6) };
            all.Click += (s, e) =>
            {
                bool everything = _databases.All(d => _picked.Contains(d.Name));
                _picked = everything ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(_databases.Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
                DatabasesPicked();
            };
            _databasesList.Children.Add(all);
            foreach (var group in new[] { false, true })
            {
                var names = _databases.Where(d => d.System == group).ToList();
                if (names.Count == 0) continue;
                _databasesList.Children.Add(new TextBlock { Text = group ? "System databases" : "User databases", Foreground = _t.Muted, FontSize = 11, Margin = new Thickness(0, 6, 0, 2) });
                foreach (var d in names)
                {
                    var box = new CheckBox { Content = d.Name.Replace("_", "__"), IsChecked = _picked.Contains(d.Name), Margin = new Thickness(0, 3, 0, 3), Tag = d.Name };
                    box.Click += (s, e) =>
                    {
                        if (box.IsChecked == true) _picked.Add(d.Name);
                        else _picked.Remove(d.Name);
                        DatabasesPicked();
                    };
                    _databasesList.Children.Add(box);
                }
            }
            UpdateDatabasesLabel();
        }

        private void DatabasesPicked()
        {
            var server = SelectedServer;
            if (server != null) Picked[server.Connection.Key] = new HashSet<string>(_picked, StringComparer.OrdinalIgnoreCase);
            foreach (var box in _databasesList.Children.OfType<CheckBox>())
                if (box.Tag is string name) box.IsChecked = _picked.Contains(name);
            UpdateDatabasesLabel();
            Search(true);
        }

        private void UpdateDatabasesLabel()
        {
            if (_databases == null) return;
            int count = _databases.Count(d => _picked.Contains(d.Name));
            var all = _databasesList.Children.OfType<CheckBox>().FirstOrDefault();
            if (all != null) all.IsChecked = count == _databases.Count ? true : count == 0 ? (bool?)false : null;
            _databasesButton.Content = count == 0 ? "No databases"
                : count == _databases.Count ? "All databases"
                : count == 1 ? _picked.First()
                : _databases.Where(d => !d.System).All(d => _picked.Contains(d.Name)) && _databases.Where(d => d.System).All(d => !_picked.Contains(d.Name)) ? "User databases"
                : count + " databases";
        }

        // ------------------------------------------------------------------ searching

        private void Search(bool now)
        {
            _debounce.Stop();
            var options = new SearchOptions
            {
                Text = _search.Text,
                WholeWord = _wholeWord,
                Wildcards = _wildcards,
                MatchCase = _matchCase,
                Kinds = _kinds,
                MatchOn = _matchOn,
            };
            var pattern = SearchPattern.Create(options);
            // Typing a space after the text: the same search, still running or done.
            if (pattern.IsValid && _shownPattern != null && !now && pattern.Text == _shownPattern.Text) return;
            _running?.Cancel();
            _running = null;
            _settle.Stop();
            int version = ++_version;
            _rows.Clear();
            _scripts.Clear();
            _shownPattern = null;
            ClearPreview();
            _status.Text = "";

            var server = SelectedServer;
            if (!pattern.IsValid)
            {
                ShowEmpty(_search.Text.Trim().Length == 0 ? null : pattern.Error);
                return;
            }
            if (!now && pattern.Text.Length < MinChars)
            {
                ShowEmpty("Type another character, or press Enter to search for this one.");
                return;
            }
            if (server == null)
            {
                ShowEmpty("Connect a query window first: Find in Database searches the servers your query windows are connected to.");
                return;
            }
            if (!server.Supported)
            {
                ShowEmpty("Quill can search servers signed in to with Windows authentication or a SQL Server login. " + server.Connection.Server + " uses another sign-in.");
                return;
            }
            if (options.Kinds == SearchKinds.None || options.MatchOn == SearchMatch.None)
            {
                ShowEmpty("Pick at least one type and one place to look in.");
                return;
            }
            if (_databases == null)
            {
                _searchWhenLoaded = true;
                ShowEmpty("Listing the databases on " + server.Connection.Server + "...");
                return;
            }
            var databases = _databases.Where(d => _picked.Contains(d.Name)).Select(d => d.Name).ToList();
            if (ObjectSearch.DatabaseSql(options.Kinds, options.MatchOn) == null) databases.Clear();
            bool jobs = (options.Kinds & SearchKinds.Jobs) != 0 && (options.MatchOn & (SearchMatch.Name | SearchMatch.Definition)) != 0 && !NoJobs.Contains(server.Connection.Key);
            if (databases.Count == 0 && !jobs)
            {
                ShowEmpty("Pick a database to search.");
                return;
            }

            var cts = new CancellationTokenSource();
            _running = cts;
            _shownPattern = pattern;
            ShowEmpty("Searching...");
            var c = server.Connection;
            var watch = Stopwatch.StartNew();
            var errors = new List<string>();
            var capped = new List<string>();
            int total = databases.Count + (jobs ? 1 : 0), done = 0;
            var gate = new SemaphoreSlim(AtOnce);

            void Progress()
            {
                if (version != _version) return;
                if (done < total)
                {
                    _status.Text = "Searching " + (total == 1 ? (databases.Count == 1 ? databases[0] : "Agent jobs") : (done + 1) + " of " + total) + "..." +
                        (_rows.Count > 0 ? "  " + Count(_rows.Count) + " so far" : "");
                    return;
                }
                var parts = new List<string> { Count(_rows.Count) + " in " + (databases.Count == 1 ? databases[0] : databases.Count + " databases") + (jobs ? (databases.Count > 0 ? " and Agent jobs" : "Agent jobs") : "") + ", " + Seconds(watch.Elapsed) };
                if (capped.Count > 0) parts.Add("only the first " + ObjectSearch.MaxRows + " matches from " + string.Join(", ", capped) + ": narrow the search");
                parts.AddRange(errors);
                _status.Text = string.Join("  |  ", parts);
                if (_rows.Count == 0) ShowEmpty(errors.Count > 0 ? "Nothing found, and some of it could not be searched (below)." : "Nothing found.");
                else
                {
                    _settleVersion = version;
                    _settle.Start();
                }
            }

            async Task One(string name, Func<SqlConnection, Task<DatabaseSearchResult>> work, string database)
            {
                try
                {
                    await gate.WaitAsync(cts.Token);
                    try
                    {
                        var result = await Task.Run(async () =>
                        {
                            using (var conn = new SqlConnection(c.ConnectionString(database)))
                            {
                                await conn.OpenAsync(cts.Token).ConfigureAwait(false);
                                return await work(conn).ConfigureAwait(false);
                            }
                        }, cts.Token);
                        if (version != _version) return;
                        if (result.Capped) capped.Add(name);
                        bool firstOnes = _rows.Count == 0;
                        foreach (var hit in result.Hits) _rows.Add(hit);
                        if (firstOnes && _rows.Count > 0)
                        {
                            ShowEmpty(null);
                            if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                        }
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
                catch (Exception ex) when (cts.IsCancellationRequested && (ex is OperationCanceledException || ex is SqlException || ex is InvalidOperationException))
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (version != _version) return;
                    var message = (ex is AggregateException a ? a.GetBaseException() : ex).Message;
                    Log.Write($"Find in Database: {name} on {c.Server} failed: {message}");
                    errors.Add(name + ": " + FirstLine(message));
                    if (database == "master") NoJobs.Add(c.Key);
                }
                done++;
                Progress();
            }

            Progress();
            foreach (var db in databases)
            {
                string database = db;
                _ = One(database, conn => ObjectSearch.SearchDatabaseAsync(conn, database, options, pattern, cts.Token), database);
            }
            if (jobs)
                _ = One("Agent jobs", async conn => new DatabaseSearchResult { Hits = await ObjectSearch.SearchJobsAsync(conn, options, pattern, cts.Token).ConfigureAwait(false) }, "master");
        }

        private static string Count(int n) => n == 1 ? "1 object" : n.ToString("N0", CultureInfo.CurrentCulture) + " objects";

        private static string Seconds(TimeSpan t) => t.TotalSeconds < 10 ? t.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s" : ((int)t.TotalSeconds) + " s";

        private static string FirstLine(string s)
        {
            s = (s ?? "").Trim();
            int n = s.IndexOfAny(new[] { '\r', '\n' });
            return n < 0 ? s : s.Substring(0, n);
        }

        private void ShowEmpty(string message)
        {
            _empty.Text = message ?? "";
            _empty.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SortBy(string key)
        {
            if (key == "found") return;
            if (_sortBy == key) _sortDescending = !_sortDescending;
            else
            {
                _sortBy = key;
                _sortDescending = false;
            }
            _view.CustomSort = new HitOrder(_sortBy, _sortDescending);
        }

        /// <summary>The list's order: by a column, or (none) best matches first.</summary>
        private sealed class HitOrder : IComparer
        {
            private readonly string _by;
            private readonly bool _descending;

            public HitOrder(string by, bool descending)
            {
                _by = by;
                _descending = descending;
            }

            public int Compare(object x, object y)
            {
                var a = (SearchHit)x;
                var b = (SearchHit)y;
                int c;
                switch (_by)
                {
                    case "name": c = Text(a.DisplayName, b.DisplayName); break;
                    case "type": c = Text(a.TypeName, b.TypeName); break;
                    case "database": c = Text(a.Database, b.Database); break;
                    case "matched": c = a.Rank.CompareTo(b.Rank); if (c == 0) c = b.DefinitionMatches.CompareTo(a.DefinitionMatches); break;
                    default: c = 0; break;
                }
                if (_descending) c = -c;
                if (c != 0) return c;
                c = a.Rank.CompareTo(b.Rank);
                if (c == 0) c = a.Kind.CompareTo(b.Kind);
                if (c == 0) c = Text(a.DisplayName, b.DisplayName);
                if (c == 0) c = Text(a.Database, b.Database);
                return c;
            }

            private static int Text(string a, string b) => StringComparer.OrdinalIgnoreCase.Compare(a ?? "", b ?? "");
        }

        // ------------------------------------------------------------------ the preview

        private SearchHit Selected => _list.SelectedItem as SearchHit;

        /// <summary>Its stored SQL is what to show (procedures, views, functions, triggers, rules; a job's steps).</summary>
        private static bool ShowsDefinition(SearchHit hit)
        {
            switch (hit.Kind)
            {
                case ObjectKind.Procedure:
                case ObjectKind.View:
                case ObjectKind.Function:
                case ObjectKind.Trigger:
                case ObjectKind.Job:
                    return true;
                default:
                    return hit.Type == "R";
            }
        }

        private void ShowSelected()
        {
            UpdateButtons();
            _previewLoad?.Cancel();
            _previewLoad = null;
            var hit = Selected;
            if (hit == null)
            {
                ClearPreview();
                return;
            }
            _previewHit = hit;
            _previewTitle.Text = hit.DisplayName;
            _previewWhere.Text = Where(hit);
            if (_scripts.TryGetValue(hit.Key, out var script))
            {
                ShowText(script);
                return;
            }
            if (hit.Definition != null && ShowsDefinition(hit))
            {
                ShowText(hit.Definition);
                return;
            }
            var server = SelectedServer;
            if (server == null) return;
            ShowPreviewMessage("Loading...");
            var cts = new CancellationTokenSource();
            _previewLoad = cts;
            var c = server.Connection;
            var bracketing = QuillHost.Engine.Settings.Completion.Bracketing;
            Task.Run(async () =>
            {
                using (var conn = new SqlConnection(c.ConnectionString(hit.Kind == ObjectKind.Job ? "msdb" : hit.Database)))
                {
                    await conn.OpenAsync(cts.Token).ConfigureAwait(false);
                    return await ObjectPreview.LoadAsync(conn, hit, bracketing, cts.Token).ConfigureAwait(false);
                }
            }, cts.Token).ContinueWith(t =>
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(Selected, hit)) return;
                if (t.IsFaulted)
                {
                    string message = t.Exception?.GetBaseException().Message ?? "";
                    Log.Write($"Find in Database: preview of {hit.Database}.{hit.DisplayName} failed: {message}");
                    ShowPreviewMessage("Could not read it: " + FirstLine(message));
                    return;
                }
                string text = t.Result ?? "";
                // Scripts Quill made read like the rest of the user's SQL; stored definitions stay as they are.
                if (!ShowsDefinition(hit) && text.Length > 0 && !text.StartsWith("--", StringComparison.Ordinal))
                {
                    try
                    {
                        text = QuillHost.Engine.FormatDocument(text).ApplyTo(text);
                    }
                    catch (Exception)
                    {
                        // As made.
                    }
                }
                _scripts[hit.Key] = text;
                ShowText(text);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private static string Where(SearchHit hit)
        {
            if (hit.Kind == ObjectKind.Job) return "Agent job";
            string where = hit.TypeName;
            if (hit.ParentDisplayName != null) where += " on " + hit.ParentDisplayName;
            return where + ", in " + hit.Database;
        }

        private void ShowText(string text)
        {
            text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            _previewText = text;
            _previewMarks = _shownPattern?.Matches(text) ?? new List<KeyValuePair<int, int>>();
            _matchIndex = 0;
            // Start at the match the list shows, not the object's own name at the top.
            var hit = _previewHit;
            if (hit != null && _previewMarks.Count > 1 && hit.Snippet.Length > 0 && hit.SnippetMarks.Count > 0)
            {
                string line = hit.Snippet.Trim('.', ' ');
                for (int i = 0; i < _previewMarks.Count; i++)
                {
                    int lineStart = text.LastIndexOf('\n', Math.Max(0, _previewMarks[i].Key - 1)) + 1;
                    int lineEnd = text.IndexOf('\n', _previewMarks[i].Key);
                    string current = text.Substring(lineStart, (lineEnd < 0 ? text.Length : lineEnd) - lineStart);
                    if (current.Replace('\t', ' ').Contains(line))
                    {
                        _matchIndex = i;
                        break;
                    }
                }
            }
            _previewEmpty.Visibility = Visibility.Collapsed;
            _preview.Visibility = Visibility.Visible;
            if (_sql == null) _sql = SqlColors.For(_t.Editor is SolidColorBrush editor ? editor.Color : (_t.Dark ? Colors.Black : Colors.White));
            _preview.Document = new FlowDocument { PagePadding = new Thickness(4), PageWidth = PageWidthFor(text) };
            int top = Math.Max(0, LineOf(CurrentMatch.Key) - 4);
            _sqlPreview.Show(_sql, text, top, _previewMarks, _t.Match, null, lineBreaks: true);
            ScrollToMatch();
            UpdateButtons();
        }

        private KeyValuePair<int, int> CurrentMatch =>
            _previewMarks.Count == 0 ? new KeyValuePair<int, int>(0, 0) : _previewMarks[Math.Max(0, Math.Min(_matchIndex, _previewMarks.Count - 1))];

        private int LineOf(int offset)
        {
            int line = 0;
            if (_previewText == null) return 0;
            for (int i = 0; i < offset && i < _previewText.Length; i++)
                if (_previewText[i] == '\n') line++;
            return line;
        }

        private void MoveMatch(int by)
        {
            Remember();
            if (_previewMarks.Count == 0) return;
            _matchIndex = (_matchIndex + by + _previewMarks.Count) % _previewMarks.Count;
            ScrollToMatch();
            UpdateButtons();
        }

        private void ScrollToMatch()
        {
            if (_previewText == null) return;
            var match = CurrentMatch;
            int line = LineOf(match.Key);
            int lineStart = _previewText.LastIndexOf('\n', Math.Max(0, match.Key - 1)) + 1;
            if (match.Key == 0) lineStart = 0;
            int column = match.Key - lineStart;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _preview.ScrollToVerticalOffset(Math.Max(0, (line - 4) * _lineHeight));
                double x = column * CharWidth();
                double view = _preview.ActualWidth - 40;
                _preview.ScrollToHorizontalOffset(x + match.Value * CharWidth() > view ? Math.Max(0, x - view / 3) : 0);
            }));
        }

        private double _charWidth;

        private double CharWidth()
        {
            if (_charWidth > 0) return _charWidth;
            var typeface = new Typeface(_t.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var sample = new FormattedText("MMMMMMMMMM", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, _t.MonoSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return _charWidth = sample.WidthIncludingTrailingWhitespace / 10;
        }

        private double PageWidthFor(string text)
        {
            int columns = 0, column = 0;
            foreach (char ch in text)
            {
                if (ch == '\n') column = 0;
                else if (ch == '\t') column += 4 - column % 4;
                else column++;
                if (column > columns) columns = column;
            }
            return Math.Max(200, columns * CharWidth() + 40);
        }

        private void ShowPreviewMessage(string message)
        {
            _sqlPreview.Clear();
            _previewText = null;
            _previewMarks = new List<KeyValuePair<int, int>>();
            _preview.Document = new FlowDocument { PagePadding = new Thickness(4) };
            _preview.Visibility = Visibility.Hidden;
            _previewEmpty.Text = message;
            _previewEmpty.Visibility = Visibility.Visible;
            UpdateButtons();
        }

        private void ClearPreview()
        {
            _previewHit = null;
            _previewTitle.Text = "";
            _previewWhere.Text = "";
            ShowPreviewMessage(_rows.Count == 0 ? "" : "Pick a result to see its SQL.");
        }

        private void UpdateButtons()
        {
            bool any = Selected != null;
            _open.IsEnabled = any && _previewText != null;
            _copy.IsEnabled = any;
            bool several = _previewMarks.Count > 1;
            _previous.IsEnabled = several;
            _next.IsEnabled = several;
            _matchPosition.Text = _previewMarks.Count == 0 ? "" : (Math.Min(_matchIndex, _previewMarks.Count - 1) + 1) + " of " + _previewMarks.Count;
        }

        // ------------------------------------------------------------------ the results' menu

        private void BuildContextMenu()
        {
            var menu = new ContextMenu();
            // Not in the window's tree: it gets the theme's styles of its own.
            ThemeStyles.Fill(menu.Resources, _t);
            var open = new MenuItem { Header = "_Open in New Query", InputGestureText = "Enter", FontWeight = FontWeights.SemiBold };
            var explorer = new MenuItem { Header = "Show in Object _Explorer" };
            var copy = new MenuItem { Header = "_Copy Name", InputGestureText = "Ctrl+C" };
            open.Click += (s, e) => OpenSelected();
            explorer.Click += (s, e) => ShowSelectedInObjectExplorer();
            copy.Click += (s, e) => CopyName();
            menu.Items.Add(open);
            menu.Items.Add(explorer);
            menu.Items.Add(new Separator());
            menu.Items.Add(copy);
            _list.ContextMenu = menu;
            _list.ContextMenuOpening += (s, e) =>
            {
                if (Selected == null)
                {
                    e.Handled = true;
                    return;
                }
                open.IsEnabled = _previewText != null && ReferenceEquals(Selected, _previewHit);
                explorer.IsEnabled = SelectedServer != null;
            };
        }

        private void ShowSelectedInObjectExplorer()
        {
            var hit = Selected;
            var server = SelectedServer;
            if (hit == null || server == null) return;
            Remember();
            ObjectExplorer.ShowInObjectExplorer.Show(server.Connection, hit, message =>
            {
                _status.Text = message;
                QuillHost.SetStatus("Quill: " + message);
            }, MakeRoomFor);
        }

        /// <summary>Moves this window off Object Explorer's tree when it covers it and there is room beside it.</summary>
        private void MakeRoomFor(System.Windows.Forms.Control tree)
        {
            try
            {
                if (tree == null || tree.IsDisposed || !IsVisible || WindowState != WindowState.Normal) return;
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget == null) return;
                var fromDevice = source.CompositionTarget.TransformFromDevice;
                var pixels = tree.RectangleToScreen(tree.ClientRectangle);
                var area = System.Windows.Forms.Screen.FromRectangle(pixels).WorkingArea;
                var treeRect = new Rect(fromDevice.Transform(new Point(pixels.Left, pixels.Top)), fromDevice.Transform(new Point(pixels.Right, pixels.Bottom)));
                var work = new Rect(fromDevice.Transform(new Point(area.Left, area.Top)), fromDevice.Transform(new Point(area.Right, area.Bottom)));
                var mine = new Rect(Left, Top, ActualWidth, ActualHeight);
                if (!treeRect.IntersectsWith(mine)) return;
                double left = treeRect.Right + 8;
                if (left + ActualWidth <= work.Right) Left = left;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("search-make-room", "Find in Database: could not move off Object Explorer - " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ actions

        private void OpenSelected()
        {
            Remember();
            var hit = Selected;
            var server = SelectedServer;
            if (hit == null || server == null || _previewText == null || !ReferenceEquals(hit, _previewHit)) return;
            try
            {
                string text = _previewText;
                var marks = _previewMarks;
                int index = Math.Min(_matchIndex, Math.Max(0, marks.Count - 1));
                if (ShowsDefinition(hit) && hit.Kind != ObjectKind.Job)
                {
                    string alter = CompletionEngine.ToAlter(text, AlterWord(text), QuillHost.Engine.Settings.Formatting.SqlVersion);
                    if (alter != null)
                    {
                        var after = _shownPattern?.Matches(alter) ?? new List<KeyValuePair<int, int>>();
                        // Matches lost with CREATE (a search for "create") were at the top.
                        index = Math.Max(0, Math.Min(after.Count - 1, index - (marks.Count - after.Count)));
                        text = alter;
                        marks = after;
                    }
                }
                int select = 0, length = 0;
                if (marks.Count > 0)
                {
                    select = marks[index].Key;
                    length = marks[index].Value;
                }
                // The editor gets Windows line ends.
                int newlines = 0;
                for (int i = 0; i < select && i < text.Length; i++)
                    if (text[i] == '\n') newlines++;
                string database = hit.Kind == ObjectKind.Job ? "msdb" : hit.Database;
                QuillHost.SetStatus(QueryWindowOpener.OpenOn(text.Replace("\n", "\r\n"), server.Connection.UiConnection, server.Connection.Server, database, select + newlines, length));
            }
            catch (Exception ex)
            {
                Log.Error("Find in Database: open", ex);
                QuillHost.SetStatus("Quill: could not open it - " + ex.Message);
            }
        }

        /// <summary>ALTER in the case the definition's CREATE is in.</summary>
        private static string AlterWord(string definition)
        {
            var m = System.Text.RegularExpressions.Regex.Match(definition ?? "", @"\bcreate\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return "alter";
            if (m.Value == "CREATE") return "ALTER";
            if (m.Value == "Create") return "Alter";
            return "alter";
        }

        private void CopyName()
        {
            Remember();
            var hit = Selected;
            if (hit == null) return;
            var bracketing = QuillHost.Engine.Settings.Completion.Bracketing;
            string name = string.IsNullOrEmpty(hit.Schema) || hit.Kind == ObjectKind.Job
                ? (hit.Kind == ObjectKind.Job ? hit.Name : Identifiers.Format(hit.Name, bracketing))
                : Identifiers.Format(hit.Schema, bracketing) + "." + Identifiers.Format(hit.Name, bracketing);
            if (QueryWindowOpener.SetClipboard(name)) QuillHost.SetStatus("Quill: copied " + name);
        }
    }

    /// <summary>A result's snippet, its matches marked.</summary>
    internal sealed class HighlightBlock : TextBlock
    {
        /// <summary>The marks' background (the window's theme).</summary>
        public static Brush Mark = Brushes.Gold;

        public static readonly DependencyProperty HitProperty = DependencyProperty.Register(
            nameof(Hit), typeof(SearchHit), typeof(HighlightBlock), new PropertyMetadata(null, (d, e) => ((HighlightBlock)d).Fill()));

        public SearchHit Hit
        {
            get => (SearchHit)GetValue(HitProperty);
            set => SetValue(HitProperty, value);
        }

        private void Fill()
        {
            Inlines.Clear();
            var hit = Hit;
            if (hit == null) return;
            string text = hit.Snippet ?? "";
            int at = 0;
            foreach (var m in hit.SnippetMarks.OrderBy(m => m.Key))
            {
                if (m.Key < at || m.Key + m.Value > text.Length) continue;
                if (m.Key > at) Inlines.Add(new Run(text.Substring(at, m.Key - at)));
                Inlines.Add(new Run(text.Substring(m.Key, m.Value)) { Background = Mark });
                at = m.Key + m.Value;
            }
            if (at < text.Length) Inlines.Add(new Run(text.Substring(at)));
        }
    }
}
