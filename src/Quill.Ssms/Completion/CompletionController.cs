using System;
using System.Linq;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Quill.Ssms.Interop;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// Completion for one SQL editor view, driven by <see cref="SqlCommandFilter"/>:
    /// - opens the list after a word starts, after "." and after FROM/JOIN/ON/EXEC/... + space (with the
    ///   configured delay), or on Ctrl+Space / Ctrl+J;
    /// - Tab commits the selected item; Enter commits too and adds the new line when the word was typed in full;
    /// - Tab with no list expands "*" into columns and "alter procedure name" into the definition (a hint says so
    ///   when the caret rests after such a "*": StarExpansionHint);
    /// - a snippet item inserts its expansion (Features.Snippets.SnippetSession); with "commit snippets immediately"
    ///   Tab right after a complete shortcut expands it without the list;
    /// - resting the mouse on an item shows its tooltip without selecting it (CompletionHoverPreview).
    /// </summary>
    internal sealed class CompletionController
    {
        /// <summary>AfterName: a space after a name, which opens the list only for a joined table's ON conditions.</summary>
        private enum Trigger { None, Word, Dot, Keyword, AfterName }

        private static readonly string[] ListAfterKeywords =
        {
            "FROM", "JOIN", "APPLY", "ON", "EXEC", "EXECUTE", "UPDATE", "INTO", "PROC", "PROCEDURE", "FUNCTION", "VIEW",
            "TRIGGER", "USE", "TABLE", "TO", "MEMBER", "TRANSFER", "AUTHORIZATION", "DATABASE", "REFERENCES",
        };

        private readonly IWpfTextView _view;
        private readonly ICompletionBroker _broker;
        private readonly DispatcherTimer _timer;
        private ICompletionSession _session;
        private QuillCompletionSet _set;
        private bool _setWasPending;
        /// <summary>The tables the open list was built from (null: not loaded yet).</summary>
        private DatabaseModel _setModel;
        /// <summary>
        /// Where the word starts whose list should come back, or null: it ran out of matches while the database was
        /// still loading (back once the tables are here), or the editor closed it, such as when something took the
        /// focus for a moment (back with the next letter, or with the focus).
        /// </summary>
        private ITrackingPoint _waitingWord;
        private bool _waitingForTables;
        private int _waitingCaret;
        private DateTime _waitingSinceUtc;
        /// <summary>Filtering: the editor closes a list by itself when nothing is left in it.</summary>
        private bool _filtering;
        private readonly DateTime _openedUtc = DateTime.UtcNow;
        private int _closedByEditor;
        private Trigger _pending;
        private int _pendingStart;
        private SsmsConnection _connection;
        private string _caption;
        private readonly StarExpansionHint _hint;

        public CompletionController(IWpfTextView view, ICompletionBroker broker)
        {
            _view = view;
            _broker = broker;
            _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += OnTimer;
            _view.GotAggregateFocus += OnFocus;
            _view.LostAggregateFocus += OnLostFocus;
            _view.Caret.PositionChanged += OnCaretMoved;
            _view.Closed += OnClosed;
            MetadataService.Loaded += OnMetadataLoaded;
            _hint = new StarExpansionHint(view, () => Active, CanExpandStar);
            // Warm the cache for the window that is being opened.
            _view.VisualElement.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)Prefetch);
        }

        private static CompletionSettings Settings => QuillHost.Engine.Settings.Completion;

        public bool Enabled => Settings.Enabled && _broker != null;

        private bool Active => _session != null && !_session.IsDismissed;

        /// <summary>The completion list is open (Tab and Enter are its own then).</summary>
        internal bool ListOpen => Active;

        private int Caret => _view.Caret.Position.BufferPosition.Position;

        // ---------------------------------------------------------------- commands

        /// <summary>
        /// Handles an editor command before it reaches the next target. True means it was fully handled and
        /// <paramref name="hr"/> is the result; false means let it run normally.
        /// </summary>
        public bool TryHandle(uint id, Func<int> next, out int hr)
        {
            hr = HResult.S_OK;
            switch (id)
            {
                case Std2KCmd.Tab:
                    if (Settings.CommitSnippetsImmediately && !(Active && _set != null && _set.UserNavigated) && TryExpandSnippet()) return true;
                    if (Active)
                    {
                        if (Commit(viaEnter: false, out _)) return true;
                        return false;
                    }
                    return TryExpand();

                case Std2KCmd.Return:
                    if (!Active) return false;
                    if (Commit(viaEnter: true, out bool newLine))
                    {
                        if (newLine) hr = next();
                        return true;
                    }
                    return false;

                case Std2KCmd.Cancel:
                    _waitingWord = null;
                    if (!Active)
                    {
                        _timer.Stop();
                        return false;
                    }
                    Dismiss();
                    return true;

                case Std2KCmd.Up:
                case Std2KCmd.Down:
                case Std2KCmd.PageUp:
                case Std2KCmd.PageDown:
                    if (!Active || _set == null) return false;
                    int page = Math.Max(1, (int)(_view.ViewportHeight / Math.Max(1, _view.LineHeight)) / 2);
                    _set.Move(id == Std2KCmd.Up ? -1 : id == Std2KCmd.Down ? 1 : id == Std2KCmd.PageUp ? -page : page);
                    return true;

                case Std2KCmd.CompleteWord:
                case Std2KCmd.ShowMemberList:
                    // Ctrl+Space always opens the list, even for a single match (SQL Complete does the same).
                    Dismiss();
                    Show(explicitRequest: true);
                    return true;

                case Std2KCmd.Backspace:
                case Std2KCmd.Delete:
                    if (!Active) return false;
                    hr = next();
                    AfterEdit();
                    return true;

                case Std2KCmd.Left:
                case Std2KCmd.Right:
                case Std2KCmd.Home:
                case Std2KCmd.End:
                case Std2KCmd.Bol:
                case Std2KCmd.Eol:
                    _waitingWord = null;
                    if (Active) Dismiss();
                    _timer.Stop();
                    return false;
            }
            return false;
        }

        /// <summary>Before a character is inserted: a non-word character closes the list (nothing is committed).</summary>
        public void BeforeTypeChar(char ch)
        {
            if (IsWordChar(ch)) return;
            _waitingWord = null;
            if (Active) Dismiss();
        }

        /// <summary>After a character was inserted: filter the open list, or schedule a new one.</summary>
        public void AfterTypeChar(char ch)
        {
            if (Active)
            {
                AfterEdit();
                return;
            }
            if (!Settings.AutoListMembers) return;
            if (_waitingWord != null && IsWordChar(ch))
            {
                _waitingCaret = Caret;
                if (Resume(typed: true)) return;
            }
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            int caret = Caret;
            if (ch == '.')
            {
                // alias. / schema. / [name]. - not 1.5
                int b = caret - 2;
                if (b >= 0 && (snapshot[b] == ']' || IsWordChar(snapshot[b])))
                {
                    int w = b;
                    while (w > 0 && IsWordChar(snapshot[w - 1])) w--;
                    if (snapshot[b] == ']' || !char.IsDigit(snapshot[w])) Schedule(Trigger.Dot, caret);
                }
                return;
            }
            if (IsWordStartChar(ch) || char.IsDigit(ch))
            {
                int before = caret - 2;
                bool startsWord = before < 0 || !IsWordChar(snapshot[before]);
                if (startsWord) Schedule(Trigger.Word, caret - 1);
                return;
            }
            if (ch == ' ')
            {
                if (KeywordBefore(snapshot, caret - 1)) Schedule(Trigger.Keyword, caret);
                else if (caret >= 2 && (IsWordChar(snapshot[caret - 2]) || snapshot[caret - 2] == ']')) Schedule(Trigger.AfterName, caret);
            }
        }

        private void AfterEdit()
        {
            if (!Active || _set == null) return;
            var span = _set.ApplicableTo.GetSpan(_view.TextBuffer.CurrentSnapshot);
            int caret = Caret;
            if (caret < span.Start.Position || caret > span.End.Position)
            {
                Dismiss();
                return;
            }
            // With nothing left to list the editor closes the session inside Filter, which clears these fields.
            var session = _session;
            var set = _set;
            var model = _setModel;
            bool pending = _setWasPending;
            int before = set.Completions.Count;
            _filtering = true;
            try
            {
                session.Filter();
            }
            finally
            {
                _filtering = false;
            }
            if (!session.IsDismissed && set.Completions.Count > 0)
            {
                set.SelectBestMatch();
                // The popup only fits itself to the list when the list's size changes, and a list held to the popup's
                // size by its scroll bar never does: with more items it stayed a row or two tall. Measure it again.
                if (set.Completions.Count != before) _view.QueueSpaceReservationStackRefresh();
                return;
            }
            Dismiss();

            // Right after connecting, nothing can match because the tables were not loaded when the list was made,
            // or were those of the database the window was on a moment before.
            if (!Settings.AutoListMembers) return;
            var now = CurrentModel();
            if (now != null && !ReferenceEquals(now, model)) Show(explicitRequest: false);
            else if (now == null && pending) WaitToResume(span.Start.Position, forTables: true);
        }

        // ---------------------------------------------------------------- bringing the list back

        private DatabaseModel CurrentModel() =>
            Metadata(QuillHost.Engine, _view.TextBuffer.CurrentSnapshot.GetText(), Caret)?.Current;

        private void WaitToResume(int wordStart, bool forTables)
        {
            _waitingWord = _view.TextBuffer.CurrentSnapshot.CreateTrackingPoint(wordStart, PointTrackingMode.Negative);
            _waitingForTables = forTables;
            _waitingCaret = Caret;
            _waitingSinceUtc = DateTime.UtcNow;
        }

        /// <summary>
        /// Lists again for the word that was waiting if it is still being typed: a letter was just
        /// <paramref name="typed"/> into it, or the caret is where the typing left it.
        /// </summary>
        private bool Resume(bool typed)
        {
            if (_waitingWord == null || Active || _view.IsClosed) return false;
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            int start = _waitingWord.GetPosition(snapshot), caret = Caret;
            bool typing = caret >= start && (typed || (caret == _waitingCaret && _view.HasAggregateFocus));
            for (int i = start; typing && i < caret; i++)
                if (!IsWordChar(snapshot[i]) && !(i == start && snapshot[i] == '[')) typing = false;
            if (!typing)
            {
                _waitingWord = null;
                return false;
            }
            if (_waitingForTables && CurrentModel() == null) return false;
            Show(explicitRequest: false, afterKeyword: caret == start);
            return Active;
        }

        // ---------------------------------------------------------------- triggering

        private void Schedule(Trigger trigger, int start)
        {
            _pending = trigger;
            _pendingStart = start;
            _timer.Stop();
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(0, Settings.TriggerDelayMs));
            _timer.Start();
        }

        private void OnTimer(object sender, EventArgs e)
        {
            _timer.Stop();
            var trigger = _pending;
            _pending = Trigger.None;
            try
            {
                if (trigger == Trigger.None || Active || _view.IsClosed) return;
                // Still typing the same word (or nothing but word characters since the trigger)?
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                int caret = Caret;
                if (caret < _pendingStart || caret > snapshot.Length) return;
                for (int i = _pendingStart; i < caret; i++)
                    if (!IsWordChar(snapshot[i]) && !(i == _pendingStart && snapshot[i] == '[')) return;
                if (trigger == Trigger.Word && caret == _pendingStart) return;
                // "from 3pl" names a table, "where x = 3" does not: only the engine can tell.
                bool digit = trigger == Trigger.Word && char.IsDigit(snapshot[_pendingStart]);
                Show(explicitRequest: false, afterKeyword: trigger == Trigger.Keyword, afterName: trigger == Trigger.AfterName, nameFrom: digit ? _pendingStart : -1);
            }
            catch (Exception ex)
            {
                Log.Error("completion trigger", ex);
            }
        }

        private static bool KeywordBefore(ITextSnapshot snapshot, int spaceAt)
        {
            int end = spaceAt;
            int start = end;
            while (start > 0 && IsWordChar(snapshot[start - 1])) start--;
            if (start == end) return false;
            if (start > 0 && (snapshot[start - 1] == '.' || snapshot[start - 1] == '@' || snapshot[start - 1] == '[')) return false;
            string word = snapshot.GetText(start, end - start);
            return ListAfterKeywords.Any(k => string.Equals(k, word, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Clauses worth opening the list for right after "keyword + space" (not "set nocount on ").</summary>
        private static readonly string[] KeywordTriggerClauses = { "TableName", "JoinCondition", "ExecTarget", "AlterTarget", "Database", "ObjectName", "SchemaName", "Principal" };

        /// <param name="nameFrom">A digit that starts the word, or -1: no list unless a name starts there.</param>
        /// <param name="afterName">A space after a name: a list only when it offers a joined table's ON conditions.</param>
        private void Show(bool explicitRequest, bool afterKeyword = false, int nameFrom = -1, bool afterName = false)
        {
            _hint.Hide();
            _waitingWord = null;
            var engine = QuillHost.Engine;
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            string text = snapshot.GetText();
            int caret = Caret;
            var md = Metadata(engine, text, caret);
            var list = engine.Complete(text, caret, md);
            bool loading = list.MetadataPending && md != null;
            if (nameFrom >= 0 && list.ReplaceStart != nameFrom) return;
            if (afterName && (list.Clause != "AfterSource" || !list.Items.Any(i => i.Kind == CompletionKind.Join))) return;
            if (list.IsEmpty)
            {
                if (loading && Settings.AutoListMembers) WaitToResume(Math.Max(0, Math.Min(list.ReplaceStart, caret)), forTables: true);
                if (explicitRequest) QuillHost.SetStatus(md == null ? "Quill: no suggestions (no connection)" : "Quill: no suggestions here");
                return;
            }
            if (afterKeyword && Array.IndexOf(KeywordTriggerClauses, list.Clause) < 0) return;

            int start = Math.Max(0, Math.Min(list.ReplaceStart, caret));
            var applicable = snapshot.CreateTrackingSpan(start, caret - start, SpanTrackingMode.EdgeInclusive);
            var set = new QuillCompletionSet(applicable, list.Items.Select(i => new QuillCompletion(i)).ToList(), Settings);
            if (set.Completions.Count == 0)
            {
                if (loading && Settings.AutoListMembers) WaitToResume(start, forTables: true);
                return;
            }

            var session = _broker.CreateCompletionSession(_view, snapshot.CreateTrackingPoint(caret, PointTrackingMode.Positive), true);
            if (session == null)
            {
                QuillHost.LogOnce("completion-no-session", "Completion: the editor does not allow a list here now");
                return;
            }
            session.Properties.AddProperty(typeof(QuillCompletionSet), set);
            session.Dismissed += OnSessionDismissed;
            session.Committed += OnSessionCommitted;
            _session = session;
            _set = set;
            _setWasPending = list.MetadataPending;
            _setModel = md?.Current;
            session.Start();
            if (session.IsDismissed)
            {
                _session = null;
                _set = null;
                return;
            }
            if (session.SelectedCompletionSet != set) session.SelectedCompletionSet = set;
            set.SelectBestMatch();
            CompletionHoverPreview.Attach(session, Settings.HoverPreviewDelayMs);
            CompletionClicks.Attach(session, Choose);
            if (loading) QuillHost.SetStatus("Quill: loading database objects...");
        }

        private void OnSessionDismissed(object sender, EventArgs e)
        {
            if (sender is ICompletionSession s)
            {
                s.Dismissed -= OnSessionDismissed;
                s.Committed -= OnSessionCommitted;
            }
            if (!ReferenceEquals(sender, _session)) return;
            var set = _set;
            bool pending = _setWasPending;
            _session = null;
            _set = null;
            if (_filtering || set == null || _view.IsClosed) return;
            try
            {
                // Closed by the editor, not by Quill (Dismiss forgets the session first). If the caret is still in
                // the word, whoever is typing did not ask for that.
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                var span = set.ApplicableTo.GetSpan(snapshot);
                int caret = Caret;
                if (caret < span.Start.Position || caret > span.End.Position) return;
                if (Settings.AutoListMembers) WaitToResume(span.Start.Position, forTables: false);
                var age = DateTime.UtcNow - _openedUtc;
                if (_closedByEditor++ < 20)
                    Log.Write($"Completion: the editor closed the list {age.TotalSeconds:0.0} s after the window opened (focus in the editor: {(_view.HasAggregateFocus ? "yes" : "no")}, {FocusInfo.Now()}, tables loaded: {(pending ? "no" : "yes")}), from {FocusInfo.Callers()}");
            }
            catch (Exception ex)
            {
                Log.Error("completion closed by the editor", ex);
            }
        }

        /// <summary>An item picked with the mouse: the editor inserts it and closes the list, which is as it should be.</summary>
        private void OnSessionCommitted(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _session)) return;
            _session = null;
            _set = null;
        }

        private void Dismiss()
        {
            var s = _session;
            _session = null;
            _set = null;
            if (s != null && !s.IsDismissed) s.Dismiss();
        }

        // ---------------------------------------------------------------- commit and expand

        /// <summary>An item double-clicked in the list: selected and inserted, as Tab inserts it.</summary>
        private void Choose(Completion completion)
        {
            var set = _set;
            if (set == null || _session == null || _session.IsDismissed || !(completion is QuillCompletion)) return;
            set.SelectionStatus = new CompletionSelectionStatus(completion, true, true);
            Commit(viaEnter: false, out _);
        }

        /// <summary>Inserts the selected item. False when nothing is really selected (the list is just closed).</summary>
        private bool Commit(bool viaEnter, out bool newLine)
        {
            newLine = false;
            var set = _set;
            var status = set?.SelectionStatus;
            if (!(status?.Completion is QuillCompletion chosen) || !(status.IsSelected || set.UserNavigated))
            {
                Dismiss();
                return false;
            }
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            var span = set.ApplicableTo.GetSpan(snapshot);
            string typed = set.Typed;
            int end = span.End.Position;
            while (end < snapshot.Length && IsWordChar(snapshot[end])) end++;
            if (span.Length > 0 && snapshot[span.Start.Position] == '[' && end < snapshot.Length && snapshot[end] == ']') end++;
            Dismiss();

            var item = chosen.Item;
            if (item.Kind == CompletionKind.Snippet && item.Snippet != null)
            {
                // Enter commits a snippet without adding a line: the caret is on its first placeholder.
                var expansion = QuillHost.Engine.ExpandSnippet(snapshot.GetText(), span.Start.Position, end - span.Start.Position, item.Snippet);
                if (expansion != null)
                {
                    InsertSnippet(expansion);
                    return true;
                }
            }
            newLine = viaEnter && Settings.NewLineOnEnterAfterFullWord &&
                (string.Equals(typed, item.InsertText, StringComparison.OrdinalIgnoreCase) || string.Equals(typed, item.Label, StringComparison.OrdinalIgnoreCase));
            // A table picked after JOIN ends with a space for its ON conditions, unless Enter starts a new line instead.
            string insert = newLine && item.ThenList ? item.InsertText.TrimEnd(' ') : item.InsertText;
            Replace(span.Start.Position, end - span.Start.Position, insert, span.Start.Position + Math.Min(item.CaretOffset ?? insert.Length, insert.Length), "Quill completion");
            if (item.ThenList && !newLine && Settings.AutoListMembers) Schedule(Trigger.AfterName, Caret);
            // An ALTER target commits just its name; the hint then offers Tab for the definition.
            return true;
        }

        /// <summary>Tab right after a snippet shortcut (completion.commitSnippetsImmediately).</summary>
        private bool TryExpandSnippet()
        {
            try
            {
                if (!_view.Selection.IsEmpty) return false;
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                int caret = Caret;
                if (caret == 0 || !IsWordChar(snapshot[caret - 1]) || (caret < snapshot.Length && IsWordChar(snapshot[caret]))) return false;
                var expansion = QuillHost.Engine.ExpandSnippetAtCaret(snapshot.GetText(), caret);
                if (expansion == null) return false;
                Dismiss();
                InsertSnippet(expansion);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("snippet expand", ex);
                return false;
            }
        }

        private void InsertSnippet(SnippetExpansion expansion)
        {
            if (!Features.Snippets.SnippetSession.Insert(_view, expansion)) return;
            // "select * from " ends where a table name goes: open the list as if "from " had just been typed.
            if (expansion.Fields.Count > 0 || !Settings.AutoListMembers) return;
            var now = _view.TextBuffer.CurrentSnapshot;
            int caret = Caret;
            if (caret > 0 && now[caret - 1] == ' ' && KeywordBefore(now, caret - 1)) Schedule(Trigger.Keyword, caret);
        }

        /// <summary>For the "Press Tab to ..." hint: what would Tab expand at the caret ("*", an ALTER target, an EXEC procedure)?</summary>
        private ExpansionKind CanExpandStar(string text, int caret)
        {
            if (!Enabled) return ExpansionKind.None;
            var engine = QuillHost.Engine;
            return engine.ExpansionAt(text, caret, Metadata(engine, text, caret));
        }

        private bool TryExpand()
        {
            try
            {
                var engine = QuillHost.Engine;
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                if (!_view.Selection.IsEmpty) return false;
                string text = snapshot.GetText();
                int caret = Caret;
                // Cheap check first: only "*" or a word right before the caret can expand.
                if (caret == 0 || !(text[caret - 1] == '*' || IsWordChar(text[caret - 1]) || text[caret - 1] == ']')) return false;
                var edit = engine.ExpandAtCaret(text, caret, Metadata(engine, text, caret));
                if (edit == null) return false;
                Replace(edit.Start, edit.Length, edit.NewText, edit.Caret, "Quill expand");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("expand", ex);
                return false;
            }
        }

        private void Replace(int start, int length, string newText, int caretAfter, string undoName)
        {
            var buffer = _view.TextBuffer;
            var history = EditorFormatter.GetUndoHistory(buffer);
            using (var transaction = history?.CreateTransaction(undoName))
            {
                using (var edit = buffer.CreateEdit())
                {
                    edit.Replace(new Span(start, length), newText);
                    edit.Apply();
                    if (edit.Canceled)
                    {
                        transaction?.Cancel();
                        return;
                    }
                }
                transaction?.Complete();
            }
            var now = buffer.CurrentSnapshot;
            _view.Caret.MoveTo(new SnapshotPoint(now, Math.Max(0, Math.Min(caretAfter, now.Length))));
            _view.Caret.EnsureVisible();
        }

        // ---------------------------------------------------------------- metadata

        /// <summary>The window's metadata for other features (parameter info, highlights): same rules as completion. Null without a connection.</summary>
        internal ICompletionMetadata MetadataFor(string text, int caret) => Metadata(QuillHost.Engine, text, caret);

        private ICompletionMetadata Metadata(Quill.Core.QuillEngine engine, string text, int caret) =>
            QueryWindowMetadata.Resolve(engine, text, caret, ref _connection, ref _caption, out _, _view);

        private void Prefetch()
        {
            try
            {
                if (!Enabled || _view.IsClosed || !_view.HasAggregateFocus) return;
                var engine = QuillHost.Engine;
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                var md = Metadata(engine, snapshot.GetText(), Caret);
                _ = md?.Current;
                _ = md?.DatabaseNames;
            }
            catch (Exception ex)
            {
                Log.Error("completion prefetch", ex);
            }
        }

        private void OnFocus(object sender, EventArgs e) =>
            _view.VisualElement.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                Prefetch();
                try
                {
                    // Gone for a moment only (not another window and back): the list it closed comes back.
                    if (_waitingWord != null && !_waitingForTables && DateTime.UtcNow - _waitingSinceUtc < TimeSpan.FromSeconds(1.5)) Resume(typed: false);
                }
                catch (Exception ex)
                {
                    Log.Error("completion after the focus came back", ex);
                }
            }));

        private void OnLostFocus(object sender, EventArgs e) => _timer.Stop();

        /// <summary>
        /// The caret can move without an editor command (mouse click, ViEmu motions in normal mode): close the
        /// list once it leaves the word being completed.
        /// </summary>
        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            try
            {
                if (!Active || _set == null) return;
                var span = _set.ApplicableTo.GetSpan(_view.TextBuffer.CurrentSnapshot);
                int caret = e.NewPosition.BufferPosition.Position;
                if (caret < span.Start.Position || caret > span.End.Position) Dismiss();
            }
            catch (Exception ex)
            {
                Log.Error("completion caret moved", ex);
            }
        }

        private void OnMetadataLoaded(object sender, EventArgs e)
        {
            QuillHost.OnUiThread(() =>
            {
                if (_view.IsClosed) return;
                QuillHost.SetStatus("Quill: database objects loaded");
                try
                {
                    if (!Active)
                    {
                        if (_waitingForTables) Resume(typed: false);
                        return;
                    }
                    // The open list was built without the database: rebuild it if it is this one that loaded.
                    if (!_setWasPending || CurrentModel() == null) return;
                    Dismiss();
                    Show(explicitRequest: false);
                }
                catch (Exception ex)
                {
                    Log.Error("completion after loading", ex);
                }
            });
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _timer.Stop();
            _view.GotAggregateFocus -= OnFocus;
            _view.LostAggregateFocus -= OnLostFocus;
            _view.Caret.PositionChanged -= OnCaretMoved;
            _view.Closed -= OnClosed;
            MetadataService.Loaded -= OnMetadataLoaded;
        }

        // ---------------------------------------------------------------- characters

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';

        private static bool IsWordStartChar(char c) => char.IsLetter(c) || c == '_' || c == '@' || c == '#' || c == '[';
    }
}
