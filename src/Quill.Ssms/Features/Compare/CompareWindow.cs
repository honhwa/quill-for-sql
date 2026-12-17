using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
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
using Quill.Core.Compare;
using Quill.Core.Search;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Features.Highlight;
using Quill.Ssms.Features.History;
using Quill.Ssms.Features.ObjectExplorer;
using Quill.Ssms.Features.Tabs;

namespace Quill.Ssms.Features.Compare
{
    /// <summary>A difference in the list.</summary>
    internal sealed class CompareRow : INotifyPropertyChanged
    {
        private bool _included;
        private string _note = "";

        public CompareRow(DacDifference item)
        {
            Item = item;
            _included = item.Included;
        }

        public DacDifference Item { get; }

        public string Group => Item.Action == CompareAction.Add ? "Add" : Item.Action == CompareAction.Delete ? "Delete" : "Change";

        public int GroupOrder => Item.Action == CompareAction.Change ? 0 : Item.Action == CompareAction.Add ? 1 : 2;

        public string Type => CompareWindow.TypeName(Item.Type);

        public string Name => Item.Name;

        public bool CanToggle => Item.Excludable;

        public bool Included
        {
            get => _included;
            set
            {
                if (_included == value) return;
                _included = value;
                Changed(nameof(Included));
            }
        }

