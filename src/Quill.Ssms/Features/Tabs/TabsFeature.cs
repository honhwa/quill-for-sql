using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Quill.Core.Settings;
using Quill.Core.Tabs;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Features.Execution;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>One query window as the Tabs feature sees it: its record (names, connection, times) and its name from the SQL.</summary>
    internal sealed class TabState
    {
        public TabState(QueryWindow window)
        {
            Window = window;
        }

        public QueryWindow Window { get; }
        public TabRecord Record { get; set; } = new TabRecord();
        /// <summary>The name from the SQL (TabNamer); null when the window has a file, the setting is off, or nothing names it.</summary>
        public string AutoName { get; set; }
        /// <summary>What the tab shows: the user's name, else the name from the SQL; null for SSMS's own name.</summary>
        public string DisplayName => Record.CustomName == null ? AutoName : Record.CustomName.Length == 0 ? null : Record.CustomName;
        /// <summary>The first lines of the SQL, for the tab's tooltip.</summary>
        public string Preview { get; set; }
        public bool Locked => Record.CustomName != null;
        /// <summary>Written to the store at least once (empty windows are not kept).</summary>
        public bool Kept { get; set; }
        public bool Closed { get; set; }
        /// <summary>
        /// SSMS is closing and the window was marked saved without asking (ExitWithoutSaving): its record stays open
        /// as it closes, so the next start offers it back.
        /// </summary>
        public bool KeepAtExit { get; set; }
        public DispatcherTimer Timer { get; set; }
        /// <summary>The text version last written to the store (-1: none), so a pause without edits writes only the record.</summary>
        public int SavedVersion { get; set; } = -1;
        /// <summary>Compared with the windows of an SSMS that ended (<see cref="TabsFeature.TakeBack"/>), once it had text.</summary>
        public bool TakeBackChecked { get; set; }
        /// <summary>The window had its text when Quill first saw it (SSMS recovered or opened it), rather than starting empty.</summary>
        public bool OpenedWithText { get; set; }
        /// <summary>
        /// SSMS's UIConnectionInfo of the window, as last seen connected, so reopening it after it closes puts it back
        /// on that server (<see cref="ClosedConnections"/>). In memory only.
        /// </summary>
        public object Connection { get; set; }

        /// <summary>The window's text now (UI thread).</summary>
        public string Text()
        {
            try
            {
                return Window.View.TextBuffer.CurrentSnapshot.GetText();
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    /// <summary>A document window that is not a query window (an execution plan, a text file), for the tab list.</summary>
    internal sealed class OtherWindow
    {
        public IVsWindowFrame Frame;
        public TabRecord Record;
    }

    /// <summary>
    /// Tabs: names for untitled query windows from their SQL (TabNamer), kept or typed names (double-click a tab,
    /// or its context menu), and a record of every query window (TabStore: text, connection, when it was last
    /// edited and run) for Quill's tab list, reopening closed windows, and getting windows back after SSMS ended
    /// without closing them. Text is written a moment after typing stops, on a worker thread, one write at a time.
    /// </summary>
    internal static class TabsFeature
    {
        private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan AdoptWithin = TimeSpan.FromSeconds(10);
        /// <summary>SSMS's files for untitled query windows: SQLQuery1.sql (SSMS 17 to 21), ~vstka3ridp.sql (SSMS 22).</summary>
        private static readonly Regex UntitledName = new Regex(@"^(SQLQuery\d+|~vs\w+)\.sql$", RegexOptions.IgnoreCase);
        private static readonly object Gate = new object();
        private static readonly List<TabState> States = new List<TabState>();
        private static Dispatcher _ui;
        private static TabStore _store;
        private static TabSession _session;
        private static Task _writes = Task.FromResult(0);
        private static TabRecord _adopt;
        private static DateTime _adoptUntil;
        private static bool _started;

        /// <summary>Windows that were open when SSMS last ended without closing them (found at start).</summary>
        public static List<TabRecord> Recovered { get; private set; } = new List<TabRecord>();

        public static event Action Changed;

        public static TabSettings Settings => QuillHost.Engine.Settings.Tabs ?? new TabSettings();

        public static string SessionId => _session?.Id ?? "";

        // ---------------------------------------------------------------- start and stop

        /// <summary>Opens the store and starts watching runs (the first query window, or the tab list).</summary>
        public static void EnsureStarted()
        {
            if (_started) return;
            _started = true;
            _ui = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            ExecutionEvents.Started += OnExecutionStarted;
            ChromeGuard.Run("tab list command", TabListButton.Register);
            ChromeGuard.Run("Ctrl+Tab order", TabSwitcher.Start);
            ChromeGuard.Run("close without asking to save", ExitWithoutSaving.Install);
            try
            {
                _store = new TabStore(TabStore.ResolveFolder(Settings.Folder, QuillHost.Store.Directory));
                _session = _store.OpenSession();
                Log.Write("Tabs: keeping query windows in " + _store.Folder + " (run " + _session.Id + ")");
            }
            catch (Exception ex)
            {
                Log.Error("Tabs: could not open the tab store; names still work, nothing is kept", ex);
                _store = null;
            }
            if (_store == null) return;
            var store = _store;
            var session = _session.Id;
            int keepDays = Settings.KeepClosedDays;
            bool smartNames = Settings.SmartNames;
            int maxLength = Settings.MaxNameLength;
            int sqlVersion = QuillHost.Engine.Settings.Formatting?.SqlVersion ?? 170;
            Write(() =>
            {
                var ended = new List<TabRecord>();
                foreach (var r in store.Load())
                {
                    if (!r.IsOpen || string.Equals(r.Session, session, StringComparison.OrdinalIgnoreCase) || store.IsAlive(r.Session)) continue;
                    // Left open by an SSMS that ended: closed now, marked as such, kept like any closed window.
                    r.ClosedUtc = DateTime.UtcNow;
                    r.Ended = true;
                    store.Save(r);
                    if (r.Length > 0) ended.Add(r);
                }
                int removed = store.Cleanup(keepDays, DateTime.UtcNow, session);
                if (removed > 0) Log.Write($"Tabs: removed {removed} closed window(s) older than {keepDays} days");
                Redescribe(store, smartNames, maxLength, sqlVersion);
                ended = ended.Select(r => store.LoadOne(r.Id) ?? r).ToList(); // with their new names and tags
                var texts = ended.ToDictionary(r => r.Id, r => Same(store.ReadText(r.Id)), StringComparer.OrdinalIgnoreCase);
                if (ended.Count > 0) _ui.BeginInvoke((Action)(() => OfferRecovered(ended, texts)));
            });
        }

        /// <summary>SSMS is closing (package Close): this run's lock goes, so the next run knows it ended normally.</summary>
        public static void Stop()
        {
            WaitForWrites(TimeSpan.FromSeconds(3));
            _session?.Dispose();
            _session = null;
        }

        /// <summary>Waits for the store writes so far; false when they took longer than <paramref name="most"/>.</summary>
        private static bool WaitForWrites(TimeSpan most)
        {
            Task pending;
            lock (Gate) pending = _writes;
            try
            {
                return pending.Wait(most);
            }
            catch (Exception)
            {
                // Logged by the write itself.
                return true;
            }
        }

        /// <summary>The SQL of the windows of an SSMS that ended, by record id (<see cref="Same"/>), while one may still come back.</summary>
        private static Dictionary<string, string> _endedTexts = new Dictionary<string, string>();

        /// <summary>Text as compared for <see cref="TakeBack"/>: line ends and trailing white space aside.</summary>
        private static string Same(string text) => text == null ? null : text.Replace("\r\n", "\n").TrimEnd();

        /// <summary>
        /// A window open now with exactly the SQL of a window of an SSMS that ended (SSMS's own recovery opened it
        /// again): it takes that window's record back (name, times), so the tab list has it once. When SSMS's backup
        /// was older than Quill's copy the texts differ, and Quill's copy stays a closed window of its own.
        /// Only a window that opened with its text (a new window starts empty: typing the same SQL into it, even on
        /// another server, must not take over the ended window's record) and, when it is connected, to the server
        /// the record was on.
        /// </summary>
        internal static void TakeBack(TabState state, string text)
        {
            if (state.TakeBackChecked || _endedTexts.Count == 0 || state.Closed) return;
            if (!state.OpenedWithText)
            {
                state.TakeBackChecked = true;
                return;
            }
            var same = Same(text);
            if (string.IsNullOrEmpty(same)) return;
            state.TakeBackChecked = true;
            var id = _endedTexts.FirstOrDefault(p => p.Value == same).Key;
            var record = id == null ? null : Recovered.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            if (record == null) return;
            var c = state.Window.Connection;
            if (c != null && c.Connected && !string.IsNullOrEmpty(c.Server) && !string.IsNullOrEmpty(record.Server) &&
                !string.Equals(c.Server, record.Server, StringComparison.OrdinalIgnoreCase))
                return;
            _endedTexts.Remove(id);
            Recovered.Remove(record);
            var own = state.Record;
            var r = record.Clone();
            r.ClosedUtc = null;
            r.Ended = false;
            r.Session = SessionId;
            r.LastEditUtc = own.LastEditUtc ?? r.LastEditUtc;
            state.Record = r;
            state.SavedVersion = -1;
            var store = _store;
            if (store != null && state.Kept && !string.Equals(own.Id, r.Id, StringComparison.OrdinalIgnoreCase)) Write(() => store.Delete(own.Id));
            state.Kept = true;
            if (r.CustomName != null) ChromeGuard.Run("tab caption", () => ChromeFeature.Refresh(state.Window)); // the name the user gave it
            Log.Write("Tabs: a window SSMS recovered took back its record from when SSMS ended");
        }

        private static void OfferRecovered(List<TabRecord> ended, Dictionary<string, string> texts)
        {
            Recovered = ended;
            _endedTexts = texts.Where(p => !string.IsNullOrEmpty(p.Value)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            // Windows SSMS's own recovery opened before this: each takes its record back (and is not offered).
            // (TakeBack waits for these texts, so no window has been checked yet.)
            foreach (var state in OpenStates())
            {
                string before = state.Record.Id;
                ChromeGuard.Run("tab take back", () => TakeBack(state, state.Text()));
                if (!string.Equals(before, state.Record.Id, StringComparison.OrdinalIgnoreCase)) ChromeGuard.Run("tab save", () => Flush(state));
            }
            ended = Recovered;
            RaiseChanged();
            if (ended.Count == 0) return;
            Log.Write($"Tabs: {ended.Count} query window(s) were open when SSMS last ended");
            if (!Settings.OfferRecovered) return; // the tab list still offers them
            var content = new ToastContent
            {
                Title = ended.Count == 1 ? "1 query window from last time" : ended.Count + " query windows from last time",
                Accent = Color.FromRgb(0xE2, 0xB9, 0x3B),
                DurationSeconds = 0,
                LinkText = "Settings",
                LinkToolTip = "Turn this note off in Quill Settings",
                OnLink = () => SettingsWindow.Open("tabs.offerRecovered"),
            };
            content.Lines.Add("SSMS ended with " + (ended.Count == 1 ? "it" : "them") + " still open.");
            content.Lines.Add("Click to see " + (ended.Count == 1 ? "it" : "them") + " in Quill's tab list.");
            IntPtr owner = IntPtr.Zero;
            try
            {
                var main = Application.Current?.MainWindow;
                if (main != null) owner = new WindowInteropHelper(main).Handle;
            }
            catch (Exception)
            {
                // Any screen will do.
            }
            NotificationToast.Show(content, () => TabListWindow.ShowOrActivate(showRecovered: true), owner);
        }

        // ---------------------------------------------------------------- windows

        /// <summary>A query window's view was created (ChromeFeature.AttachView).</summary>
        public static TabState Attach(QueryWindow window)
        {
            EnsureStarted();
            ChromeGuard.Run("close without asking to save", ExitWithoutSaving.Install);
            var state = new TabState(window);
            state.Record.Session = SessionId;
            try
            {
                state.OpenedWithText = window.View.TextBuffer.CurrentSnapshot.Length > 0;
            }
            catch (Exception)
            {
                // Unknown: never takes back a record.
            }
            lock (Gate)
            {
                if (_adopt != null && DateTime.UtcNow < _adoptUntil)
                {
                    // Reopened from the list: the window takes the closed one's record (name, times) back.
                    state.Record = _adopt;
                    state.Record.ClosedUtc = null;
                    state.Record.Ended = false;
                    state.Record.Session = SessionId;
                    state.Kept = true;
                    _adopt = null;
                }
                States.Add(state);
            }
            state.Timer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = SaveDelay };
            state.Timer.Tick += (s, e) =>
            {
                state.Timer.Stop();
                ChromeGuard.Run("tab save", () => Flush(state));
            };
            window.View.TextBuffer.Changed += (s, e) => OnEdited(state);
            // The first name once the frame is known (the text may already be there: an opened file, a script).
            state.Timer.Start();
            return state;
        }

        /// <summary>The window closed: kept as a closed window, or forgotten when it was empty.</summary>
        public static void Closed(TabState state)
        {
            if (state == null || state.Closed) return;
            state.Closed = true;
            state.Timer?.Stop();
            lock (Gate) States.Remove(state);
            string text = state.Text();
            Fill(state);
            // Closed as SSMS closes without asking to save: still open as far as the store knows, so the next start
            // offers it back with the windows of an SSMS that ended.
            if (!state.KeepAtExit) state.Record.ClosedUtc = DateTime.UtcNow;
            var record = state.Record.Clone();
            var store = _store;
            if (store == null) return;
            bool keep = Settings.KeepText && text.Trim().Length > 0;
            if (keep && !state.KeepAtExit) ClosedConnections.Keep(record.Id, state.Connection);
            Write(() =>
            {
                if (keep) store.Save(record, Limit(text));
                else store.Delete(record.Id);
            });
            // Written before going on: when SSMS is closing, the process may end right after its windows close,
            // and a record still marked open would read as "SSMS ended with it open" at the next start.
            WaitForWrites(TimeSpan.FromSeconds(2));
            RaiseChanged();
        }

        private static void OnEdited(TabState state)
        {
            if (state.Closed) return;
            state.KeepAtExit = false; // SSMS stayed open, and the edit marks the window unsaved again
            state.Record.LastEditUtc = DateTime.UtcNow;
            state.Timer.Stop();
            state.Timer.Start();
        }

        private static void OnExecutionStarted(ExecutionRecord record)
        {
            var window = ChromeFeature.ActiveQueryWindow();
            var state = window?.Tab;
            if (state == null || state.Closed) return;
            state.Record.LastExecUtc = DateTime.UtcNow;
            ChromeGuard.Run("tab save", () => Flush(state));
        }

        /// <summary>
        /// Writes the window's text and record now and waits for it (SSMS is about to close). False when its text
        /// is not kept: the setting is off, there is no store, or it is too big.
        /// </summary>
        public static bool KeepNow(TabState state)
        {
            if (state.Closed || _store == null || !Settings.KeepText) return false;
            string text = state.Text();
            if (text.Trim().Length == 0 || Limit(text).Length == 0) return false;
            Flush(state);
            return WaitForWrites(TimeSpan.FromSeconds(3)) && state.Kept;
        }

        /// <summary>Names the window from its SQL, and keeps its text and record.</summary>
        private static void Flush(TabState state)
        {
            if (state.Closed) return;
            int version;
            string text;
            try
            {
                var snapshot = state.Window.View.TextBuffer.CurrentSnapshot;
                version = snapshot.Version.VersionNumber;
                text = snapshot.GetText();
            }
            catch (Exception)
            {
                return;
            }
            TakeBack(state, text);
            // While it is on screen: the colors the editor draws, for Quill's previews.
            Features.Highlight.EditorPalette.Refresh(state.Window.View);
            string before = state.DisplayName, beforePreview = state.Preview;
            Describe(state, text);
            state.Preview = PreviewOf(text);
            if (!string.Equals(before, state.DisplayName, StringComparison.Ordinal) || !string.Equals(beforePreview, state.Preview, StringComparison.Ordinal))
                ChromeFeature.Refresh(state.Window); // the tab's name and its tooltip
            Fill(state);
            var store = _store;
            if (store == null || !Settings.KeepText) return;
            if (!state.Kept && text.Trim().Length == 0) return; // nothing worth keeping yet
            state.Kept = true;
            string kept = Limit(text);
            state.Record.Length = kept.Length;
            bool textChanged = version != state.SavedVersion;
            state.SavedVersion = version;
            var record = state.Record.Clone();
            Write(() => store.Save(record, textChanged ? kept : null));
            RaiseChanged();
        }

        /// <summary>The window's name from its SQL (untitled windows, with the setting on) and its tags (every window).</summary>
        private static void Describe(TabState state, string text)
        {
            var settings = Settings;
            var summary = TabNamer.Describe(text, settings.MaxNameLength, QuillHost.Engine.Settings.Formatting?.SqlVersion ?? 170);
            state.AutoName = settings.SmartNames && IsUntitled(state.Window) ? summary.Name : null;
            state.Record.Tags = TabRecord.JoinTags(summary.Tags);
            state.Record.Described = TabNamer.Version;
        }

        /// <summary>
        /// Closed windows named before the names and tags of this <see cref="TabNamer.Version"/>: described again
        /// from their kept SQL (once; worker thread). A name the user gave stays.
        /// </summary>
        private static void Redescribe(TabStore store, bool smartNames, int maxLength, int sqlVersion)
        {
            int done = 0;
            foreach (var r in store.Load())
            {
                if (r.IsOpen || r.Described >= TabNamer.Version) continue;
                var text = r.Length > 0 ? store.ReadText(r.Id) : null;
                var summary = text == null ? TabSummary.Empty : TabNamer.Describe(text, maxLength, sqlVersion);
                r.Tags = TabRecord.JoinTags(summary.Tags);
                if (smartNames && r.CustomName == null && string.IsNullOrEmpty(r.File) && text != null) r.Name = summary.Name ?? r.SsmsName;
                r.Described = TabNamer.Version;
                store.Save(r);
                done++;
            }
            if (done > 0) Log.Write($"Tabs: described {done} closed window(s) again (names and tags v{TabNamer.Version})");
        }

        /// <summary>Drops the name from the SQL once the window has a file of its own (saved), or the setting went off.</summary>
        public static void Recheck(TabState state)
        {
            if (state?.AutoName == null) return;
            if (!Settings.SmartNames || !IsUntitled(state.Window)) state.AutoName = null;
        }

        /// <summary>A query window with no file of its own: SSMS's SQLQuery1.sql and the like.</summary>
        public static bool IsUntitled(QueryWindow window)
        {
            string moniker = FrameProps.GetString(window.Frame, FrameProps.MkDocument);
            if (string.IsNullOrEmpty(moniker)) moniker = window.File;
            if (string.IsNullOrEmpty(moniker)) return true;
            try
            {
                if (!Path.IsPathRooted(moniker) || !File.Exists(moniker)) return true;
                return IsTempQueryFile(moniker);
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>The temp file SSMS keeps an untitled query window in (not a file of the user's).</summary>
        public static bool IsTempQueryFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                return Path.IsPathRooted(path) && UntitledName.IsMatch(Path.GetFileName(path)) &&
                       Path.GetFullPath(path).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Copies what the window shows now into its record.</summary>
        private static void Fill(TabState state)
        {
            var r = state.Record;
            var w = state.Window;
            string ssmsName = w.Frame != null ? FrameProps.FileName(w.Frame) : "";
            if (string.IsNullOrEmpty(ssmsName)) ssmsName = FrameProps.SafeFileName(w.File ?? "");
            ssmsName = ssmsName ?? "";
            // SSMS 22's temp file name (~vstka3ridp.sql) shows when the tab's name is not to be had, as while it
            // closes: keep the name it had (SQLQuery1.sql).
            bool tempName = ssmsName.StartsWith("~", StringComparison.Ordinal) && UntitledName.IsMatch(ssmsName);
            if (!(tempName && !string.IsNullOrEmpty(r.SsmsName))) r.SsmsName = ssmsName;
            r.Name = state.DisplayName ?? r.SsmsName;
            r.File = IsUntitled(w) ? "" : (FrameProps.GetString(w.Frame, FrameProps.MkDocument) ?? w.File ?? "");
            var c = w.Connection;
            if (c != null && c.Connected)
            {
                r.Server = c.Server ?? "";
                r.Database = c.Database ?? "";
                r.User = c.User ?? "";
                var connection = ClosedConnections.Of(w.DocView);
                if (connection != null) state.Connection = connection;
            }
            r.Environment = w.Environment == null || w.Environment.Name == EnvironmentDefinition.NotSpecified ? "" : w.Environment.Name ?? "";
        }

        private static string Limit(string text)
        {
            int max = Math.Max(16, Settings.MaxTextKb) * 1024;
            return text.Length <= max ? text : "";
        }

        private static string PreviewOf(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).Take(14)
                .Select(l => l.Length > 110 ? l.Substring(0, 109) + "…" : l).ToList();
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        // ---------------------------------------------------------------- names (tab double-click, context menu)

        /// <summary>Keeps the name the tab shows, or lets it follow the SQL again.</summary>
        public static void ToggleLock(TabState state)
        {
            if (state == null) return;
            if (state.Locked)
            {
                state.Record.CustomName = null;
                QuillHost.SetStatus("Quill: the tab name follows the SQL again.");
            }
            else
            {
                var name = state.DisplayName;
                state.Record.CustomName = name ?? ""; // nothing named it yet: SSMS's name, kept
                QuillHost.SetStatus("Quill: tab name kept: " + (name ?? state.Record.SsmsName) + ". Right-click the tab > Tab Name From SQL to let it follow the SQL again.");
            }
            NameChanged(state);
        }

        /// <summary>Asks for a new name (the one it shows, selected; Enter keeps it) and renames the window.</summary>
        public static void AskRename(TabState state)
        {
            if (state == null || state.Closed) return;
            var name = RenameTabDialog.Ask(state.DisplayName ?? state.Record.SsmsName);
            if (name != null) Rename(state, name);
        }

        /// <summary>
        /// A closed window's name: the user's (kept when it is reopened, after SSMS restarts too), or "" for the name
        /// from its SQL again.
        /// </summary>
        public static void RenameClosed(TabRecord record, string name)
        {
            var store = _store;
            if (store == null || record == null) return;
            name = (name ?? "").Trim();
            record.CustomName = name.Length == 0 ? null : name;
            if (record.CustomName != null) record.Name = record.CustomName;
            else
            {
                string text = store.ReadText(record.Id);
                var summary = text == null ? TabSummary.Empty : TabNamer.Describe(text, Settings.MaxNameLength, QuillHost.Engine.Settings.Formatting?.SqlVersion ?? 170);
                record.Name = (Settings.SmartNames && string.IsNullOrEmpty(record.File) ? summary.Name : null) ?? record.SsmsName;
            }
            var copy = record.Clone();
            Write(() => store.Save(copy));
            RaiseChanged();
        }

        public static void Rename(TabState state, string name)
        {
            if (state == null) return;
            name = (name ?? "").Trim();
            state.Record.CustomName = name.Length == 0 ? null : name;
            NameChanged(state);
        }

        /// <summary>Back to the automatic name (from the SQL, or SSMS's own).</summary>
        public static void Unlock(TabState state)
        {
            if (state == null || !state.Locked) return;
            state.Record.CustomName = null;
            NameChanged(state);
        }

        /// <summary>SSMS's own name (SQLQuery3.sql, the file name), kept while the SQL changes.</summary>
        public static void UseSsmsName(TabState state)
        {
            if (state == null) return;
            state.Record.CustomName = "";
            NameChanged(state);
        }

        /// <summary>The window whose tab was right-clicked last (the tab context menu's commands act on it).</summary>
        public static TabState ContextState()
        {
            var clicked = _contextTab;
            if (clicked != null && !clicked.Closed && DateTime.UtcNow - _contextAt < TimeSpan.FromMinutes(1)) return clicked;
            return ActiveState();
        }

        public static void TabRightClicked(TabState state)
        {
            _contextTab = state;
            _contextAt = DateTime.UtcNow;
        }

        private static TabState _contextTab;
        private static DateTime _contextAt;

        private static void NameChanged(TabState state)
        {
            Describe(state, state.Text());
            ChromeFeature.Refresh(state.Window);
            state.Kept = state.Kept || state.Locked;
            ChromeGuard.Run("tab save", () => Flush(state));
        }

        public static TabState ActiveState() => ChromeFeature.ActiveQueryWindow()?.Tab;

        // ---------------------------------------------------------------- the list

        public static List<TabState> OpenStates()
        {
            lock (Gate) return States.Where(s => !s.Closed && s.Window.Frame != null && !s.Window.NotQueryEditor).ToList();
        }

        public static TabStore Store => _store;

        /// <summary>The document windows that are not query windows Quill knows (execution plans, text files ...).</summary>
        public static List<OtherWindow> OtherWindows()
        {
            var list = new List<OtherWindow>();
            try
            {
                var shell = QuillHost.Services?.Get<IVsUIShell>(typeof(SVsUIShell));
                if (shell == null || shell.GetDocumentWindowEnum(out IEnumWindowFrames frames) < 0 || frames == null) return list;
                var mine = OpenStates().Select(s => s.Window.Frame).Where(f => f != null).ToList();
                var one = new IVsWindowFrame[1];
                int n = 0;
                while (frames.Next(1, one, out uint fetched) >= 0 && fetched == 1 && n++ < 500)
                {
                    var frame = one[0];
                    if (frame == null || mine.Any(f => ReferenceEquals(f, frame) || f.Equals(frame))) continue;
                    string path = FrameProps.GetString(frame, FrameProps.MkDocument) ?? "";
                    string name = FrameProps.FileName(frame);
                    if (string.IsNullOrEmpty(name)) name = FrameProps.SafeFileName(path);
                    if (string.IsNullOrEmpty(name)) continue;
                    list.Add(new OtherWindow
                    {
                        Frame = frame,
                        Record = new TabRecord { Id = "other:" + n, Name = name, SsmsName = name, File = Path.IsPathRooted(path) ? path : "" },
                    });
                }
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("tabs-other:" + ex.GetType().Name, "Tabs: listing the other document windows failed: " + ex.Message);
            }
            return list;
        }

        /// <summary>Brings an open window to the front.</summary>
        public static void Activate(TabState state)
        {
            try
            {
                state.Window.Frame?.Show();
            }
            catch (Exception ex)
            {
                QuillHost.SetStatus("Quill: could not switch to that window - " + ex.Message);
            }
        }

        /// <summary>
        /// Opens a closed window again: its file, or a new query window with its SQL, on the server it was closed on
        /// (never the active window's instead: not connected when nothing is connected to that server now).
        /// </summary>
        public static void Reopen(TabRecord record)
        {
            if (record == null || _store == null) return;
            var r = record.Clone();
            var connection = ClosedConnections.For(r, OpenStates());
            if (!string.IsNullOrEmpty(r.File) && Path.IsPathRooted(r.File) && File.Exists(r.File) && !IsTempQueryFile(r.File))
            {
                Adopt(r);
                if (ClosedConnections.OpenWith(connection, () => OpenFile(r.File), out bool? newWindow))
                {
                    if (newWindow == false)
                    {
                        lock (Gate) _adopt = null;
                        QuillHost.SetStatus("Quill: " + Path.GetFileName(r.File) + " is already open.");
                    }
                    else
                    {
                        QuillHost.SetStatus(ReopenedOn(r, connection));
                    }
                    return;
                }
            }
            string text = _store.ReadText(r.Id);
            if (text == null)
            {
                QuillHost.SetStatus("Quill: that window's SQL was not kept.");
                return;
            }
            Adopt(r);
            if (connection != null)
            {
                QuillHost.SetStatus(History.QueryWindowOpener.OpenOn(text, connection, r.Server, r.Database));
            }
            else
            {
                // Not on the active window's server either: the new window is left not connected.
                string status = null;
                ClosedConnections.OpenWith(null, () =>
                {
                    status = History.QueryWindowOpener.Open(text, r.Server, r.Database);
                    return true;
                }, out _);
                QuillHost.SetStatus(status);
            }
            Recovered.RemoveAll(x => x.Id == r.Id);
            RaiseChanged();
        }

        /// <summary>Where a reopened file's window is: checked, since SSMS chose it when the connection could not be handed over.</summary>
        private static string ReopenedOn(TabRecord r, object connection)
        {
            string where = r.Server + (string.IsNullOrEmpty(r.Database) ? "" : "." + r.Database);
            var now = ClosedConnections.ServerOf(ClosedConnections.Of(SqlQueryWindow.ActiveDocView()));
            if (now.Length > 0 && r.Server.Length > 0 && !string.Equals(now, r.Server, StringComparison.OrdinalIgnoreCase))
                return "Quill: reopened on " + now + ", not " + r.Server + " where it was. Change the connection before running it.";
            if (connection != null) return "Quill: reopened on " + where;
            return r.Server.Length == 0
                ? "Quill: reopened (not connected)"
                : "Quill: reopened not connected: nothing is connected to " + r.Server + " now.";
        }

        /// <summary>The most recently closed window (Ctrl+Shift+T), not counting windows of an SSMS that ended.</summary>
        public static void ReopenLastClosed()
        {
            EnsureStarted();
            var store = _store;
            if (store == null) return;
            var open = new HashSet<string>(OpenStates().Select(s => s.Record.Id));
            var last = store.Load().Where(r => !r.IsOpen && !open.Contains(r.Id) && r.Length > 0).OrderByDescending(r => r.ClosedUtc).FirstOrDefault();
            if (last == null) QuillHost.SetStatus("Quill: no closed query windows to reopen.");
            else Reopen(last);
        }

        /// <summary>Forgets a closed window (Delete in the list).</summary>
        public static void Forget(TabRecord record)
        {
            var store = _store;
            if (store == null || record == null) return;
            Write(() => store.Delete(record.Id));
            ClosedConnections.Forget(record.Id);
            Recovered.RemoveAll(x => x.Id == record.Id);
        }

        private static void Adopt(TabRecord r)
        {
            lock (Gate)
            {
                _adopt = r;
                _adoptUntil = DateTime.UtcNow + AdoptWithin;
            }
        }

        private static bool OpenFile(string path)
        {
            try
            {
                var dte = SsmsConnection.Dte();
                if (dte == null) return false;
                dte.GetType().InvokeMember("ExecuteCommand", BindingFlags.InvokeMethod, null, dte, new object[] { "File.OpenFile", "\"" + path + "\"" });
                return true;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("tabs-openfile:" + ex.GetType().Name, "Tabs: File.OpenFile failed: " + ex.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- plumbing

        /// <summary>Runs store writes on a worker thread, one after another.</summary>
        private static void Write(Action work)
        {
            lock (Gate)
            {
                _writes = _writes.ContinueWith(_ =>
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex)
                    {
                        QuillHost.LogOnce("tabs-write:" + ex.GetType().Name, "Tabs: writing a window to the store failed: " + ex.Message);
                    }
                }, TaskScheduler.Default);
            }
        }

        private static void RaiseChanged()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("Tabs: change handler", ex);
            }
        }
    }
}
