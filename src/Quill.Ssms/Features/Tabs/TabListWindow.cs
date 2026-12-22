using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Quill.Core.Settings;
using Quill.Core.Tabs;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Features.Highlight;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Quill's tab list (Tools > Quill > Tabs, Ctrl+K Ctrl+T, the tab well's list button): the open query windows by
    /// when they were last worked in (typed in or run), then the closed ones Quill kept. Typing filters by name,
    /// server, database and the SQL inside; the SQL of the row under the mouse (or selected) shows on the right with
    /// the filter's words marked, and its text can be selected and copied. Enter or a click switches to an open
    /// window or reopens a closed one; Shift+Delete forgets a closed one; Esc or clicking elsewhere closes the list.
    /// </summary>
    internal sealed class TabListWindow : Window
    {
        private const int MaxClosedRows = 300;
        private const int MaxPreviewChars = 60000;
        private static readonly Thickness PreviewPadding = new Thickness(14, 8, 14, 14);
        private static TabListWindow _instance;

        private readonly TabTheme _t;
        private readonly TextBox _filter;
        private readonly TextBlock _filterHint;
        private readonly TextBlock _counts;
        private readonly StackPanel _rowsPanel = new StackPanel();
        private readonly ScrollViewer _rowsScroll;
        private readonly TextBlock _previewTitle;
        private readonly TextBlock _previewInfo;
        private readonly Border _previewTags = new Border { Margin = new Thickness(0, 4, 0, 0) };
        private readonly Button _reopen;
        /// <summary>Closed-window groups opened or closed by a click (Today, Yesterday, Monday, Week of ..., November ...), for this run of SSMS.</summary>
        private static readonly Dictionary<string, bool> GroupOpen = new Dictionary<string, bool>();
        /// <summary>Read-only, so a piece of the SQL can be selected and copied without opening the window.</summary>
        private readonly RichTextBox _preview;
        private readonly SqlColors _sql;
        private readonly SqlPreview _sqlPreview;
        private readonly Border _previewHead;
        private readonly Border _banner;
        private readonly ColumnDefinition _listColumn;
        private readonly ColumnDefinition _previewColumn;
        private KeyHook _keys;
        /// <summary>Opened by Ctrl+Tab: the open windows only, and letting go of Ctrl switches (<see cref="ShowSwitcher"/>).</summary>
        private readonly bool _switcher;
        private DispatcherTimer _ctrlWatch;
        private readonly DispatcherTimer _filterDelay;
        private readonly List<Row> _rows = new List<Row>();
        private List<TabRecord> _closed = new List<TabRecord>();
        private Dictionary<string, string> _closedTexts = new Dictionary<string, string>();
        private bool _textsLoaded;
        private int _selected = -1;
        /// <summary>Where the pointer last was, in screen pixels; null until it first moves over the list.</summary>
        private Point? _pointer;
        private Row _shown;
        private bool _closing;
        /// <summary>A dialog of the list's own is up (Rename): losing focus to it does not close the list.</summary>
        private bool _modal;
        /// <summary>A row's right-click menu, while it is open.</summary>
        private Popup _menu;
        /// <summary>Ctrl+Tab's "Show all tabs" was clicked: the full list opens as this closes.</summary>
        private bool _openListAfter;

        private sealed class Row
        {
            public TabState Open;
            public TabRecord Closed;
            public OtherWindow Other;
            public Border Element;
            public string Text;
            public TabRecord Record => Open?.Record ?? Closed ?? Other.Record;
            public Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame Frame => Open?.Window.Frame ?? Other?.Frame;
        }

        private TabListWindow(bool showRecovered, bool switcher = false)
        {
            _switcher = switcher;
            _t = TabTheme.Current();
            Title = "Quill - Tabs";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;
            Background = _t.Window;
            Foreground = _t.Text;
            BorderBrush = _t.Border;
            BorderThickness = new Thickness(1);
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;
            var work = SystemParameters.WorkArea;
            var layout = Layout.Read();
            MinWidth = 600;
            MinHeight = 300;
            Width = Math.Max(MinWidth, Math.Min(layout.Width ?? 1150, work.Width * (layout.Width != null ? 1 : 0.85)));
            Height = Math.Max(MinHeight, Math.Min(layout.Height ?? 640, work.Height * (layout.Height != null ? 1 : 0.8)));
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            _filterDelay = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
            _filterDelay.Tick += (s, e) =>
            {
                _filterDelay.Stop();
                Build();
            };

            // Filter
            _filter = new TextBox
            {
                FontSize = 14,
                Padding = new Thickness(30, 6, 8, 6),
                Background = _t.Input,
                Foreground = _t.Text,
                CaretBrush = _t.Text,
                BorderBrush = _t.Border,
                SelectionBrush = _t.Selected,
            };
            _filter.TextChanged += (s, e) =>
            {
                _filterHint.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _filterDelay.Stop();
                _filterDelay.Start();
            };
            _filter.PreviewKeyDown += OnFilterKey;
            _filterHint = new TextBlock
            {
                Text = "Filter: tab name, server, database, or SQL inside",
                Foreground = _t.Faint,
                FontSize = 14,
                Margin = new Thickness(31, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            var glass = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Foreground = _t.Faint,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            var filterBox = new Grid();
            filterBox.Children.Add(_filter);
            filterBox.Children.Add(glass);
            filterBox.Children.Add(_filterHint);
            _counts = new TextBlock { Foreground = _t.Faint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 4, 0) };
            var close = _t.IconButton("\uE8BB", "Close (Esc)");
            close.Margin = new Thickness(8, 0, 0, 0);
            close.Click += (s, e) => CloseList();
            _reopen = _t.ToolButton("\uE7A7", "Reopen closed tab", "Opens the query window you closed last, with its SQL and connection (Ctrl+Shift+T)");
            _reopen.Margin = new Thickness(6, 0, 0, 0);
            _reopen.Click += (s, e) =>
            {
                CloseList();
                TabsFeature.ReopenLastClosed();
            };
            var top = new DockPanel { Margin = new Thickness(12, 12, 8, 8) };
            DockPanel.SetDock(close, Dock.Right);
            DockPanel.SetDock(_reopen, Dock.Right);
            DockPanel.SetDock(_counts, Dock.Right);
            top.Children.Add(close);
            top.Children.Add(_reopen);
            top.Children.Add(_counts);
            top.Children.Add(filterBox);
            // Ctrl+Tab: no filter (Ctrl is held), just the windows.
            if (_switcher) top.Visibility = Visibility.Collapsed;

            // Windows SSMS left open when it ended
            _banner = new Border
            {
                Background = _t.Header,
                BorderBrush = _t.Warning,
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(12, 0, 12, 8),
                Visibility = Visibility.Collapsed,
            };

            // Rows
            _rowsScroll = new ScrollViewer
            {
                Content = _rowsPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            };

            // Preview
            _previewTitle = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = _t.Strong, TextTrimming = TextTrimming.CharacterEllipsis };
            _previewInfo = new TextBlock { Foreground = _t.Faint, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            var previewHead = new StackPanel { Margin = new Thickness(14, 10, 14, 8) };
            previewHead.Children.Add(_previewTitle);
            previewHead.Children.Add(_previewInfo);
            previewHead.Children.Add(_previewTags);
            _sql = SqlColors.For((_t.Editor as SolidColorBrush)?.Color ?? Colors.Black);
            _preview = new RichTextBox
            {
                IsReadOnly = true,
                IsReadOnlyCaretVisible = true,
                FontFamily = _t.Mono,
                FontSize = _t.MonoSize,
                Background = _t.Editor,
                Foreground = _sql.Text ?? _t.Text,
                CaretBrush = _t.Text,
                SelectionBrush = _t.Accent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Document = new FlowDocument { PagePadding = PreviewPadding },
                // Set to null, not left unset: no Cut, Copy, Paste menu of WPF's own (ShowPreviewMenu instead).
                ContextMenu = null,
            };
            _preview.ContextMenuOpening += (s, e) =>
            {
                e.Handled = true;
                if (!_switcher) ShowPreviewMenu();
            };
            _preview.PreviewKeyDown += OnPreviewBoxKey;
            _preview.PreviewTextInput += OnPreviewBoxTyped;
            _sqlPreview = new SqlPreview(_preview, _preview.FontSize * _preview.FontFamily.LineSpacing, span =>
            {
                _preview.Document.Blocks.Clear();
                _preview.Document.Blocks.Add(new Paragraph(span) { Margin = new Thickness(0) });
            }, () => _preview.Selection.IsEmpty);
            var previewPane = new DockPanel { Background = _t.Editor };
            _previewHead = new Border { Child = previewHead, BorderBrush = _t.Border, BorderThickness = new Thickness(0, 0, 0, 1), Background = _t.Header };
            DockPanel.SetDock(_previewHead, Dock.Top);
            previewPane.Children.Add(_previewHead);
            previewPane.Children.Add(_preview);

            // The list and the preview, with a draggable 1px line between them (it grabs 2px either side).
            var body = new Grid();
            double split = layout.Split ?? 0.535;
            _listColumn = new ColumnDefinition { Width = new GridLength(split, GridUnitType.Star), MinWidth = 220 };
            _previewColumn = new ColumnDefinition { Width = new GridLength(1 - split, GridUnitType.Star), MinWidth = 160 };
            body.ColumnDefinitions.Add(_listColumn);
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            body.ColumnDefinitions.Add(_previewColumn);
            var listBorder = new Border { Child = _rowsScroll, BorderBrush = _t.Border, BorderThickness = new Thickness(0, 1, 0, 0) };
            var previewBorder = new Border { Child = previewPane, BorderBrush = _t.Border, BorderThickness = new Thickness(0, 1, 0, 0) };
            var line = new Border { Background = _t.Border };
            var splitter = new GridSplitter
            {
                Width = 5,
                Margin = new Thickness(-2, 0, -2, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = Brushes.Transparent,
                Focusable = false,
                Cursor = Cursors.SizeWE,
            };
            Grid.SetColumn(line, 1);
            Grid.SetColumn(splitter, 1);
            Grid.SetColumn(previewBorder, 2);
            body.Children.Add(listBorder);
            body.Children.Add(previewBorder);
            body.Children.Add(line);
            body.Children.Add(splitter);

            // Footer
            var keys = new TextBlock
            {
                Foreground = _t.Faint,
                VerticalAlignment = VerticalAlignment.Center,
                Text = _switcher
                    ? "Tab, Shift+Tab: move    Let go of Ctrl: switch"
                    : "Up, Down: pick    Enter: switch to it or reopen it    Right-click: rename    Shift+Delete: forget a closed tab    Esc: close",
            };
            // Ctrl+Tab: the full list (closed windows, the filter) one click away; Esc is no way out while Ctrl is
            // held (Ctrl+Esc is Windows' Start menu).
            TextBlock allTabs = null;
            if (_switcher)
            {
                allTabs = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 18, 0) };
                var all = new Hyperlink(new Run("Show all tabs")) { Foreground = _t.Accent, TextDecorations = null };
                all.Click += (s, e) =>
                {
                    _openListAfter = true;
                    CloseList();
                };
                allTabs.Inlines.Add(all);
            }
            var settings = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            var link = new Hyperlink(new Run("Tabs settings")) { Foreground = _t.Accent, TextDecorations = null };
            link.Click += (s, e) =>
            {
                CloseList();
                SettingsWindow.Open("tabs");
            };
            settings.Inlines.Add(link);
            var footer = new DockPanel { Margin = new Thickness(12, 7, 12, 8) };
            DockPanel.SetDock(settings, Dock.Right);
            footer.Children.Add(settings);
            if (allTabs != null)
            {
                DockPanel.SetDock(allTabs, Dock.Right);
                footer.Children.Add(allTabs);
            }
            footer.Children.Add(keys);
            var footerBorder = new Border { Child = footer, Background = _t.Header, BorderBrush = _t.Border, BorderThickness = new Thickness(0, 1, 0, 0) };

            var root = new DockPanel();
            // No title bar: a grip along the top (and the top row's empty space) moves the list.
            var grip = new Border
            {
                Height = 12,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll,
                ToolTip = "Drag to move",
                Child = new TextBlock
                {
                    Text = "\uE76F",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 12,
                    Foreground = _t.Faint,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            grip.MouseLeftButtonDown += (s, e) => Drag(e);
            top.Background = Brushes.Transparent;
            top.MouseLeftButtonDown += (s, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, top) || ReferenceEquals(e.OriginalSource, _counts)) Drag(e);
            };
            top.Margin = new Thickness(12, 0, 8, 8);
            if (_switcher) grip.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(grip, Dock.Top);
            root.Children.Add(grip);
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(_banner, Dock.Top);
            DockPanel.SetDock(footerBorder, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(_banner);
            root.Children.Add(footerBorder);
            root.Children.Add(body);
            Content = root;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CloseList();
                }
                else if (_switcher) OnSwitcherKey(e);
            };
            Deactivated += (s, e) =>
            {
                if (!_modal) CloseList();
            };
            SourceInitialized += (s, e) => _keys = new KeyHook(this, Escape);
            Closing += (s, e) => SaveLayout();
            Closed += (s, e) =>
            {
                if (_switcher) SwitcherMarker.Hide(forget: true);
                // "Show all tabs": the full list once this one is gone (it is the open instance until then).
                if (_openListAfter) Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)(() => ShowOrActivate()));
                _keys?.Dispose();
                _keys = null;
                _ctrlWatch?.Stop();
                TabsFeature.Changed -= OnTabsChanged;
                if (ReferenceEquals(_instance, this)) _instance = null;
            };
            TabsFeature.Changed += OnTabsChanged;
            Loaded += (s, e) =>
            {
                if (_switcher) Focus();
                else _filter.Focus();
            };

            if (!_switcher) LoadClosed(showRecovered);
            Build();
        }

        /// <summary>Opens the list (or brings it back). <paramref name="showRecovered"/>: from the "windows from last time" notification.</summary>
        public static void ShowOrActivate(bool showRecovered = false)
        {
            try
            {
                QuillHost.EnsureInitialized();
                TabsFeature.EnsureStarted();
                if (_instance != null)
                {
                    _instance.Activate();
                    _instance._filter.Focus();
                    return;
                }
                _instance = new TabListWindow(showRecovered);
                TabTheme.OwnBySsms(_instance);
                _instance.Show();
                _instance.Activate();
            }
            catch (Exception ex)
            {
                Log.Error("Tab list", ex);
                QuillHost.SetStatus("Quill: could not open the tab list - " + ex.Message);
            }
        }

        /// <summary>
        /// Ctrl+Tab (Ctrl+Shift+Tab: <paramref name="backward"/>): the open windows in the order of
        /// <see cref="TabSettings.CtrlTabOrder"/>, the next (or previous) one after the active one picked. While Ctrl
        /// is held, Tab and Shift+Tab move; letting go switches. With Ctrl already up (a quick tap, or the menu) it
        /// switches straight away. False when it could not (SSMS's own switcher runs then).
        /// </summary>
        public static bool ShowSwitcher(bool backward)
        {
            try
            {
                QuillHost.EnsureInitialized();
                TabsFeature.EnsureStarted();
                if (_instance != null && _instance._switcher && !_instance._closing)
                {
                    _instance.Move(backward ? -1 : 1, wrap: true);
                    return true;
                }
                _instance?.CloseList();
                var rows = SwitcherRows();
                if (rows.Count == 0) return false;
                var active = TabSwitcher.Key(TabSwitcher.ActiveFrame());
                int at = active == null ? -1 : rows.FindIndex(r => ReferenceEquals(TabSwitcher.Key(r.Frame), active));
                int target = at < 0 ? (backward ? rows.Count - 1 : 0) : (at + (backward ? -1 : 1) + rows.Count) % rows.Count;
                if (!TabSwitcher.CtrlDown())
                {
                    SwitchTo(rows[target]);
                    return true;
                }
                var window = new TabListWindow(false, switcher: true);
                _instance = window;
                window._selected = Math.Min(target, window._rows.Count - 1);
                window.Paint();
                window.ShowPreview();
                TabTheme.OwnBySsms(window);
                window.Show();
                window.Activate();
                window.Reveal(window._selected);
                window.WatchCtrl();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Tab list: Ctrl+Tab", ex);
                return false;
            }
        }

        /// <summary>The open windows (query windows and the rest), in the Ctrl+Tab order the settings ask for.</summary>
        private static List<Row> SwitcherRows()
        {
            var rows = TabsFeature.OpenStates().Select(s => new Row { Open = s, Text = s.Text() })
                .Concat(TabsFeature.OtherWindows().Select(o => new Row { Other = o }))
                .ToList();
            var indexed = rows.Select((r, i) => (Row: r, Index: i));
            if (TabsFeature.Settings.CtrlTabOrder == TabSwitchOrder.RecentlyUsed)
            {
                return indexed.OrderBy(x => TabSwitcher.RecentRank(x.Row.Frame))
                    .ThenByDescending(x => x.Row.Record.LastWorkedUtc)
                    .ThenBy(x => x.Index)
                    .Select(x => x.Row).ToList();
            }
            var views = TabSwitcher.ViewsInTabOrder();
            return indexed.OrderBy(x =>
                {
                    var key = TabSwitcher.Key(x.Row.Frame);
                    int i = key == null ? -1 : views.FindIndex(v => ReferenceEquals(v, key));
                    return i < 0 ? int.MaxValue : i;
                })
                .ThenBy(x => x.Index)
                .Select(x => x.Row).ToList();
        }

        private static void SwitchTo(Row row)
        {
            if (row.Open != null) TabsFeature.Activate(row.Open);
            else if (row.Other != null) ShowFrame(row.Other.Frame);
        }

        /// <summary>Letting go of Ctrl switches to the picked window (watched, as the key may go up anywhere).</summary>
        private void WatchCtrl()
        {
            _ctrlWatch = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(25) };
            _ctrlWatch.Tick += (s, e) =>
            {
                if (_closing)
                {
                    _ctrlWatch.Stop();
                    return;
                }
                if (TabSwitcher.CtrlDown()) return;
                _ctrlWatch.Stop();
                if (_selected >= 0 && _selected < _rows.Count) Choose(_rows[_selected]);
                else CloseList();
            };
            _ctrlWatch.Start();
        }

        private void OnSwitcherKey(KeyEventArgs e)
        {
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            switch (e.Key)
            {
                case Key.Tab: Move(shift ? -1 : 1, wrap: true); break;
                case Key.Down: case Key.Right: Move(1, wrap: true); break;
                case Key.Up: case Key.Left: Move(-1, wrap: true); break;
                case Key.Enter:
                    if (_selected >= 0 && _selected < _rows.Count) Choose(_rows[_selected]);
                    break;
                default: return;
            }
            e.Handled = true;
        }

        private void Drag(MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            e.Handled = true;
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // the button went up before the move started
            }
        }

        /// <summary>Esc: closes a row's menu if one is open, else the list.</summary>
        private void Escape()
        {
            if (_menu != null && _menu.IsOpen) _menu.IsOpen = false;
            else CloseList();
        }

        private void CloseList()
        {
            if (_closing) return;
            _closing = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Close);
        }

        private void SaveLayout()
        {
            double list = _listColumn.ActualWidth, preview = _previewColumn.ActualWidth;
            Layout.Write(new Layout
            {
                Split = list + preview > 0 ? list / (list + preview) : (double?)null,
                Width = WindowState == WindowState.Normal ? ActualWidth : (double?)null,
                Height = WindowState == WindowState.Normal ? ActualHeight : (double?)null,
            });
        }

        /// <summary>
        /// The list's size and where its divider was left, in %LocalAppData%\Quill\tab-list.txt ("split=0.53",
        /// "width=1150", "height=640"; the user wants no registry). Missing or unreadable: the defaults.
        /// </summary>
        private sealed class Layout
        {
            public double? Split;
            public double? Width;
            public double? Height;

            private static string FilePath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "tab-list.txt");

            public static Layout Read()
            {
                var layout = new Layout();
                try
                {
                    if (!File.Exists(FilePath)) return layout;
                    foreach (var line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0 || !double.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) continue;
                        switch (line.Substring(0, eq).Trim())
                        {
                            case "split": if (v >= 0.15 && v <= 0.85) layout.Split = v; break;
                            case "width": if (v >= 300 && v <= 20000) layout.Width = v; break;
                            case "height": if (v >= 200 && v <= 20000) layout.Height = v; break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Tab list: could not read its layout - " + ex.Message);
                }
                return layout;
            }

            public static void Write(Layout layout)
            {
                try
                {
                    var lines = new List<string>();
                    if (layout.Split != null) lines.Add("split=" + layout.Split.Value.ToString("0.####", CultureInfo.InvariantCulture));
                    if (layout.Width != null) lines.Add("width=" + Math.Round(layout.Width.Value).ToString(CultureInfo.InvariantCulture));
                    if (layout.Height != null) lines.Add("height=" + Math.Round(layout.Height.Value).ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
                    File.WriteAllLines(FilePath, lines);
                }
                catch (Exception ex)
                {
                    Log.Write("Tab list: could not save its layout - " + ex.Message);
                }
            }
        }

        private void OnTabsChanged() => Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            if (!_closing) Build();
        }));

        // ---------------------------------------------------------------- data

        /// <summary>The closed windows (records now, their SQL on a worker thread for the filter).</summary>
        private void LoadClosed(bool showRecovered)
        {
            var store = TabsFeature.Store;
            if (store == null) return;
            var open = new HashSet<string>(TabsFeature.OpenStates().Select(s => s.Record.Id), StringComparer.OrdinalIgnoreCase);
            try
            {
                _closed = store.Load().Where(r => !r.IsOpen && !open.Contains(r.Id) && r.Length > 0)
                    .OrderByDescending(r => r.LastWorkedUtc).ToList();
            }
            catch (Exception ex)
            {
                Log.Error("Tab list: reading the kept windows", ex);
            }
            ShowBanner(showRecovered);
            var ids = _closed.Select(r => r.Id).ToList();
            Task.Run(() =>
            {
                var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var id in ids) texts[id] = store.ReadText(id) ?? "";
                return texts;
            }).ContinueWith(t =>
            {
                if (t.IsFaulted || _closing) return;
                _closedTexts = t.Result;
                _textsLoaded = true;
                if (TabSearch.Terms(_filter.Text).Length > 0) Build();
                else ShowPreview();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void ShowBanner(bool showRecovered)
        {
            var recovered = TabsFeature.Recovered.Where(r => _closed.Any(c => c.Id == r.Id)).ToList();
            if (recovered.Count == 0)
            {
                _banner.Visibility = Visibility.Collapsed;
                return;
            }
            var reopen = _t.Button(recovered.Count == 1 ? "Reopen it" : "Reopen all " + recovered.Count, accent: true);
            reopen.Click += (s, e) =>
            {
                CloseList();
                foreach (var r in recovered.ToList()) TabsFeature.Reopen(r);
            };
            var dismiss = _t.Button("Dismiss");
            dismiss.Margin = new Thickness(8, 0, 0, 0);
            dismiss.Click += (s, e) =>
            {
                TabsFeature.Recovered.Clear();
                _banner.Visibility = Visibility.Collapsed;
                _filter.Focus();
            };
            var text = new TextBlock
            {
                Text = (recovered.Count == 1 ? "1 query window was" : recovered.Count + " query windows were") + " open when SSMS last ended. Their SQL is below, marked \"SSMS ended\".",
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            };
            var panel = new DockPanel();
            DockPanel.SetDock(dismiss, Dock.Right);
            DockPanel.SetDock(reopen, Dock.Right);
            panel.Children.Add(dismiss);
            panel.Children.Add(reopen);
            panel.Children.Add(text);
            _banner.Child = panel;
            _banner.Visibility = Visibility.Visible;
        }

        // ---------------------------------------------------------------- the rows

        private void Build()
        {
            var terms = TabSearch.Terms(_filter.Text);
            var selectedId = _selected >= 0 && _selected < _rows.Count ? _rows[_selected].Record.Id : null;
            var active = TabsFeature.ActiveState();
            _rows.Clear();
            _rowsPanel.Children.Clear();
            if (_switcher)
            {
                var activeKey = TabSwitcher.Key(TabSwitcher.ActiveFrame());
                foreach (var r in SwitcherRows()) Add(r, activeKey != null && ReferenceEquals(TabSwitcher.Key(r.Frame), activeKey));
                _counts.Text = "";
                _selected = _rows.Count == 0 ? -1 : Math.Max(0, _rows.FindIndex(r => r.Record.Id == selectedId));
                Paint();
                ShowPreview();
                Reveal(_selected);
                return;
            }

            var open = TabsFeature.OpenStates()
                .Select(s => new Row { Open = s, Text = s.Text() })
                .Where(r => TabSearch.Matches(terms, Fresh(r.Open), r.Text))
                .OrderByDescending(r => r.Open.Record.LastWorkedUtc)
                .ToList();
            var closed = _closed
                .Select(c => new Row { Closed = c, Text = _closedTexts.TryGetValue(c.Id, out var text) ? text : null })
                .Where(r => TabSearch.Matches(terms, r.Closed, r.Text))
                .ToList();
            int closedMatches = closed.Count;
            closed = closed.Take(MaxClosedRows).ToList();
            var others = TabsFeature.OtherWindows()
                .Select(o => new Row { Other = o })
                .Where(r => TabSearch.Matches(terms, r.Other.Record, null))
                .ToList();

            if (open.Count > 0) _rowsPanel.Children.Add(Heading("Open"));
            foreach (var r in open) Add(r, ReferenceEquals(r.Open, active));
            if (others.Count > 0) _rowsPanel.Children.Add(Heading("Other windows"));
            foreach (var r in others) Add(r, false);
            if (closed.Count > 0) _rowsPanel.Children.Add(Heading(closedMatches > closed.Count ? $"Closed (latest {closed.Count} of {closedMatches})" : "Closed"));
            // By when you last worked in them: days for the last week, then weeks, months and years. Today and
            // Yesterday start open (or the newest group, without those); a filter opens every group it matches in.
            var now = DateTime.Now;
            bool first = true;
            foreach (var group in closed.GroupBy(r => TabPeriod.Of(r.Closed.LastWorkedUtc.ToLocalTime(), now)))
            {
                var period = group.Key;
                bool isOpen = terms.Length > 0 || (GroupOpen.TryGetValue(period.Key, out var o) ? o : period.Recent || (first && !closed.Any(c => TabPeriod.Of(c.Closed.LastWorkedUtc.ToLocalTime(), now).Recent)));
                first = false;
                _rowsPanel.Children.Add(GroupHeading(period, group.Count(), isOpen, terms.Length == 0));
                if (isOpen) foreach (var r in group) Add(r, false);
            }
            _reopen.IsEnabled = _closed.Count > 0;
            if (_rows.Count == 0)
            {
                _rowsPanel.Children.Add(new TextBlock
                {
                    Text = terms.Length > 0 ? (_textsLoaded ? "No tab matches." : "No tab matches yet: still reading the closed ones...") : "No query windows yet.",
                    Foreground = _t.Faint,
                    Margin = new Thickness(14, 12, 14, 12),
                });
            }

            int openCount = TabsFeature.OpenStates().Count;
            _counts.Text = $"{openCount} open    {_closed.Count} closed";
            _selected = _rows.Count == 0 ? -1 : Math.Max(0, _rows.FindIndex(r => r.Record.Id == selectedId));
            // Opened: the window you are in is picked (Ctrl+Tab's switcher starts on the one before instead).
            if (selectedId == null && terms.Length == 0 && _rows.FindIndex(r => ReferenceEquals(r.Open, active)) is int at && at >= 0) _selected = at;
            Paint();
            ShowPreview();
            Reveal(_selected);
        }

        /// <summary>The record with what the window shows now (its name can change while the list is open).</summary>
        private static TabRecord Fresh(TabState s)
        {
            var r = s.Record;
            r.Name = s.DisplayName ?? r.SsmsName;
            return r;
        }

        private UIElement Heading(string text) => new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = _t.Faint,
            Margin = new Thickness(14, 10, 14, 4),
        };

        /// <summary>A group of closed windows: a click opens or closes it (not while filtering, when all are open).</summary>
        private UIElement GroupHeading(TabPeriod period, int count, bool isOpen, bool canToggle)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 4, 14, 3) };
            if (canToggle)
            {
                line.Children.Add(new TextBlock
                {
                    Text = isOpen ? "\uE70D" : "\uE76C",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 9,
                    Foreground = _t.Faint,
                    Width = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            line.Children.Add(new TextBlock { Text = period.Label, Foreground = _t.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock { Text = "  " + count, Foreground = _t.Faint, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
            var border = new Border { Child = line, Background = Brushes.Transparent };
            if (!canToggle) return border;
            border.Cursor = Cursors.Hand;
            border.ToolTip = isOpen ? "Hide these" : "Show these";
            border.MouseLeftButtonUp += (s, e) =>
            {
                GroupOpen[period.Key] = !isOpen;
                double offset = _rowsScroll.VerticalOffset;
                Build();
                _rowsScroll.ScrollToVerticalOffset(offset);
                _filter.Focus();
            };
            return border;
        }

        private void Add(Row row, bool isActive)
        {
            var r = row.Open != null ? Fresh(row.Open) : row.Record;
            int index = _rows.Count;
            _rows.Add(row);

            var grid = new Grid { Margin = new Thickness(10, 5, 12, 5) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });


            var names = new StackPanel();
            var name = new TextBlock
            {
                Foreground = row.Open != null ? _t.Strong : _t.Text,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            name.Text = TabBadgeChip.ShownName(r);
            names.Children.Add(name);
            var where = new List<string>();
            if (!string.IsNullOrEmpty(r.Server)) where.Add(string.IsNullOrEmpty(r.Database) ? r.Server : r.Server + "  ·  " + r.Database);
            if (!string.IsNullOrEmpty(r.Name) && !string.Equals(r.Name, r.SsmsName, StringComparison.OrdinalIgnoreCase)) where.Add(r.SsmsName);
            if (r.CustomName != null) where.Add("name kept");
            if (ShownFile(r).Length > 0) where.Add(ShownFile(r));
            // What its SQL does (SP, DELETE, SELECT ...) as tags, then where it ran.
            var info = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 1, 0, 0) };
            var tags = row.Other == null ? TagLine(r) : null;
            if (tags != null)
            {
                DockPanel.SetDock(tags, Dock.Left);
                info.Children.Add(tags);
            }
            info.Children.Add(new TextBlock
            {
                Text = where.Count == 0 ? (row.Other != null ? "not a query window" : "not connected") : string.Join("    ", where),
                Foreground = _t.Faint,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            names.Children.Add(info);
            Grid.SetColumn(names, 1);
            grid.Children.Add(names);

            var now = DateTime.UtcNow;
            var when = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
            if (row.Other != null) when.Visibility = Visibility.Collapsed;
            when.Children.Add(new TextBlock { Text = TabSearch.Ago(r.LastWorkedUtc, now), Foreground = _t.Muted, HorizontalAlignment = HorizontalAlignment.Right });
            string how = r.LastExecUtc != null && r.LastExecUtc >= (r.LastEditUtc ?? DateTime.MinValue) ? "ran" : r.LastEditUtc != null ? "edited" : "opened";
            if (row.Closed != null) how = r.Ended ? "SSMS ended" : "closed";
            when.Children.Add(new TextBlock
            {
                Text = how,
                Foreground = _t.Faint,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Right,
            });
            when.ToolTip = Times(r, row.Closed != null);
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);

            var border = new Border { Child = grid, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            // Pointing at a row picks it, so its SQL stays in the preview when the mouse moves over there to scroll.
            // Only a real move counts: the window opening under the pointer, or rows scrolling under it, does not.
            border.MouseMove += (s, e) =>
            {
                if (!PointerMoved(e) || _selected == index) return;
                _selected = index;
                Paint();
                ShowPreview();
            };
            border.MouseLeftButtonUp += (s, e) =>
            {
                _selected = index;
                Choose(row);
            };
            border.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                _selected = index;
                Paint();
                ShowPreview();
                ShowMenu(row);
            };
            row.Element = border;
            _rowsPanel.Children.Add(border);
        }

        /// <summary>The window's file, when it is one of the user's (not SSMS's temp file for an untitled window, which older records kept).</summary>
        private static string ShownFile(TabRecord r) => string.IsNullOrEmpty(r.File) || TabsFeature.IsTempQueryFile(r.File) ? "" : r.File;

        /// <summary>The environment chip (when the connection's environment has a color) and what the SQL does.</summary>
        private StackPanel TagLine(TabRecord r)
        {
            var color = EnvironmentColor(r, out var environment);
            return TabBadgeChip.Tags(r.TagList, _t, environment, color);
        }

        private static Color? EnvironmentColor(TabRecord r, out string name)
        {
            name = null;
            if (string.IsNullOrEmpty(r.Server)) return null;
            try
            {
                var env = QuillHost.Engine.ResolveEnvironment(r.Server, r.Database);
                var color = env == null ? null : ChromeGuard.ParseColor(env.Color);
                if (color != null) name = string.IsNullOrEmpty(env.Name) ? r.Environment : env.Name;
                return color;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string Times(TabRecord r, bool closed)
        {
            var now = DateTime.UtcNow;
            var parts = new List<string>();
            if (r.LastEditUtc != null) parts.Add("Edited " + TabSearch.Ago(r.LastEditUtc.Value, now));
            if (r.LastExecUtc != null) parts.Add("Ran " + TabSearch.Ago(r.LastExecUtc.Value, now));
            parts.Add("Opened " + TabSearch.Ago(r.CreatedUtc, now));
            if (closed && r.ClosedUtc != null) parts.Add((r.Ended ? "SSMS ended, noticed " : "Closed ") + TabSearch.Ago(r.ClosedUtc.Value, now));
            return string.Join("\n", parts);
        }

        /// <summary>True when the pointer is somewhere new on the screen (WPF also raises moves when layout changes under it).</summary>
        private bool PointerMoved(MouseEventArgs e)
        {
            var at = PointToScreen(e.GetPosition(this));
            bool first = _pointer == null;
            if (!first && Math.Abs(at.X - _pointer.Value.X) < 1 && Math.Abs(at.Y - _pointer.Value.Y) < 1) return false;
            _pointer = at;
            return !first;
        }

        private void Paint()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                row.Element.Background = i == _selected ? _t.Selected : Brushes.Transparent;
            }
            // Ctrl+Tab: SSMS's own tab of the window it would switch to is outlined too.
            if (_switcher && !_closing)
                SwitcherMarker.Show(_selected >= 0 && _selected < _rows.Count ? _rows[_selected].Frame : null, (_t.Accent as SolidColorBrush)?.Color ?? Colors.DodgerBlue);
        }

        private void Reveal(int index)
        {
            if (index < 0 || index >= _rows.Count) return;
            var element = _rows[index].Element;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() => element.BringIntoView()));
        }

        // ---------------------------------------------------------------- preview

        private void ShowPreview()
        {
            var row = _selected >= 0 && _selected < _rows.Count ? _rows[_selected] : null;
            if (row != null && ReferenceEquals(row, _shown) && row.Text != null) return;
            _shown = row;
            _sqlPreview.Clear();
            _preview.Document = new FlowDocument { PagePadding = PreviewPadding };
            _previewHead.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
            if (row == null)
            {
                _previewTitle.Text = "";
                _previewInfo.Text = "";
                _previewTags.Child = null;
                return;
            }
            var r = row.Open != null ? Fresh(row.Open) : row.Record;
            _previewTitle.Text = TabBadgeChip.ShownName(r);
            _previewTags.Child = row.Other == null ? TagLine(r) : null;
            _previewTags.Visibility = _previewTags.Child == null ? Visibility.Collapsed : Visibility.Visible;
            _previewInfo.Text = (string.IsNullOrEmpty(r.Server) ? "not connected" : r.Server + (string.IsNullOrEmpty(r.Database) ? "" : "." + r.Database))
                + (ShownFile(r).Length == 0 ? "" : "    " + ShownFile(r));
            if (row.Other != null)
            {
                _previewInfo.Text = ShownFile(r);
                PreviewMessage("Not a query window: Quill keeps no preview of it.");
                return;
            }
            string text = row.Text ?? (_closedTexts.TryGetValue(r.Id, out var t) ? t : null);
            if (text == null && row.Closed != null)
            {
                text = TabsFeature.Store?.ReadText(r.Id);
                row.Text = text;
            }
            if (string.IsNullOrEmpty(text))
            {
                PreviewMessage(text == null ? "Not kept." : "Empty.");
                return;
            }
            text = text.Replace("\r\n", "\n");
            if (text.Length > MaxPreviewChars) text = text.Substring(0, MaxPreviewChars) + "\n...";
            var terms = TabSearch.Terms(_filter.Text);
            int first = TabSearch.FirstMatch(text, terms);
            var marks = new List<KeyValuePair<int, int>>();
            int at = 0;
            while (at < text.Length && terms.Length > 0)
            {
                int next = -1, length = 0;
                foreach (var term in terms)
                {
                    int i = text.IndexOf(term, at, StringComparison.OrdinalIgnoreCase);
                    if (i >= 0 && (next < 0 || i < next))
                    {
                        next = i;
                        length = term.Length;
                    }
                }
                if (next < 0) break;
                marks.Add(new KeyValuePair<int, int>(next, length));
                at = next + length;
            }
            // Scroll so the first match shows, a few lines down.
            int line = first < 0 ? 0 : text.Take(first).Count(c => c == '\n');
            // No wrapping: the page is as wide as the longest line.
            _preview.Document.PageWidth = SqlPreview.PageWidth(text, _preview, PreviewPadding.Left + PreviewPadding.Right);
            _sqlPreview.Show(_sql, text, Math.Max(0, line - 3), marks, _t.Match, _t.Strong, lineBreaks: true);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
            {
                double lineHeight = _preview.FontSize * _preview.FontFamily.LineSpacing;
                _preview.ScrollToVerticalOffset(Math.Max(0, (line - 3) * lineHeight));
                _preview.ScrollToHorizontalOffset(0);
            }));
        }

        private void PreviewMessage(string message)
        {
            _preview.Document.Blocks.Add(new Paragraph(new Run(message) { Foreground = _t.Faint }) { Margin = new Thickness(0) });
        }

        /// <summary>
        /// The preview has the keyboard once text is selected in it: the arrows and Shift move the selection there,
        /// Ctrl+C copies it, and Enter still switches to the row (or reopens it).
        /// </summary>
        private void OnPreviewBoxKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (_selected >= 0 && _selected < _rows.Count) Choose(_rows[_selected]);
        }

        /// <summary>Typing while the preview has the keyboard goes on with the filter.</summary>
        private void OnPreviewBoxTyped(object sender, TextCompositionEventArgs e)
        {
            if (_switcher || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            e.Handled = true;
            _filter.Focus();
            _filter.Text += e.Text;
            _filter.CaretIndex = _filter.Text.Length;
        }

        // ---------------------------------------------------------------- keys and choosing

        private void OnFilterKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Down: Move(1); break;
                case Key.Up: Move(-1); break;
                case Key.PageDown: Move(10); break;
                case Key.PageUp: Move(-10); break;
                case Key.Enter:
                    if (_selected >= 0 && _selected < _rows.Count) Choose(_rows[_selected]);
                    break;
                case Key.Delete:
                    if (Keyboard.Modifiers != ModifierKeys.Shift) return; // Delete edits the filter
                    if (_selected >= 0 && _selected < _rows.Count && _rows[_selected].Closed != null) Forget(_rows[_selected]);
                    break;
                default: return;
            }
            e.Handled = true;
        }

        private void Move(int by, bool wrap = false)
        {
            if (_rows.Count == 0) return;
            int from = _selected < 0 ? 0 : _selected;
            _selected = wrap ? ((from + by) % _rows.Count + _rows.Count) % _rows.Count : Math.Max(0, Math.Min(_rows.Count - 1, from + by));
            Paint();
            ShowPreview();
            Reveal(_selected);
        }

        private void Choose(Row row)
        {
            CloseList();
            if (row.Open != null) TabsFeature.Activate(row.Open);
            else if (row.Other != null) ShowFrame(row.Other.Frame);
            else TabsFeature.Reopen(row.Closed);
        }

        private static void ShowFrame(Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame frame)
        {
            try
            {
                frame.Show();
            }
            catch (Exception ex)
            {
                QuillHost.SetStatus("Quill: could not switch to that window - " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- a row's menu

        /// <summary>Right-click on a query window's row: switch to it or reopen it, rename it, forget a closed one.</summary>
        private void ShowMenu(Row row)
        {
            if (_switcher || row.Other != null) return;
            OpenMenu((item, line) =>
            {
                bool named = row.Record.CustomName != null;
                item(row.Open != null ? "Switch to It" : "Reopen", "Enter", () => Choose(row));
                item("Rename...", null, () => RenameRow(row));
                if (named) item("Automatic Name", null, () => Rename(row, ""));
                if (row.Closed != null)
                {
                    line();
                    item("Forget", "Shift+Delete", () => Forget(row));
                }
            });
        }

        /// <summary>Right-click in the preview: copy what is selected, or select all of it.</summary>
        private void ShowPreviewMenu()
        {
            OpenMenu((item, line) =>
            {
                if (!_preview.Selection.IsEmpty) item("Copy", "Ctrl+C", () => _preview.Copy());
                item("Select All", "Ctrl+A", () =>
                {
                    _preview.Focus();
                    _preview.SelectAll();
                });
            });
        }

        /// <summary>
        /// A menu in the list's own look, at the pointer: <paramref name="fill"/> adds its items (text, keys or null,
        /// what it does) and lines. A Popup, not WPF's ContextMenu, which took the list's focus and closed the list
        /// as it went away. Esc closes it (<see cref="Escape"/>).
        /// </summary>
        private void OpenMenu(Action<Action<string, string, Action>, Action> fill)
        {
            if (_menu != null) _menu.IsOpen = false;
            var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4), MinWidth = 170 };
            var popup = new Popup
            {
                StaysOpen = false,
                Placement = PlacementMode.MousePoint,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.None,
            };
            void Item(string text, string keys, Action act)
            {
                var line = new DockPanel { LastChildFill = true };
                if (keys != null)
                {
                    var hint = new TextBlock { Text = keys, Foreground = _t.Faint, Margin = new Thickness(18, 0, 0, 0) };
                    DockPanel.SetDock(hint, Dock.Right);
                    line.Children.Add(hint);
                }
                line.Children.Add(new TextBlock { Text = text, Foreground = _t.Text });
                var item = new Border { Padding = new Thickness(14, 5, 14, 5), Background = Brushes.Transparent, Child = line, Cursor = Cursors.Hand };
                item.MouseEnter += (s, e) => item.Background = _t.Hover;
                item.MouseLeave += (s, e) => item.Background = Brushes.Transparent;
                item.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    popup.IsOpen = false;
                    act();
                };
                panel.Children.Add(item);
            }
            void Line() => panel.Children.Add(new Border { Height = 1, Background = _t.Border, Margin = new Thickness(0, 4, 0, 4) });

            fill(Item, Line);
            popup.Child = new Border
            {
                Background = _t.Window,
                BorderBrush = _t.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 8, 8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 },
                Child = panel,
            };
            TextElement.SetFontSize(popup.Child, 12.5);
            TextElement.SetFontFamily(popup.Child, FontFamily);
            popup.Closed += (s, e) =>
            {
                if (ReferenceEquals(_menu, popup)) _menu = null;
            };
            _menu = popup;
            popup.IsOpen = true;
        }

        /// <summary>
        /// Asks for a name for the row's window (the list stays open behind the dialog). The name stays when the
        /// window is closed and reopened, after SSMS restarts too; empty goes back to the automatic name.
        /// </summary>
        private void RenameRow(Row row)
        {
            string current = row.Open != null
                ? row.Open.DisplayName ?? row.Open.Record.SsmsName
                : row.Closed.CustomName ?? (string.IsNullOrEmpty(row.Closed.Name) ? row.Closed.SsmsName : row.Closed.Name);
            string name;
            _modal = true;
            try
            {
                name = RenameTabDialog.Ask(current, this);
            }
            finally
            {
                _modal = false;
            }
            if (_closing) return;
            Activate();
            if (name != null) Rename(row, name);
        }

        private void Rename(Row row, string name)
        {
            if (row.Open != null) TabsFeature.Rename(row.Open, name);
            else TabsFeature.RenameClosed(row.Closed, name);
            Build();
            ShowPreview();
        }

        private void Forget(Row row)
        {
            TabsFeature.Forget(row.Closed);
            _closed.RemoveAll(r => r.Id == row.Closed.Id);
            _selected = Math.Min(_selected, _rows.Count - 2);
            Build();
        }
    }
}