        public string Note
        {
            get => _note;
            set
            {
                if (_note == value) return;
                _note = value ?? "";
                Changed(nameof(Note));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// Quill > Compare Schemas: what differs between two databases (the source, to copy from, and the target, to
    /// update), from DacFx's schema compare (Visual Studio's, from the copy SSMS ships). Pick what to bring over:
    /// everything but deletes at first; picking something picks what it needs, and what is needed cannot be
    /// unpicked on its own. The selected difference's source and target scripts show side by side, the changed
    /// lines marked. Script opens the update in a new query window on the target, as plain T-SQL in one
    /// transaction (DacFx's script without SQLCMD mode), to review and run. The servers are those of the open
    /// query windows and Object Explorer, with their sign-ins (Windows or SQL Server logins). One non-modal window,
    /// in the editor's colors; it hides after Script and keeps the picks until it is closed.
    /// </summary>
    internal sealed class CompareWindow : Window
    {
        private static CompareWindow _instance;
        private static readonly Dictionary<string, List<string>> KnownDatabases = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // The last pair compared, kept between sessions (server key: server|auth|login, no password).
        private static bool _rememberedRead;
        private static string _rememberedSource;
        private static string _rememberedSourceDatabase;
        private static string _rememberedTarget;
        private static string _rememberedTargetDatabase;

        private sealed class ServerChoice
        {
            public SsmsConnection Connection;
            /// <summary>The database its query window is using, if it came from one.</summary>
            public string Database;
            public bool Supported => Connection.Supported;
            public string Label => Connection.Server + "  (" + (Connection.AuthenticationType == 0 ? "Windows" : Connection.AuthenticationType == 1 ? Connection.User : "sign-in not supported") + ")";
        }

        /// <summary>A server and database, as picked.</summary>
        private sealed class Side
        {
            public SsmsConnection Connection;
            public string Database;
            public string Label => Database + " on " + Connection.Server;
        }

        /// <summary>One side's server and database lists.</summary>
        private sealed class Picker
        {
            public readonly ComboBox Server = new ComboBox { MinWidth = 280, MaxWidth = 420 };
            public readonly ComboBox Database = new ComboBox { MinWidth = 220, MaxWidth = 360, IsTextSearchEnabled = true };
            /// <summary>The database to pick once its server's list is in.</summary>
            public string Want;
        }

        private readonly TabTheme _t = TabTheme.Current();
        private readonly Picker _source = new Picker();
        private readonly Picker _target = new Picker();
        private readonly Button _swap = MakeButton("S_wap");
        private readonly Button _compare = MakeButton("_Compare");
        private readonly TextBox _filter = new TextBox { MinHeight = 26, Width = 260, Padding = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock _filterPlaceholder;
        private readonly ToggleButton _showChange;
        private readonly ToggleButton _showAdd;
        private readonly ToggleButton _showDelete;
        private readonly Button _pickAll = MakeButton("Pick _all");
        private readonly Button _pickNone = MakeButton("Pick _none");
        private readonly ListView _list = new ListView();
        private readonly ObservableCollection<CompareRow> _rows = new ObservableCollection<CompareRow>();
        private readonly ListCollectionView _view;
        private readonly TextBlock _empty = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Button _script = MakeButton("_Script");

        // The selected difference, side by side.
        private readonly TextBlock _previewTitle = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _sourceTitle = new TextBlock { Margin = new Thickness(2, 6, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _targetTitle = new TextBlock { Margin = new Thickness(2, 6, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _changePosition = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        private readonly Button _previousChange = MakeButton("‹");
        private readonly Button _nextChange = MakeButton("›");
        private readonly RichTextBox _sourceBox = new RichTextBox();
        private readonly RichTextBox _targetBox = new RichTextBox();
        private readonly Grid _panes = new Grid();
        private readonly TextBlock _previewEmpty = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, TextAlignment = TextAlignment.Center };
        private readonly SqlPreview _sourcePreview;
        private readonly SqlPreview _targetPreview;
        private readonly Brush _added;
        private readonly Brush _removed;
        private readonly double _lineHeight;
        private SqlColors _sql;
        private double _charWidth;
        private SideBySide _shown;
        private int _changeIndex;
        private int _previewVersion;
        private bool _syncing;

        private readonly DispatcherTimer _clock;
        private KeyHook _keys;
        private List<ServerChoice> _servers = new List<ServerChoice>();
        private bool _building;
        private DacCompareResult _result;
        private Side _comparedSource;
        private Side _comparedTarget;
        private CancellationTokenSource _running;
        private Stopwatch _elapsed;
        private Task _work = Task.FromResult(0);
        /// <summary>What including each difference brings in with it (DacFx's include dependencies), once read.</summary>
        private Dictionary<DacDifference, List<DacDifference>> _needs;

        private CompareWindow()
        {
            Title = "Quill - Compare Schemas";
            var work = SystemParameters.WorkArea;
            Width = Math.Max(820, Math.Min(1240, work.Width * 0.9));
            Height = Math.Max(520, Math.Min(860, work.Height * 0.9));
            MinWidth = 760;
            MinHeight = 460;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ThemeStyles.Apply(this, _t);

            _filter.SetResourceReference(StyleProperty, "Field");
            _filterPlaceholder = new TextBlock
            {
                Text = "Filter by name or type",
                Foreground = _t.Faint,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 0, 0),
            };
            _showChange = Chip("Change", "Objects on both that differ.");
            _showAdd = Chip("Add", "Objects only on the source: created on the target.");
            _showDelete = Chip("Delete", "Objects only on the target: dropped from it when picked. None are picked at first.");

            _added = Frozen(_t.Dark ? Color.FromRgb(0x24, 0x47, 0x2C) : Color.FromRgb(0xD5, 0xF0, 0xD9));
            _removed = Frozen(_t.Dark ? Color.FromRgb(0x52, 0x27, 0x2B) : Color.FromRgb(0xF8, 0xD8, 0xDB));
            _lineHeight = _t.MonoSize * _t.Mono.LineSpacing;
            _sourcePreview = new SqlPreview(_sourceBox, _lineHeight, span => Place(_sourceBox, span), () => _sourceBox.Selection.IsEmpty);
            _targetPreview = new SqlPreview(_targetBox, _lineHeight, span => Place(_targetBox, span), () => _targetBox.Selection.IsEmpty);

            _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
            _view.CustomSort = new RowOrder();
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CompareRow.Group)));
            _view.Filter = o => o is CompareRow r && Shown(r);

            _clock = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            _clock.Tick += (s, e) => ShowElapsed();

            Content = BuildLayout();
            Wire();
            ReadRemembered();
            ShowEmpty("Pick the source (the database to copy from) and the target (the one to update), then Compare (F5).");
            PreviewMessage("");
            UpdateCounts();
        }

        // ------------------------------------------------------------------ showing

        /// <summary>Shows the window, or brings it back (after Script it hides, keeping what is picked).</summary>
        public static void ShowOrActivate()
        {
            var window = _instance;
            if (window == null)
            {
                window = new CompareWindow();
                TabTheme.OwnBySsms(window);
                _instance = window;
                window.Show();
            }
            else
            {
                if (!window.IsVisible) window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }
            window.LoadServers();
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

            // Source and target.
            var pair = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pair.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pair.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            pair.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddSide(pair, 0, "Source", "The database to copy from.", _source);
            AddSide(pair, 2, "Target", "The database to update: it is made to match the source.", _target);
            var hint = new TextBlock { Text = "The target is changed to match the source.", Foreground = _t.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(hint, 3);
            pair.Children.Add(hint);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _swap.ToolTip = "Swaps the source and the target.";
            _compare.ToolTip = "Compares the two databases' schemas (F5). DacFx reads both whole: it takes a while.";
            _compare.MinWidth = 90;
            buttons.Children.Add(_swap);
            buttons.Children.Add(Spaced(_compare, 6));
            var below = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(buttons, Dock.Right);
            below.Children.Add(buttons);
            Grid.SetColumn(below, 3);
            Grid.SetRow(below, 2);
            pair.Children.Add(below);
            root.Children.Add(pair);

            // Filter and picks.
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var picks = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _pickAll.ToolTip = "Picks every difference shown (the filter and the Change, Add and Delete chips decide which).";
            _pickNone.ToolTip = "Unpicks every difference shown, except what something still picked needs.";
            picks.Children.Add(_pickAll);
            picks.Children.Add(Spaced(_pickNone, 6));
            DockPanel.SetDock(picks, Dock.Right);
            bar.Children.Add(picks);
            var filterBox = new Grid { VerticalAlignment = VerticalAlignment.Center };
            filterBox.Children.Add(_filter);
            filterBox.Children.Add(_filterPlaceholder);
            bar.Children.Add(filterBox);
            bar.Children.Add(Spaced(_showChange, 10));
            bar.Children.Add(Spaced(_showAdd, 6));
            bar.Children.Add(Spaced(_showDelete, 6));
            bar.Children.Add(new FrameworkElement());
            Grid.SetRow(bar, 1);
            root.Children.Add(bar);

            // The differences.
            BuildList();
            _empty.Foreground = _t.Muted;
            var listBox = new Grid();
            listBox.Children.Add(_list);
            listBox.Children.Add(_empty);
            Grid.SetRow(listBox, 2);
            root.Children.Add(listBox);

            var splitter = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Rows };
            Grid.SetRow(splitter, 3);
            root.Children.Add(splitter);

            // Source and target scripts of the selected difference.
            var preview = new DockPanel();
            var head = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal };
            _previousChange.ToolTip = "Previous change (Shift+F8)";
            _nextChange.ToolTip = "Next change (F8)";
            _previousChange.MinWidth = _nextChange.MinWidth = 30;
            _changePosition.Foreground = _t.Muted;
            nav.Children.Add(_previousChange);
            nav.Children.Add(_changePosition);
            nav.Children.Add(_nextChange);
            DockPanel.SetDock(nav, Dock.Right);
            head.Children.Add(nav);
            head.Children.Add(_previewTitle);
            DockPanel.SetDock(head, Dock.Top);
            preview.Children.Add(head);

            _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _panes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _panes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _sourceTitle.Foreground = _t.Muted;
            _targetTitle.Foreground = _t.Muted;
            Grid.SetColumn(_targetTitle, 2);
            _panes.Children.Add(_sourceTitle);
            _panes.Children.Add(_targetTitle);
            SetUpBox(_sourceBox, 0);
            SetUpBox(_targetBox, 2);
            _previewEmpty.Foreground = _t.Muted;
            var previewBox = new Grid();
            previewBox.Children.Add(_panes);
            previewBox.Children.Add(_previewEmpty);
            preview.Children.Add(previewBox);
            Grid.SetRow(preview, 4);
            root.Children.Add(preview);

            // Status and Script.
            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            _script.MinWidth = 90;
            _script.ToolTip = "Opens the update for what is picked in a new query window on the target, to review and run.";
            DockPanel.SetDock(_script, Dock.Right);
            bottom.Children.Add(_script);
            _status.Foreground = _t.Muted;
            _status.Margin = new Thickness(0, 0, 12, 0);
            bottom.Children.Add(_status);
            Grid.SetRow(bottom, 5);
            root.Children.Add(bottom);
            return root;
        }

        private void AddSide(Grid grid, int row, string label, string tip, Picker picker)
        {
            var text = new TextBlock { Text = label, Foreground = _t.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), MinWidth = 44, ToolTip = tip };
            Grid.SetRow(text, row);
            grid.Children.Add(text);
            picker.Server.ToolTip = "The servers of the open query windows and Object Explorer.";
            Grid.SetRow(picker.Server, row);
            Grid.SetColumn(picker.Server, 1);
            grid.Children.Add(picker.Server);
            picker.Database.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetRow(picker.Database, row);
            Grid.SetColumn(picker.Database, 2);
            grid.Children.Add(picker.Database);
        }

        private void SetUpBox(RichTextBox box, int column)
        {
            box.IsReadOnly = true;
            box.IsReadOnlyCaretVisible = true;
            box.AcceptsReturn = true;
            box.FontFamily = _t.Mono;
            box.FontSize = _t.MonoSize;
            box.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.Background = _t.Editor;
            box.Foreground = _t.Text;
            box.BorderBrush = _t.Border;
            box.CaretBrush = _t.Text;
            box.SelectionBrush = _t.Accent;
            box.Document = new FlowDocument { PagePadding = new Thickness(4) };
            box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => KeepInStep(box, e)), true);
            Grid.SetRow(box, 1);
            Grid.SetColumn(box, column);
            _panes.Children.Add(box);
        }

