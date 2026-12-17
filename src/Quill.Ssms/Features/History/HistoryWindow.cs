using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Core.History;
using Quill.Ssms.Features.Highlight;
using Quill.Ssms.Features.Tabs;

namespace Quill.Ssms.Features.History
{
    /// <summary>
    /// Quill > Execution History: one non-modal window (owned by the SSMS main window) listing executed scripts,
    /// newest first, with a text search, a date range, server and database filters, a preview of the selected SQL,
    /// and Copy / Open in New Query / Delete. Queries run on a worker thread; the list follows new executions.
    /// Built in code, in the SQL editor's dark or light colors (<see cref="TabTheme"/>, <see cref="ThemeStyles"/>).
    /// </summary>
    internal sealed class HistoryWindow : Window
    {
        private const int MaxRows = 2000;
        private const string AllServers = "(all servers)";
        private const string AllDatabases = "(all databases)";
        private const int MaxColoredPreview = 60000;

        private static HistoryWindow _instance;

        // Buttons, the search box, the list's rows and headers, and the date pickers; the rest is ThemeStyles'.
        private const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Header}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
    <Setter Property='BorderThickness' Value='1' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  CornerRadius='3' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' />
              <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Faint}' />
            </Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Foreground' Value='{DynamicResource Fg.Faint}' />
              <Setter TargetName='Bd' Property='Background' Value='Transparent' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Field' TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Input}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
    <Setter Property='CaretBrush' Value='{DynamicResource Fg.Default}' />
    <Setter Property='SelectionBrush' Value='{DynamicResource Border.Focus}' />
    <Setter Property='BorderThickness' Value='1' />
    <Setter Property='Padding' Value='4,0' />
    <Setter Property='MinHeight' Value='26' />
    <Setter Property='VerticalContentAlignment' Value='Center' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  CornerRadius='3' SnapsToDevicePixels='True'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Fg.Faint}' /></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Border.Focus}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ListView'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Input}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
  </Style>
  <!-- The list's scroll viewer: the default draws white lines in the scroll bars' corner. -->
  <Style x:Key='{x:Static GridView.GridViewScrollViewerStyleKey}' TargetType='ScrollViewer'>
    <Setter Property='Focusable' Value='False' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollViewer'>
          <Grid Background='{TemplateBinding Background}' SnapsToDevicePixels='True'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='*' /><ColumnDefinition Width='Auto' /></Grid.ColumnDefinitions>
            <Grid.RowDefinitions><RowDefinition Height='*' /><RowDefinition Height='Auto' /></Grid.RowDefinitions>
            <DockPanel Margin='{TemplateBinding Padding}'>
              <ScrollViewer DockPanel.Dock='Top' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden' Focusable='False'>
                <GridViewHeaderRowPresenter SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}'
                    Columns='{Binding TemplatedParent.View.Columns, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderContainerStyle='{Binding TemplatedParent.View.ColumnHeaderContainerStyle, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderTemplate='{Binding TemplatedParent.View.ColumnHeaderTemplate, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderTemplateSelector='{Binding TemplatedParent.View.ColumnHeaderTemplateSelector, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderStringFormat='{Binding TemplatedParent.View.ColumnHeaderStringFormat, RelativeSource={RelativeSource TemplatedParent}}'
                    AllowsColumnReorder='{Binding TemplatedParent.View.AllowsColumnReorder, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderContextMenu='{Binding TemplatedParent.View.ColumnHeaderContextMenu, RelativeSource={RelativeSource TemplatedParent}}'
                    ColumnHeaderToolTip='{Binding TemplatedParent.View.ColumnHeaderToolTip, RelativeSource={RelativeSource TemplatedParent}}' />
              </ScrollViewer>
              <ScrollContentPresenter x:Name='PART_ScrollContentPresenter' KeyboardNavigation.DirectionalNavigation='Local'
                  CanContentScroll='{TemplateBinding CanContentScroll}' CanHorizontallyScroll='False' CanVerticallyScroll='False' />
            </DockPanel>
            <ScrollBar x:Name='PART_HorizontalScrollBar' Grid.Row='1' Orientation='Horizontal' Cursor='Arrow'
                Maximum='{TemplateBinding ScrollableWidth}' ViewportSize='{TemplateBinding ViewportWidth}' Value='{TemplateBinding HorizontalOffset}'
                Visibility='{TemplateBinding ComputedHorizontalScrollBarVisibility}' />
            <ScrollBar x:Name='PART_VerticalScrollBar' Grid.Column='1' Cursor='Arrow'
                Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}' Value='{TemplateBinding VerticalOffset}'
                Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}' />
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='GridViewColumnHeader'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Muted}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Header}' />
    <Setter Property='HorizontalContentAlignment' Value='Left' />
    <Setter Property='Padding' Value='7,4' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='GridViewColumnHeader'>
          <Grid>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource Border.Input}' BorderThickness='0,0,1,1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center' RecognizesAccessKey='True' />
            </Border>
            <Thumb x:Name='PART_HeaderGripper' HorizontalAlignment='Right' Width='8' Margin='0,0,-4,0'>
              <Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='Transparent' /></ControlTemplate></Thumb.Template>
            </Thumb>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='Role' Value='Padding'>
              <Setter TargetName='Bd' Property='BorderThickness' Value='0,0,0,1' />
              <Setter TargetName='PART_HeaderGripper' Property='Visibility' Value='Collapsed' />
            </Trigger>
            <Trigger Property='Role' Value='Floating'><Setter TargetName='Bd' Property='Opacity' Value='0.8' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Row' TargetType='ListViewItem'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Padding' Value='0,3' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ListViewItem'>
          <Border x:Name='Bd' Background='Transparent' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <GridViewRowPresenter Columns='{TemplateBinding GridView.ColumnCollection}' Content='{TemplateBinding Content}' VerticalAlignment='Center' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Hover}' /></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Bg.Selected}' /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='DatePicker'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='{DynamicResource Bg.Input}' />
    <Setter Property='BorderBrush' Value='{DynamicResource Border.Input}' />
  </Style>
  <Style TargetType='DatePickerTextBox'>
    <Setter Property='Foreground' Value='{DynamicResource Fg.Default}' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='CaretBrush' Value='{DynamicResource Fg.Default}' />
    <Setter Property='SelectionBrush' Value='{DynamicResource Border.Focus}' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='DatePickerTextBox'>
          <ScrollViewer x:Name='PART_ContentHost' Margin='2,0' VerticalAlignment='Center' />
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
        private readonly TabTheme _t = TabTheme.Current();

        private readonly TextBox _search = new TextBox { Width = 260, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly ComboBox _range = new ComboBox { Width = 120 };
        private readonly DatePicker _from = new DatePicker { Width = 120, Visibility = Visibility.Collapsed };
        private readonly DatePicker _to = new DatePicker { Width = 120, Visibility = Visibility.Collapsed };
        private readonly ComboBox _server = new ComboBox { MinWidth = 170 };
        private readonly ComboBox _database = new ComboBox { MinWidth = 150 };
        private readonly ListView _list = new ListView();
        private readonly TextBox _empty = new TextBox();
        private readonly TextBlock _details = new TextBlock { Margin = new Thickness(0, 6, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        /// <summary>The SQL, colored. Entries past <see cref="MaxColoredPreview"/> characters show in <see cref="_plainPreview"/> instead, which stays fast.</summary>
        private readonly RichTextBox _preview = new RichTextBox();
        private readonly TextBox _plainPreview = new TextBox();
        private SqlPreview _sqlPreview;
        private SqlColors _sql;
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Button _copy = MakeButton("_Copy");
        private readonly Button _open = MakeButton("_Open in New Query");
        private readonly Button _delete = MakeButton("_Delete");
        private readonly Button _clear = MakeButton("C_lear History...");
        private readonly Button _import = MakeButton("_Import from SQL Complete");
        private readonly DispatcherTimer _debounce;

        private KeyHook _keys;
        private CancellationTokenSource _running;
        private int _version;
        private bool _updatingFilters;
        private string _previewId;
        private string _previewText;

        private HistoryWindow()
        {
            Title = "Quill - Execution History";
            var work = SystemParameters.WorkArea;
            Width = Math.Max(640, Math.Min(1100, work.Width * 0.9));
            Height = Math.Max(400, Math.Min(700, work.Height * 0.9));
            MinWidth = 640;
            MinHeight = 400;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ThemeStyles.Apply(this, _t);
            Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse(StylesXaml));
            _search.SetResourceReference(StyleProperty, "Field");

            _debounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
            _debounce.Tick += (s, e) =>
            {
                _debounce.Stop();
                Requery();
            };

            Content = BuildLayout();

            foreach (var name in new[] { "Today", "Last week", "Last month", "All", "Custom range" }) _range.Items.Add(name);
            _range.SelectedIndex = (int)HistoryQuery.ParseRange(SafeSettings()?.DefaultFilter);
            _from.SelectedDate = DateTime.Today.AddDays(-7);
            _to.SelectedDate = DateTime.Today;
            _server.Items.Add(AllServers);
            _server.SelectedIndex = 0;
            _database.Items.Add(AllDatabases);
            _database.SelectedIndex = 0;

            _search.TextChanged += (s, e) => Schedule();
            _range.SelectionChanged += (s, e) =>
            {
                var custom = _range.SelectedIndex == (int)HistoryRange.Custom ? Visibility.Visible : Visibility.Collapsed;
                _from.Visibility = custom;
                _to.Visibility = custom;
                Schedule();
            };
            _from.SelectedDateChanged += (s, e) => Schedule();
            _to.SelectedDateChanged += (s, e) => Schedule();
            _server.SelectionChanged += (s, e) =>
            {
                if (_updatingFilters) return;
                // Databases depend on the server: start over with all of them.
                _updatingFilters = true;
                _database.SelectedIndex = 0;
                _updatingFilters = false;
                Schedule();
            };
            _database.SelectionChanged += (s, e) =>
            {
                if (!_updatingFilters) Schedule();
            };
            _list.SelectionChanged += (s, e) => ShowSelected();
            _list.KeyDown += OnListKeyDown;
            _copy.Click += (s, e) => CopySelected();
            _open.Click += (s, e) => OpenSelected();
            _delete.Click += (s, e) => DeleteSelected();
            _clear.Click += (s, e) => ClearAll();
            _import.Click += (s, e) => ImportFromSqlComplete();
            _import.ToolTip = "Copies dbForge SQL Complete's execution history into Quill's (entries already here are skipped).\n" + SqlCompletePath;
            _import.Visibility = File.Exists(SqlCompletePath) ? Visibility.Visible : Visibility.Collapsed;
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    _search.Focus();
                    _search.SelectAll();
                }
            };
            // Bubbling, so an open drop-down or calendar gets Escape first.
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Close();
                }
            };

            // SSMS runs its own shortcuts before a modeless window gets a key (Esc never arrives): the hook hands
            // the window its keys.
            SourceInitialized += (s, e) => _keys = new KeyHook(this, OnEscape);
            HistoryFeature.Changed += OnHistoryChanged;
            Closed += (s, e) =>
            {
                _keys?.Dispose();
                _keys = null;
                HistoryFeature.Changed -= OnHistoryChanged;
                _running?.Cancel();
                _debounce.Stop();
                if (ReferenceEquals(_instance, this)) _instance = null;
            };
            Loaded += (s, e) =>
            {
                _search.Focus();
                Requery();
            };
            UpdateButtons();
        }

        /// <summary>Esc: closes an open drop-down or calendar first, then the window.</summary>
        private void OnEscape()
        {
            foreach (var combo in new[] { _range, _server, _database })
            {
                if (!combo.IsDropDownOpen) continue;
                combo.IsDropDownOpen = false;
                return;
            }
            foreach (var picker in new[] { _from, _to })
            {
                if (!picker.IsDropDownOpen) continue;
                picker.IsDropDownOpen = false;
                return;
            }
            Close();
        }

        /// <summary>Shows the window, or brings the open one to the front.</summary>
        public static void ShowOrActivate()
        {
            if (_instance != null)
            {
                if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
                _instance.Activate();
                _instance._search.Focus();
                _instance.Requery();
                return;
            }
            var window = new HistoryWindow();
            SetOwner(window);
            _instance = window;
            window.Show();
        }

        // ------------------------------------------------------------------ layout

        private UIElement BuildLayout()
        {
            var root = new Grid { Margin = new Thickness(10) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 80 });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 60 });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            filters.Children.Add(MakeLabel("_Search:", _search));
            filters.Children.Add(_search);
            filters.Children.Add(MakeLabel("Da_te:", _range, 14));
            filters.Children.Add(_range);
            filters.Children.Add(Spaced(_from, 6));
            filters.Children.Add(Spaced(_to, 6));
            filters.Children.Add(MakeLabel("Se_rver:", _server, 14));
            filters.Children.Add(_server);
            filters.Children.Add(MakeLabel("Data_base:", _database, 14));
            filters.Children.Add(_database);
            Grid.SetRow(filters, 0);
            root.Children.Add(filters);

            BuildList();
            var listArea = new Grid();
            listArea.Children.Add(_list);
            _empty.IsReadOnly = true;
            _empty.BorderThickness = new Thickness(0);
            _empty.Background = Brushes.Transparent;
            _empty.TextWrapping = TextWrapping.Wrap;
            _empty.TextAlignment = TextAlignment.Center;
            _empty.HorizontalAlignment = HorizontalAlignment.Center;
            _empty.VerticalAlignment = VerticalAlignment.Center;
            _empty.MaxWidth = 620;
            _empty.Visibility = Visibility.Collapsed;
            _empty.Foreground = _t.Muted;
            listArea.Children.Add(_empty);
            Grid.SetRow(listArea, 1);
            root.Children.Add(listArea);

            var splitter = new GridSplitter
            {
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                Background = Brushes.Transparent,
            };
            Grid.SetRow(splitter, 2);
            root.Children.Add(splitter);

            var previewArea = new DockPanel();
            DockPanel.SetDock(_details, Dock.Top);
            previewArea.Children.Add(_details);
            _preview.IsReadOnly = true;
            _preview.IsReadOnlyCaretVisible = true;
            _preview.AcceptsReturn = true;
            _preview.AcceptsTab = true;
            _preview.FontFamily = _t.Mono;
            _preview.FontSize = _t.MonoSize;
            Editor(_preview);
            _preview.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _preview.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _preview.Document = new FlowDocument { PagePadding = new Thickness(2) };
            _sqlPreview = new SqlPreview(_preview, _preview.FontSize * _preview.FontFamily.LineSpacing, span =>
            {
                _preview.Document.Blocks.Clear();
                _preview.Document.Blocks.Add(new Paragraph(span) { Margin = new Thickness(0) });
            }, () => _preview.Selection.IsEmpty);
            _plainPreview.IsReadOnly = true;
            _plainPreview.IsReadOnlyCaretVisible = true;
            _plainPreview.AcceptsReturn = true;
            _plainPreview.AcceptsTab = true;
            _plainPreview.TextWrapping = TextWrapping.NoWrap;
            _plainPreview.FontFamily = _preview.FontFamily;
            _plainPreview.FontSize = _preview.FontSize;
            _plainPreview.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _plainPreview.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _plainPreview.Visibility = Visibility.Collapsed;
            Editor(_plainPreview);
            var previewBox = new Grid();
            previewBox.Children.Add(_preview);
            previewBox.Children.Add(_plainPreview);
            previewArea.Children.Add(previewBox);
            Grid.SetRow(previewArea, 3);
            root.Children.Add(previewArea);

            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(_import);
            buttons.Children.Add(_copy);
            buttons.Children.Add(_open);
            buttons.Children.Add(_delete);
            buttons.Children.Add(_clear);
            DockPanel.SetDock(buttons, Dock.Right);
            bottom.Children.Add(buttons);
            bottom.Children.Add(_status);
            Grid.SetRow(bottom, 4);
            root.Children.Add(bottom);
            return root;
        }

        /// <summary>The SQL previews read like the editor: its background and text colors.</summary>
        private void Editor(TextBoxBase box)
        {
            box.Background = _t.Editor;
            box.Foreground = _t.Text;
            box.BorderBrush = _t.Border;
            box.CaretBrush = _t.Text;
            box.SelectionBrush = _t.Accent;
        }

        private void BuildList()
        {
            var grid = new GridView();
            grid.Columns.Add(Column("Time", nameof(Row.Time), 135));
            grid.Columns.Add(Column("Duration", nameof(Row.DurationText), 70));
            grid.Columns.Add(Column("Status", nameof(Row.Status), 70));
            grid.Columns.Add(Column("Server.Database", nameof(Row.Location), 190));
            grid.Columns.Add(Column("Document", nameof(Row.Document), 150));
            grid.Columns.Add(Column("SQL", nameof(Row.Sql), 480));
            _list.View = grid;
            _list.SelectionMode = SelectionMode.Single;
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);

            var style = new Style(typeof(ListViewItem), (Style)Resources["Row"]);
            style.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(Row.Error))));
            style.Setters.Add(new EventSetter(MouseDoubleClickEvent, new MouseButtonEventHandler((s, e) => OpenSelected())));
            var failed = new DataTrigger { Binding = new Binding(nameof(Row.Failed)), Value = true };
            failed.Setters.Add(new Setter(ForegroundProperty, _t.Error));
            style.Triggers.Add(failed);
            _list.ItemContainerStyle = style;
        }

        private static GridViewColumn Column(string header, string path, double width) =>
            new GridViewColumn { Header = header, DisplayMemberBinding = new Binding(path), Width = width };

        private Label MakeLabel(string text, UIElement target, double left = 0) =>
            new Label { Content = text, Target = target, Foreground = _t.Muted, Padding = new Thickness(0, 0, 6, 0), Margin = new Thickness(left, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        private static FrameworkElement Spaced(FrameworkElement e, double left)
        {
            e.Margin = new Thickness(left, 0, 0, 0);
            return e;
        }

        private static Button MakeButton(string text) =>
            new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0), MinWidth = 70 };

        private static void SetOwner(Window window)
        {
            try
            {
                var shell = QuillHost.Services?.Get<IVsUIShell>(typeof(SVsUIShell));
                if (shell != null && shell.GetDialogOwnerHwnd(out IntPtr hwnd) >= 0 && hwnd != IntPtr.Zero)
                {
                    new WindowInteropHelper(window).Owner = hwnd;
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Error("History window owner", ex);
            }
            var main = Application.Current?.MainWindow;
            if (main != null && !ReferenceEquals(main, window)) window.Owner = main;
        }

        // ------------------------------------------------------------------ querying

        private void Schedule()
        {
            _debounce.Stop();
            _debounce.Start();
        }

        private void OnHistoryChanged()
        {
            // Worker thread: hop to the UI and fold bursts of executions into one refresh.
            Dispatcher.BeginInvoke((Action)Schedule);
        }

        private sealed class QueryResult
        {
            public HistoryPage Page;
            public int Stored;
            public IReadOnlyList<string> Servers;
            public IReadOnlyList<string> Databases;
        }

        private void Requery()
        {
            HistoryStore store;
            try
            {
                store = HistoryFeature.Store;
            }
            catch (Exception ex)
            {
                Log.Error("History store", ex);
                _status.Text = "Execution history is not available: " + ex.Message;
                return;
            }
            _running?.Cancel();
            var cancel = _running = new CancellationTokenSource();
            int version = ++_version;
            var query = BuildQuery();
            string server = query.Server;

            Task.Run(() =>
            {
                var page = store.Query(query, cancel.Token);
                return new QueryResult
                {
                    Page = page,
                    Stored = page.Total > 0 ? page.Total : store.Count,
                    Servers = store.Servers(),
                    Databases = store.Databases(server),
                };
            }, cancel.Token).ContinueWith(t => Dispatcher.BeginInvoke((Action)(() =>
            {
                if (version != _version || t.IsCanceled) return;
                if (t.IsFaulted)
                {
                    var ex = t.Exception?.GetBaseException();
                    if (ex is OperationCanceledException) return;
                    Log.Error("History query", ex);
                    _status.Text = "Could not read the history: " + ex?.Message;
                    return;
                }
                Apply(t.Result, store);
            })), TaskScheduler.Default);
        }

        private HistoryQuery BuildQuery()
        {
            var q = new HistoryQuery
            {
                Range = (HistoryRange)Math.Max(0, _range.SelectedIndex),
                Text = _search.Text.Length == 0 ? null : _search.Text,
                Server = _server.SelectedIndex > 0 ? _server.SelectedItem as string : null,
                Database = _database.SelectedIndex > 0 ? _database.SelectedItem as string : null,
                Take = MaxRows,
            };
            if (q.Range == HistoryRange.Custom)
            {
                if (_from.SelectedDate.HasValue) q.FromUtc = DateTime.SpecifyKind(_from.SelectedDate.Value.Date, DateTimeKind.Local).ToUniversalTime();
                if (_to.SelectedDate.HasValue) q.ToUtc = DateTime.SpecifyKind(_to.SelectedDate.Value.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();
            }
            return q;
        }

        private void Apply(QueryResult result, HistoryStore store)
        {
            var keep = (_list.SelectedItem as Row)?.Entry.Id;
            UpdateFilterLists(result);

            var rows = result.Page.Entries.Select(e => new Row(e)).ToList();
            _list.ItemsSource = rows;
            var again = keep == null ? null : rows.FirstOrDefault(r => r.Entry.Id == keep);
            if (again != null)
            {
                _list.SelectedItem = again;
                _list.ScrollIntoView(again);
            }
            else
            {
                ShowSelected();
            }

            int total = result.Page.Total;
            _status.Text = total == 0 ? ""
                : total > rows.Count ? string.Format(CultureInfo.CurrentCulture, "Showing the newest {0:N0} of {1:N0} entries; narrow the search to see the rest", rows.Count, total)
                : string.Format(CultureInfo.CurrentCulture, total == 1 ? "{0:N0} entry" : "{0:N0} entries", total);
            if (!HistoryFeature.Enabled) _status.Text = "Recording is off (history.enabled in settings.json). " + _status.Text;

            if (rows.Count > 0)
            {
                _empty.Visibility = Visibility.Collapsed;
            }
            else
            {
                _empty.Text = result.Stored > 0
                    ? "No executions match these filters."
                    : "No execution history yet. Queries you run in SSMS are recorded here (folder: " + store.Folder + ")." +
                      (File.Exists(SqlCompletePath)
                          ? "\n\nTo bring over dbForge SQL Complete's history, click Import from SQL Complete."
                          : "");
                _empty.Visibility = Visibility.Visible;
            }
        }

        private void UpdateFilterLists(QueryResult result)
        {
            _updatingFilters = true;
            try
            {
                Refill(_server, AllServers, result.Servers);
                Refill(_database, AllDatabases, result.Databases);
            }
            finally
            {
                _updatingFilters = false;
            }
        }

        /// <summary>Replaces a filter's choices, keeping the current choice (even when it has no entries any more).</summary>
        private static void Refill(ComboBox box, string all, IReadOnlyList<string> values)
        {
            var current = box.SelectedIndex > 0 ? box.SelectedItem as string : null;
            var wanted = new List<string> { all };
            wanted.AddRange(values);
            if (current != null && !values.Contains(current, StringComparer.OrdinalIgnoreCase)) wanted.Add(current);
            if (box.Items.Cast<object>().Select(o => o as string).SequenceEqual(wanted)) return;
            box.Items.Clear();
            foreach (var v in wanted) box.Items.Add(v);
            box.SelectedIndex = current == null ? 0 : wanted.FindIndex(v => string.Equals(v, current, StringComparison.OrdinalIgnoreCase));
        }

        // ------------------------------------------------------------------ selection and actions

        private Row Selected => _list.SelectedItem as Row;

        private void ShowSelected()
        {
            var row = Selected;
            UpdateButtons();
            if (row == null)
            {
                _previewId = null;
                _previewText = null;
                ShowText(null, "");
                _details.Text = "";
                return;
            }
            if (row.Entry.Id == _previewId) return;
            _previewId = row.Entry.Id;
            var e = row.Entry;
            var parts = new List<string> { row.LocalTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) };
            if (e.Location.Length > 0) parts.Add(e.Location);
            if (e.User.Length > 0) parts.Add(e.User);
            if (e.Environment.Length > 0) parts.Add(e.Environment);
            if (row.DurationText.Length > 0) parts.Add(row.DurationText);
            parts.Add(row.Status + (string.IsNullOrEmpty(e.Error) ? "" : ": " + OneLine(e.Error)));
            if (e.Truncated)
                parts.Add(string.Format(CultureInfo.CurrentCulture, "only the start of {0:N0} characters was kept", e.TextLength));
            _details.Text = string.Join("   |   ", parts);
            _details.ToolTip = string.IsNullOrEmpty(e.Error) ? null : e.Error;

            string text = null;
            try
            {
                text = HistoryFeature.Store.LoadText(e);
            }
            catch (Exception ex)
            {
                Log.Error("History: loading the SQL", ex);
            }
            _previewText = text;
            ShowText(text, "(This entry was deleted.)");
        }

        /// <summary>Shows the SQL in the preview (colored a screenful at a time), plain past <see cref="MaxColoredPreview"/>; <paramref name="missing"/> when there is none.</summary>
        private void ShowText(string text, string missing)
        {
            bool plain = text != null && text.Length > MaxColoredPreview;
            _plainPreview.Visibility = plain ? Visibility.Visible : Visibility.Collapsed;
            _preview.Visibility = plain ? Visibility.Collapsed : Visibility.Visible;
            _sqlPreview.Clear();
            if (plain)
            {
                _plainPreview.Text = text;
                _plainPreview.ScrollToHome();
                _preview.Document = new FlowDocument { PagePadding = new Thickness(2) };
                return;
            }
            _plainPreview.Text = "";
            // No wrapping: the page is as wide as the longest line.
            _preview.Document = new FlowDocument { PagePadding = new Thickness(2), PageWidth = PageWidthFor(text) };
            if (string.IsNullOrEmpty(text))
            {
                _preview.Document.Blocks.Add(new Paragraph(new Run(missing) { Foreground = _t.Faint }) { Margin = new Thickness(0) });
            }
            else
            {
                if (_sql == null) _sql = SqlColors.For(_t.Editor is SolidColorBrush editor ? editor.Color : (_t.Dark ? Colors.Black : Colors.White));
                _sqlPreview.Show(_sql, text.Replace("\r\n", "\n"), 0, lineBreaks: true);
            }
            _preview.ScrollToHome();
        }

        private double PageWidthFor(string text)
        {
            int columns = 0;
            if (text != null)
            {
                int column = 0;
                foreach (char c in text)
                {
                    if (c == '\n') column = 0;
                    else if (c == '\t') column += 4 - column % 4;
                    else if (c != '\r') column++;
                    if (column > columns) columns = column;
                }
            }
            var typeface = new Typeface(_preview.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var sample = new FormattedText("MMMMMMMMMM", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, _preview.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return Math.Max(200, columns * sample.WidthIncludingTrailingWhitespace / 10 + 40);
        }

        private void UpdateButtons()
        {
            bool any = Selected != null;
            _copy.IsEnabled = any;
            _open.IsEnabled = any;
            _delete.IsEnabled = any;
        }

        private string SelectedText()
        {
            var row = Selected;
            if (row == null) return null;
            if (row.Entry.Id == _previewId) return _previewText;
            return HistoryFeature.Store.LoadText(row.Entry);
        }

        private void OnListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                OpenSelected();
            }
            else if (e.Key == Key.Delete)
            {
                e.Handled = true;
                DeleteSelected();
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                CopySelected();
            }
        }

        private void CopySelected()
        {
            try
            {
                var text = SelectedText();
                if (text == null) return;
                _status.Text = QueryWindowOpener.SetClipboard(text) ? "Copied the SQL to the clipboard." : "Could not use the clipboard.";
            }
            catch (Exception ex)
            {
                Report("copy", ex);
            }
        }

        private void OpenSelected()
        {
            var row = Selected;
            if (row == null) return;
            try
            {
                var text = SelectedText();
                if (text == null) return;
                var message = QueryWindowOpener.Open(text, row.Entry.Server, row.Entry.Database);
                QuillHost.SetStatus(message);
                _status.Text = message.StartsWith("Quill: ", StringComparison.Ordinal) ? message.Substring(7) : message;
            }
            catch (Exception ex)
            {
                Report("open", ex);
            }
        }

        private void DeleteSelected()
        {
            var row = Selected;
            if (row == null) return;
            int index = _list.SelectedIndex;
            var store = HistoryFeature.Store;
            var id = row.Entry.Id;
            Task.Run(() => store.Delete(id)).ContinueWith(t => Dispatcher.BeginInvoke((Action)(() =>
            {
                if (t.IsFaulted)
                {
                    Report("delete", t.Exception?.GetBaseException());
                    return;
                }
                // Select the next row so Delete can be pressed repeatedly.
                if (_list.ItemsSource is List<Row> rows)
                {
                    rows.Remove(row);
                    _list.Items.Refresh();
                    if (rows.Count > 0) _list.SelectedIndex = Math.Min(index, rows.Count - 1);
                    var item = _list.ItemContainerGenerator.ContainerFromIndex(_list.SelectedIndex) as ListViewItem;
                    item?.Focus();
                }
                Schedule();
            })), TaskScheduler.Default);
        }

        private void ClearAll()
        {
            var store = HistoryFeature.Store;
            int count;
            try
            {
                count = store.Count;
            }
            catch (Exception ex)
            {
                Report("clear", ex);
                return;
            }
            if (count == 0) return;
            var answer = MessageBox.Show(this,
                string.Format(CultureInfo.CurrentCulture, "Delete all {0:N0} entries of the execution history in\n{1}?\n\nThis cannot be undone.", count, store.Folder),
                "Quill", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
            Task.Run(() => store.Clear()).ContinueWith(t => Dispatcher.BeginInvoke((Action)(() =>
            {
                if (t.IsFaulted) Report("clear", t.Exception?.GetBaseException());
                Requery();
            })), TaskScheduler.Default);
        }

        /// <summary>Where dbForge SQL Complete keeps its execution history (a LiteDB file).</summary>
        private static string SqlCompletePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Devart", "dbForge SQL Complete", "ExecutedQueries", "ExecutedQueries.db");

        /// <summary>
        /// Copies SQL Complete's history into Quill's on a worker thread (the file is read from a temporary copy,
        /// never in place). Running it again adds nothing: entries already imported are skipped.
        /// </summary>
        private void ImportFromSqlComplete()
        {
            var store = HistoryFeature.Store;
            var engine = QuillHost.Engine;
            string path = SqlCompletePath;
            _import.IsEnabled = false;
            _status.Text = "Importing SQL Complete's execution history...";
            Task.Run(() => ImportWorker.Run(path, store, engine)).ContinueWith(t => Dispatcher.BeginInvoke((Action)(() =>
            {
                _import.IsEnabled = true;
                if (t.IsFaulted)
                {
                    Report("import SQL Complete's history", t.Exception?.GetBaseException());
                    return;
                }
                Requery();
                _status.Text = t.Result;
                Log.Write("History: " + t.Result);
            })), TaskScheduler.Default);
        }

        /// <summary>Kept apart so LiteDB is only loaded when an import actually runs.</summary>
        private static class ImportWorker
        {
            public static string Run(string path, HistoryStore store, Core.QuillEngine engine)
            {
                var entries = Quill.Import.SqlCompleteHistory.Read(path, (server, database) =>
                {
                    var name = engine?.ResolveEnvironment(server, database)?.Name ?? "";
                    return name == Core.Settings.EnvironmentDefinition.NotSpecified ? "" : name;
                }, out var stats);
                int added = store.Import(entries, out int duplicates);
                return string.Format(CultureInfo.CurrentCulture, "Imported {0:N0} of {1:N0} SQL Complete entries", added, stats.Queries) +
                    (duplicates > 0 ? string.Format(CultureInfo.CurrentCulture, " ({0:N0} were already here)", duplicates) : "") +
                    (stats.PreviewOnly > 0 ? string.Format(CultureInfo.CurrentCulture, "; {0:N0} have only SQL Complete's 200-character preview", stats.PreviewOnly) : "") +
                    ".";
            }
        }

        private void Report(string what, Exception ex)
        {
            Log.Error("History: " + what, ex);
            _status.Text = "Could not " + what + ": " + ex?.Message;
        }

        private static Core.Settings.HistorySettings SafeSettings()
        {
            try
            {
                return QuillHost.Engine.Settings.History;
            }
            catch (Exception ex)
            {
                Log.Error("History settings", ex);
                return null;
            }
        }

        private static string OneLine(string s)
        {
            s = (s ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            return s.Length > 300 ? s.Substring(0, 300) + "..." : s;
        }

        /// <summary>One list row: display strings for an entry.</summary>
        private sealed class Row
        {
            public Row(HistoryEntry e)
            {
                Entry = e;
                LocalTime = e.TimestampUtc.ToLocalTime();
                Time = LocalTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
                DurationText = FormatDuration(e.Duration);
                Status = e.Outcome == HistoryOutcome.Succeeded ? "OK"
                    : e.Outcome == HistoryOutcome.Failed ? "Error"
                    : e.Outcome == HistoryOutcome.Cancelled ? "Cancelled" : "";
                Location = e.Location;
                Document = DocumentName(e.Document);
                Sql = e.Preview;
                Error = string.IsNullOrEmpty(e.Error) ? null : e.Error;
                Failed = e.Outcome == HistoryOutcome.Failed;
            }

            public HistoryEntry Entry { get; }
            public DateTime LocalTime { get; }
            public string Time { get; }
            public string DurationText { get; }
            public string Status { get; }
            public string Location { get; }
            public string Document { get; }
            public string Sql { get; }
            public string Error { get; }
            public bool Failed { get; }

            private static string DocumentName(string document)
            {
                if (string.IsNullOrEmpty(document)) return "";
                try
                {
                    return document.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathRooted(document) ? Path.GetFileName(document) : document;
                }
                catch (ArgumentException)
                {
                    return document;
                }
            }

            internal static string FormatDuration(TimeSpan? d)
            {
                if (d == null) return "";
                var t = d.Value;
                if (t.TotalSeconds < 1) return string.Format(CultureInfo.CurrentCulture, "{0:0} ms", t.TotalMilliseconds);
                if (t.TotalSeconds < 60) return string.Format(CultureInfo.CurrentCulture, "{0:0.0} s", t.TotalSeconds);
                if (t.TotalHours < 1) return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00} min", (int)t.TotalMinutes, t.Seconds);
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00} h", (int)t.TotalHours, t.Minutes, t.Seconds);
            }
        }
    }
}
