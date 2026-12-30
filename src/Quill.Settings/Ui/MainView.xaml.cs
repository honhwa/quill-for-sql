using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using Quill.Core.Analysis;
using Quill.Core.Json;
using Quill.Core.Settings;
using Quill.Core.Updates;
using Quill.Settings.Model;

namespace Quill.Settings.Ui
{
    /// <summary>
    /// The whole UI: pages on the left (the formatter's with its sections under it), the options of the page, and
    /// for the formatter the profile bar and the live preview. Edits three files: settings.json, the profile and
    /// snippets.json; Save writes whichever changed. The window hosts it (the screenshot mode renders it alone).
    /// </summary>
    public partial class MainView : UserControl, ITablePolicy, IMatchHost
    {
        internal const string FormatterPage = "formatting";
        internal const string SnippetsPage = "snippets";
        internal const string MatchPage = "matchStyle";

        private const string UserSqlPlaceholder =
            "-- Your SQL: paste some with the Paste button, or type it under Original.\n" +
            "-- Opened from SSMS (Quill > Settings...), this is the query you have open, or its selection.\n";

        private readonly AppOptions _opts;
        private readonly SettingsStore _store;
        private readonly ProfileFiles _files;
        private readonly OptionCatalog _formatCatalog;
        private readonly OptionCatalog _settingsCatalog;
        private readonly ObservableCollection<Row> _rows = new ObservableCollection<Row>();
        /// <summary>The rows as built, page after page: their order outside a search (<see cref="Arrange"/>).</summary>
        private List<Row> _builtOrder = new List<Row>();
        private readonly List<OptionRow> _optionRows = new List<OptionRow>();
        private readonly Dictionary<OptionDef, OptionRow> _byDef = new Dictionary<OptionDef, OptionRow>();
        private readonly List<SectionItem> _nav = new List<SectionItem>();
        private SectionItem _formatterNav;
        private readonly List<SampleItem> _sampleItems;
        private readonly TextEditor _formatted;
        private readonly TextEditor _source;
        private readonly DispatcherTimer _previewTimer;
        private readonly DispatcherTimer _filesTimer;
        private HeaderRow _formatterTitle;
        private LinkRow _snippetLink;
        private LinkRow _matchLink;
        private SettingsSession _settings;
        private ProfileSession _session;
        private SnippetSession _snippets;
        private string _profileName;
        private bool _brokenProfile;
        private bool _brokenSettings;
        private bool _brokenSnippets;
        private string _page = FormatterPage;
        private bool _searching;
        private bool _formatterShown = true;
        private GridLength _optionsWidth = new GridLength(520);
        private OptionRow _selected;
        private UpdateRow _updateRow;
        private const string UpdatesPage = "updates";

        /// <summary>A place to come back to: a search's results, or a page scrolled somewhere.</summary>
        private sealed class Place
        {
            public string Search;
            public string Page;
            public double Offset;
            public OptionRow Selected;
        }

        private readonly Stack<Place> _back = new Stack<Place>();
        private readonly Stack<Place> _forward = new Stack<Place>();
        private bool _restoring;
        private string _lastSearch = "";
        private string _userSql;
        private FileSystemWatcher _watcher;
        private int _previewVersion;
        private int _pickVersion;
        private int _busy;
        private bool _markChanges;
        private bool _revealImpact;
        private string _lastFormatted;
        private string _lastKey;
        private bool _loadingProfiles;
        private bool _syncingNav;
        private bool _suppressSpy;
        private bool _pickingSample;
        private bool _settingSource;

        /// <summary>Raised when the window title should change (unsaved marker).</summary>
        public event Action<string> TitleChanged;

        internal MainView(AppOptions opts)
        {
            _opts = opts;
            InitializeComponent();
            TableHost.Policy = this;
            _store = new SettingsStore(opts.SettingsDir);
            _files = new ProfileFiles(_store);
            var docs = LoadDocs();
            _formatCatalog = OptionCatalog.Build(docs);
            // The Vim page only for VsVim users: its options do nothing without it. Never in screenshots, which
            // are for the docs and show what someone new to Quill sees.
            bool vim = opts.Screenshot == null && VsVim.Installed();
            _settingsCatalog = vim ? OptionCatalog.BuildSettings(docs) : OptionCatalog.BuildSettings(docs, "vim");
            Logo.Source = LoadLogo();

            LoadSettingsFile();
            LoadSnippetsFile();
            BuildRows();

            string font = !string.IsNullOrWhiteSpace(opts.Font) ? opts.Font : DefaultMonoFont();
            _formatted = SqlEditor.Create(true, font, opts.FontSize);
            _source = SqlEditor.Create(false, font, opts.FontSize);
            _source.Visibility = Visibility.Collapsed;
            _source.TextChanged += OnSourceEdited;
            EditorHost.Children.Add(_formatted);
            EditorHost.Children.Add(_source);
            SnippetsPane.Init(font, opts.FontSize);
            SnippetsPane.Session = _snippets;
            MatchPane.Host = this;
            MatchPane.Init(font, opts.FontSize);

            _previewTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
            _previewTimer.Tick += (s, e) =>
            {
                _previewTimer.Stop();
                RunPreview();
            };
            _filesTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
            _filesTimer.Tick += (s, e) =>
            {
                _filesTimer.Stop();
                OnFilesChanged();
            };

            KnownServers.ReadConnections(opts.ConnectionsPath);
            bool given = ReadSample(opts.SamplePath, out _userSql);
            _sampleItems = new List<SampleItem> { new SampleItem(null) };
            _sampleItems.AddRange(Samples.All.Select(s => new SampleItem(s)));
            _pickingSample = true;
            SampleBox.ItemsSource = _sampleItems;
            SampleBox.SelectedIndex = given ? 0 : 1;
            FollowBox.IsChecked = !given;
            _pickingSample = false;
            ShowSourceText();

            LoadProfileList(opts.Profile ?? _files.ActiveName());
            GoTo(opts.Page);
            string movedRules = MoveOlderSettings();
            if (!NavState.Known(_formatterNav.Label) && _page != FormatterPage && NavItemFor(_page)?.Parent != _formatterNav)
            {
                // Formatting's long list starts unfolded only on its own pages, until it is folded or unfolded by hand.
                _formatterNav.Expanded = false;
                UpdateNavVisibility();
            }
            AddSnippetFrom(opts.NewSnippetPath);
            if (ReadSample(opts.MatchPath, out var matchSql))
            {
                MatchPane.SetSample(matchSql);
                MatchPane.Find();
                if (opts.MatchView == "layout") MatchPane.ShowLayoutView();
            }
            WatchFiles();
            Status(opts.Host != null ? "Opened from " + opts.Host + "." : "Pick an option to see what it changes.");
            if (movedRules != null) Status(movedRules);
            if (_store.LastError != null) Status(_store.LastError, error: true);

            PreviewKeyDown += OnKeys;
            PreviewMouseDown += OnMouseNav;
            PreviewMouseUp += (s, e) =>
            {
                // The release too, so Windows does not also send it on as a browser command.
                if (e.ChangedButton == MouseButton.XButton1 || e.ChangedButton == MouseButton.XButton2) e.Handled = true;
            };
        }

        /// <summary>A preview or sample search is still running (the screenshot mode waits for it).</summary>
        public bool IsBusy => _busy > 0 || _previewTimer.IsEnabled || MatchPane.IsBusy;

        private int DirtyCount =>
            (_settings?.DirtyOptions().Count ?? 0) + (_session?.DirtyOptions().Count ?? 0) + (_snippets != null && _snippets.IsDirty ? 1 : 0);

        public bool HasUnsavedChanges => DirtyCount > 0;

        /// <summary>What the unsaved changes are, one to a line: the page, then the option.</summary>
        private IEnumerable<string> DirtyLabels()
        {
            var dirty = (_settings?.DirtyOptions() ?? new List<OptionDef>()).Concat(_session?.DirtyOptions() ?? new List<OptionDef>());
            foreach (var def in dirty)
            {
                string page = _byDef.TryGetValue(def, out var row) ? NavItemFor(row.Page)?.Label : null;
                yield return string.IsNullOrEmpty(page) || page == def.Label ? def.Label : page + ": " + def.Label;
            }
            if (_snippets != null && _snippets.IsDirty) yield return "Snippets";
        }

        // ---------------------------------------------------------------- setup

        /// <summary>The page a --page argument names: a page key, its label, or a few short names.</summary>
        /// <summary>
        /// Opens a page (--page tabs) or one setting on its page, selected (--page tabs.offerRecovered: a setting's
        /// path, for links like the one on SSMS's "windows from last time" note).
        /// </summary>
        private void GoTo(string place)
        {
            var def = string.IsNullOrWhiteSpace(place) ? null : _settingsCatalog.Find(place.Trim());
            if (def != null && _byDef.TryGetValue(def, out var row))
            {
                ShowPage(row.Page, AnchorOf(row), row);
                return;
            }
            ShowPage(PageKey(place), null);
        }

        private string PageKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return FormatterPage;
            var n = name.Trim().Replace(" ", "").Replace("-", "").ToLowerInvariant();
            if (n == "format" || n == "formatter" || n == "formatting" || n == "profile") return FormatterPage;
            if (n == "snippet" || n == "snippets") return SnippetsPage;
            if (n == "match" || n == "matchstyle" || n == "matchmystyle") return MatchPage;
            // A page's own entry: settings pages have a header row, the formatter's sections are sub entries.
            var page = _nav.FirstOrDefault(p => !IsAnchor(p) && (p.Page.ToLowerInvariant() == n || p.Label.Replace(" ", "").ToLowerInvariant() == n));
            return page?.Page ?? FormatterPage;
        }

