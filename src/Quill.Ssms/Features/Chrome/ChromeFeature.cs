using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Quill.Core;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// SQL Complete's "SSMS Caption" and "Tabs Color": the main window title and each query tab's caption from the
    /// Caption templates, and the environment color (Environments / EnvironmentRules) on the query tab, the query
    /// window's status bar and, as a fallback, a bar above the editor.
    ///
    /// What triggers a refresh (never a keystroke):
    /// - the window frame's own change notifications: SSMS rewrites the caption on connect, disconnect, database
    ///   change (USE, the database box) and execution start/end, so that is when the connection is re-read;
    /// - the active document changing (IVsMonitorSelection), the editor getting focus, an execution completing;
    /// - a 2 second timer on the active query window only (and all windows after a settings change).
    /// </summary>
    internal static class ChromeFeature
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
        private static readonly object Gate = new object();
        private static readonly List<QueryWindow> Windows = new List<QueryWindow>();
        private static Dispatcher _dispatcher;
        private static DispatcherTimer _timer;
        private static QuillEngine _engine;
        private static IVsMonitorSelection _selection;
        private static SelectionEvents _selectionSink;
        private static IVsSolution _solution;
        private static IVsUIShell _shell;
        private const int MaxFrameSearches = 30;
        private static int _selectionAttempts;
        private static bool _mainTitlePending;
        private static bool _started;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = Interval };
            _timer.Tick += (s, e) => ChromeGuard.Run("timer", OnTick);
            _timer.Start();
            ChromeGuard.Run("selection events", AdviseSelection);
            Execution.ExecutionEvents.Completed += record => ScheduleActive();
            Log.Write("Chrome: window captions and tab colors started");
        }

        public static void AttachView(IWpfTextView view, IVsTextView adapter, string file)
        {
            if (!_started) Start();
            var window = new QueryWindow(view, adapter, file, ScheduleRefresh);
            lock (Gate) Windows.Add(window);
            ChromeGuard.Run("tabs", () => window.Tab = Tabs.TabsFeature.Attach(window));
            EventHandler onClosed = null;
            onClosed = (s, e) =>
            {
                view.Closed -= onClosed;
                lock (Gate) Windows.Remove(window);
                ChromeGuard.Run("tabs", () => Tabs.TabsFeature.Closed(window.Tab));
                window.Detach();
                ScheduleMainTitle();
            };
            view.Closed += onClosed;
            view.GotAggregateFocus += (s, e) => ScheduleRefresh(window);
            ScheduleRefresh(window);
        }

        /// <summary>
        /// The current database of a query window, read live from SSMS's editor (follows USE and the database box);
        /// null when unknown. Safe to call from any thread. Unlike the window caption, it does not depend on the tab template.
        /// </summary>
        internal static string DatabaseOf(ITextView view)
        {
            QueryWindow window;
            lock (Gate) window = Windows.FirstOrDefault(w => ReferenceEquals(w.View, view));
            var docView = window?.DocView;
            if (docView == null) return null;
            try
            {
                var connection = SsmsQueryEditor.Read(docView);
                return connection.Connected && connection.Database.Length > 0 ? connection.Database : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Applies the caption and colors again soon (a tab name changed).</summary>
        internal static void Refresh(QueryWindow window)
        {
            if (window != null && _dispatcher != null) ScheduleRefresh(window);
        }

        /// <summary>The active document's query window, or null (UI thread).</summary>
        internal static QueryWindow ActiveQueryWindow() => _started ? ActiveWindow() : null;

        /// <summary>The open query windows (a copy), for other features.</summary>
        internal static List<QueryWindow> QueryWindows()
        {
            lock (Gate) return Windows.Where(w => !w.Closed).ToList();
        }

        // ---------------------------------------------------------------- scheduling

        private static void ScheduleRefresh(QueryWindow window)
        {
            if (window.RefreshPending || window.Closed) return;
            window.RefreshPending = true;
            // Normal priority: after SSMS has finished rewriting the caption, but before the tab is rendered with it.
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)(() =>
            {
                window.RefreshPending = false;
                ChromeGuard.Run("refresh", () => Refresh(window, searchTab: false));
                ChromeGuard.Run("main window title", UpdateMainTitle);
            }));
        }

        private static void ScheduleActive()
        {
            _dispatcher?.BeginInvoke(DispatcherPriority.Background, (Action)(() => ChromeGuard.Run("refresh", () =>
            {
                var active = ActiveWindow();
                if (active != null) ScheduleRefresh(active);
                else ScheduleMainTitle();
            })));
        }

        private static void ScheduleMainTitle()
        {
            if (_mainTitlePending || _dispatcher == null) return;
            _mainTitlePending = true;
            _dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                _mainTitlePending = false;
                ChromeGuard.Run("main window title", UpdateMainTitle);
            }));
        }

        private static void OnTick()
        {
            QueryWindow[] windows;
            lock (Gate) windows = Windows.ToArray();
            if (windows.Length == 0) return;
            var engine = QuillHost.Engine;
            if (!ReferenceEquals(engine, _engine))
            {
                // Settings changed (or first tick): every window, so switched-off parts are handed back to SSMS.
                _engine = engine;
                ResolveFrames(ActiveDocumentFrame());
                foreach (var w in windows) ChromeGuard.Run("refresh", () => Refresh(w, searchTab: true));
                UpdateMainTitle();
                return;
            }
            if (_selection == null && _selectionAttempts < 5) ChromeGuard.Run("selection events", AdviseSelection);
            if (!AnyWindowActive()) return; // SSMS in the background: frame events still arrive
            if (windows.Any(w => w.Frame == null)) ResolveFrames(ActiveDocumentFrame());
            var active = ActiveWindow();
            if (active != null) Refresh(active, searchTab: false);
            UpdateMainTitle();
        }

        private static bool AnyWindowActive()
        {
            var app = Application.Current;
            if (app == null) return true;
            foreach (Window w in app.Windows)
                if (w.IsActive) return true;
            return false;
        }

        private static void Refresh(QueryWindow window, bool searchTab)
        {
            if (window.Closed) return;
            if (window.Frame == null) ResolveFrames(ActiveDocumentFrame());
            if (window.Frame == null) return;
            window.Refresh(QuillHost.Engine, SolutionName(), searchTab);
        }

        // ---------------------------------------------------------------- frames

        /// <summary>
        /// Finds the window frames of views that do not have one yet (the frame is created after the view). Views with
        /// a document name are matched against every document frame by moniker (then by their code window's view);
        /// any view is matched against the active frame by its code window's view. Other frames are never asked for
        /// their DocView, so lazily restored documents are not forced to load.
        /// A view that matches nothing for a minute (a SQL pane inside a designer) stops being looked for.
        /// </summary>
        private static void ResolveFrames(IVsWindowFrame activeFrame)
        {
            QueryWindow[] pending;
            lock (Gate) pending = Windows.Where(w => w.Frame == null && !w.Closed && w.FrameSearches < MaxFrameSearches).ToArray();
            if (pending.Length == 0) return;
            foreach (var w in pending)
            {
                if (++w.FrameSearches == MaxFrameSearches)
                    QuillHost.LogOnce("chrome-noframe:" + w.File, "Chrome: no query window frame found for '" + (w.File ?? "(no document)") + "'; its caption and colors are left alone");
            }

            if (activeFrame != null && FindByFrame(activeFrame) == null)
            {
                string moniker = FrameProps.GetString(activeFrame, FrameProps.MkDocument);
                var match = pending.FirstOrDefault(w => w.Matches(activeFrame, moniker, anyName: true));
                if (match != null) match.Attach(activeFrame);
            }

            var named = pending.Where(w => w.Frame == null && !string.IsNullOrEmpty(w.File)).ToArray();
            if (named.Length == 0) return;
            var shell = _shell ?? (_shell = QuillHost.Services?.Get<IVsUIShell>(typeof(SVsUIShell)));
            if (shell == null || shell.GetDocumentWindowEnum(out IEnumWindowFrames frames) < 0 || frames == null) return;
            var one = new IVsWindowFrame[1];
            while (frames.Next(1, one, out uint fetched) == 0 && fetched == 1)
            {
                var frame = one[0];
                if (frame == null || FindByFrame(frame) != null) continue;
                string moniker = FrameProps.GetString(frame, FrameProps.MkDocument);
                var match = named.FirstOrDefault(w => w.Frame == null && w.Matches(frame, moniker, anyName: false));
                match?.Attach(frame);
            }
        }

        private static IVsWindowFrame ActiveDocumentFrame()
        {
            object value = null;
            return _selection != null && _selection.GetCurrentElementValue(SelectionEvents.DocumentFrame, out value) >= 0 ? value as IVsWindowFrame : null;
        }

        /// <summary>The server and database of every open, connected query window (for the settings window's suggestions).</summary>
        internal static List<QueryConnection> OpenConnections()
        {
            lock (Gate)
                return Windows.Where(w => !w.Closed && w.Connection != null && w.Connection.Connected).Select(w => w.Connection).ToList();
        }

        private static QueryWindow FindByFrame(IVsWindowFrame frame)
        {
            lock (Gate) return Windows.FirstOrDefault(w => ReferenceEquals(w.Frame, frame));
        }

        /// <summary>The query window of the active document, or null when the active document is something else.</summary>
        private static QueryWindow ActiveWindow()
        {
            if (_selection == null)
            {
                lock (Gate) return Windows.FirstOrDefault(w => !w.Closed && w.View.HasAggregateFocus);
            }
            var frame = ActiveDocumentFrame();
            if (frame == null) return null;
            var window = FindByFrame(frame);
            if (window == null)
            {
                ResolveFrames(frame);
                window = FindByFrame(frame);
            }
            return window;
        }

        private static void AdviseSelection()
        {
            _selectionAttempts++;
            var selection = QuillHost.Services?.Get<IVsMonitorSelection>(typeof(SVsShellMonitorSelection));
            if (selection == null)
            {
                QuillHost.LogOnce("chrome-noselection", "Chrome: no IVsMonitorSelection yet; until then the main window title follows the focused editor");
                return;
            }
            _selectionSink = new SelectionEvents(ScheduleActive);
            selection.AdviseSelectionEvents(_selectionSink, out uint _);
            _selection = selection;
        }

        // ---------------------------------------------------------------- main window title

        private static void UpdateMainTitle()
        {
            var engine = QuillHost.Engine;
            var active = ActiveWindow();
            string caption = active != null && active.DocView != null
                ? engine.MainWindowCaption(active.Values(SolutionName(), mainWindow: true))
                : null;
            if (caption == null) MainWindowTitle.Restore();
            else MainWindowTitle.Apply(caption);
        }

        /// <summary>The open solution's name for $Project$, or "".</summary>
        private static string SolutionName()
        {
            try
            {
                var solution = _solution ?? (_solution = QuillHost.Services?.Get<IVsSolution>(typeof(SVsSolution)));
                if (solution == null || solution.GetSolutionInfo(out string _, out string file, out string _) < 0 || string.IsNullOrEmpty(file)) return "";
                return Path.GetFileNameWithoutExtension(file);
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
