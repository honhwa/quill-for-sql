using System;
using System.ComponentModel;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Quill.Core;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Quill.Ssms.Features.Tabs;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// One SQL editor and, once found, its window frame and SSMS query editor control. Applies the tab caption,
    /// the tab / status bar / editor bar colors, and remembers what it changed so it can hand each one back to SSMS.
    /// All members run on the UI thread except <see cref="DocView"/> reads.
    /// </summary>
    internal sealed class QueryWindow
    {
        private static readonly TimeSpan TabSearchInterval = TimeSpan.FromSeconds(5);
        private readonly Action<QueryWindow> _changed;
        private INotifyPropertyChanged _frameEvents;
        private bool _applying;
        private bool _captionOverridden;
        private bool _tipOverridden;
        private string _ssmsEditorCaption;
        private DocumentTab _tab;
        private DateTime _tabSearchUtc = DateTime.MinValue;
        private object _statusOriginal;
        private object _statusApplied;

        public QueryWindow(IWpfTextView view, IVsTextView adapter, string file, Action<QueryWindow> changed)
        {
            View = view;
            Adapter = adapter;
            File = file;
            _changed = changed;
        }

        public IWpfTextView View { get; }
        public IVsTextView Adapter { get; }
        public string File { get; }
        public IVsWindowFrame Frame { get; private set; }

        /// <summary>SSMS's query editor control (the frame's DocView), or null until found / for other editors.</summary>
        public object DocView { get; private set; }

        /// <summary>The frame was found and its DocView is not SSMS's query editor (a designer pane, a plain .sql file...).</summary>
        public bool NotQueryEditor { get; private set; }

        public bool Closed { get; private set; }
        public bool RefreshPending { get; set; }

        /// <summary>How many times the frame was looked for (see ChromeFeature.ResolveFrames).</summary>
        public int FrameSearches { get; set; }
        public QueryConnection Connection { get; private set; } = new QueryConnection();

        /// <summary>The connection's environment, or null when not connected.</summary>
        public EnvironmentDefinition Environment { get; private set; }

        /// <summary>Names, times and kept text (Tabs feature); null when it could not start.</summary>
        public TabState Tab { get; set; }

        // ---------------------------------------------------------------- frame

        /// <summary>
        /// Whether <paramref name="frame"/> shows this view: its code window's view is our adapter, or its moniker is
        /// our file. Without <paramref name="anyName"/>, only frames with our file name are looked into (asking a frame
        /// for its DocView makes the shell load a lazily restored document).
        /// </summary>
        public bool Matches(IVsWindowFrame frame, string moniker, bool anyName)
        {
            bool sameName = !string.IsNullOrEmpty(File) && !string.IsNullOrEmpty(moniker) &&
                (string.Equals(moniker, File, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(FrameProps.SafeFileName(moniker), FrameProps.SafeFileName(File), StringComparison.OrdinalIgnoreCase));
            if (!sameName && !anyName) return false;
            if (FrameProps.Get(frame, FrameProps.DocView) is IVsCodeWindow codeWindow)
            {
                if (codeWindow.GetPrimaryView(out IVsTextView primary) >= 0 && ReferenceEquals(primary, Adapter)) return true;
                if (codeWindow.GetSecondaryView(out IVsTextView secondary) >= 0 && secondary != null && ReferenceEquals(secondary, Adapter)) return true;
            }
            if (Adapter.GetBuffer(out IVsTextLines buffer) >= 0 && buffer != null && ReferenceEquals(FrameProps.Get(frame, FrameProps.DocData), buffer)) return true;
            return sameName && string.Equals(moniker, File, StringComparison.OrdinalIgnoreCase);
        }

        public void Attach(IVsWindowFrame frame)
        {
            Frame = frame;
            _frameEvents = frame as INotifyPropertyChanged;
            if (_frameEvents != null) _frameEvents.PropertyChanged += OnFrameChanged;
            QuillHost.LogOnce("chrome-frame", $"Chrome: query window frame {frame.GetType().FullName}, change events {(_frameEvents != null ? "yes" : "no (timer only)")}");
            ChromeGuard.Run("close without asking to save", () => Tabs.CloseWithoutSaving.Watch(this));
        }

        private bool EnsureDocView()
        {
            if (DocView != null) return true;
            if (Frame == null || NotQueryEditor) return false;
            var docView = FrameProps.Get(Frame, FrameProps.DocView);
            if (docView == null) return false;
            if (!SsmsQueryEditor.IsQueryEditor(docView))
            {
                NotQueryEditor = true;
                QuillHost.LogOnce("chrome-docview:" + docView.GetType().FullName, "Chrome: not a query editor, captions and colors left alone: " + docView.GetType().FullName);
                return false;
            }
            QuillHost.LogOnce("chrome-docview:" + docView.GetType().FullName, "Chrome: query editor " + docView.GetType().FullName);
            DocView = docView;
            return true;
        }

        private void OnFrameChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_applying || Closed) return;
            switch (e.PropertyName)
            {
                case "EditorCaption":
                case "OwnerCaption":
                case "OverrideCaption":
                case "Title":
                case "DocumentMoniker":
                case "DocumentIsDirty":
                    _changed(this);
                    break;
            }
        }

        // ---------------------------------------------------------------- refresh

        /// <summary>
        /// Re-reads the connection and applies captions and colors. <paramref name="searchTab"/> allows a walk of the
        /// visual tree for the document tab (otherwise at most every few seconds).
        /// </summary>
        public void Refresh(QuillEngine engine, string project, bool searchTab)
        {
            if (Closed || !EnsureDocView()) return;
            Connection = SsmsQueryEditor.Read(DocView);
            Environment = Connection.Connected ? engine.ResolveEnvironment(Connection.Server, Connection.Database) : null;
            var color = Environment != null ? ChromeGuard.ParseColor(Environment.Color) : null;
            var tabColors = engine.Settings.TabColors ?? new TabColorSettings();
            bool adjustWidth = engine.Settings.Caption?.AdjustTabWidth == true;

            ChromeGuard.Run("tab width", () => ApplyTabWidth(adjustWidth, searchTab));
            ChromeGuard.Run("tab name", () => TabsFeature.Recheck(Tab));
            ChromeGuard.Run("tab caption", () =>
            {
                var caption = engine.TabCaption(Values(project, mainWindow: false));
                var name = Tab?.DisplayName;
                // The connection only on hover (Tabs.ConnectionOnTab off): SSMS's suffix blanked, the name alone.
                bool bare = Tab != null && !(engine.Settings.Tabs?.ConnectionOnTab ?? false);
                if (caption != null) ApplyCaption(caption, blankSuffix: true);
                else if (name != null) ApplyCaption(name, blankSuffix: bare); // templates off: the name (and SSMS's suffix, when wanted)
                else if (bare) ApplyCaption(null, blankSuffix: true); // SSMS's own name, without the suffix
                else RestoreCaption();
            });
            ChromeGuard.Run("tab double-click", () =>
            {
                bool wanted = Tab != null;
                if (EnsureTab(wanted, searchTab))
                {
                    // Double-click: rename (the name it shows, selected: Enter keeps it as it is).
                    _tab.SetDoubleClick(wanted ? (Action)(() => TabsFeature.AskRename(Tab)) : null,
                        wanted ? (Action)(() => TabsFeature.TabRightClicked(Tab)) : null);
                    TabListButton.Hook(_tab.Element);
                }
            });
            bool tabColored = false;
            ChromeGuard.Run("tab color", () => tabColored = ApplyTabColor(tabColors.ColorTabs ? color : null, searchTab));
            ChromeGuard.Run("tab badge", () => ApplyTabBadge(engine.TabBadge(Values(project, mainWindow: false)), color, searchTab));
            ChromeGuard.Run("status bar color", () => ApplyStatusBar(tabColors.ColorStatusBar ? color : null));
            ChromeGuard.Run("environment bar", () =>
            {
                var barColor = BarColor(tabColors.EditorBar, color, tabColored);
                EnvironmentBarState.For(View).Set(barColor, barColor == null ? null : engine.EditorBarText(Values(project, mainWindow: false)));
            });
        }

        public CaptionValues Values(string project, bool mainWindow)
        {
            string file = FrameProps.FileName(Frame);
            if (string.IsNullOrEmpty(file)) file = FrameProps.SafeFileName(File ?? "");
            file = Tab?.DisplayName ?? file;
            return new CaptionValues
            {
                File = file,
                Server = Connection.Server,
                Database = Connection.Database,
                User = Connection.User,
                Project = project ?? "",
                IsModified = mainWindow && FrameProps.IsDirty(Frame),
                Environment = Environment == null || Environment.Name == EnvironmentDefinition.NotSpecified ? "" : Environment.Name,
            };
        }

        private static Color? BarColor(EnvironmentBarMode mode, Color? color, bool tabColored)
        {
            switch (mode)
            {
                case EnvironmentBarMode.Always: return color;
                case EnvironmentBarMode.WhenTabNotColored: return tabColored ? null : color;
                default: return null;
            }
        }

        // ---------------------------------------------------------------- tab caption

        /// <summary>
        /// Puts the caption in OverrideCaption (null: none, SSMS's own name shows). With <paramref name="blankSuffix"/>
        /// (a caption template, or the connection only on hover) EditorCaption is blanked too (SSMS's
        /// " - SERVER.db (login (spid))" suffix, which the shell would append to any caption); without it SSMS's suffix
        /// stays. The tab's tooltip is Quill's too (<see cref="ToolTipText"/>).
        /// </summary>
        private void ApplyCaption(string caption, bool blankSuffix)
        {
            _applying = true;
            try
            {
                var editor = FrameProps.GetString(Frame, FrameProps.EditorCaption);
                if (blankSuffix && !string.IsNullOrEmpty(editor))
                {
                    _ssmsEditorCaption = editor;
                    FrameProps.Set(Frame, FrameProps.EditorCaption, "");
                }
                else if (!blankSuffix && _ssmsEditorCaption != null && string.IsNullOrEmpty(editor))
                {
                    FrameProps.Set(Frame, FrameProps.EditorCaption, _ssmsEditorCaption);
                    _ssmsEditorCaption = null;
                }
                if (caption == null)
                {
                    if (!string.IsNullOrEmpty(FrameProps.GetString(Frame, FrameProps.OverrideCaption)))
                        FrameProps.Set(Frame, FrameProps.OverrideCaption, "");
                }
                else if (!string.Equals(FrameProps.GetString(Frame, FrameProps.OverrideCaption), caption, StringComparison.Ordinal))
                    FrameProps.Set(Frame, FrameProps.OverrideCaption, caption);

                string tip = ToolTipText(caption);
                if (tip != null)
                {
                    if (!string.Equals(FrameProps.GetString(Frame, FrameProps.OverrideToolTip), tip, StringComparison.Ordinal))
                        FrameProps.Set(Frame, FrameProps.OverrideToolTip, tip);
                    _tipOverridden = true;
                }
                else if (_tipOverridden)
                {
                    FrameProps.Set(Frame, FrameProps.OverrideToolTip, null);
                    _tipOverridden = false;
                }
                _captionOverridden = true;
            }
            finally
            {
                _applying = false;
            }
        }

        /// <summary>
        /// The tab's tooltip: its name, then the connection one item a line (server and database first, what a look
        /// at a tab is usually for), the file, and the first lines of the SQL. Null when there is nothing to show.
        /// </summary>
        private string ToolTipText(string caption)
        {
            var moniker = FrameProps.GetString(Frame, FrameProps.MkDocument);
            bool noFile = string.IsNullOrEmpty(moniker) || TabsFeature.IsTempQueryFile(moniker);
            string name = Tab?.DisplayName ?? caption ?? FrameProps.FileName(Frame) ?? "";
            var details = new System.Collections.Generic.List<string>();
            if (Connection.Connected)
            {
                details.Add("Server:  " + Connection.Server);
                if (Connection.Database.Length > 0) details.Add("Database:  " + Connection.Database);
                if (Connection.User.Length > 0 || Connection.Spid.Length > 0)
                    details.Add("Login:  " + (Connection.User.Length > 0 ? Connection.User : "?") + (Connection.Spid.Length > 0 ? "  (session " + Connection.Spid + ")" : ""));
                if (Environment != null && Environment.Name.Length > 0 && Environment.Name != EnvironmentDefinition.NotSpecified)
                    details.Add("Environment:  " + Environment.Name);
            }
            else details.Add("Not connected");
            if (!noFile) details.Add("File:  " + moniker);

            var tip = new System.Text.StringBuilder(name);
            if (tip.Length > 0) tip.Append("\n\n");
            tip.Append(string.Join("\n", details));
            if (Tab?.Preview != null) tip.Append("\n\n").Append(Tab.Preview);
            return tip.Length == 0 ? null : tip.ToString();
        }

        private void RestoreCaption()
        {
            if (!_captionOverridden) return;
            _captionOverridden = false;
            _applying = true;
            try
            {
                FrameProps.Set(Frame, FrameProps.OverrideCaption, "");
                if (_tipOverridden) FrameProps.Set(Frame, FrameProps.OverrideToolTip, null);
                _tipOverridden = false;
                if (_ssmsEditorCaption != null)
                {
                    if (string.IsNullOrEmpty(FrameProps.GetString(Frame, FrameProps.EditorCaption)))
                        FrameProps.Set(Frame, FrameProps.EditorCaption, _ssmsEditorCaption);
                    _ssmsEditorCaption = null;
                }
            }
            finally
            {
                _applying = false;
            }
            SsmsQueryEditor.UpdateWindowCaption(DocView);
        }

        // ---------------------------------------------------------------- tab color and width

        private bool EnsureTab(bool needed, bool search)
        {
            var frameView = FrameProps.FrameView(Frame);
            if (_tab != null && !_tab.IsValidFor(frameView))
            {
                // Re-created (the document moved to another tab group or window): look again right away.
                _tab.Reset();
                _tab = null;
                _tabSearchUtc = DateTime.MinValue;
            }
            if (_tab != null || !needed || frameView == null) return _tab != null;
            if (!search && DateTime.UtcNow - _tabSearchUtc < TabSearchInterval) return false;
            _tabSearchUtc = DateTime.UtcNow;
            _tab = DocumentTab.Find(frameView);
            QuillHost.LogOnce("chrome-tab:" + (_tab != null), _tab != null
                ? "Chrome: document tab found (DocumentTabItem)"
                : "Chrome: no document tab found for a query window (floating, or the shell's tab type changed); the editor bar is used instead");
            return _tab != null;
        }

        private bool ApplyTabColor(Color? color, bool search)
        {
            if (!EnsureTab(color != null, search)) return false;
            bool ok = _tab.SetColor(color);
            if (!ok) QuillHost.LogOnce("chrome-adorner", "Chrome: the document tab has no adorner layer; the editor bar is used instead");
            return ok && color != null;
        }

        /// <summary>The badge before the caption (Caption.TabBadge), in the environment's color whether or not tabs are tinted.</summary>
        private void ApplyTabBadge(string badge, Color? color, bool search)
        {
            if (!EnsureTab(badge != null, search)) return;
            if (!_tab.SetBadge(badge, color)) QuillHost.LogOnce("chrome-badge-layer", "Chrome: the document tab has no adorner layer; no tab badge");
        }

        private void ApplyTabWidth(bool adjust, bool search)
        {
            if (EnsureTab(adjust, search)) _tab.SetAdjustWidth(adjust);
        }

        // ---------------------------------------------------------------- status bar

        /// <summary>
        /// Colors the query window's status bar through QEStatusBarManager.singleServerBackColor (what SSMS's own
        /// "custom connection color" sets) and UpdateStatusBar(). SSMS resets that field on every connect; the
        /// value it set then becomes the color to restore.
        /// </summary>
        private void ApplyStatusBar(Color? color)
        {
            var manager = SsmsQueryEditor.StatusBar(DocView);
            if (manager == null)
            {
                _statusApplied = null;
                return;
            }
            var field = Reflect.Field(manager, "singleServerBackColor");
            object current = field.GetValue(manager);
            if (color == null)
            {
                if (_statusApplied != null && Equals(current, _statusApplied) && _statusOriginal != null)
                {
                    field.SetValue(manager, _statusOriginal);
                    Reflect.Invoke(manager, "UpdateStatusBar");
                }
                _statusApplied = null;
                _statusOriginal = null;
                return;
            }
            if (_statusApplied == null || !Equals(current, _statusApplied)) _statusOriginal = current;
            var fromArgb = field.FieldType.GetMethod("FromArgb", new[] { typeof(int), typeof(int), typeof(int) });
            if (fromArgb == null) return;
            object wanted = fromArgb.Invoke(null, new object[] { (int)color.Value.R, (int)color.Value.G, (int)color.Value.B });
            if (!Equals(current, wanted))
            {
                field.SetValue(manager, wanted);
                Reflect.Invoke(manager, "UpdateStatusBar");
            }
            _statusApplied = wanted;
        }

        // ---------------------------------------------------------------- close

        /// <summary>The view closed: stop listening and take the tab adorner away (the frame is going too).</summary>
        public void Detach()
        {
            if (Closed) return;
            Closed = true;
            if (_frameEvents != null) _frameEvents.PropertyChanged -= OnFrameChanged;
            _frameEvents = null;
            ChromeGuard.Run("tab color", () => _tab?.Reset());
            _tab = null;
            DocView = null;
            Frame = null;
        }
    }
}