        private void BuildRows()
        {
            // Formatting first, under a pointer to Match my style: its title row shows only while searching (the profile bar says it otherwise).
            _matchLink = new LinkRow(MatchPage, "Match my style") { Text = "Have SQL laid out your way? Quill can find the settings for it." };
            _rows.Add(_matchLink);
            _formatterTitle = new HeaderRow("Formatting", FormatterPage);
            _rows.Add(_formatterTitle);
            var formatterNav = new SectionItem(FormatterPage, "Formatting", null, false) { HasChildren = true, Expanded = NavState.IsExpanded("Formatting", true) };
            _formatterNav = formatterNav;
            _nav.Add(formatterNav);
            // Settings pages under Formatting go here, before Match my style.
            int formattingPagesAt = _nav.Count;
            // A page of its own, listed under Formatting.
            _nav.Add(new SectionItem(MatchPage, "Match my style", null, true) { Parent = formatterNav });
            foreach (var section in _formatCatalog.Sections)
            {
                var header = new HeaderRow(section, FormatterPage);
                _rows.Add(header);
                var sub = new SectionItem(FormatterPage, section.Label, header, true) { Parent = formatterNav };
                _nav.Add(sub);
                AddGroup(section, FormatterPage, () => _session, sub, formatterNav);
            }

            // Settings pages, in their groups (SettingsText.NavGroups); a group's entry comes before its first page.
            var present = new HashSet<string>(_settingsCatalog.Sections.Select(x => x.Path)) { SnippetsPage };
            var groups = new Dictionary<SettingsText.NavGroup, SectionItem>();
            SectionItem GroupOf(string page)
            {
                var g = SettingsText.NavGroups.FirstOrDefault(x => x.Pages.Contains(page));
                if (g == null || g.Pages.Count(present.Contains) < 2) return null;
                if (!groups.TryGetValue(g, out var item))
                {
                    item = new SectionItem(g.Pages.First(present.Contains), g.Label, null, false) { IsGroup = true, HasChildren = true, Expanded = NavState.IsExpanded(g.Label, false) };
                    groups[g] = item;
                    _nav.Add(item);
                }
                return item;
            }
            void AddSnippets()
            {
                var parent = GroupOf(SnippetsPage);
                _nav.Add(new SectionItem(SnippetsPage, "Snippets", null, parent != null) { Parent = parent });
                _snippetLink = new LinkRow(SnippetsPage, "Show them");
                _rows.Add(_snippetLink);
            }
            foreach (var section in _settingsCatalog.Sections)
            {
                var header = new HeaderRow(section, section.Path);
                _rows.Add(header);
                if (section.Path == UpdatesPage)
                {
                    _updateRow = new UpdateRow(UpdatesPage) { IncludePrereleases = () => (_settings?.Root as QuillSettings)?.Updates?.IncludePrereleases ?? false };
                    _rows.Add(_updateRow);
                }
                bool underFormatting = SettingsText.FormattingPages.Contains(section.Path);
                var parent = underFormatting ? formatterNav : GroupOf(section.Path);
                var nav = new SectionItem(section.Path, section.Label, header, parent != null) { Parent = parent };
                if (underFormatting) _nav.Insert(formattingPagesAt++, nav);
                else _nav.Add(nav);
                AddGroup(section, section.Path, () => _settings, nav, parent);
                // Snippets come right after completion and its aliases.
                if (section.Path == "aliases" || (section.Path == "completion" && !present.Contains("aliases"))) AddSnippets();
            }
            if (_snippetLink == null) AddSnippets();
            _builtOrder = _rows.ToList();
            OptionsList.ItemsSource = _rows;
            SectionList.ItemsSource = _nav;
        }

        private void AddGroup(OptionGroup g, string page, Func<OptionSession> session, SectionItem nav, SectionItem pageNav)
        {
            if (g.Depth > 0 && g.Options.Count > 0) _rows.Add(new HeaderRow(g, page));
            foreach (var o in g.Options)
            {
                var row = new OptionRow(o, session, page);
                _rows.Add(row);
                _optionRows.Add(row);
                _byDef[o] = row;
                nav.Rows.Add(row);
                pageNav?.Rows.Add(row);
            }
            foreach (var c in g.Groups) AddGroup(c, page, session, nav, pageNav);
        }

        private static IDocSource LoadDocs()
        {
            try
            {
                using (var s = typeof(MainView).Assembly.GetManifestResourceStream("Quill.Core.xml"))
                    return s != null ? DocSource.Load(s) : DocSource.Empty;
            }
            catch (Exception)
            {
                return DocSource.Empty;
            }
        }