        private void BuildList()
        {
            var grid = new GridView();
            var check = new FrameworkElementFactory(typeof(CheckBox));
            check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(CompareRow.Included)) { Mode = BindingMode.OneWay });
            check.SetBinding(IsEnabledProperty, new Binding(nameof(CompareRow.CanToggle)) { Mode = BindingMode.OneWay });
            check.SetValue(FocusableProperty, false);
            check.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            check.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnCheckClick));
            grid.Columns.Add(new GridViewColumn { CellTemplate = new DataTemplate { VisualTree = check }, Width = 34 });
            grid.Columns.Add(new GridViewColumn { Header = "Type", DisplayMemberBinding = new Binding(nameof(CompareRow.Type)), Width = 150 });
            grid.Columns.Add(new GridViewColumn { Header = "Name", DisplayMemberBinding = new Binding(nameof(CompareRow.Name)), Width = 360 });
            var note = new FrameworkElementFactory(typeof(TextBlock));
            note.SetBinding(TextBlock.TextProperty, new Binding(nameof(CompareRow.Note)));
            note.SetValue(TextBlock.ForegroundProperty, _t.Muted);
            note.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            grid.Columns.Add(new GridViewColumn { Header = "Note", CellTemplate = new DataTemplate { VisualTree = note }, Width = 420 });
            _list.View = grid;
            _list.ItemsSource = _view;
            _list.SelectionMode = SelectionMode.Extended;
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetIsVirtualizingWhenGrouping(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
            _list.ItemContainerStyle = (Style)Resources["Row"];

            var header = new FrameworkElementFactory(typeof(TextBlock));
            var text = new MultiBinding { StringFormat = "{0}  ({1})" };
            text.Bindings.Add(new Binding("Name"));
            text.Bindings.Add(new Binding("ItemCount"));
            header.SetBinding(TextBlock.TextProperty, text);
            header.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            header.SetValue(TextBlock.ForegroundProperty, _t.Muted);
            header.SetValue(MarginProperty, new Thickness(6, 8, 0, 3));
            _list.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = header } });
        }

        private ToggleButton Chip(string text, string tip)
        {
            var chip = new ToggleButton { Content = text, ToolTip = tip, IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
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

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        // ------------------------------------------------------------------ events

        private void Wire()
        {
            _source.Server.SelectionChanged += (s, e) => { if (!_building) ServerChanged(_source); };
            _target.Server.SelectionChanged += (s, e) => { if (!_building) ServerChanged(_target); };
            _swap.Click += (s, e) => Swap();
            _compare.Click += (s, e) =>
            {
                if (_running != null) Cancel();
                else Compare();
            };
            _filter.TextChanged += (s, e) =>
            {
                _filterPlaceholder.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _view.Refresh();
                UpdateCounts();
            };
            foreach (var chip in new[] { _showChange, _showAdd, _showDelete })
            {
                chip.Checked += (s, e) => FilterChanged();
                chip.Unchecked += (s, e) => FilterChanged();
            }
            _pickAll.Click += (s, e) => Toggle(_view.Cast<CompareRow>().ToList(), true);
            _pickNone.Click += (s, e) => Toggle(_view.Cast<CompareRow>().ToList(), false);
            _list.SelectionChanged += (s, e) => ShowPreview();
            _list.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None) return;
                e.Handled = true;
                var rows = _list.SelectedItems.Cast<CompareRow>().ToList();
                if (rows.Count > 0) Toggle(rows, !rows[0].Included);
            };
            _previousChange.Click += (s, e) => GoToChange(_changeIndex - 1);
            _nextChange.Click += (s, e) => GoToChange(_changeIndex + 1);
            _script.Click += (s, e) => Script();
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.F5)
                {
                    e.Handled = true;
                    if (_running == null) Compare();
                }
                else if (e.Key == Key.F8)
                {
                    e.Handled = true;
                    GoToChange(_changeIndex + (Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1));
                }
                else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    _filter.Focus();
                    _filter.SelectAll();
                }
            };
            // Without the hook SSMS runs its own shortcuts first and Esc never arrives.
            SourceInitialized += (s, e) => _keys = new KeyHook(this, OnEscape);
            Closed += (s, e) =>
            {
                _keys?.Dispose();
                _keys = null;
                _clock.Stop();
                _running?.Cancel();
                _running = null;
                _result = null;
                _needs = null;
                if (ReferenceEquals(_instance, this)) _instance = null;
            };
        }

        private void OnEscape()
        {
            foreach (var combo in new[] { _source.Server, _source.Database, _target.Server, _target.Database })
            {
                if (!combo.IsDropDownOpen) continue;
                combo.IsDropDownOpen = false;
                return;
            }
            Close();
        }

        private void FilterChanged()
        {
            _view.Refresh();
            UpdateCounts();
        }

        private bool Shown(CompareRow row)
        {
            var chip = row.Item.Action == CompareAction.Add ? _showAdd : row.Item.Action == CompareAction.Delete ? _showDelete : _showChange;
            if (chip.IsChecked != true) return false;
            string filter = _filter.Text.Trim();
            return filter.Length == 0
                || row.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || row.Name.Replace("[", "").Replace("]", "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || row.Type.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ------------------------------------------------------------------ servers and databases

        /// <summary>The servers of the open query windows and Object Explorer; each side keeps or gets its pick.</summary>
        private void LoadServers()
        {
            string sourceKey = SelectedServer(_source)?.Connection.Key;
            string targetKey = SelectedServer(_target)?.Connection.Key;
            bool first = sourceKey == null && targetKey == null;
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
                    if (c != null && seen.Add(c.Key)) servers.Add(new ServerChoice { Connection = c, Database = w.Connection.Database });
                }
            }
            catch (Exception ex)
            {
                Log.Error("Compare Schemas: query window servers", ex);
            }
            try
            {
                foreach (var node in OpenQueryOnConnect.Roots())
                {
                    if (!OpenQueryOnConnect.ServerNode(node, out var info, out _, out _)) continue;
                    var ui = OpenQueryOnConnect.UIConnectionFor(info);
                    var c = ui != null ? SsmsConnection.FromUi(ui) : null;
                    if (c != null && seen.Add(c.Key)) servers.Add(new ServerChoice { Connection = c });
                }
            }
            catch (Exception ex)
            {
                Log.Error("Compare Schemas: Object Explorer servers", ex);
            }
            _servers = servers;

            if (first)
            {
                // The pair compared last time when its servers are here; the target is otherwise the active window's.
                if (Has(_rememberedTarget)) { targetKey = _rememberedTarget; _target.Want = _rememberedTargetDatabase; }
                else
                {
                    var active = servers.FirstOrDefault(s => s.Supported);
                    targetKey = active?.Connection.Key;
                    _target.Want = active?.Database;
                }
                if (Has(_rememberedSource)) { sourceKey = _rememberedSource; _source.Want = _rememberedSourceDatabase; }
                else sourceKey = servers.FirstOrDefault(s => s.Supported && s.Connection.Key != targetKey)?.Connection.Key;
            }
            Fill(_source, sourceKey);
            Fill(_target, targetKey);
            if (servers.Count == 0) ShowEmpty("Connect to the servers in Object Explorer (or open a query window on each), then pick the source and the target.");
        }

        private bool Has(string key) => key != null && _servers.Any(s => s.Supported && s.Connection.Key == key);

        private void Fill(Picker picker, string key)
        {
            string before = SelectedServer(picker)?.Connection.Key;
            _building = true;
            picker.Server.Items.Clear();
            foreach (var s in _servers) picker.Server.Items.Add(new ComboBoxItem { Content = s.Label, Tag = s, IsEnabled = s.Supported });
            picker.Server.SelectedIndex = _servers.FindIndex(s => s.Supported && s.Connection.Key == key);
            _building = false;
            if (before == null || before != key || picker.Database.Items.Count == 0) ServerChanged(picker);
        }

        private static ServerChoice SelectedServer(Picker picker) => (picker.Server.SelectedItem as ComboBoxItem)?.Tag as ServerChoice;

        private void ServerChanged(Picker picker)
        {
            var server = SelectedServer(picker);
            string want = picker.Want ?? picker.Database.SelectedItem as string ?? server?.Database;
            picker.Database.ItemsSource = null;
            if (server == null || !server.Supported) return;
            if (KnownDatabases.TryGetValue(server.Connection.Key, out var known)) ShowDatabases(picker, known, want);
            var c = server.Connection;
            Task.Run(() =>
            {
                using (var conn = new SqlConnection(c.ConnectionString("master")))
                {
                    conn.Open();
                    return ObjectSearch.LoadDatabases(conn).Where(d => !d.System).Select(d => d.Name).ToList();
                }
            }).ContinueWith(t =>
            {
                if (!ReferenceEquals(SelectedServer(picker), server)) return;
                if (t.IsFaulted)
                {
                    string message = t.Exception?.GetBaseException().Message ?? "";
                    Log.Write("Compare Schemas: listing databases on " + c + " failed: " + message);
                    _status.Text = "Could not list the databases on " + c.Server + ": " + message;
                    return;
                }
                KnownDatabases[c.Key] = t.Result;
                ShowDatabases(picker, t.Result, picker.Want ?? picker.Database.SelectedItem as string ?? want);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private static void ShowDatabases(Picker picker, List<string> databases, string want)
        {
            picker.Database.ItemsSource = databases;
            string match = databases.FirstOrDefault(d => string.Equals(d, want, StringComparison.OrdinalIgnoreCase));
            if (match != null) picker.Database.SelectedItem = match;
            picker.Want = null;
        }

        private static Side Pick(Picker picker)
        {
            var server = SelectedServer(picker);
            string database = picker.Database.SelectedItem as string;
            if (server == null || !server.Supported || string.IsNullOrEmpty(database)) return null;
            return new Side { Connection = server.Connection, Database = database };
        }

        private void Swap()
        {
            string sourceKey = SelectedServer(_source)?.Connection.Key, sourceDatabase = _source.Database.SelectedItem as string;
            string targetKey = SelectedServer(_target)?.Connection.Key, targetDatabase = _target.Database.SelectedItem as string;
            Set(_source, targetKey, targetDatabase);
            Set(_target, sourceKey, sourceDatabase);
        }

        private void Set(Picker picker, string key, string database)
        {
            if (SelectedServer(picker)?.Connection.Key == key && KnownDatabases.TryGetValue(key ?? "", out var known))
            {
                ShowDatabases(picker, known, database);
                return;
            }
            picker.Want = database;
            _building = true;
            picker.Server.SelectedIndex = _servers.FindIndex(s => s.Supported && s.Connection.Key == key);
            _building = false;
            ServerChanged(picker);
        }

        // ------------------------------------------------------------------ the pair compared last

        private static string RememberedPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "compare.txt");

        private static void ReadRemembered()
        {
            if (_rememberedRead) return;
            _rememberedRead = true;
            try
            {
                if (!File.Exists(RememberedPath)) return;
                var lines = File.ReadAllLines(RememberedPath);
                if (lines.Length < 4) return;
                _rememberedSource = lines[0];
                _rememberedSourceDatabase = lines[1];
                _rememberedTarget = lines[2];
                _rememberedTargetDatabase = lines[3];
            }
            catch (Exception ex)
            {
                Log.Write("Compare Schemas: could not read the last pair - " + ex.Message);
            }
        }

        private static void Remember(Side source, Side target)
        {
            _rememberedSource = source.Connection.Key;
            _rememberedSourceDatabase = source.Database;
            _rememberedTarget = target.Connection.Key;
            _rememberedTargetDatabase = target.Database;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RememberedPath));
                File.WriteAllLines(RememberedPath, new[] { _rememberedSource, _rememberedSourceDatabase, _rememberedTarget, _rememberedTargetDatabase });
            }
            catch (Exception ex)
            {
                Log.Write("Compare Schemas: could not save the pair - " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ comparing

        /// <summary>A connection string for DacFx: the window's sign-in, its own pool, time to connect.</summary>
        private static string DacConnectionString(Side side)
        {
            var b = new SqlConnectionStringBuilder(side.Connection.ConnectionString(side.Database))
            {
                ApplicationName = "Quill Compare Schemas",
                ConnectTimeout = 30,
                MaxPoolSize = 100,
            };
            return b.ConnectionString;
        }

        private void Compare()
        {
            var source = Pick(_source);
            var target = Pick(_target);
            if (source == null || target == null)
            {
                ShowEmpty("Pick a server and a database for both the source and the target.");
                return;
            }
            if (source.Connection.Key == target.Connection.Key && string.Equals(source.Database, target.Database, StringComparison.OrdinalIgnoreCase))
            {
                ShowEmpty("The source and the target are the same database.");
                return;
            }
            Remember(source, target);
            ClearResult();
            var cancel = new CancellationTokenSource();
            _running = cancel;
            _elapsed = Stopwatch.StartNew();
            _clock.Start();
            SetRunning(true);
            ShowEmpty("Comparing " + source.Label + " with " + target.Label + "...\n\nDacFx reads both databases' whole schemas: this takes a while, longer the first time.");
            ShowElapsed();
            string sourceCs = DacConnectionString(source);
            string targetCs = DacConnectionString(target);
            Log.Write("Compare Schemas: comparing " + source.Label + " with " + target.Label);
            Task.Run(() =>
            {
                if (!DacCompare.Available(out string why))
                    throw new InvalidOperationException("Compare Schemas needs DacFx, which comes with SSMS 19 and later, and it was not found: " + why);
                var result = DacCompare.Compare(sourceCs, targetCs, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                // Deletes start unpicked: what is only on the target is often work in progress there.
                foreach (var d in result.Differences)
                    if (d.Action == CompareAction.Delete && d.Included) result.SetIncluded(d, false);
                result.Refresh();
                return result;
            }, cancel.Token).ContinueWith(t =>
            {
                if (!ReferenceEquals(_running, cancel)) return;
                _running = null;
                _clock.Stop();
                SetRunning(false);
                double seconds = _elapsed.Elapsed.TotalSeconds;
                if (t.IsCanceled || cancel.IsCancellationRequested)
                {
                    ShowEmpty("Compare cancelled.");
                    _status.Text = "";
                    return;
                }
                if (t.IsFaulted)
                {
                    var ex = t.Exception.GetBaseException();
                    Log.Error("Compare Schemas", ex);
                    ShowEmpty("The compare failed: " + ex.Message);
                    _status.Text = "";
                    return;
                }
                Log.Write($"Compare Schemas: {t.Result.Differences.Count} differences in {seconds:0.0} s");
                ShowResult(t.Result, source, target, seconds);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void Cancel()
        {
            _running?.Cancel();
            _status.Text = "Cancelling...";
        }

        private void SetRunning(bool running)
        {
            _compare.Content = running ? "_Cancel" : "_Compare";
            _swap.IsEnabled = !running;
            _source.Server.IsEnabled = _source.Database.IsEnabled = !running;
            _target.Server.IsEnabled = _target.Database.IsEnabled = !running;
        }

        private void ShowElapsed()
        {
            if (_elapsed == null) return;
            _status.Text = "Comparing... " + ((int)_elapsed.Elapsed.TotalSeconds).ToString(CultureInfo.CurrentCulture) + " s";
        }

        private void ClearResult()
        {
            _result = null;
            _needs = null;
            _comparedSource = _comparedTarget = null;
            _rows.Clear();
            PreviewMessage("");
            UpdateCounts();
        }

        private void ShowResult(DacCompareResult result, Side source, Side target, double seconds)
        {
            _result = result;
            _comparedSource = source;
            _comparedTarget = target;
            _sourceTitle.Text = "Source: " + source.Label;
            _targetTitle.Text = "Target: " + target.Label;
            foreach (var d in result.Differences) _rows.Add(new CompareRow(d));
            string took = " (compared in " + seconds.ToString("0", CultureInfo.CurrentCulture) + " s)";
            if (!result.IsValid && result.Errors.Count > 0)
                Log.Write("Compare Schemas: DacFx reported " + result.Errors.Count + " errors, first: " + result.Errors[0]);
            if (_rows.Count == 0)
            {
                ShowEmpty(result.IsValid || result.Errors.Count == 0
                    ? "The schemas match: nothing to update." + took
                    : "DacFx could not compare them: " + result.Errors[0]);
                UpdateCounts();
                return;
            }
            _empty.Visibility = Visibility.Collapsed;
            _list.Visibility = Visibility.Visible;
            UpdateCounts();
            _status.Text = _rows.Count + " differences" + took + (result.Errors.Count > 0 ? ". DacFx warned: " + result.Errors[0] : "");
            PreviewMessage("Select a difference to see the source and the target side by side.");
            _list.SelectedIndex = 0;
            _list.Focus();

            // What each difference needs, for the notes; in the background, after the list is up.
            InOrder(() =>
            {
                var needs = new Dictionary<DacDifference, List<DacDifference>>();
                foreach (var d in result.Differences) needs[d] = result.IncludeDependencies(d);
                return needs;
            }, needs =>
            {
                if (!ReferenceEquals(result, _result)) return;
                _needs = needs;
                UpdateNotes();
            });
        }

        // ------------------------------------------------------------------ picking

        private void OnCheckClick(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is CompareRow row)) return;
            bool include = (sender as ToggleButton)?.IsChecked == true;
            var rows = _list.SelectedItems.Contains(row) && _list.SelectedItems.Count > 1
                ? _list.SelectedItems.Cast<CompareRow>().ToList()
                : new List<CompareRow> { row };
            Toggle(rows, include);
        }

        /// <summary>
        /// Picks or unpicks the rows. DacFx decides: picking brings in what they need, and what a picked difference
        /// needs stays picked. The rows change at once and are set to DacFx's answer when it comes.
        /// </summary>
        private void Toggle(IList<CompareRow> rows, bool include)
        {
            var result = _result;
            if (result == null) return;
            var changing = rows.Where(r => r.CanToggle && r.Included != include).ToList();
            if (changing.Count == 0) return;
            var before = _rows.Where(r => r.Included).Select(r => r.Item).ToList();
            foreach (var r in changing) r.Included = include;
            InOrder(() =>
            {
                var refused = new List<DacDifference>();
                foreach (var r in changing)
                    if (!result.SetIncluded(r.Item, include)) refused.Add(r.Item);
                result.Refresh();
                return refused;
            }, refused =>
            {
                if (!ReferenceEquals(result, _result)) return;
                foreach (var r in _rows) r.Included = r.Item.Included;
                UpdateNotes();
                UpdateCounts();
                var asked = new HashSet<DacDifference>(changing.Select(r => r.Item));
                var brought = _rows.Where(r => r.Included && !before.Contains(r.Item) && !asked.Contains(r.Item)).Select(r => r.Item).ToList();
                if (refused.Count > 0)
                {
                    var first = refused[0];
                    string by = NeededBy(first).FirstOrDefault();
                    _status.Text = "Kept " + first.Name + (by != null ? ": " + by + " needs it. Unpick that first." : ": DacFx needs it for what is picked.")
                        + (refused.Count > 1 ? " (" + (refused.Count - 1) + " more kept)" : "");
                }
                else if (brought.Count > 0)
                    _status.Text = "Also picked " + brought[0].Name + (brought.Count > 1 ? " and " + (brought.Count - 1) + " more" : "") + ": what you picked needs it.";
            });
        }

        /// <summary>The picked differences that need <paramref name="item"/>.</summary>
        private List<string> NeededBy(DacDifference item)
        {
            var names = new List<string>();
            if (_needs == null) return names;
            foreach (var pair in _needs)
                if (pair.Key.Included && !ReferenceEquals(pair.Key, item) && pair.Value.Contains(item)) names.Add(pair.Key.Name);
            return names;
        }

        private void UpdateNotes()
        {
            foreach (var row in _rows)
            {
                if (!row.CanToggle)
                {
                    row.Note = "Always part of the update";
                    continue;
                }
                var by = row.Included ? NeededBy(row.Item) : new List<string>();
                row.Note = by.Count == 0 ? "" : "Needed by " + by[0] + (by.Count > 1 ? " and " + (by.Count - 1) + " more" : "");
            }
        }

        private void UpdateCounts()
        {
            int change = _rows.Count(r => r.Item.Action == CompareAction.Change);
            int add = _rows.Count(r => r.Item.Action == CompareAction.Add);
            int delete = _rows.Count(r => r.Item.Action == CompareAction.Delete);
            _showChange.Content = "Change " + change;
            _showAdd.Content = "Add " + add;
            _showDelete.Content = "Delete " + delete;
            int picked = _rows.Count(r => r.Included);
            _script.IsEnabled = _result != null && picked > 0;
            _script.Content = picked == 0 ? "_Script" : picked == 1 ? "_Script 1 change" : "_Script " + picked + " changes";
            _pickAll.IsEnabled = _pickNone.IsEnabled = _result != null;
        }

        /// <summary>Runs DacFx work in order, off the UI thread; <paramref name="done"/> on the UI thread.</summary>
        private void InOrder<T>(Func<T> work, Action<T> done, Action<Exception> failed = null)
        {
            var ui = TaskScheduler.FromCurrentSynchronizationContext();
            var next = _work.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _work = next;
            next.ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    var ex = t.Exception.GetBaseException();
                    Log.Error("Compare Schemas", ex);
                    if (failed != null) failed(ex);
                    else _status.Text = "Something went wrong: " + ex.Message;
                    return;
                }
                done(t.Result);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        // ------------------------------------------------------------------ the script

        private void Script()
        {
            var result = _result;
            var source = _comparedSource;
            var target = _comparedTarget;
            if (result == null || target == null) return;
            var picked = _rows.Where(r => r.Included).Select(r => r.Name).ToList();
            if (picked.Count == 0) return;
            _script.IsEnabled = false;
            _status.Text = "Making the update script...";
            InOrder(() =>
            {
                string dac = result.GenerateScript(target.Database, CancellationToken.None);
                return SchemaUpdateScript.Make(dac, new SchemaUpdate
                {
                    SourceServer = source.Connection.Server,
                    SourceDatabase = source.Database,
                    TargetServer = target.Connection.Server,
                    TargetDatabase = target.Database,
                    When = DateTime.Now,
                    Picked = picked,
                });
            }, script =>
            {
                UpdateCounts();
                if (!ReferenceEquals(result, _result)) return;
                string opened = QueryWindowOpener.OpenOn(script.Replace("\n", "\r\n"), target.Connection.UiConnection, target.Connection.Server, target.Database);
                Log.Write("Compare Schemas: " + opened);
                if (opened.IndexOf("opened", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    _status.Text = opened.Replace("Quill: ", "");
                    return;
                }
                _status.Text = "The update is in a new query window on " + target.Label + ": review it, then run it.";
                // Out of the way of the script; Compare Schemas brings it back with the picks as they were.
                Hide();
                QuillHost.SetStatus(opened + ". Tools > Quill > Compare Schemas brings the compare back.");
            }, ex =>
            {
                UpdateCounts();
                _status.Text = "DacFx could not make the script: " + ex.Message;
            });
        }

        // ------------------------------------------------------------------ side by side

        private void ShowPreview()
        {
            int version = ++_previewVersion;
            var row = _list.SelectedItems.Count == 1 ? _list.SelectedItem as CompareRow : null;
            var result = _result;
            if (row == null || result == null)
            {
                PreviewMessage(result == null ? "" : _list.SelectedItems.Count > 1 ? "Space picks or unpicks the selected differences." : "Select a difference to see the source and the target side by side.");
                return;
            }
            _previewTitle.Text = row.Type + " " + row.Name;
            Task.Run(() =>
            {
                result.Scripts(row.Item, out string source, out string target);
                return Tuple.Create(SideBySide.Of(source, target), source != null, target != null);
            }).ContinueWith(t =>
            {
                if (version != _previewVersion) return;
                if (t.IsFaulted)
                {
                    PreviewMessage("Could not script it: " + t.Exception?.GetBaseException().Message);
                    return;
                }
                ShowSideBySide(t.Result.Item1, t.Result.Item2, t.Result.Item3);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void ShowSideBySide(SideBySide s, bool onSource, bool onTarget)
        {
            _shown = s;
            _previewEmpty.Visibility = Visibility.Collapsed;
            _panes.Visibility = Visibility.Visible;
            _sourceTitle.Text = "Source: " + _comparedSource?.Label + (onSource ? "" : "  (not there: dropped from the target)");
            _targetTitle.Text = "Target: " + _comparedTarget?.Label + (onTarget ? "" : "  (not there: created)");
            if (_sql == null) _sql = SqlColors.For(_t.Editor is SolidColorBrush editor ? editor.Color : (_t.Dark ? Colors.Black : Colors.White));
            double width = Math.Max(PageWidthFor(s.Left), PageWidthFor(s.Right));
            _sourceBox.Document = new FlowDocument { PagePadding = new Thickness(4), PageWidth = width };
            _targetBox.Document = new FlowDocument { PagePadding = new Thickness(4), PageWidth = width };
            bool toChange = s.Changes.Count > 0 && onSource && onTarget;
            int top = toChange ? Math.Max(0, s.Changes[0] - 3) : 0;
            _sourcePreview.Show(_sql, s.Left, top, s.LeftMarks, _added, null, lineBreaks: true);
            _targetPreview.Show(_sql, s.Right, top, s.RightMarks, _removed, null, lineBreaks: true);
            _changeIndex = 0;
            if (toChange) GoToChange(0);
            else
            {
                Scroll(0);
                UpdateChangePosition();
            }
        }

        private static void Place(RichTextBox box, Span span)
        {
            box.Document.Blocks.Clear();
            box.Document.Blocks.Add(new Paragraph(span) { Margin = new Thickness(0) });
        }

        private void PreviewMessage(string message)
        {
            _shown = null;
            _sourcePreview.Clear();
            _targetPreview.Clear();
            _previewTitle.Text = "";
            _panes.Visibility = Visibility.Collapsed;
            _previewEmpty.Text = message;
            _previewEmpty.Visibility = Visibility.Visible;
            UpdateChangePosition();
        }

        private void GoToChange(int index)
        {
            if (_shown == null || _shown.Changes.Count == 0) return;
            _changeIndex = Math.Max(0, Math.Min(_shown.Changes.Count - 1, index));
            Scroll(Math.Max(0, _shown.Changes[_changeIndex] - 3) * _lineHeight);
            UpdateChangePosition();
        }

        private void UpdateChangePosition()
        {
            int count = _shown?.Changes.Count ?? 0;
            _changePosition.Text = _shown == null ? "" : count == 0 ? "no changed lines" : count == 1 ? "1 change" : (_changeIndex + 1) + " of " + count + " changes";
            _previousChange.IsEnabled = count > 1 && _changeIndex > 0;
            _nextChange.IsEnabled = count > 1 && _changeIndex < count - 1;
        }

        private void Scroll(double offset)
        {
            _syncing = true;
            try
            {
                FindScroller(_sourceBox)?.ScrollToVerticalOffset(offset);
                FindScroller(_targetBox)?.ScrollToVerticalOffset(offset);
            }
            finally
            {
                _syncing = false;
            }
        }

        /// <summary>The two sides scroll together.</summary>
        private void KeepInStep(RichTextBox from, ScrollChangedEventArgs e)
        {
            if (_syncing || (e.VerticalChange == 0 && e.HorizontalChange == 0)) return;
            var other = FindScroller(ReferenceEquals(from, _sourceBox) ? _targetBox : _sourceBox);
            if (other == null) return;
            _syncing = true;
            try
            {
                if (Math.Abs(other.VerticalOffset - e.VerticalOffset) > 0.5) other.ScrollToVerticalOffset(e.VerticalOffset);
                if (Math.Abs(other.HorizontalOffset - e.HorizontalOffset) > 0.5) other.ScrollToHorizontalOffset(e.HorizontalOffset);
            }
            finally
            {
                _syncing = false;
            }
        }

        private static ScrollViewer FindScroller(DependencyObject parent)
        {
            if (parent == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is ScrollViewer viewer) return viewer;
                var found = FindScroller(child);
                if (found != null) return found;
            }
            return null;
        }

        private double PageWidthFor(string text)
        {
            int columns = 0, column = 0;
            foreach (char ch in text)
            {
                if (ch == '\n') column = 0;
                else column++;
                if (column > columns) columns = column;
            }
            return Math.Max(200, columns * CharWidth() + 40);
        }

        private double CharWidth()
        {
            if (_charWidth > 0) return _charWidth;
            var typeface = new Typeface(_t.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var sample = new FormattedText("MMMMMMMMMM", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, _t.MonoSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return _charWidth = sample.WidthIncludingTrailingWhitespace / 10;
        }

        private void ShowEmpty(string message)
        {
            _empty.Text = message;
            _empty.Visibility = Visibility.Visible;
            _list.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        }

        // ------------------------------------------------------------------ names

        private static readonly Dictionary<string, string> TypeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ScalarFunction"] = "Scalar function",
            ["TableValuedFunction"] = "Table-valued function",
            ["InlineTableValuedFunction"] = "Inline function",
            ["TableType"] = "Table type",
            ["UserDefinedType"] = "User-defined type",
            ["DmlTrigger"] = "Trigger",
            ["DatabaseDdlTrigger"] = "Database trigger",
            ["PrimaryKeyConstraint"] = "Primary key",
            ["ForeignKeyConstraint"] = "Foreign key",
            ["UniqueConstraint"] = "Unique constraint",
            ["CheckConstraint"] = "Check constraint",
            ["DefaultConstraint"] = "Default",
            ["ExtendedProperty"] = "Extended property",
            ["XmlSchemaCollection"] = "XML schema collection",
            ["FullTextIndex"] = "Full-text index",
            ["FullTextCatalog"] = "Full-text catalog",
            ["ColumnStoreIndex"] = "Columnstore index",
            ["SpatialIndex"] = "Spatial index",
            ["XmlIndex"] = "XML index",
        };

        /// <summary>DacFx's type name for people: ScalarFunction is "Scalar function".</summary>
        internal static string TypeName(string type)
        {
            if (string.IsNullOrEmpty(type)) return "";
            if (TypeNames.TryGetValue(type, out var name)) return name;
            var sb = new StringBuilder();
            for (int i = 0; i < type.Length; i++)
            {
                char ch = type[i];
                if (i > 0 && char.IsUpper(ch) && !char.IsUpper(type[i - 1])) sb.Append(' ').Append(char.ToLowerInvariant(ch));
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>Change, Add, Delete; then by type and name.</summary>
        private sealed class RowOrder : IComparer
        {
            public int Compare(object x, object y)
            {
                var a = (CompareRow)x;
                var b = (CompareRow)y;
                int c = a.GroupOrder.CompareTo(b.GroupOrder);
                if (c == 0) c = string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c;
            }
        }
    }
}
