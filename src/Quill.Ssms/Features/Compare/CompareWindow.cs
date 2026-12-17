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
using System.Text.RegularExpressions;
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
using Quill.Core.Analysis;
using Quill.Core.Compare;
using Quill.Core.Search;
using Quill.Core.Settings;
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

        /// <summary>Only comments, white space, letter case, brackets or semicolons differ (once checked).</summary>
        public bool Cosmetic { get; set; }

        /// <summary>What DacFx warns about it (possible data loss, say), or null.</summary>
        public string Warning { get; set; }

        private Brush _noteBrush;

        public Brush NoteBrush
        {
            get => _noteBrush;
            set
            {
                if (ReferenceEquals(_noteBrush, value)) return;
                _noteBrush = value;
                Changed(nameof(NoteBrush));
            }
        }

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

    /// <summary>A group's header (Change, Add, Delete): its check box and count, for the rows shown.</summary>
    internal sealed class GroupState : INotifyPropertyChanged
    {
        private bool? _checked = false;
        private string _text = "";
        private bool _enabled;

        public string Name { get; set; } = "";

        public bool? Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                Changed(nameof(Checked));
            }
        }

        public string Text
        {
            get => _text;
            set
            {
                if (_text == value) return;
                _text = value;
                Changed(nameof(Text));
            }
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Changed(nameof(Enabled));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// Quill > Compare Schemas: what differs between two databases (the source, to copy from, and the target, to
    /// update), from DacFx's schema compare (Visual Studio's, from the copy SSMS ships). Check what to bring over:
    /// everything but deletes at first; checking something checks what it needs, and what is needed cannot be
    /// unchecked on its own. Changes only in comments, spacing or case can be left out (Ignore cosmetic). The
    /// selected difference's source and target scripts show side by side, the changed lines marked (and on the
    /// scroll bars). Script opens the update in a new query window on the target, as plain T-SQL in one
    /// transaction (DacFx's script without SQLCMD mode), to review and run. The servers are those of the open
    /// query windows and Object Explorer, with their sign-ins (Windows or SQL Server logins). One non-modal window,
    /// in the editor's colors; it hides after Script and keeps what is checked until it is closed.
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
        private static bool _ignoreCosmeticSetting = true;

        private sealed class ServerChoice
        {
            public SsmsConnection Connection;
            /// <summary>The database its query window is using, if it came from one.</summary>
            public string Database;
            /// <summary>Its name in Object Explorer, if it came from there.</summary>
            public string ExplorerName;
            /// <summary>What My Servers calls it (Cloud Prod), if a row there is for it.</summary>
            public string MyName;
            public bool Supported => Connection.Supported;
            private string SignIn => Connection.AuthenticationType == 0 ? "Windows" : Connection.AuthenticationType == 1 ? Connection.User : "sign-in not supported";
            public string Label => string.IsNullOrEmpty(MyName)
                ? Connection.Server + "  (" + SignIn + ")"
                : MyName + "  (" + Connection.Server + ", " + SignIn + ")";
            public bool Is(ServerEntry row) =>
                ServerList.Matches(row, ExplorerName ?? Connection.Server, RegisteredServers.ServerNameOf)
                || (ExplorerName != null && ServerList.Matches(row, Connection.Server, RegisteredServers.ServerNameOf));
        }

        /// <summary>A My Servers row not connected yet: picking it connects it.</summary>
        private sealed class MyServerChoice
        {
            public ServerEntry Row;
            public string Label
            {
                get
                {
                    string server = Row.Server.Trim(), database = (Row.Database ?? "").Trim(), name = (Row.Name ?? "").Trim();
                    return name.Length > 0 ? name + "  (" + server + ")" : database.Length > 0 ? server + "  (" + database + ")" : server;
                }
            }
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
            /// <summary>The My Servers row it is connecting to: picked once Object Explorer has it.</summary>
            public ServerEntry Pending;
            public DateTime PendingSince;
        }

        private readonly TabTheme _t = TabTheme.Current();
        private readonly Picker _source = new Picker();
        private readonly Picker _target = new Picker();
        private readonly Button _swap = new Button { Width = 32, Height = 30, Padding = new Thickness(0) };
        private readonly Button _compare = MakeButton("");
        private readonly AccessText _compareText = new AccessText { Text = "_Compare", VerticalAlignment = VerticalAlignment.Center };
        /// <summary>Two arrows, one each way.</summary>
        private readonly System.Windows.Shapes.Path _compareIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1,4 L12,4 M9,1 L12,4 L9,7 M13,10 L2,10 M5,7 L2,10 L5,13"),
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 14,
            Height = 14,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBox _filter = new TextBox { MinHeight = 26, Width = 260, Padding = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock _filterPlaceholder;
        private readonly ToggleButton _showChange;
        private readonly ToggleButton _showAdd;
        private readonly ToggleButton _showDelete;
        private readonly CheckBox _ignoreCosmetic = new CheckBox { Content = "_Ignore cosmetic changes", VerticalAlignment = VerticalAlignment.Center };
        /// <summary>In the check column's header: every row shown.</summary>
        private readonly CheckBox _allCheck = new CheckBox { Focusable = false, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Checks or unchecks every difference shown" };
        private GridViewColumn _nameColumn;
        private GridViewColumn _typeColumn;
        private GridViewColumn _noteColumn;
        private readonly Button _warningsButton = new Button { Visibility = Visibility.Collapsed, Padding = new Thickness(8, 2, 8, 2) };
        private readonly Popup _warningsPopup = new Popup();
        private readonly TextBox _warningsText = new TextBox();
        private readonly List<string> _warnings = new List<string>();
        private readonly Dictionary<string, GroupState> _groups = new Dictionary<string, GroupState>(StringComparer.OrdinalIgnoreCase);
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
        private readonly Button _previousChange = MakeButton("");
        private readonly Button _nextChange = MakeButton("");
        private readonly RichTextBox _sourceBox = new RichTextBox();
        private readonly RichTextBox _targetBox = new RichTextBox();
        private readonly Grid _panes = new Grid();
        private readonly TextBlock _previewEmpty = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, TextAlignment = TextAlignment.Center };
        private readonly SqlPreview _sourcePreview;
        private readonly SqlPreview _targetPreview;
        private readonly Brush _added;
        private readonly Brush _removed;
        private readonly Brush _addedMark;
        private readonly Brush _removedMark;
        private ChangeMarks _sourceMarks;
        private ChangeMarks _targetMarks;
        private readonly double _lineHeight;
        private SqlColors _sql;
        private double _charWidth;
        private SideBySide _shown;
        /// <summary>Why the shown difference has no changed lines (a setting, line ends...), or null.</summary>
        private string _shownWhy;
        private int _changeIndex;
        private int _previewVersion;
        private bool _syncing;

        private const string PickHint = "Pick the source (the database to copy from) and the target (the one to update), then Compare (F5).";
        private const string ConnectHint = "Connect to the servers in Object Explorer (or open a query window on each): they show up here as you do.";

        private readonly DispatcherTimer _clock;
        /// <summary>Looks for servers connected or gone while the window is up.</summary>
        private readonly DispatcherTimer _watch;
        private string _serversSeen;
        private KeyHook _keys;
        private List<ServerChoice> _servers = new List<ServerChoice>();
        /// <summary>My Servers rows not connected: listed after the servers, to connect.</summary>
        private List<MyServerChoice> _toConnect = new List<MyServerChoice>();
        private bool _building;
        private DacCompareResult _result;
        private Side _comparedSource;
        private Side _comparedTarget;
        private CancellationTokenSource _running;
        private Stopwatch _elapsed;
        private Task _work = Task.FromResult(0);
        /// <summary>What including each difference brings in with it (DacFx's include dependencies), once read.</summary>
        private Dictionary<DacDifference, List<DacDifference>> _needs;
        /// <summary>Cosmetic changes that were checked when Ignore cosmetic unchecked them: checked again when it is off.</summary>
        private readonly HashSet<DacDifference> _cosmeticWasChecked = new HashSet<DacDifference>();
        private bool _cosmeticKnown;

        private CompareWindow()
        {
            Title = "Quill - Compare Schemas";
            ReadRemembered();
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
            _showDelete = Chip("Delete", "Objects only on the target: dropped from it when checked. None are checked at first.");
            _ignoreCosmetic.ToolTip = "Hides and leaves out changes only in comments, spacing, letter case, [brackets], semicolons, or line ends inside strings: they do not change what the code does (on a case-insensitive collation; the case of a column alias can still show in FOR JSON keys). Lines that differ only in spacing or case are not marked either.";
            _ignoreCosmetic.IsChecked = _ignoreCosmeticSetting;

            _added = Frozen(_t.Dark ? Color.FromRgb(0x24, 0x47, 0x2C) : Color.FromRgb(0xD5, 0xF0, 0xD9));
            _removed = Frozen(_t.Dark ? Color.FromRgb(0x52, 0x27, 0x2B) : Color.FromRgb(0xF8, 0xD8, 0xDB));
            _addedMark = Frozen(_t.Dark ? Color.FromRgb(0x57, 0xA8, 0x63) : Color.FromRgb(0x3E, 0x9E, 0x4C));
            _removedMark = Frozen(_t.Dark ? Color.FromRgb(0xD6, 0x5A, 0x63) : Color.FromRgb(0xD1, 0x44, 0x50));
            _lineHeight = _t.MonoSize * _t.Mono.LineSpacing;
            _sourcePreview = new SqlPreview(_sourceBox, _lineHeight, span => Place(_sourceBox, span), () => _sourceBox.Selection.IsEmpty);
            _targetPreview = new SqlPreview(_targetBox, _lineHeight, span => Place(_targetBox, span), () => _targetBox.Selection.IsEmpty);

            _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
            _view.CustomSort = new RowOrder();
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CompareRow.Group)));
            _view.Filter = o => o is CompareRow r && Shown(r);

            _watch = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
            _watch.Tick += (s, e) => WatchServers();
            _clock = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            _clock.Tick += (s, e) => ShowElapsed();

            Content = BuildLayout();
            Wire();
            ShowEmpty(PickHint);
            PreviewMessage("");
            UpdateCounts();
        }

        // ------------------------------------------------------------------ showing

        /// <summary>Shows the window, or brings it back (after Script it hides, keeping what is checked).</summary>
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

            // Source and target, Swap between them and Compare beside them.
            var pair = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            for (int c = 0; c < 5; c++) pair.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pair.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pair.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            pair.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pair.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddSide(pair, 0, "Source", "The database to copy from.", _source);
            AddSide(pair, 2, "Target", "The database to update: it is made to match the source.", _target);

            _swap.ToolTip = "Swap the source and the target";
            _swap.Content = SwapIcon();
            _swap.Margin = new Thickness(8, 0, 0, 0);
            _swap.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_swap, 3);
            Grid.SetRowSpan(_swap, 3);
            pair.Children.Add(_swap);

            _compare.ToolTip = "Compares the two databases' schemas (F5). DacFx reads both whole: it takes a while.";
            _compare.MinWidth = 112;
            _compare.MinHeight = 32;
            _compare.Padding = new Thickness(14, 2, 16, 2);
            _compare.Margin = new Thickness(10, 0, 0, 0);
            _compare.VerticalAlignment = VerticalAlignment.Center;
            _compareIcon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding(nameof(Foreground)) { Source = _compare });
            var compareContent = new StackPanel { Orientation = Orientation.Horizontal };
            compareContent.Children.Add(_compareIcon);
            compareContent.Children.Add(_compareText);
            _compare.Content = compareContent;
            Grid.SetColumn(_compare, 4);
            Grid.SetRowSpan(_compare, 3);
            pair.Children.Add(_compare);

            var hint = new TextBlock
            {
                Text = "The target is updated to match the source. Nothing changes until you run the script.",
                Foreground = _t.Faint,
                Margin = new Thickness(0, 5, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetRow(hint, 3);
            Grid.SetColumn(hint, 1);
            Grid.SetColumnSpan(hint, 5);
            pair.Children.Add(hint);
            root.Children.Add(pair);

            // Filter, what to show, and the cosmetic option.
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = false };
            _ignoreCosmetic.Margin = new Thickness(16, 0, 2, 0);
            DockPanel.SetDock(_ignoreCosmetic, Dock.Right);
            bar.Children.Add(_ignoreCosmetic);
            var filterBox = new Grid { VerticalAlignment = VerticalAlignment.Center };
            filterBox.Children.Add(_filter);
            filterBox.Children.Add(_filterPlaceholder);
            bar.Children.Add(filterBox);
            bar.Children.Add(new TextBlock { Text = "Show", Foreground = _t.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) });
            bar.Children.Add(_showChange);
            bar.Children.Add(Spaced(_showAdd, 6));
            bar.Children.Add(Spaced(_showDelete, 6));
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
            _previousChange.Content = ThemeStyles.Chevron(true, _previousChange);
            _nextChange.Content = ThemeStyles.Chevron(false, _nextChange);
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
            var sourceHead = PaneTitle(_sourceTitle, _addedMark, "Lines marked green are what the target gets");
            var targetHead = PaneTitle(_targetTitle, _removedMark, "Lines marked red are what changes on the target");
            Grid.SetColumn(targetHead, 2);
            _panes.Children.Add(sourceHead);
            _panes.Children.Add(targetHead);
            SetUpBox(_sourceBox, 0);
            SetUpBox(_targetBox, 2);
            _previewEmpty.Foreground = _t.Muted;
            var previewBox = new Grid();
            previewBox.Children.Add(_panes);
            previewBox.Children.Add(_previewEmpty);
            preview.Children.Add(previewBox);
            Grid.SetRow(preview, 4);
            root.Children.Add(preview);

            // Status, DacFx's warnings, and Script.
            var bottom = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _status.Foreground = _t.Muted;
            _status.Margin = new Thickness(0, 0, 12, 0);
            // The whole text on hover when it does not fit.
            DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(_status, (s, e) => _status.ToolTip = string.IsNullOrEmpty(_status.Text) ? null : _status.Text);
            bottom.Children.Add(_status);
            BuildWarnings();
            _warningsButton.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(_warningsButton, 1);
            bottom.Children.Add(_warningsButton);
            _script.MinWidth = 112;
            _script.MinHeight = 30;
            _script.Padding = new Thickness(14, 2, 14, 2);
            _script.ToolTip = "Opens the update for what is checked in a new query window on the target, to review and run.";
            Grid.SetColumn(_script, 2);
            bottom.Children.Add(_script);
            Grid.SetRow(bottom, 5);
            root.Children.Add(bottom);
            return root;
        }

        /// <summary>Two arrows, up and down.</summary>
        private FrameworkElement SwapIcon()
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M4,13 L4,1 M1,4 L4,1 L7,4 M10,1 L10,13 M7,10 L10,13 L13,10"),
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 14,
                Height = 14,
            };
            path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding(nameof(Foreground)) { Source = _swap });
            return path;
        }

        /// <summary>A pane's title with a swatch of its marks' color.</summary>
        private static FrameworkElement PaneTitle(TextBlock title, Brush mark, string tip)
        {
            var panel = new DockPanel { Margin = new Thickness(2, 6, 0, 4), ToolTip = tip };
            var swatch = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Background = mark, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(swatch);
            title.Margin = new Thickness(0);
            panel.Children.Add(title);
            return panel;
        }

        private void BuildWarnings()
        {
            _warningsButton.Foreground = _t.Warning;
            _warningsButton.Click += (s, e) => _warningsPopup.IsOpen = !_warningsPopup.IsOpen;
            _warningsText.IsReadOnly = true;
            _warningsText.TextWrapping = TextWrapping.Wrap;
            _warningsText.BorderThickness = new Thickness(0);
            _warningsText.Background = Brushes.Transparent;
            _warningsText.Foreground = _t.Text;
            _warningsText.CaretBrush = _t.Text;
            _warningsText.SelectionBrush = _t.Accent;
            _warningsText.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _warningsPopup.Child = new Border
            {
                Background = _t.Header,
                BorderBrush = _t.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 4),
                Width = 620,
                MaxHeight = 320,
                Child = _warningsText,
            };
            _warningsPopup.PlacementTarget = _warningsButton;
            _warningsPopup.Placement = PlacementMode.Top;
            _warningsPopup.StaysOpen = false;
            _warningsPopup.AllowsTransparency = true;
            // While it is open, a click on the button only closes it (and does not open it again).
            _warningsPopup.Opened += (s, e) => _warningsButton.IsHitTestVisible = false;
            _warningsPopup.Closed += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _warningsButton.IsHitTestVisible = true));
        }

        /// <summary>DacFx's warnings: on the rows they name, and all of them behind the warnings button.</summary>
        private void ShowWarnings(DacCompareResult result)
        {
            _warnings.Clear();
            foreach (var row in _rows) row.Warning = null;
            foreach (var message in result.Errors)
            {
                string text = Regex.Replace(message ?? "", @"^\s*(Warning|Error)\s+SQL\d+:\s*", "").Trim();
                if (text.Length == 0) continue;
                _warnings.Add(text);
                foreach (var row in _rows)
                    if (!string.IsNullOrEmpty(row.Name) && text.IndexOf(row.Name, StringComparison.OrdinalIgnoreCase) >= 0) row.Warning = row.Warning == null ? text : row.Warning + " " + text;
            }
            _warningsText.Text = string.Join(Environment.NewLine + Environment.NewLine, _warnings);
            _warningsButton.Content = "\u26A0 " + _warnings.Count + (_warnings.Count == 1 ? " warning" : " warnings");
            _warningsButton.ToolTip = "What DacFx warns about (possible data loss, say). The rows it names say so in their Note.";
            _warningsButton.Visibility = _warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
            _allCheck.Click += (s, e) => Toggle(ShownRows(), _allCheck.IsChecked == true);
            _allCheck.Margin = new Thickness(5, 0, 0, 0);
            grid.Columns.Add(new GridViewColumn { Header = _allCheck, CellTemplate = new DataTemplate { VisualTree = check }, Width = 34 });
            grid.Columns.Add(new GridViewColumn { Header = "Name", DisplayMemberBinding = new Binding(nameof(CompareRow.Name)), Width = 360 });
            grid.Columns.Add(new GridViewColumn { Header = "Type", DisplayMemberBinding = new Binding(nameof(CompareRow.Type)), Width = 150 });
            var note = new FrameworkElementFactory(typeof(TextBlock));
            note.SetBinding(TextBlock.TextProperty, new Binding(nameof(CompareRow.Note)));
            note.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(CompareRow.NoteBrush)));
            note.SetBinding(ToolTipProperty, new Binding(nameof(CompareRow.Note)));
            note.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            _noteColumn = new GridViewColumn { Header = "Note", CellTemplate = new DataTemplate { VisualTree = note }, Width = 420 };
            grid.Columns.Add(_noteColumn);
            _nameColumn = grid.Columns[1];
            _typeColumn = grid.Columns[2];
            // Note takes the room left over.
            _list.SizeChanged += (s, e) => FitNote();
            _list.View = grid;
            _list.ItemsSource = _view;
            _list.SelectionMode = SelectionMode.Extended;
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetIsVirtualizingWhenGrouping(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
            _list.ItemContainerStyle = (Style)Resources["Row"];

            // Each group's header: a check box for its rows shown (a dash when some are checked) and the count.
            var header = new FrameworkElementFactory(typeof(StackPanel));
            header.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            header.SetValue(MarginProperty, new Thickness(0, 8, 0, 3));
            header.SetBinding(DataContextProperty, new Binding("Name") { Converter = new GroupLookup(this) });
            var groupCheck = new FrameworkElementFactory(typeof(CheckBox));
            groupCheck.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(GroupState.Checked)) { Mode = BindingMode.OneWay });
            groupCheck.SetBinding(IsEnabledProperty, new Binding(nameof(GroupState.Enabled)) { Mode = BindingMode.OneWay });
            groupCheck.SetValue(FocusableProperty, false);
            groupCheck.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            groupCheck.SetValue(MarginProperty, new Thickness(6, 0, 10, 0));
            groupCheck.SetValue(ToolTipProperty, "Checks or unchecks this group's differences shown");
            groupCheck.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnGroupCheckClick));
            header.AppendChild(groupCheck);
            var title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetBinding(TextBlock.TextProperty, new Binding(nameof(GroupState.Text)));
            title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            title.SetValue(TextBlock.ForegroundProperty, _t.Muted);
            title.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            header.AppendChild(title);
            _list.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = header } });
            BuildMenu();
        }

        private void FitNote()
        {
            if (_noteColumn == null || _list.ActualWidth <= 0) return;
            double used = 34 + _nameColumn.ActualWidth + _typeColumn.ActualWidth + SystemParameters.VerticalScrollBarWidth + 12;
            _noteColumn.Width = Math.Max(160, _list.ActualWidth - used);
        }

        private void BuildMenu()
        {
            var menu = new ContextMenu();
            ThemeStyles.Fill(menu.Resources, _t);
            var check = new MenuItem { Header = "_Check Selected", InputGestureText = "Space" };
            var uncheck = new MenuItem { Header = "_Uncheck Selected", InputGestureText = "Space" };
            var all = new MenuItem { Header = "Check _All" };
            var none = new MenuItem { Header = "Uncheck A_ll" };
            var copy = new MenuItem { Header = "Copy _Name", InputGestureText = "Ctrl+C" };
            check.Click += (s, e) => Toggle(SelectedRows(), true);
            uncheck.Click += (s, e) => Toggle(SelectedRows(), false);
            all.Click += (s, e) => Toggle(ShownRows(), true);
            none.Click += (s, e) => Toggle(ShownRows(), false);
            copy.Click += (s, e) => CopyNames();
            menu.Items.Add(check);
            menu.Items.Add(uncheck);
            menu.Items.Add(new Separator());
            menu.Items.Add(all);
            menu.Items.Add(none);
            menu.Items.Add(new Separator());
            menu.Items.Add(copy);
            menu.Opened += (s, e) =>
            {
                var rows = SelectedRows();
                check.IsEnabled = _result != null && rows.Any(r => r.CanToggle && !r.Included);
                uncheck.IsEnabled = _result != null && rows.Any(r => r.CanToggle && r.Included);
                all.IsEnabled = none.IsEnabled = _result != null;
                copy.IsEnabled = rows.Count > 0;
            };
            _list.ContextMenu = menu;
        }

        private List<CompareRow> SelectedRows() => _list.SelectedItems.Cast<CompareRow>().ToList();

        private List<CompareRow> ShownRows() => _view.Cast<CompareRow>().ToList();

        private void CopyNames()
        {
            var rows = SelectedRows();
            if (rows.Count == 0) return;
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(r => r.Name)));
            }
            catch (Exception ex)
            {
                _status.Text = "Could not copy: " + ex.Message;
            }
        }

        /// <summary>A group's header state, made when first asked for.</summary>
        private GroupState GroupFor(string name)
        {
            if (name == null) return null;
            if (!_groups.TryGetValue(name, out var state))
            {
                _groups[name] = state = new GroupState { Name = name };
                UpdateGroups();
            }
            return state;
        }

        private sealed class GroupLookup : IValueConverter
        {
            private readonly CompareWindow _window;

            public GroupLookup(CompareWindow window) => _window = window;

            public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => _window.GroupFor(value as string);

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
        }

        private void OnGroupCheckClick(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is GroupState group)) return;
            bool include = (sender as ToggleButton)?.IsChecked == true;
            Toggle(ShownRows().Where(r => r.Group == group.Name).ToList(), include);
        }

        /// <summary>Each group's check box and count, from the rows shown.</summary>
        private void UpdateGroups()
        {
            var shown = ShownRows();
            int all = shown.Count(r => r.Included);
            _allCheck.IsChecked = all == 0 ? false : all == shown.Count ? true : (bool?)null;
            _allCheck.IsEnabled = _result != null && shown.Any(r => r.CanToggle);
            foreach (var group in _groups.Values)
            {
                var rows = shown.Where(r => r.Group == group.Name).ToList();
                int on = rows.Count(r => r.Included);
                group.Checked = on == 0 ? false : on == rows.Count ? true : (bool?)null;
                group.Enabled = _result != null && rows.Any(r => r.CanToggle);
                group.Text = group.Name + "  (" + (on == rows.Count ? rows.Count + " checked" : on + " of " + rows.Count + " checked") + ")";
            }
        }

        /// <summary>The placeholder exactly where typed text starts (the caret's place in the empty box).</summary>
        private void AlignPlaceholder()
        {
            var at = _filter.GetRectFromCharacterIndex(0);
            if (at.IsEmpty || double.IsNaN(at.X) || double.IsInfinity(at.X) || double.IsNaN(at.Y)) return;
            _filterPlaceholder.HorizontalAlignment = HorizontalAlignment.Left;
            _filterPlaceholder.VerticalAlignment = VerticalAlignment.Top;
            _filterPlaceholder.Margin = new Thickness(at.X, at.Y, 0, 0);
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
            _source.Server.SelectionChanged += (s, e) => { if (!_building) ServerPicked(_source); };
            _target.Server.SelectionChanged += (s, e) => { if (!_building) ServerPicked(_target); };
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
            _ignoreCosmetic.Checked += (s, e) => CosmeticChanged();
            _ignoreCosmetic.Unchecked += (s, e) => CosmeticChanged();
            _filter.Loaded += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(AlignPlaceholder));
            _filter.SizeChanged += (s, e) => AlignPlaceholder();
            _list.SelectionChanged += (s, e) => ShowPreview();
            _list.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    CopyNames();
                    return;
                }
                if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None) return;
                e.Handled = true;
                var rows = SelectedRows();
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
            // Servers connected meanwhile (in Object Explorer, say) are in the lists by the time you look.
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible) _watch.Start();
                else _watch.Stop();
            };
            Activated += (s, e) => WatchServers();
            Closed += (s, e) =>
            {
                _keys?.Dispose();
                _keys = null;
                _watch.Stop();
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
            if (_warningsPopup.IsOpen)
            {
                _warningsPopup.IsOpen = false;
                return;
            }
            if (_list.ContextMenu?.IsOpen == true)
            {
                _list.ContextMenu.IsOpen = false;
                return;
            }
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
            // A cosmetic change stays in sight while it is checked (something needs it).
            if (row.Cosmetic && !row.Included && _ignoreCosmetic.IsChecked == true) return false;
            string filter = _filter.Text.Trim();
            return filter.Length == 0
                || row.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || row.Name.Replace("[", "").Replace("]", "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                || row.Type.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ------------------------------------------------------------------ servers and databases

        /// <summary>
        /// The servers of the open query windows and Object Explorer. Each side keeps its pick (listed even when its
        /// window or connection has gone: Quill connects on its own). A side with none gets the server compared last
        /// time once it is here, else one just connected; the first time, the target is the active window's.
        /// </summary>
        private void LoadServers()
        {
            _serversSeen = ServersSignature();
            var picked = new[] { SelectedServer(_source), SelectedServer(_target) };
            string sourceKey = picked[0]?.Connection.Key;
            string targetKey = picked[1]?.Connection.Key;
            bool first = _servers.Count == 0 && sourceKey == null && targetKey == null;
            var before = new HashSet<string>(_servers.Select(s => s.Connection.Key), StringComparer.OrdinalIgnoreCase);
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
                    if (!OpenQueryOnConnect.ServerNode(node, out var info, out _, out string name)) continue;
                    var ui = OpenQueryOnConnect.UIConnectionFor(info);
                    var c = ui != null ? SsmsConnection.FromUi(ui) : null;
                    if (c == null) continue;
                    if (seen.Add(c.Key)) servers.Add(new ServerChoice { Connection = c, ExplorerName = name });
                    else if (servers.FirstOrDefault(x => x.Connection.Key == c.Key) is ServerChoice known && known.ExplorerName == null) known.ExplorerName = name;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Compare Schemas: Object Explorer servers", ex);
            }
            foreach (var p in picked)
                if (p != null && seen.Add(p.Connection.Key)) servers.Add(p);
            _servers = servers;

            // My Servers: the names of those connected; the rest listed to connect.
            _toConnect = new List<MyServerChoice>();
            try
            {
                foreach (var row in ServerList.MenuRows(QuillHost.Engine?.Settings))
                {
                    var connected = servers.Where(x => x.Is(row)).ToList();
                    foreach (var x in connected)
                        if (string.IsNullOrEmpty(x.MyName) && !string.IsNullOrWhiteSpace(row.Name)) x.MyName = row.Name.Trim();
                    if (connected.Count == 0) _toConnect.Add(new MyServerChoice { Row = row });
                }
            }
            catch (Exception ex)
            {
                Log.Error("Compare Schemas: My Servers", ex);
            }

            // A side connecting to a My Servers row gets it now that it is here.
            foreach (var p in new[] { _source, _target })
            {
                if (p.Pending == null) continue;
                var arrived = servers.FirstOrDefault(x => x.Supported && x.Is(p.Pending));
                if (arrived != null)
                {
                    if (ReferenceEquals(p, _source)) sourceKey = arrived.Connection.Key;
                    else targetKey = arrived.Connection.Key;
                    _status.Text = "Connected to " + arrived.Label.Replace("  (", " (") + ".";
                    p.Pending = null;
                }
                else if (DateTime.UtcNow - p.PendingSince > TimeSpan.FromMinutes(3)) p.Pending = null;
            }

            var fresh = servers.Where(s => s.Supported && (first || !before.Contains(s.Connection.Key))).ToList();
            if (targetKey == null)
            {
                if (Has(_rememberedTarget)) { targetKey = _rememberedTarget; _target.Want = _rememberedTargetDatabase; }
                else if (fresh.FirstOrDefault(s => first || s.Connection.Key != sourceKey) is ServerChoice t)
                {
                    targetKey = t.Connection.Key;
                    _target.Want = t.Database;
                }
            }
            if (sourceKey == null)
            {
                if (Has(_rememberedSource)) { sourceKey = _rememberedSource; _source.Want = _rememberedSourceDatabase; }
                else if (fresh.FirstOrDefault(s => s.Connection.Key != targetKey) is ServerChoice f)
                {
                    sourceKey = f.Connection.Key;
                    _source.Want = f.Database;
                }
            }
            Fill(_source, sourceKey);
            Fill(_target, targetKey);
            if (servers.Count == 0) ShowEmpty(ConnectHint);
            else if (_result == null && _running == null && _empty.Text == ConnectHint) ShowEmpty(PickHint);
        }

        /// <summary>Which servers are connected, cheaply: the lists are made again only when it changes.</summary>
        private static string ServersSignature()
        {
            var sb = new StringBuilder();
            try
            {
                foreach (var w in ChromeFeature.QueryWindows())
                    if (w.DocView != null && w.Connection.Connected) sb.Append(w.Connection.Server).Append('|').Append(w.Connection.User).Append(';');
                foreach (var node in OpenQueryOnConnect.Roots())
                    if (OpenQueryOnConnect.ServerNode(node, out _, out _, out string server))
                        sb.Append(server).Append('#').Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node)).Append(';');
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("compare-servers", "Compare Schemas: watching servers - " + ex.Message);
            }
            return sb.ToString();
        }

        private void WatchServers()
        {
            if (!IsVisible || _serversSeen == null) return;
            // Not under an open list: it would change as you pick.
            if (_source.Server.IsDropDownOpen || _target.Server.IsDropDownOpen || _source.Database.IsDropDownOpen || _target.Database.IsDropDownOpen) return;
            if (ServersSignature() != _serversSeen) LoadServers();
        }

        private bool Has(string key) => key != null && _servers.Any(s => s.Supported && s.Connection.Key == key);

        private void Fill(Picker picker, string key)
        {
            string before = SelectedServer(picker)?.Connection.Key;
            _building = true;
            picker.Server.Items.Clear();
            foreach (var s in _servers) picker.Server.Items.Add(new ComboBoxItem { Content = s.Label, Tag = s, IsEnabled = s.Supported });
            if (_toConnect.Count > 0)
            {
                picker.Server.Items.Add(new ComboBoxItem
                {
                    Content = "My Servers - not connected",
                    IsEnabled = false,
                    Foreground = _t.Muted,
                    FontSize = Math.Max(9, FontSize - 1),
                    Margin = new Thickness(0, _servers.Count > 0 ? 6 : 0, 0, 0),
                });
                foreach (var m in _toConnect)
                    picker.Server.Items.Add(new ComboBoxItem { Content = m.Label, Tag = m, ToolTip = "Connects Object Explorer to it, with the sign-in My Servers uses" });
            }
            picker.Server.SelectedIndex = _servers.FindIndex(s => s.Supported && s.Connection.Key == key);
            _building = false;
            if (before == null || before != key || picker.Database.Items.Count == 0) ServerChanged(picker);
        }

        private static ServerChoice SelectedServer(Picker picker) => (picker.Server.SelectedItem as ComboBoxItem)?.Tag as ServerChoice;

        /// <summary>A server picked: a My Servers row not connected yet connects, the rest lists its databases.</summary>
        private void ServerPicked(Picker picker)
        {
            if (!((picker.Server.SelectedItem as ComboBoxItem)?.Tag is MyServerChoice my))
            {
                picker.Pending = null;
                ServerChanged(picker);
                return;
            }
            // The list shows what it did until the connection is there.
            _building = true;
            picker.Server.SelectedIndex = -1;
            _building = false;
            picker.Database.ItemsSource = null;
            Connect(picker, my);
        }

        private void Connect(Picker picker, MyServerChoice my)
        {
            var row = my.Row;
            picker.Pending = row;
            picker.PendingSince = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(row.Database)) picker.Want = row.Database.Trim();
            _status.Text = "Connecting to " + my.Label.Replace("  (", " (") + "...";
            bool started;
            try
            {
                // Its New query and Select in tree are for connecting by hand, not for this.
                OpenQueryOnConnect.QuietNextConnect(row);
                started = RegisteredServers.Connect(row.Server);
            }
            catch (Exception ex)
            {
                Log.Error("Compare Schemas: connecting to a My Servers row", ex);
                started = false;
            }
            if (started) return;
            picker.Pending = null;
            _status.Text = "Could not connect to " + row.Server.Trim() + ": see Quill's log.";
        }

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
                if (lines.Length >= 5) _ignoreCosmeticSetting = lines[4].Trim() != "0";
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
            SaveRemembered();
        }

        private static void SaveRemembered()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RememberedPath));
                File.WriteAllLines(RememberedPath, new[] { _rememberedSource ?? "", _rememberedSourceDatabase ?? "", _rememberedTarget ?? "", _rememberedTargetDatabase ?? "", _ignoreCosmeticSetting ? "1" : "0" });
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
                ShowEmpty("Choose a server and a database for both the source and the target.");
                return;
            }
            if (source.Connection.Key == target.Connection.Key && string.Equals(source.Database, target.Database, StringComparison.OrdinalIgnoreCase))
            {
                ShowEmpty("The source and the target are the same database.");
                return;
            }
            // The same pair again (after a change to a procedure, say) keeps what was checked, and the selected row.
            Dictionary<string, bool> carry = null;
            string selectedKey = null;
            if (_result != null && Same(_comparedSource, source) && Same(_comparedTarget, target))
            {
                carry = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in _rows) carry[KeyOf(r.Item)] = r.Included || _cosmeticWasChecked.Contains(r.Item);
                if (_list.SelectedItem is CompareRow selected) selectedKey = KeyOf(selected.Item);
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
                Start(result, carry);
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
                ShowResult(t.Result, source, target, seconds, carry != null, selectedKey);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void Cancel()
        {
            _running?.Cancel();
            _status.Text = "Cancelling...";
        }

        private void SetRunning(bool running)
        {
            _compareText.Text = running ? "_Cancel" : "_Compare";
            _compareIcon.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            UpdateCallToAction();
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
            _warnings.Clear();
            _warningsButton.Visibility = Visibility.Collapsed;
            _cosmeticKnown = false;
            _cosmeticWasChecked.Clear();
            _comparedSource = _comparedTarget = null;
            _rows.Clear();
            PreviewMessage("");
            UpdateCounts();
        }

        /// <summary>A difference, the same from one compare to the next.</summary>
        private static string KeyOf(DacDifference d) => d.Action + "|" + d.Type + "|" + d.Name;

        private static bool Same(Side a, Side b) =>
            a != null && b != null && a.Connection.Key == b.Connection.Key && string.Equals(a.Database, b.Database, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// What starts checked (DacFx checks everything): what was checked before for a difference seen before,
        /// otherwise everything but deletes (what is only on the target is often work in progress there).
        /// Unchecking is refused while something checked needs it, so it is tried again until nothing more gives.
        /// </summary>
        private static void Start(DacCompareResult result, Dictionary<string, bool> carry)
        {
            var off = result.Differences
                .Where(d => carry != null && carry.TryGetValue(KeyOf(d), out bool on) ? !on : d.Action == CompareAction.Delete)
                .ToList();
            bool gave = true;
            while (gave && off.Count > 0)
            {
                gave = false;
                foreach (var d in off.ToList())
                {
                    if (!result.SetIncluded(d, false)) continue;
                    off.Remove(d);
                    gave = true;
                }
            }
            result.Refresh();
        }

        private void ShowResult(DacCompareResult result, Side source, Side target, double seconds, bool kept, string selectedKey)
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
            ShowWarnings(result);
            UpdateNotes();
            _status.Text = _rows.Count + " differences" + took + (kept ? ". What you checked is kept" : "");
            PreviewMessage("Select a difference to see the source and the target side by side.");
            var again = selectedKey == null ? null : _rows.FirstOrDefault(r => KeyOf(r.Item) == selectedKey);
            if (again != null && _view.Contains(again))
            {
                _list.SelectedItem = again;
                _list.ScrollIntoView(again);
            }
            else _list.SelectedIndex = 0;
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
            // Which changes are only cosmetic: each one's two scripts, token by token.
            InOrder(() =>
            {
                var cosmetic = new HashSet<DacDifference>();
                foreach (var d in result.Differences)
                    if (d.Action == CompareAction.Change && result.IsCosmetic(d)) cosmetic.Add(d);
                return cosmetic;
            }, cosmetic =>
            {
                if (!ReferenceEquals(result, _result)) return;
                foreach (var r in _rows) r.Cosmetic = cosmetic.Contains(r.Item);
                _cosmeticKnown = true;
                Log.Write("Compare Schemas: " + cosmetic.Count + " changes only cosmetic");
                ApplyCosmetic(announce: true);
                UpdateNotes();
            });
        }

        // ------------------------------------------------------------------ checking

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
        /// Checks or unchecks the rows. DacFx decides: checking brings in what they need, and what a checked
        /// difference needs stays checked. The rows change at once and are set to DacFx's answer when it comes.
        /// </summary>
        private void Toggle(IList<CompareRow> rows, bool include, Action after = null)
        {
            var result = _result;
            if (result == null) return;
            var changing = rows.Where(r => r.CanToggle && r.Included != include).ToList();
            if (changing.Count == 0)
            {
                after?.Invoke();
                return;
            }
            var before = _rows.Where(r => r.Included).Select(r => r.Item).ToList();
            foreach (var r in changing) r.Included = include;
            UpdateCounts();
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
                    _status.Text = "Kept " + first.Name + (by != null ? ": " + by + " needs it. Uncheck that first." : ": DacFx needs it for what is checked.")
                        + (refused.Count > 1 ? " (" + (refused.Count - 1) + " more kept)" : "");
                }
                else if (brought.Count > 0)
                    _status.Text = "Also checked " + brought[0].Name + (brought.Count > 1 ? " and " + (brought.Count - 1) + " more" : "") + ": what you checked needs it.";
                after?.Invoke();
            });
        }

        /// <summary>The checked differences that need <paramref name="item"/>.</summary>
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
                    row.NoteBrush = _t.Muted;
                    continue;
                }
                var by = row.Included ? NeededBy(row.Item) : new List<string>();
                string needed = by.Count > 0 ? "Needed by " + by[0] + (by.Count > 1 ? " and " + (by.Count - 1) + " more" : "") : "";
                row.Note = row.Warning != null ? "\u26A0 " + row.Warning
                    : needed.Length > 0 ? needed
                    : row.Cosmetic ? "Only comments, spacing or case differ" : "";
                row.NoteBrush = row.Warning != null ? _t.Warning : _t.Muted;
            }
        }

        private void UpdateCounts()
        {
            bool hiding = _ignoreCosmetic.IsChecked == true;
            int change = _rows.Count(r => r.Item.Action == CompareAction.Change && !(hiding && r.Cosmetic && !r.Included));
            int add = _rows.Count(r => r.Item.Action == CompareAction.Add);
            int delete = _rows.Count(r => r.Item.Action == CompareAction.Delete);
            _showChange.Content = "Change " + change;
            _showAdd.Content = "Add " + add;
            _showDelete.Content = "Delete " + delete;
            int picked = _rows.Count(r => r.Included);
            _script.IsEnabled = _result != null && picked > 0;
            _script.Content = picked == 0 ? "_Script" : picked == 1 ? "_Script 1 change" : "_Script " + picked + " changes";
            UpdateGroups();
            UpdateCallToAction();
        }

        /// <summary>The next step stands out: Compare until there is something checked to script, then Script.</summary>
        private void UpdateCallToAction()
        {
            bool script = _result != null && _rows.Any(r => r.Included);
            Primary(_compare, _running == null && !script);
            Primary(_script, script);
        }

        private static void Primary(Button button, bool on)
        {
            if (on) button.SetResourceReference(StyleProperty, "Primary");
            else button.ClearValue(StyleProperty);
        }

        private void CosmeticChanged()
        {
            _ignoreCosmeticSetting = _ignoreCosmetic.IsChecked == true;
            SaveRemembered();
            ApplyCosmetic(announce: false);
            ShowPreview();
        }

        /// <summary>
        /// Ignore cosmetic on: cosmetic changes unchecked (each remembered) and hidden. Off: shown, and those it
        /// unchecked checked again.
        /// </summary>
        private void ApplyCosmetic(bool announce)
        {
            if (_result == null || !_cosmeticKnown)
            {
                FilterChanged();
                return;
            }
            var cosmetic = _rows.Where(r => r.Cosmetic).ToList();
            if (_ignoreCosmetic.IsChecked == true)
            {
                var on = cosmetic.Where(r => r.Included).ToList();
                foreach (var r in on) _cosmeticWasChecked.Add(r.Item);
                FilterChanged();
                Toggle(on, false, FilterChanged);
                if (cosmetic.Count > 0)
                    _status.Text = (announce ? _status.Text.TrimEnd('.') + ". " : "") + cosmetic.Count + (cosmetic.Count == 1 ? " change differs" : " changes differ")
                        + " only in comments, spacing or case: hidden and left out (Ignore cosmetic).";
            }
            else
            {
                var back = cosmetic.Where(r => _cosmeticWasChecked.Contains(r.Item)).ToList();
                _cosmeticWasChecked.Clear();
                FilterChanged();
                Toggle(back, true, FilterChanged);
            }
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
                // Out of the way of the script; Compare Schemas brings it back with the checks as they were.
                Hide();
                QuillHost.SetStatus(opened + ". Tools > Quill > Compare Schemas brings the compare back.");
            }, ex =>
            {
                UpdateCounts();
                _status.Text = "DacFx could not make the script: " + ex.Message.TrimEnd('.') + ". Compare again (F5): what you checked is kept.";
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
                PreviewMessage(result == null ? "" : _list.SelectedItems.Count > 1 ? "Space checks or unchecks the selected differences." : "Select a difference to see the source and the target side by side.");
                return;
            }
            _previewTitle.Text = row.Type + " " + row.Name;
            bool loose = _ignoreCosmetic.IsChecked == true;
            Task.Run(() =>
            {
                result.Scripts(row.Item, out string source, out string target);
                var s = SideBySide.Of(source, target, loose);
                string why = null;
                if (s.Changes.Count == 0 && source != null && target != null)
                {
                    var settings = result.SettingsChanged(row.Item);
                    why = settings.Count > 0 ? string.Join(" and ", settings) + " differs (not in the script)"
                        : loose && SideBySide.Of(source, target).Changes.Count > 0 ? "only spacing or case differs"
                        : source != target ? "only line ends or trailing spaces differ" : "the scripts match";
                }
                return Tuple.Create(s, source != null, target != null, why);
            }).ContinueWith(t =>
            {
                if (version != _previewVersion) return;
                if (t.IsFaulted)
                {
                    PreviewMessage("Could not script it: " + t.Exception?.GetBaseException().Message);
                    return;
                }
                _shownWhy = t.Result.Item4;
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
            // On the scroll bars once they are there (the panes were hidden until now).
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ShowMarks));
        }

        private void ShowMarks()
        {
            if (_sourceMarks == null) _sourceMarks = ChangeMarks.On(_sourceBox, _addedMark, GoToRow);
            if (_targetMarks == null) _targetMarks = ChangeMarks.On(_targetBox, _removedMark, GoToRow);
            _sourceMarks?.Show(_shown?.LeftRuns, _shown?.Rows ?? 0);
            _targetMarks?.Show(_shown?.RightRuns, _shown?.Rows ?? 0);
        }

        /// <summary>To the change a scroll bar mark is for.</summary>
        private void GoToRow(int row)
        {
            if (_shown == null || _shown.Changes.Count == 0) return;
            int index = 0;
            for (int i = 0; i < _shown.Changes.Count; i++)
                if (_shown.Changes[i] <= row) index = i;
            GoToChange(index);
        }

        private static void Place(RichTextBox box, Span span)
        {
            box.Document.Blocks.Clear();
            box.Document.Blocks.Add(new Paragraph(span) { Margin = new Thickness(0) });
        }

        private void PreviewMessage(string message)
        {
            _shown = null;
            _sourceMarks?.Show(null, 0);
            _targetMarks?.Show(null, 0);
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
            _changePosition.Text = _shown == null ? "" : count == 0 ? "No changed lines: " + (_shownWhy ?? "the scripts match") : count == 1 ? "1 change" : (_changeIndex + 1) + " of " + count + " changes";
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