        private static ImageSource LoadLogo()
        {
            try
            {
                return BitmapFrame.Create(new Uri("pack://application:,,,/QuillSettings;component/Quill.ico", UriKind.Absolute));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string DefaultMonoFont()
        {
            foreach (var name in new[] { "Cascadia Mono", "Consolas" })
                if (Fonts.SystemFontFamilies.Any(f => string.Equals(f.Source, name, StringComparison.OrdinalIgnoreCase))) return name;
            return "Courier New";
        }

        /// <summary>New Snippet from Selection: a new snippet with the body the host wrote to <paramref name="path"/> (a temp file, removed after reading).</summary>
        private void AddSnippetFrom(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            string body;
            try
            {
                body = File.ReadAllText(path);
                string temp = Path.GetFullPath(Path.GetTempPath());
                if (Path.GetFullPath(path).StartsWith(temp, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            }
            catch (Exception ex)
            {
                Status("Could not read the new snippet: " + ex.Message, error: true);
                return;
            }
            if (string.IsNullOrWhiteSpace(body)) return;
            ShowPage(SnippetsPage, null);
            SnippetsPane.AddNew(body);
            if (_brokenSnippets) Status("snippets.json could not be read, so Save leaves it alone: fix the file before adding snippets here.", error: true);
        }

        /// <summary>The SQL the host passed (its temp file is removed after reading), or the placeholder.</summary>
        private static bool ReadSample(string path, out string sql)
        {
            sql = UserSqlPlaceholder;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            try
            {
                sql = File.ReadAllText(path);
                string temp = Path.GetFullPath(Path.GetTempPath());
                if (Path.GetFullPath(path).StartsWith(temp, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
                if (string.IsNullOrWhiteSpace(sql))
                {
                    sql = UserSqlPlaceholder;
                    return false;
                }
                return true;
            }
            catch (Exception)
            {
                return !string.IsNullOrEmpty(sql) && sql != UserSqlPlaceholder;
            }
        }

        /// <summary>Another start of Quill Settings handed over its page, SQL, open connections and new snippet (SSMS, with this window already open).</summary>
        internal void HandOver(string page, string samplePath, string connectionsPath = null, string newSnippetPath = null)
        {
            KnownServers.ReadConnections(connectionsPath);
            if (!string.IsNullOrEmpty(page)) GoTo(page);
            AddSnippetFrom(newSnippetPath);
            if (!ReadSample(samplePath, out var sql)) return;
            _userSql = sql;
            SelectSample(null);
            FollowBox.IsChecked = false;
            ShowSourceText();
            SchedulePreview(false);
        }

        // ---------------------------------------------------------------- settings.json and snippets.json

        private static string ReadShared(string path)
        {
            if (!File.Exists(path)) return null;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs)) return r.ReadToEnd();
        }

        private void LoadSettingsFile()
        {
            _brokenSettings = false;
            SettingsSession session;
            try
            {
                session = new SettingsSession(ReadShared(_store.SettingsPath), _settingsCatalog);
            }
            catch (Exception ex)
            {
                // Show the defaults, but never write over a file that could not be read.
                _brokenSettings = true;
                session = new SettingsSession(null, _settingsCatalog);
                Status($"settings.json could not be read ({ex.Message}). Fix the file; until then these pages show Quill's defaults and Save leaves it alone.", error: true);
            }
            if (_settings != null) _settings.Changed -= OnSessionChanged;
            _settings = session;
            _settings.Changed += OnSessionChanged;
        }

        private void LoadSnippetsFile()
        {
            _brokenSnippets = false;
            SnippetSession session;
            try
            {
                session = new SnippetSession(ReadShared(_store.SnippetsPath));
            }
            catch (Exception ex)
            {
                _brokenSnippets = true;
                session = new SnippetSession(null);
                Status($"snippets.json could not be read ({ex.Message}). Fix the file; until then Save leaves it alone.", error: true);
            }
            if (_snippets != null) _snippets.Changed -= OnSnippetsChanged;
            _snippets = session;
            _snippets.Changed += OnSnippetsChanged;
            if (SnippetsPane != null && _formatted != null) SnippetsPane.Session = _snippets;
        }

        private void OnSnippetsChanged(Core.Completion.Snippet s) => UpdateChrome();

        // ---------------------------------------------------------------- profiles

        private sealed class ProfileItem
        {
            public ProfileItem(string name, bool active)
            {
                Name = name;
                IsActive = active;
            }

            public string Name { get; }
            public bool IsActive { get; }
            public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LoadProfileList(string select)
        {
            var active = _files.ActiveName();
            var names = _files.List();
            if (!names.Any(n => Same(n, select))) select = names.FirstOrDefault(n => Same(n, active)) ?? names[0];
            var items = names.Select(n => new ProfileItem(n, Same(n, active))).ToList();
            _loadingProfiles = true;
            ProfileBox.ItemsSource = items;
            ProfileBox.SelectedItem = items.First(i => Same(i.Name, select));
            _loadingProfiles = false;
            if (!Same(select, _profileName)) OpenProfile(select);
            else UpdateChrome();
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private void OpenProfile(string name)
        {
            _brokenProfile = false;
            ProfileSession session;
            try
            {
                session = new ProfileSession(name, _files.ReadText(name), _formatCatalog);
            }
            catch (Exception ex)
            {
                // Show Quill's defaults, but never write over a file that could not be read.
                _brokenProfile = true;
                session = new ProfileSession(name, null, _formatCatalog);
                Status($"{Path.GetFileName(_files.PathOf(name))} could not be read ({ex.Message}). Fix the file, or pick another profile.", error: true);
            }
            if (_session != null) _session.Changed -= OnSessionChanged;
            _session = session;
            _profileName = name;
            _session.Changed += OnSessionChanged;
            _formatterTitle.Title = "Formatting, profile " + name;
            foreach (var r in _optionRows.Where(r => r.IsFormatter)) r.Refresh();
            _lastKey = null;
            UpdateChrome();
            UpdateSectionCounts();
            ApplyFilter();
            SchedulePreview(false);
            if (_page == MatchPage) MatchPane.Refresh();
        }

        private void OnProfilePicked(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingProfiles || !(ProfileBox.SelectedItem is ProfileItem item) || Same(item.Name, _profileName)) return;
            if (!ConfirmLeaveProfile())
            {
                _loadingProfiles = true;
                ProfileBox.SelectedItem = ((IEnumerable<ProfileItem>)ProfileBox.ItemsSource).FirstOrDefault(i => Same(i.Name, _profileName));
                _loadingProfiles = false;
                return;
            }
            OpenProfile(item.Name);
        }

        /// <summary>Before another profile opens: what to do with this one's unsaved changes. False: stay.</summary>
        private bool ConfirmLeaveProfile()
        {
            if (_session == null || !_session.AnyDirty()) return true;
            var answer = MessageDialog.Show(Window.GetWindow(this), $"Save your changes to the {_profileName} profile first?", "Quill Settings",
                MessageBoxButton.YesNoCancel);
            if (answer == MessageBoxResult.Cancel) return false;
            if (answer == MessageBoxResult.Yes) return SaveProfile(out _);
            return true;
        }

        /// <summary>Before the window closes: what to do with unsaved changes. False: stay open.</summary>
        internal bool ConfirmClose()
        {
            if (!HasUnsavedChanges) return true;
            var answer = MessageDialog.Show(Window.GetWindow(this), "Save your changes first?", "Quill Settings",
                MessageBoxButton.YesNoCancel);
            if (answer == MessageBoxResult.Cancel) return false;
            if (answer == MessageBoxResult.Yes) return SaveAll();
            return true;
        }

        private void UpdateChrome()
        {
            if (_session == null || _settings == null) return;
            string activeName = _files.ActiveName();
            bool active = Same(activeName, _profileName);
            ActiveBadge.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            InactivePanel.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            InactiveText.Text = $"Not in use: SSMS and VS Code format with {activeName}.";
            UseButton.Content = (_profileName ?? "").Length <= 24 ? "Use " + _profileName : "Use this profile";
            int dirty = DirtyCount;
            DirtyText.Text = dirty == 0 ? "" : dirty == 1 ? "1 unsaved change" : dirty + " unsaved changes";
            DirtyText.ToolTip = dirty == 0 ? null : string.Join("\n", DirtyLabels());
            SaveButton.IsEnabled = dirty > 0;
            RevertButton.IsEnabled = dirty > 0;
            string path = UnderFormatting(_page) ? _files.PathOf(_profileName ?? "Default")
                : _page == SnippetsPage ? _store.SnippetsPath : _store.SettingsPath;
            bool exists = File.Exists(path);
            FileLink.Content = exists ? path : "Saving creates " + path;
            FileLink.Tag = path;
            TitleChanged?.Invoke("Quill Settings" + (dirty > 0 ? " *" : ""));
        }

        private void UpdateSectionCounts()
        {
            foreach (var s in _nav) s.Customized = s.Rows.Count(r => r.Session != null && r.IsCustomized);
        }

        private void OnSessionChanged(OptionDef def)
        {
            if (def == null)
            {
                foreach (var r in _optionRows) r.Refresh();
            }
            else
            {
                if (_byDef.TryGetValue(def, out var row)) row.Refresh();
                // Options that depend on it (greyed out while it is off).
                foreach (var r in _optionRows)
                    if (r.Def.Requires == def) r.Refresh();
            }
            UpdateChrome();
            UpdateSectionCounts();
            // The preview formats with settings.json too (its T-SQL version): any change may show there.
            SchedulePreview(markChanges: def != null && (def.Catalog.IsFormatter || def.Path.StartsWith("formatting.", StringComparison.Ordinal)));
            if (def != null && !def.Catalog.IsFormatter && def.Kind == OptionKind.Table) RefreshTables(def);
        }

        // ---------------------------------------------------------------- saving

        private void OnSave(object sender, RoutedEventArgs e) => SaveAll();

        internal bool SaveAll()
        {
            var parts = new List<string>();
            bool ok = true;
            if (_settings.AnyDirty())
            {
                if (SaveSettings(out var n)) parts.Add(Count(n, "setting"));
                else ok = false;
            }
            if (_session.AnyDirty())
            {
                if (SaveProfile(out var n)) parts.Add(Count(n, "option") + " of " + _profileName);
                else ok = false;
            }
            if (_snippets.IsDirty)
            {
                if (SaveSnippets()) parts.Add("the snippets");
                else ok = false;
            }
            if (ok && parts.Count > 0)
                Status("Saved " + string.Join(", ", parts) + ". SSMS and VS Code pick it up on their own."
                    + (Same(_files.ActiveName(), _profileName) || !parts.Any(p => p.Contains(" of ")) ? "" : " (They format with " + _files.ActiveName() + ": Use this profile switches.)"));
            UpdateChrome();
            return ok;
        }

        private static string Count(int n, string what) => n == 1 ? "1 " + what : n + " " + what + "s";

        private bool SaveSettings(out int count)
        {
            count = 0;
            if (_brokenSettings)
            {
                Status("settings.json could not be read when it was opened, so it is not saved over. Fix it and reopen.", error: true);
                return false;
            }
            try
            {
                var dirty = _settings.DirtyOptions();
                string text = _settings.BuildSaveText(ReadShared(_store.SettingsPath));
                var check = QuillSettings.FromJson(text);
                var wrong = dirty.FirstOrDefault(d => !d.SameValue(d.GetValue(check), d.GetValue(_settings.Root)));
                if (wrong != null) throw new InvalidOperationException("the file would not hold the new value of " + wrong.Path);
                ProfileFiles.WriteText(_store.SettingsPath, text);
                _settings.MarkSaved(text);
                foreach (var r in _optionRows.Where(r => !r.IsFormatter)) r.Refresh();
                count = dirty.Count;
                return true;
            }
            catch (Exception ex)
            {
                Status("Could not save settings.json: " + ex.Message, error: true);
                return false;
            }
        }

        private bool SaveProfile(out int count)
        {
            count = 0;
            if (_brokenProfile)
            {
                Status($"{Path.GetFileName(_files.PathOf(_profileName))} could not be read when it was opened, so it is not saved over.", error: true);
                return false;
            }
            try
            {
                var dirty = _session.DirtyOptions();
                string text = _session.BuildSaveText(_files.ReadText(_profileName));
                // Read it back the way the hosts will before it goes to disk.
                var check = JsonBinder.Read<FormatProfile>(text);
                var wrong = dirty.FirstOrDefault(d => !d.SameValue(d.GetValue(check), d.GetValue(_session.Profile)));
                if (wrong != null) throw new InvalidOperationException("the file would not hold the new value of " + wrong.Path);
                _files.Write(_profileName, text);
                _session.MarkSaved(text);
                foreach (var r in _optionRows.Where(r => r.IsFormatter)) r.Refresh();
                count = dirty.Count;
                UpdateChrome();
                return true;
            }
            catch (Exception ex)
            {
                Status("Could not save the profile: " + ex.Message, error: true);
                return false;
            }
        }

        private bool SaveSnippets()
        {
            if (_brokenSnippets)
            {
                Status("snippets.json could not be read when it was opened, so it is not saved over. Fix it and reopen.", error: true);
                return false;
            }
            try
            {
                string text = _snippets.BuildSaveText(ReadShared(_store.SnippetsPath));
                Core.Completion.SnippetFile.Parse(text);
                ProfileFiles.WriteText(_store.SnippetsPath, text);
                _snippets.MarkSaved(text);
                return true;
            }
            catch (Exception ex)
            {
                Status("Could not save snippets.json: " + ex.Message, error: true);
                return false;
            }
        }

        private void OnRevert(object sender, RoutedEventArgs e)
        {
            int n = DirtyCount;
            if (n == 0) return;
            if (MessageDialog.Show(Window.GetWindow(this), $"Throw away {Count(n, "unsaved change")}?", "Quill Settings",
                    MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            if (_settings.AnyDirty())
            {
                LoadSettingsFile();
                foreach (var r in _optionRows.Where(r => !r.IsFormatter)) r.Refresh();
                RefreshTables(null);
            }
            if (_session.AnyDirty()) OpenProfile(_profileName);
            if (_snippets.IsDirty) LoadSnippetsFile();
            UpdateChrome();
            UpdateSectionCounts();
            ApplyFilter();
            SchedulePreview(false);
            Status("Back to what is saved.");
        }

        // ---------------------------------------------------------------- export and import

        private static string QuillVersion => Releases.Normalize(UpdateRow.Installed)?.ToString() ?? "";

        /// <summary>Before export or import: save or leave unsaved changes. False: stop.</summary>
        private bool ConfirmUnsaved(string question)
        {
            if (!HasUnsavedChanges) return true;
            var answer = MessageDialog.Show(Window.GetWindow(this), question, "Quill Settings", MessageBoxButton.YesNoCancel);
            if (answer == MessageBoxResult.Cancel) return false;
            return answer != MessageBoxResult.Yes || SaveAll();
        }

        private void OnExport(object sender, RoutedEventArgs e)
        {
            if (!ConfirmUnsaved("Save your changes first? Export takes what is saved.")) return;
            var found = SettingsBundle.Survey(_store);
            string active = _files.ActiveName();
            var choices = new List<ChoiceDialog.Choice>
            {
                new ChoiceDialog.Choice
                {
                    Label = "Settings", Tag = "settings", Enabled = found.HasSettings,
                    Detail = found.HasSettings ? "Every page but My Servers and Formatting." : "Nothing set yet: you use Quill's defaults.",
                },
                new ChoiceDialog.Choice
                {
                    Label = "My Servers", Tag = "servers", Enabled = found.ServerCount + found.RuleCount > 0,
                    Detail = found.ServerCount + found.RuleCount == 0 ? "No servers yet."
                        : ServerSummary(found.ServerCount, found.RuleCount) + ". Leave this out to share without your server names.",
                },
            };
            foreach (var name in found.Profiles)
                choices.Add(new ChoiceDialog.Choice { Label = "Profile " + name + (Same(name, active) ? " (in use)" : ""), Tag = "profile:" + name });
            if (found.HasSnippets)
                choices.Add(new ChoiceDialog.Choice { Label = "Snippets", Tag = "snippets", Detail = Count(found.SnippetCount, "snippet") + "." });
            if (found.Profiles.Count == 0)
                choices.Add(new ChoiceDialog.Choice { Label = "Formatting profiles", Enabled = false, Detail = "You format with Quill's built-in Default profile: nothing to export." });
            string note = found.Unreadable.Count == 0 ? null : "Left out, because they could not be read: " + string.Join("; ", found.Unreadable.Select(Path.GetFileName));

            var picked = ChoiceDialog.Ask(Window.GetWindow(this), "Export settings", "What goes in the file:", choices, note, "Export...");
            if (picked == null) return;
            var tags = picked.Select(c => (string)c.Tag).Where(t => t != null).ToList();

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export Quill settings",
                Filter = "Quill settings (*.json)|*.json",
                FileName = "Quill settings " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                AddExtension = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                var bundle = SettingsBundle.Export(_store, tags.Contains("settings"), tags.Contains("servers"),
                    tags.Where(t => t.StartsWith("profile:")).Select(t => t.Substring(8)), tags.Contains("snippets"), QuillVersion);
                ProfileFiles.WriteText(dialog.FileName, bundle.ToJson());
                Status("Exported " + Describe(picked.Select(c => (string)c.Tag)) + " to " + dialog.FileName + ".");
            }
            catch (Exception ex)
            {
                Status("Could not export: " + ex.Message, error: true);
            }
        }

        private void OnImport(object sender, RoutedEventArgs e)
        {
            var open = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import Quill settings",
                Filter = "Quill settings (*.json)|*.json|All files (*.*)|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (open.ShowDialog(Window.GetWindow(this)) != true) return;
            SettingsBundle bundle;
            try
            {
                bundle = SettingsBundle.Parse(File.ReadAllText(open.FileName));
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageDialog.Show(Window.GetWindow(this), Path.GetFileName(open.FileName) + " cannot be imported. " + ex.Message, "Quill Settings", MessageBoxButton.OK);
                return;
            }

            var mine = SettingsBundle.Survey(_store);
            var choices = new List<ChoiceDialog.Choice>();
            if (bundle.Settings != null)
                choices.Add(new ChoiceDialog.Choice
                {
                    Label = "Settings", Tag = "settings",
                    Detail = "Replace yours on every page but My Servers and Formatting" +
                        (string.IsNullOrWhiteSpace(bundle.ActiveProfile) ? "." : ", and format with " + bundle.ActiveProfile + "."),
                });
            if (bundle.Servers != null)
            {
                int rules = (bundle.Servers["environmentRules"] as Core.Json.JsonArray)?.Items.Count ?? 0;
                choices.Add(new ChoiceDialog.Choice
                {
                    Label = "My Servers", Tag = "servers",
                    Detail = ServerSummary(bundle.ServerCount, rules) + (mine.ServerCount + mine.RuleCount > 0 ? ", in place of yours." : "."),
                });
            }
            foreach (var name in bundle.ProfileNames)
                choices.Add(new ChoiceDialog.Choice
                {
                    Label = "Profile " + name, Tag = "profile:" + name,
                    Detail = _files.Exists(name) ? "Replaces your " + name + " profile." : "A new profile.",
                });
            if (bundle.Snippets != null)
            {
                var (added, replaced) = bundle.SnippetChanges(_store);
                choices.Add(new ChoiceDialog.Choice
                {
                    Label = "Snippets", Tag = "snippets",
                    Detail = (added > 0 ? "Adds " + added : "Adds none") + (replaced > 0 ? ", and replaces " + replaced + " with the same shortcut" : "") + ". Your other snippets stay.",
                });
            }
            if (choices.Count == 0)
            {
                MessageDialog.Show(Window.GetWindow(this), Path.GetFileName(open.FileName) + " holds nothing to import.", "Quill Settings", MessageBoxButton.OK);
                return;
            }

            string from = Path.GetFileName(open.FileName) +
                (bundle.Exported.HasValue ? ", exported " + bundle.Exported.Value.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.CurrentCulture) : "") +
                (string.IsNullOrEmpty(bundle.QuillVersion) ? "" : " from Quill " + bundle.QuillVersion);
            var picked = ChoiceDialog.Ask(Window.GetWindow(this), "Import settings", "From " + from + ". What to take:", choices,
                "First, what you have now is copied to the backups folder in Quill's settings folder.", "Import");
            if (picked == null) return;
            if (!ConfirmUnsaved("Save your changes first? Otherwise the import replaces them.")) return;

            var tags = picked.Select(c => (string)c.Tag).ToList();
            var choice = new SettingsBundle.Choice
            {
                Settings = tags.Contains("settings"),
                Servers = tags.Contains("servers"),
                Snippets = tags.Contains("snippets"),
            };
            foreach (var t in tags.Where(t => t.StartsWith("profile:"))) choice.Profiles.Add(t.Substring(8));

            try
            {
                string backup = SettingsBundle.Backup(_store, DateTime.Now);
                var result = bundle.ImportInto(_store, choice);
                ReloadAll(choice.Settings);
                string moved = choice.Settings || choice.Servers ? MoveOlderSettings() : null;
                string kept = result.ActiveProfileKept == null ? ""
                    : " " + result.ActiveProfileKept + " was not imported, so you still format with " + _files.ActiveName() + ".";
                Status("Imported " + Describe(tags) + "." + kept + (backup == null ? "" : " What you had is in " + backup + ".") + (moved == null ? "" : " " + moved));
            }
            catch (Exception ex)
            {
                ReloadAll(false);
                Status("Could not import: " + ex.Message, error: true);
            }
        }

        private static string ServerSummary(int servers, int rules) =>
            servers > 0 && rules > 0 ? Count(servers, "server") + " and " + Count(rules, "environment rule")
                : servers > 0 ? Count(servers, "server") : Count(rules, "environment rule");

        /// <summary>"settings, My Servers, 2 profiles and the snippets" for a list of choice tags.</summary>
        private static string Describe(IEnumerable<string> tags)
        {
            var list = tags.Where(t => t != null).ToList();
            var parts = new List<string>();
            if (list.Contains("settings")) parts.Add("settings");
            if (list.Contains("servers")) parts.Add("My Servers");
            int profiles = list.Count(t => t.StartsWith("profile:"));
            if (profiles == 1) parts.Add("the " + list.First(t => t.StartsWith("profile:")).Substring(8) + " profile");
            else if (profiles > 1) parts.Add(profiles + " profiles");
            if (list.Contains("snippets")) parts.Add("the snippets");
            return parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts.Last();
        }

        /// <summary>Everything from disk again, unsaved changes dropped (after an import). <paramref name="activeProfile"/>: open the profile in use.</summary>
        private void ReloadAll(bool activeProfile)
        {
            LoadSettingsFile();
            foreach (var r in _optionRows.Where(r => !r.IsFormatter)) r.Refresh();
            RefreshTables(null);
            LoadSnippetsFile();
            string name = activeProfile ? _files.ActiveName() : _profileName;
            LoadProfileList(name);
            OpenProfile(_profileName);
            UpdateChrome();
            UpdateSectionCounts();
            ApplyFilter();
            SchedulePreview(false);
        }

        private void OnMakeActive(object sender, RoutedEventArgs e)
        {
            try
            {
                string text = _files.SetActive(_profileName);
                if (!_brokenSettings) _settings.FileWritten(text);
                LoadProfileList(_profileName);
                Status($"SSMS and VS Code now format with {_profileName}" + (_session.AnyDirty() ? " (as saved: Save to include your changes)." : "."));
            }
            catch (Exception ex)
            {
                Status("Could not change the active profile: " + ex.Message, error: true);
            }
        }

        private void OnMore(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = MoreButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var t in ProfileTemplates.All)
            {
                var item = new MenuItem { Header = "New profile: " + t.Title, ToolTip = t.Description };
                item.Click += (s, a) => NewFromTemplate(t);
                menu.Items.Add(item);
            }
            var match = new MenuItem { Header = "New profile: match my style...", ToolTip = "Paste SQL laid out your way, and Quill finds the settings that lay it out the same." };
            match.Click += (s, a) =>
            {
                Remember();
                ShowPage(MatchPage, null);
            };
            menu.Items.Add(match);
            menu.Items.Add(new Separator());
            var copy = new MenuItem { Header = "Copy to a new profile...", ToolTip = "A new profile with this one's options, unsaved changes included. This one stays as saved." };
            copy.Click += (s, a) => Duplicate();
            menu.Items.Add(copy);
            var rename = new MenuItem { Header = "Rename...", IsEnabled = _files.Exists(_profileName) };
            rename.Click += (s, a) => Rename();
            menu.Items.Add(rename);
            menu.Items.Add(new Separator());
            var open = new MenuItem { Header = "Open the profile file", IsEnabled = _files.Exists(_profileName) };
            open.Click += (s, a) => OpenFile(_files.PathOf(_profileName));
            menu.Items.Add(open);
            var folder = new MenuItem { Header = "Show the profiles folder" };
            folder.Click += (s, a) => ShowInExplorer(_files.PathOf(_profileName));
            menu.Items.Add(folder);
            menu.IsOpen = true;
        }

        private string AskName(string title, string initial, string except = null) =>
            InputDialog.Ask(Window.GetWindow(this), title, "Name", initial, n => _files.ValidateNewName(n, except));

        private string UniqueName(string stem)
        {
            string name = stem;
            for (int i = 2; _files.ValidateNewName(name) != null && i < 100; i++) name = stem + " " + i;
            return name;
        }

        private void NewFromTemplate(ProfileTemplates.Template t)
        {
            if (!ConfirmLeaveProfile()) return;
            var name = AskName("New profile: " + t.Title, UniqueName(t.Title == "Quill default" ? "My profile" : t.Title));
            if (name == null) return;
            try
            {
                _files.Create(name, t.Profile);
                _profileName = null;
                LoadProfileList(name);
                Status($"Created {name} from {t.Title}.");
            }
            catch (Exception ex)
            {
                Status("Could not create the profile: " + ex.Message, error: true);
            }
        }

        private void Duplicate()
        {
            var name = AskName("Copy " + _profileName, UniqueName(_profileName + " copy"));
            if (name == null) return;
            try
            {
                bool hadChanges = _session.AnyDirty();
                _files.CreateFromText(name, _session.HasFile ? _session.BuildSaveText() : null, _session.Profile);
                string from = _profileName;
                _profileName = null;
                LoadProfileList(name);
                Status(hadChanges ? $"Copied to {name}, with your changes. {from} stays as it was saved." : $"Copied {from} to {name}.");
            }
            catch (Exception ex)
            {
                Status("Could not copy the profile: " + ex.Message, error: true);
            }
        }

        private void Rename()
        {
            var name = AskName("Rename " + _profileName, _profileName, except: _profileName);
            if (name == null || name == _profileName) return;
            try
            {
                var carry = _session.DirtyOptions().Select(d => (d, v: _session.Get(d))).ToList();
                bool wasActive = Same(_files.ActiveName(), _profileName);
                _files.Rename(_profileName, name);
                if (wasActive && !_brokenSettings) _settings.FileWritten(ReadShared(_store.SettingsPath));
                _profileName = null;
                LoadProfileList(name);
                foreach (var (d, v) in carry) _session.Set(d, v);
                Status($"Renamed to {name}.");
            }
            catch (Exception ex)
            {
                Status("Could not rename the profile: " + ex.Message, error: true);
            }
        }

        // ---------------------------------------------------------------- match my style

        OptionCatalog IMatchHost.FormatCatalog => _formatCatalog;

        IReadOnlyList<string> IMatchHost.ProfileNames() => _files.List();

        string IMatchHost.OpenProfileName => _profileName;

        FormatProfile IMatchHost.ProfileFor(string name)
        {
            if (Same(name, _profileName)) return _session.Profile;
            try
            {
                return new ProfileSession(name, _files.ReadText(name), _formatCatalog).Profile;
            }
            catch (Exception ex)
            {
                Status($"{name} could not be read ({ex.Message}). Start from another profile.", error: true);
                return null;
            }
        }

        QuillSettings IMatchHost.CurrentSettings() => PreviewSettings();

        void IMatchHost.ShowStatus(string text, bool error) => Status(text, error);

        void IMatchHost.SaveAsNewProfile(FormatProfile learned, string sql)
        {
            if (!ConfirmLeaveProfile()) return;
            bool use = true;
            var name = InputDialog.Ask(Window.GetWindow(this), "New profile from your SQL", "Name", UniqueName("My style"), n => _files.ValidateNewName(n),
                "Format with it in SSMS and VS Code", ref use);
            if (name == null) return;
            try
            {
                _files.Create(name, learned);
                if (use)
                {
                    string text = _files.SetActive(name);
                    if (!_brokenSettings) _settings.FileWritten(text);
                }
                _profileName = null;
                LoadProfileList(name);
                ShowMatchedSql(sql);
                Status(use ? $"Created {name} from your SQL. SSMS and VS Code format with it now."
                    : $"Created {name} from your SQL. To format with it, click Use {name} at the top.");
            }
            catch (Exception ex)
            {
                Status("Could not create the profile: " + ex.Message, error: true);
            }
        }

        void IMatchHost.UpdateProfile(string name, FormatProfile learned, string sql)
        {
            if (!Same(name, _profileName))
            {
                if (!ConfirmLeaveProfile()) return;
                LoadProfileList(name);
                if (!Same(name, _profileName)) return;
            }
            int n = 0;
            foreach (var d in _formatCatalog.Options)
            {
                var v = d.GetValue(learned);
                if (d.SameValue(v, _session.Get(d))) continue;
                _session.Set(d, d.CloneValue(v));
                n++;
            }
            ShowMatchedSql(sql);
            Status(n == 0 ? $"{name} has these settings already." : $"Changed {n} setting{(n == 1 ? "" : "s")} in {name}. Save to keep them, or Revert to undo.");
        }

        /// <summary>The formatter page, previewing the SQL the settings were found from.</summary>
        private void ShowMatchedSql(string sql)
        {
            _userSql = sql;
            FollowBox.IsChecked = false;
            SelectSample(null);
            ShowFormatted.IsChecked = true;
            ShowPage(FormatterPage, null);
            SchedulePreview(false);
        }

        private void OnShowInFolder(object sender, RoutedEventArgs e) => ShowInExplorer(FileLink.Tag as string ?? _store.SettingsPath);

        private void ShowInExplorer(string path)
        {
            try
            {
                if (File.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"")?.Dispose();
                else
                {
                    var dir = Path.GetDirectoryName(path);
                    Directory.CreateDirectory(dir);
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"")?.Dispose();
                }
            }
            catch (Exception ex)
            {
                Status(ex.Message, error: true);
            }
        }

        private void OpenFile(string path)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                Status(ex.Message, error: true);
            }
        }

        // ---------------------------------------------------------------- files changed on disk

        private void WatchFiles()
        {
            try
            {
                Directory.CreateDirectory(_store.Directory);
                _watcher = new FileSystemWatcher(_store.Directory, "*.json")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                FileSystemEventHandler changed = (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _filesTimer.Stop();
                    _filesTimer.Start();
                }));
                _watcher.Changed += changed;
                _watcher.Created += changed;
                _watcher.Deleted += changed;
                _watcher.Renamed += (s, e) => changed(s, e);
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception)
            {
                // Without watching, changes made elsewhere show after reopening.
            }
        }

        /// <summary>A file changed on disk: reload what has no unsaved changes; say so for the rest (Save merges into the new file).</summary>
        private void OnFilesChanged()
        {
            var notes = new List<string>();
            try
            {
                var disk = ReadShared(_store.SettingsPath);
                if (disk != _settings.FileText && !_brokenSettings)
                {
                    if (!_settings.AnyDirty())
                    {
                        LoadSettingsFile();
                        foreach (var r in _optionRows.Where(r => !r.IsFormatter)) r.Refresh();
                        RefreshTables(null);
                    }
                    else notes.Add("settings.json");
                }
            }
            catch (Exception)
            {
                // Half written: the next change event reads it again.
            }

            LoadProfileList(_profileName);
            try
            {
                var disk = _files.ReadText(_profileName);
                if (disk != _session.FileText && !(disk == null && !_session.HasFile) && !_brokenProfile)
                {
                    if (!_session.AnyDirty()) OpenProfile(_profileName);
                    else notes.Add(Path.GetFileName(_files.PathOf(_profileName)));
                }
            }
            catch (Exception)
            {
                // As above.
            }

            try
            {
                var disk = ReadShared(_store.SnippetsPath);
                if (disk != _snippets.FileText && !_brokenSnippets)
                {
                    if (!_snippets.IsDirty) LoadSnippetsFile();
                    else notes.Add("snippets.json");
                }
            }
            catch (Exception)
            {
                // As above.
            }

            if (notes.Count > 0)
                Status(string.Join(" and ", notes) + " changed on disk. Saving writes only your changes into it.", error: true);
            UpdateChrome();
            UpdateSectionCounts();
            SchedulePreview(false);
        }

        internal void StopWatching()
        {
            _watcher?.Dispose();
            _watcher = null;
        }

        // ---------------------------------------------------------------- pages and the options list

        /// <summary>
        /// Opens a page, and scrolls to a formatter section on it (<paramref name="scrollTo"/>, highlighted in the
        /// list) or to a row (<paramref name="reveal"/>, a heading or an option, which is selected).
        /// </summary>
        private void ShowPage(string page, HeaderRow scrollTo, Row reveal = null)
        {
            if (_searching)
            {
                _searching = false;
                SearchBox.Text = "";
            }
            _page = page;
            var pageItem = NavItemFor(page);
            var anchor = scrollTo != null ? _nav.FirstOrDefault(n => n.Header == scrollTo) : null;
            var item = anchor ?? pageItem;
            if (item?.Parent != null) SetExpanded(item.Parent, true); // its entry is listed under Formatting or its group
            UpdateNavVisibility();
            if (page == MatchPage) MatchPane.Refresh();
            _syncingNav = true;
            SectionList.SelectedItem = item;
            _syncingNav = false;
            if (item != null) Dispatcher.BeginInvoke(new Action(() => SectionList.ScrollIntoView(item)), DispatcherPriority.Loaded);
            ApplyFilter();
            UpdateChrome();
            if (reveal is OptionRow option) SelectRow(option);
            var target = reveal ?? scrollTo;
            if (target != null) Dispatcher.BeginInvoke(new Action(() => ScrollTo(target, reveal is OptionRow)), DispatcherPriority.Loaded);
            else OptionsScroll.ScrollToTop();
        }

        /// <summary>Scrolls a row to the top; an option a little lower, so the heading above it shows too.</summary>
        private void ScrollTo(Row row, bool belowItsHeading = false)
        {
            var c = OptionsList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;
            if (c == null || !row.IsVisible) return;
            var p = c.TransformToAncestor(OptionsList).Transform(new Point(0, 0));
            _suppressSpy = true;
            OptionsScroll.ScrollToVerticalOffset(Math.Max(0, belowItsHeading ? p.Y - 70 : p.Y + 10));
        }

        /// <summary>The formatter section heading a row is under, when the list has an entry for it.</summary>
        private HeaderRow AnchorOf(Row row)
        {
            for (int i = _rows.IndexOf(row); i >= 0; i--)
            {
                if (_rows[i].Page != row.Page) break;
                if (_rows[i] is HeaderRow h && !h.IsPageTitle && _nav.Any(n => IsAnchor(n) && n.Header == h)) return h;
            }
            return null;
        }

        // ---------------------------------------------------------------- back and forward

        private Place Here() => new Place { Search = _searching ? SearchBox.Text : null, Page = _page, Offset = OptionsScroll.VerticalOffset, Selected = _selected };

        /// <summary>Remembers a place (by default where the window is) before going somewhere else; Forward is forgotten.</summary>
        private void Remember(Place place = null)
        {
            if (_restoring) return;
            _back.Push(place ?? Here());
            _forward.Clear();
            UpdateHistoryButtons();
        }

        private void UpdateHistoryButtons()
        {
            BackButton.IsEnabled = _back.Count > 0;
            ForwardButton.IsEnabled = _forward.Count > 0;
        }

        private void OnBack(object sender, RoutedEventArgs e) => GoBack();

        private void OnForward(object sender, RoutedEventArgs e) => GoForward();

        private void GoBack()
        {
            if (_back.Count == 0) return;
            var to = _back.Pop();
            _forward.Push(Here());
            Restore(to);
        }

        private void GoForward()
        {
            if (_forward.Count == 0) return;
            var to = _forward.Pop();
            _back.Push(Here());
            Restore(to);
        }

        private void Restore(Place place)
        {
            _restoring = true;
            try
            {
                if (place.Search != null) SearchBox.Text = place.Search; // OnSearch shows the results
                else ShowPage(place.Page, null);
                if (place.Selected != null && _optionRows.Contains(place.Selected)) SelectRow(place.Selected);
            }
            finally
            {
                _restoring = false;
            }
            UpdateHistoryButtons();
            double offset = place.Offset;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _suppressSpy = place.Search != null;
                OptionsScroll.ScrollToVerticalOffset(offset);
            }), DispatcherPriority.Loaded);
        }

        private void OnMouseNav(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.XButton1) GoBack();
            else if (e.ChangedButton == MouseButton.XButton2) GoForward();
            else return;
            e.Handled = true;
        }

        private void OnCheckUpdates(object sender, RoutedEventArgs e) => _updateRow?.Check();

        private void OnUpdatePrimary(object sender, RoutedEventArgs e) => _updateRow?.Primary();

        private void OnUpdateSecondary(object sender, RoutedEventArgs e) => _updateRow?.Secondary();

        private void OnReleasePage(object sender, RoutedEventArgs e) => _updateRow?.OpenReleasePage();

        /// <summary>A setting's name or a heading among search results: go to it on its page (Back comes back).</summary>
        private void OnResultClicked(object sender, MouseButtonEventArgs e)
        {
            if (!_searching || !((sender as FrameworkElement)?.DataContext is Row row)) return;
            e.Handled = true;
            Remember();
            if (row is HeaderRow h && h.IsPageTitle) ShowPage(h.Page, null);
            else ShowPage(row.Page, AnchorOf(row), row);
        }

        /// <summary>Pages listed under Formatting in the list: its sections show while one is open.</summary>
        private static bool UnderFormatting(string page) => page == FormatterPage || page == MatchPage;

        /// <summary>A formatter section's entry: it scrolls the formatter page rather than opening a page.</summary>
        private static bool IsAnchor(SectionItem n) => n.IsSub && n.Page == FormatterPage && n.Header != null;

        /// <summary>The list entry that opens a page (not a group's entry, which opens its first page too).</summary>
        private SectionItem NavItemFor(string page) => _nav.FirstOrDefault(n => n.Page == page && !n.IsGroup && !IsAnchor(n));

        /// <summary>The page's entry, or the entry it is folded under.</summary>
        private SectionItem ListedItemFor(string page)
        {
            var item = NavItemFor(page);
            return item?.Parent != null && !item.Parent.Expanded ? item.Parent : item;
        }

        /// <summary>Entries under Formatting or a group show while it is unfolded (any number of them), except while searching.</summary>
        private void UpdateNavVisibility()
        {
            foreach (var n in _nav)
            {
                n.Shown = !n.IsSub || (!_searching && n.Parent != null && n.Parent.Expanded);
                if (n.HasChildren) n.ChildrenShown = !_searching && n.Expanded;
            }
        }

        /// <summary>Folds or unfolds Formatting or a group, remembered for the next time the window opens.</summary>
        private static void SetExpanded(SectionItem item, bool expanded)
        {
            item.Expanded = expanded;
            NavState.SetExpanded(item.Label, expanded);
        }

        /// <summary>Which parts show: the formatter's (profile bar, preview), the options, or a page of its own (snippets, match my style).</summary>
        private void UpdateLayout(bool formatterVisible)
        {
            bool snippets = !_searching && _page == SnippetsPage;
            bool match = !_searching && _page == MatchPage;
            SnippetsPane.Visibility = snippets ? Visibility.Visible : Visibility.Collapsed;
            MatchPane.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            OptionsPane.Visibility = snippets || match ? Visibility.Collapsed : Visibility.Visible;
            bool formatter = !snippets && !match && formatterVisible;
            ProfileBar.Visibility = formatter || match ? Visibility.Visible : Visibility.Collapsed;
            if (formatter == _formatterShown && PreviewPane.Visibility == (formatter ? Visibility.Visible : Visibility.Collapsed)) return;
            if (!formatter && _formatterShown) _optionsWidth = OptionsColumn.Width;
            _formatterShown = formatter;
            PreviewPane.Visibility = formatter && !snippets ? Visibility.Visible : Visibility.Collapsed;
            PreviewSplitter.Visibility = PreviewPane.Visibility;
            OptionsColumn.Width = formatter ? _optionsWidth : new GridLength(1, GridUnitType.Star);
            // Without the preview the options get the room, but lines past ~1000 px are hard to follow.
            OptionsList.MaxWidth = formatter ? double.PositiveInfinity : 1000;
            OptionsList.HorizontalAlignment = formatter ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            PreviewSplitColumn.Width = new GridLength(formatter ? 5 : 0);
            PreviewColumn.Width = formatter ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            if (!formatter) PreviewColumn.Width = new GridLength(0);
        }

        private void OnRowPressed(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is OptionRow row) SelectRow(row);
        }

        private void OnRowFocused(object sender, KeyboardFocusChangedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is OptionRow row) SelectRow(row);
        }

        private void SelectRow(OptionRow row)
        {
            if (_selected == row) return;
            if (_selected != null) _selected.IsSelected = false;
            _selected = row;
            if (row == null) return;
            row.IsSelected = true;
            if (!row.IsFormatter) return;
            _revealImpact = true;
            if (FollowBox.IsChecked == true) PickSampleFor(row.Def);
            else SchedulePreview(false);
        }

        private OptionDef SelectedFormatterOption => _selected != null && _selected.IsFormatter ? _selected.Def : null;

        private void OnReset(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is OptionRow row)
            {
                SelectRow(row);
                row.Session.ResetToDefault(row.Def);
            }
        }

        private void OnUseBuiltIn(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is OptionRow row && row.BuiltInText != null) row.TextValue = row.BuiltInText;
        }

        private void OnStep(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is OptionRow row && int.TryParse((sender as FrameworkElement).Tag as string, out int d))
            {
                SelectRow(row);
                row.Step(d);
            }
        }

        private void OnNumberKey(object sender, KeyEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is OptionRow row)) return;
            int d = e.Key == Key.Up ? 1 : e.Key == Key.Down ? -1 : e.Key == Key.PageUp ? 10 : e.Key == Key.PageDown ? -10 : 0;
            if (d == 0) return;
            row.Step(d);
            e.Handled = true;
        }

        private void OnSearch(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearSearch.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            bool searching = SearchBox.Text.Trim().Length > 0;
            if (searching != _searching)
            {
                // Into the results, or out of them all at once (Esc, the X): Back returns. Deleting the last
                // letter of a search is not a place worth going back to.
                if (searching) Remember(new Place { Page = _page, Offset = OptionsScroll.VerticalOffset, Selected = _selected });
                else if (_lastSearch.Trim().Length > 1) Remember(new Place { Search = _lastSearch, Page = _page, Offset = OptionsScroll.VerticalOffset });
                if (searching && !_restoring) Status("Click a setting's name to go to it. Back (Alt+Left) returns to these results.");
                _searching = searching;
                _syncingNav = true;
                SectionList.SelectedItem = searching ? null : ListedItemFor(_page);
                _syncingNav = false;
                UpdateNavVisibility();
            }
            _lastSearch = SearchBox.Text;
            ApplyFilter();
            OptionsScroll.ScrollToTop();
        }

        private void OnSearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
            {
                SearchBox.Clear();
                e.Handled = true;
            }
        }

        private void OnClearSearch(object sender, RoutedEventArgs e)
        {
            SearchBox.Clear();
            SearchBox.Focus();
        }

        private void OnFilterToggled(object sender, RoutedEventArgs e) => ApplyFilter();

        private static int Level(HeaderRow h) => h.IsPageTitle ? 0 : h.IsSection ? 1 : 2;

        private void ApplyFilter()
        {
            if (_session == null || _settings == null) return;
            var terms = SearchBox.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool changedOnly = ChangedOnly.IsChecked == true;
            foreach (var row in _rows) row.InResults = _searching;
            int shown = 0;
            foreach (var r in _optionRows)
            {
                bool onPage = _searching || r.Page == _page;
                // Older settings are kept only to be read: MoveOlderSettings puts them where they belong as the window opens.
                r.IsVisible = onPage && !Retired.Contains(r.Def.Path) && terms.All(t => r.SearchText.Contains(t)) && (!changedOnly || r.IsCustomized);
                if (r.IsVisible) shown++;
            }
            Arrange(terms);
            int snippetMatches = _searching && !changedOnly
                ? _snippets.Snippets.Count(s => terms.All(t => (s.Shortcut + " " + s.Description + " " + s.Body).ToLowerInvariant().Contains(t)))
                : 0;
            _snippetLink.IsVisible = snippetMatches > 0;
            if (_updateRow != null) _updateRow.IsVisible = !_searching && _page == UpdatesPage;
            _matchLink.IsVisible = !_searching && !changedOnly && _page == FormatterPage;
            _snippetLink.Text = snippetMatches == 1 ? "1 snippet matches." : snippetMatches + " snippets match.";
            if (snippetMatches > 0) shown++;

            // A heading shows when anything under it does, up to the next heading of its level or above.
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!(_rows[i] is HeaderRow h)) continue;
                bool any = false;
                if (!h.IsPageTitle || _searching)
                {
                    for (int j = i + 1; j < _rows.Count; j++)
                    {
                        if (_rows[j] is HeaderRow next && Level(next) <= Level(h)) break;
                        if (_rows[j] is LinkRow || _rows[j].Page != h.Page) break;
                        if (_rows[j] is OptionRow o && o.IsVisible)
                        {
                            any = true;
                            break;
                        }
                    }
                }
                h.IsVisible = any;
            }
            NoMatches.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoMatches.Text = _searching ? "Nothing matches." : "Everything here is at Quill's default.";
            UpdateLayout(_searching ? _optionRows.Any(r => r.IsFormatter && r.IsVisible) : _page == FormatterPage);
        }

        /// <summary>
        /// While searching, the pages whose settings match best come first, so a setting named just what was typed
        /// is at the top; each page keeps its own order, under its headings. Outside a search, the order as built.
        /// Rows are moved, not rebuilt, so their controls stay.
        /// </summary>
        private void Arrange(string[] terms)
        {
            var order = _builtOrder;
            if (_searching && terms.Length > 0)
            {
                string phrase = string.Join(" ", terms);
                var pages = new List<List<Row>>();
                foreach (var row in _builtOrder)
                {
                    if (pages.Count == 0 || pages[pages.Count - 1][0].Page != row.Page) pages.Add(new List<Row>());
                    pages[pages.Count - 1].Add(row);
                }
                order = pages
                    .Select((rows, i) => new
                    {
                        Rows = rows,
                        Index = i,
                        Score = rows.OfType<OptionRow>().Where(r => r.IsVisible).Select(r => SearchScore(r, phrase, terms)).DefaultIfEmpty(-1).Max(),
                    })
                    .OrderByDescending(p => p.Score).ThenBy(p => p.Index)
                    .SelectMany(p => p.Rows)
                    .ToList();
            }
            for (int i = 0; i < order.Count && i < _rows.Count; i++)
            {
                if (!ReferenceEquals(_rows[i], order[i])) _rows.Move(_rows.IndexOf(order[i]), i);
            }
        }

        /// <summary>
        /// How well a setting matches a search: first its name being what was typed, starting with it, or having it
        /// as words; then how many of the words typed are whole words in its name or description ("tab" in "tab
        /// title", not in "table"); then how many are in its name.
        /// </summary>
        private static int SearchScore(OptionRow row, string phrase, string[] terms)
        {
            string label = row.SearchLabel, description = row.SearchDescription;
            int name = label == phrase ? 3 : label.StartsWith(phrase, StringComparison.Ordinal) ? 2 : IsWord(label, phrase, prefix: true) ? 1 : 0;
            int words = terms.Count(t => IsWord(label, t) || IsWord(description, t));
            int inName = terms.Count(t => label.Contains(t));
            return name * 10000 + words * 100 + inName;
        }

        /// <summary><paramref name="word"/> in <paramref name="text"/> with no letter or digit just before it, nor (unless <paramref name="prefix"/>) just after.</summary>
        private static bool IsWord(string text, string word, bool prefix = false)
        {
            if (word.Length == 0) return false;
            for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                int end = at + word.Length;
                if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (prefix || end == text.Length || !char.IsLetterOrDigit(text[end]))) return true;
            }
            return false;
        }

        private void OnLinkRow(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is LinkRow link)) return;
            string search = SearchBox.Text.Trim();
            Remember();
            ShowPage(link.Page, null);
            if (link.Page == SnippetsPage) SnippetsPane.Filter(search);
        }

        private void OnSectionPicked(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingNav || !(SectionList.SelectedItem is SectionItem item)) return;
            if (_searching || item.Page != _page || IsAnchor(item)) Remember();
            ShowPage(item.Page, IsAnchor(item) ? item.Header : null);
        }

        private void OnOptionsScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange == 0 && e.ExtentHeightChange == 0) return;
            if (_suppressSpy)
            {
                _suppressSpy = false;
                return;
            }
            if (_searching || _page != FormatterPage) return;
            SectionItem current = null;
            foreach (var s in _nav.Where(n => IsAnchor(n) && _formatterNav.Expanded))
            {
                var c = OptionsList.ItemContainerGenerator.ContainerFromItem(s.Header) as FrameworkElement;
                if (c == null || !s.Header.IsVisible) continue;
                var p = c.TransformToAncestor(OptionsList).Transform(new Point(0, 0));
                if (p.Y <= OptionsScroll.VerticalOffset + 40) current = s;
                else break;
            }
            current = current ?? _nav.First(n => n.Page == FormatterPage && !n.IsSub);
            if (SectionList.SelectedItem == current) return;
            _syncingNav = true;
            SectionList.SelectedItem = current;
            SectionList.ScrollIntoView(current);
            _syncingNav = false;
        }

        /// <summary>
        /// The arrow on Formatting or a group: folds or unfolds its entries, leaving the others as they are. The page
        /// stays; when its entry folds away, the entry it is under is highlighted instead.
        /// </summary>
        private void OnNavChevron(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!((sender as FrameworkElement)?.DataContext is SectionItem item) || !item.HasChildren) return;
            if (_searching)
            {
                // The list shows no entries under anything while searching: the arrow opens it instead.
                SetExpanded(item, true);
                SectionList.SelectedItem = item;
                return;
            }
            SetExpanded(item, !item.Expanded);
            UpdateNavVisibility();
            // The open page's entry folded away (its parent is highlighted) or came back.
            var listed = ListedItemFor(_page);
            if (SectionList.SelectedItem is SectionItem selected && selected != listed && (selected == item || selected.Parent == item))
            {
                _syncingNav = true;
                SectionList.SelectedItem = listed;
                _syncingNav = false;
            }
        }

        private void OnKeys(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool alt = Keyboard.Modifiers == ModifierKeys.Alt;
            if (key == Key.BrowserBack || (alt && key == Key.Left))
            {
                GoBack();
                e.Handled = true;
                return;
            }
            if (key == Key.BrowserForward || (alt && key == Key.Right))
            {
                GoForward();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.F)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.S)
            {
                if (SaveButton.IsEnabled) SaveAll();
                e.Handled = true;
            }
        }

        // ---------------------------------------------------------------- tables (ITablePolicy)

        private static bool IsNotSpecified(object row) => row is EnvironmentDefinition env && env.Name == EnvironmentDefinition.NotSpecified;

        IEnumerable<string> ITablePolicy.Suggestions(OptionDef table, ColumnDef column)
        {
            if (column.Property.DeclaringType == typeof(EnvironmentRule) && column.Property.Name == nameof(EnvironmentRule.Environment))
                return _settings.Settings.Environments.Select(x => x.Name).Where(n => !string.IsNullOrWhiteSpace(n));
            // A My Servers row: none (blank, another row decides), an environment, or (Not specified) last, for
            // databases a wider row would otherwise give one.
            if (column.Property.DeclaringType == typeof(ServerEntry) && column.Property.Name == nameof(ServerEntry.Environment))
                return new[] { "" }.Concat(_settings.Settings.Environments.Select(x => x.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n) && n != EnvironmentDefinition.NotSpecified))
                    .Concat(new[] { EnvironmentDefinition.NotSpecified });
            return null;
        }

        string ITablePolicy.SuggestionColor(OptionDef table, ColumnDef column, string value)
        {
            bool environment = column.Property.Name == nameof(EnvironmentRule.Environment)
                && (column.Property.DeclaringType == typeof(EnvironmentRule) || column.Property.DeclaringType == typeof(ServerEntry));
            if (!environment || string.IsNullOrEmpty(value)) return null;
            return _settings.Settings.Environments.FirstOrDefault(x => x.Name == value)?.Color;
        }

        /// <summary>My Servers as cards: the friendly name (or the server), where, the environment's color, what it does.</summary>
        CardFace ITablePolicy.Card(OptionDef table, object row)
        {
            if (table.ElementType == typeof(EnvironmentDefinition)) return EnvironmentCard(row as EnvironmentDefinition);
            if (table.ElementType != typeof(ServerEntry)) return null;
            if (!(row is ServerEntry s)) return new CardFace { Title = "Add a server" };
            string server = (s.Server ?? "").Trim(), database = (s.Database ?? "").Trim(), name = (s.Name ?? "").Trim();
            string environment = (s.Environment ?? "").Trim(), only = (s.EnvironmentDatabases ?? "").Trim();
            var does = new List<string>();
            if (s.ConnectAtStartup) does.Add("At startup");
            if (s.OpenQuery) does.Add("New query");
            if (s.SelectDatabase) does.Add("Select in tree");
            if (!s.Menu) does.Add("Not in menu");
            // A row that only gives an environment (a wildcard, or one database of a server): which databases.
            bool environmentOnly = does.Count == 1 && !s.Menu && environment.Length > 0;
            if (environmentOnly) does[0] = "Sets the environment only";
            string where = environmentOnly && database.Length == 0 ? only : database;
            // The environment first: what the server's windows look like comes from it (Environments).
            if (environment.Length > 0) does.Insert(0, environment + (only.Length > 0 && !environmentOnly ? " (" + only + ")" : ""));
            return new CardFace
            {
                Title = ServerTitle(s),
                Detail = name.Length > 0 ? string.Join(" \u00B7 ", new[] { server, where }.Where(x => x.Length > 0)) : where,
                Color = environment.Length == 0 ? null : _settings.Settings.Environments.FirstOrDefault(x => x.Name == environment)?.Color,
                ColorTip = environment.Length == 0 ? "No environment" : environment + (only.Length > 0 ? " (" + only + ")" : ""),
                Summary = string.Join(" \u00B7 ", does),
            };
        }

        /// <summary>
        /// The environment a My Servers row is in: the one it gives, else (a server without a wildcard) the one its
        /// connections get from the other rows, as SSMS works it out.
        /// </summary>
        private string EnvironmentOf(ServerEntry s)
        {
            string own = (s.Environment ?? "").Trim();
            if (own.Length > 0) return own;
            string server = (s.Server ?? "").Trim();
            if (server.IndexOfAny(new[] { '*', '?' }) >= 0) return EnvironmentDefinition.NotSpecified;
            try
            {
                return EnvironmentResolver.Resolve(_settings.Settings, KnownServers.RegisteredServerOf(server) ?? server, (s.Database ?? "").Trim())?.Name
                    ?? EnvironmentDefinition.NotSpecified;
            }
            catch
            {
                return EnvironmentDefinition.NotSpecified;
            }
        }

        private static string ServerTitle(ServerEntry s)
        {
            string server = (s.Server ?? "").Trim(), name = (s.Name ?? "").Trim();
            return name.Length > 0 ? name : server == "*" ? "Any server" : server.Length > 0 ? server : "New server";
        }

        /// <summary>
        /// An environment's card: its color and name, the My Servers rows in it (so both pages show how they meet),
        /// then its badge and warnings.
        /// </summary>
        private CardFace EnvironmentCard(EnvironmentDefinition env)
        {
            if (env == null) return new CardFace { Title = "Add an environment" };
            string name = (env.Name ?? "").Trim();
            bool none = name == EnvironmentDefinition.NotSpecified;
            var servers = (_settings.Settings.Servers ?? new List<ServerEntry>())
                .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Server) && string.Equals(EnvironmentOf(s), name, StringComparison.OrdinalIgnoreCase))
                .Select(s => ServerTitle(s) + (string.IsNullOrWhiteSpace(s.EnvironmentDatabases) ? "" : " (" + s.EnvironmentDatabases.Trim() + ")"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            string detail = servers.Count > 0 ? string.Join(", ", servers)
                : none ? "Servers without an environment" : "No servers yet: pick it in My Servers";
            int warnings = new[] { env.WarnOnDelete, env.WarnOnUpdate, env.WarnOnDrop, env.WarnOnTruncate }.Count(w => w);
            var summary = new List<string>();
            if (!string.IsNullOrWhiteSpace(env.Badge)) summary.Add("Badge " + env.Badge.Trim());
            summary.Add(warnings == 4 ? "Warns" : warnings == 0 ? "No warnings" : warnings + " warnings");
            return new CardFace
            {
                Title = name.Length > 0 ? name : "New environment",
                Detail = detail,
                Color = string.IsNullOrWhiteSpace(env.Color) ? null : env.Color,
                ColorTip = string.IsNullOrWhiteSpace(env.Color) ? "No color" : env.Color,
                Summary = string.Join(" \u00B7 ", summary),
            };
        }

        string ITablePolicy.Placeholder(OptionDef table, ColumnDef column)
        {
            if (column.Property.DeclaringType == typeof(ServerEntry))
            {
                switch (column.Property.Name)
                {
                    case nameof(ServerEntry.Name): return "optional";
                    case nameof(ServerEntry.Server): return "registered name or server";
                    case nameof(ServerEntry.Database): return "default database";
                    case nameof(ServerEntry.Environment): return "None";
                    case nameof(ServerEntry.EnvironmentDatabases): return "Any";
                    default: return null;
                }
            }
            // An environment rule's blank server or database matches any (EnvironmentMatch.IsWildcard).
            if (column.Property.DeclaringType != typeof(EnvironmentRule)) return null;
            switch (column.Property.Name)
            {
                case nameof(EnvironmentRule.Server): return "any server";
                case nameof(EnvironmentRule.Database): return "any database";
                default: return null;
            }
        }

        Func<IReadOnlyList<Suggestion>> ITablePolicy.Autocomplete(OptionDef table, object row, ColumnDef column)
        {
            // Any table's Server and Database columns (environment rules, My Servers): registered and connected
            // servers, SSMS's Connect history, and what other rows name. Databases follow the row's server.
            if (column.Property.PropertyType != typeof(string)) return null;
            switch (column.Property.Name)
            {
                case "Server":
                    return () => KnownServers.Servers(_settings?.Settings, row);
                case "Database":
                    var server = row.GetType().GetProperty("Server");
                    if (server == null || server.PropertyType != typeof(string)) return null;
                    return () => KnownServers.Databases(_settings?.Settings, row, server.GetValue(row) as string);
                default:
                    return null;
            }
        }

        // (Not specified) keeps its name, and has no badge: a tab without an environment shows the Tab badge setting's.
        bool ITablePolicy.CanEdit(OptionDef table, object row, ColumnDef column) =>
            !(IsNotSpecified(row) && column.Property.Name == nameof(EnvironmentDefinition.Name));

        bool ITablePolicy.CanRemove(OptionDef table, object row) => !IsNotSpecified(row);

        object ITablePolicy.NewRow(OptionDef table)
        {
            var row = Activator.CreateInstance(table.ElementType);
            if (row is EnvironmentRule rule)
            {
                // Blank (any) rather than "*", so the server and database lists open as soon as the box has focus.
                rule.Server = "";
                rule.Database = "";
                rule.Environment = _settings.Settings.Environments.FirstOrDefault()?.Name ?? "";
            }
            if (row is EnvironmentDefinition env) env.Name = "New environment";
            return row;
        }

        void ITablePolicy.CellChanged(OptionDef table, object row, ColumnDef column, object oldValue, object newValue)
        {
            // Renaming an environment renames it in the rules and the My Servers rows that name it.
            if (row is EnvironmentDefinition && column.Property.Name == nameof(EnvironmentDefinition.Name) && oldValue is string from && newValue is string to)
            {
                var rules = _settings.Settings.EnvironmentRules.Where(r => r.Environment == from).ToList();
                foreach (var r in rules) r.Environment = to;
                if (rules.Count > 0)
                {
                    var rulesDef = _settingsCatalog.Find("environmentRules");
                    if (rulesDef != null) _settings.Touch(rulesDef);
                }
                var servers = (_settings.Settings.Servers ?? new List<ServerEntry>()).Where(r => r != null && r.Environment == from).ToList();
                foreach (var r in servers) r.Environment = to;
                if (servers.Count > 0)
                {
                    var serversDef = _settingsCatalog.Find("servers");
                    if (serversDef != null) _settings.Touch(serversDef);
                }
            }
        }

        /// <summary>
        /// Tables that show values from another one rebuild when it changes: My Servers shows each environment's
        /// color and name, and Environments the servers in each one.
        /// </summary>
        private void RefreshTables(OptionDef changed)
        {
            string[] others = changed == null ? new[] { "environmentRules", "servers", "environments" }
                : changed.Path == "environments" ? new[] { "environmentRules", "servers" }
                : changed.Path == "servers" ? new[] { "environments" }
                : new string[0];
            foreach (string path in others)
            {
                var table = _settingsCatalog.Find(path);
                if (table != null && _byDef.TryGetValue(table, out var row)) row.RefreshTable();
            }
        }

        /// <summary>
        /// Settings of older files that are kept only to be read, never shown (<see cref="MoveOlderSettings"/>
        /// moves them where they belong now).
        /// </summary>
        private static readonly HashSet<string> Retired = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "environmentRules", "caption.tabBadge" };

        /// <summary>
        /// As the window opens (and after an import): what an older settings file has where it no longer belongs
        /// moves there, and is saved right away, after a backup. The environment rules become rows of My Servers
        /// (EnvironmentResolver.MoveRules), and the tab badge each environment's badge (MoveTabBadge). The move is
        /// Quill's, not a change to save or revert, and every query window looks as it did; until then SSMS and VS
        /// Code read those settings where they were. Returns what to say about it, or null when nothing moved.
        /// </summary>
        private string MoveOlderSettings()
        {
            if (_brokenSettings) return null;
            var paths = new List<string>();
            var what = new List<string>();
            int rules = EnvironmentResolver.MoveRules(_settings.Settings, KnownServers.RegisteredServerOf);
            if (rules > 0)
            {
                paths.AddRange(new[] { "environmentRules", "servers" });
                what.Add(rules == 1 ? "your environment rule into My Servers" : $"your {rules} environment rules into My Servers");
            }
            if (EnvironmentResolver.MoveTabBadge(_settings.Settings))
            {
                paths.AddRange(new[] { "caption.tabBadge", "environments" });
                what.Add("the tab badge into each environment's Badge");
            }
            if (paths.Count == 0) return null;
            foreach (string path in paths)
            {
                var def = _settingsCatalog.Find(path);
                if (def == null) continue;
                _settings.Touch(def);
                if (_byDef.TryGetValue(def, out var row))
                {
                    if (def.Kind == OptionKind.Table) row.RefreshTable();
                    else row.Refresh();
                }
            }
            string moved = string.Join(" and ", what);
            string backup;
            try
            {
                backup = SettingsBundle.Backup(_store, DateTime.Now, "Before moving older settings");
            }
            catch (Exception ex)
            {
                return "Moved " + moved + ", not saved yet: no backup could be made (" + ex.Message + "). Save keeps the move.";
            }
            if (!SaveSettings(out _))
                return "Moved " + moved + ", but settings.json could not be saved. Save keeps the move.";
            UpdateChrome();
            return "Moved and saved: " + moved + ". Nothing changes in SSMS" + (backup == null ? "." : ", and the old file is in backups.");
        }

        // ---------------------------------------------------------------- preview

        private SampleItem CurrentSample => SampleBox.SelectedItem as SampleItem ?? _sampleItems[0];
        private string CurrentSql => CurrentSample.IsUser ? _userSql : CurrentSample.Sample.Sql;
        private string CurrentKey => CurrentSample.IsUser ? "user" : CurrentSample.Sample.Id;

        private void SelectSample(Sample sample)
        {
            _pickingSample = true;
            SampleBox.SelectedItem = _sampleItems.First(i => i.Sample == sample);
            _pickingSample = false;
            ShowSourceText();
        }

        private void ShowSourceText()
        {
            _settingSource = true;
            _source.IsReadOnly = !CurrentSample.IsUser;
            _source.Text = CurrentSql;
            _source.ScrollToHome();
            _settingSource = false;
        }

        private void OnSamplePicked(object sender, SelectionChangedEventArgs e)
        {
            if (_pickingSample || _source == null) return;
            if (CurrentSample.IsUser) FollowBox.IsChecked = false;
            ShowSourceText();
            _revealImpact = true;
            SchedulePreview(false);
        }

        private void OnFollowToggled(object sender, RoutedEventArgs e)
        {
            if (_pickingSample || _source == null) return;
            if (FollowBox.IsChecked == true && SelectedFormatterOption != null) PickSampleFor(SelectedFormatterOption);
        }

        private void OnModeChanged(object sender, RoutedEventArgs e)
        {
            if (_source == null) return;
            bool original = ShowOriginal.IsChecked == true;
            _source.Visibility = original ? Visibility.Visible : Visibility.Collapsed;
            _formatted.Visibility = original ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnPaste(object sender, RoutedEventArgs e)
        {
            string text = null;
            try
            {
                text = Clipboard.GetText();
            }
            catch (Exception)
            {
                // Clipboard busy: nothing to paste.
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                Status("The clipboard has no text.");
                return;
            }
            _userSql = text;
            FollowBox.IsChecked = false;
            SelectSample(null);
            SchedulePreview(false);
        }

        private void OnSourceEdited(object sender, EventArgs e)
        {
            if (_settingSource || !CurrentSample.IsUser) return;
            _userSql = _source.Text;
            SchedulePreview(false);
        }

        private QuillSettings PreviewSettings() =>
            JsonBinder.Read<QuillSettings>(JsonBinder.Write(_settings.Settings));

        private void PickSampleFor(OptionDef def)
        {
            int v = ++_pickVersion;
            var profile = _session.Profile.Clone();
            var settings = PreviewSettings();
            RunOffThread(() => Preview.SampleFor(def, profile, settings), sample =>
            {
                if (v != _pickVersion || SelectedFormatterOption != def || FollowBox.IsChecked != true) return;
                if (CurrentSample.Sample != sample) SelectSample(sample);
                _revealImpact = true;
                SchedulePreview(false);
            });
        }

        private void SchedulePreview(bool markChanges)
        {
            _markChanges |= markChanges;
            _previewTimer.Stop();
            _previewTimer.Start();
        }

        private void RunPreview()
        {
            if (_session == null) return;
            string sql = CurrentSql;
            string key = CurrentKey;
            var profile = _session.Profile.Clone();
            var settings = PreviewSettings();
            var def = SelectedFormatterOption;
            bool mark = _markChanges;
            _markChanges = false;
            bool reveal = _revealImpact;
            _revealImpact = false;
            string previous = _lastKey == key ? _lastFormatted : null;
            int v = ++_previewVersion;
            RunOffThread(() =>
            {
                var r = Preview.Format(profile, settings, sql);
                // No earlier text to compare with (the first preview still running): no marks rather than wrong ones.
                var changed = mark && previous != null && r.Success ? LineDiff.ChangedLines(previous, r.Text) : null;
                var impact = def != null && r.Success && def.Kind != OptionKind.Text
                    ? Preview.AffectedLines(def, profile, settings, sql, r.Text) : new HashSet<int>();
                return (r, changed, impact);
            }, res =>
            {
                if (v != _previewVersion) return;
                var (r, changed, impact) = res;
                bool sameDoc = _lastKey == key;
                if (sameDoc) SqlEditor.SetTextKeepingScroll(_formatted, r.Text);
                else
                {
                    _formatted.Text = r.Text;
                    _formatted.ScrollToHome();
                }
                _formatted.Options.IndentationSize = Math.Max(1, profile.Text.TabSize);
                _source.Options.IndentationSize = _formatted.Options.IndentationSize;
                _lastFormatted = r.Text;
                _lastKey = key;

                var highlights = SqlEditor.Highlights(_formatted);
                highlights.Set(!sameDoc ? new HashSet<int>() : changed, impact, _formatted.TextArea.TextView);
                if (!sameDoc) ChangedLegend.Text = "Changed by your last edit";
                if (changed != null)
                    ChangedLegend.Text = changed.Count == 0 ? "Your last edit changes nothing here"
                        : $"Changed by your last edit ({changed.Count} line{(changed.Count == 1 ? "" : "s")})";
                ImpactLegend.Text = def == null ? "Pick an option to see what it changes"
                    : impact.Count == 0 ? $"\"{def.Label}\" makes no difference to this SQL"
                    : $"What \"{def.Label}\" changes ({impact.Count} line{(impact.Count == 1 ? "" : "s")})";

                MessageBar.Visibility = r.Success && r.Message == null ? Visibility.Collapsed : Visibility.Visible;
                MessageText.Text = r.Success ? r.Message : "Not formatted: " + r.Message;

                if (changed != null && changed.Count > 0) SqlEditor.Reveal(_formatted, changed.Min());
                else if (reveal && impact.Count > 0) SqlEditor.Reveal(_formatted, impact.Min());
            });
        }

        /// <summary>Runs work off the UI thread and the continuation back on it.</summary>
        private void RunOffThread<T>(Func<T> work, Action<T> done)
        {
            _busy++;
            Task.Run(work).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                _busy--;
                if (t.IsFaulted)
                {
                    Status("Preview failed: " + t.Exception?.GetBaseException().Message, error: true);
                    return;
                }
                try
                {
                    done(t.Result);
                }
                catch (Exception ex)
                {
                    Status("Preview failed: " + ex.Message, error: true);
                }
            })));
        }

        /// <summary>Escape with something unsaved: say why the window stays open.</summary>
        internal void UnsavedChangesHint() =>
            Status("You have unsaved changes. Save or Revert them, and Escape will close Quill Settings.");

        private void Status(string text, bool error = false)
        {
            StatusText.Text = text;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, error ? "Fg.Error" : "Fg.Muted");
        }

        // ---------------------------------------------------------------- screenshots

        /// <summary>Puts the view in the state the screenshot options ask for (search, selected option, sample).</summary>
        internal void Prepare(AppOptions o)
        {
            if (!string.IsNullOrEmpty(o.Search)) SearchBox.Text = o.Search;
            if (!string.IsNullOrEmpty(o.SampleId) && Samples.Find(o.SampleId) is Sample s)
            {
                FollowBox.IsChecked = false;
                SelectSample(s);
                SchedulePreview(false);
            }
            var def = _formatCatalog.Find(o.Select) ?? _settingsCatalog.Find(o.Select);
            if (def != null && _byDef.TryGetValue(def, out var row))
            {
                SelectRow(row);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var c = OptionsList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;
                    if (c == null) return;
                    var p = c.TransformToAncestor(OptionsList).Transform(new Point(0, 0));
                    OptionsScroll.ScrollToVerticalOffset(Math.Max(0, p.Y - OptionsScroll.ViewportHeight / 3));
                }), DispatcherPriority.Loaded);
            }
        }

        /// <summary>Screenshot mode, after the first preview is in: change the selected option (to show the change marks).</summary>
        internal void SimulateChange()
        {
            if (_selected == null) return;
            var alt = Preview.Alternatives(_selected.Def, _selected.Value).FirstOrDefault();
            if (alt != null) _selected.Session.Set(_selected.Def, alt);
        }

        /// <summary>Screenshot mode: some unsaved edits on a settings page (two servers and a changed option).</summary>
        internal void SimulateSettingsEdits()
        {
            var servers = _settingsCatalog.Find("servers");
            if (servers != null && _settings.Get(servers) is List<ServerEntry> list)
            {
                list.Add(new ServerEntry { Server = "nursery-sql-01", Environment = "Production" });
                list.Add(new ServerEntry { Server = "nursery-dev*", Environment = "Development", Menu = false, OpenQuery = false, SelectDatabase = false });
                _settings.Touch(servers);
                if (_byDef.TryGetValue(servers, out var row)) row.RefreshTable();
                RefreshTables(servers);
            }
            var bar = _settingsCatalog.Find("tabColors.editorBar");
            if (bar != null) _settings.Set(bar, true);
        }
    }
}
