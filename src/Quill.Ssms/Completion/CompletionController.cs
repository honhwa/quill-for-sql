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
    /// - Tab with no list expands "*" into columns and "alter procedure name" into the definition;
    /// - a snippet item inserts its expansion (Features.Snippets.SnippetSession); with "commit snippets immediately"
    ///   Tab right after a complete shortcut expands it without the list.
    /// </summary>
    internal sealed class CompletionController
    {
        private enum Trigger { None, Word, Dot, Keyword }

        private static readonly string[] ListAfterKeywords =
        {
            "FROM", "JOIN", "APPLY", "ON", "EXEC", "EXECUTE", "UPDATE", "INTO", "PROC", "PROCEDURE", "FUNCTION", "VIEW",
            "TRIGGER", "USE",
        };

        private readonly IWpfTextView _view;
        private readonly ICompletionBroker _broker;
        private readonly DispatcherTimer _timer;
        private ICompletionSession _session;
        private QuillCompletionSet _set;
        private bool _setWasPending;
        private Trigger _pending;
        private int _pendingStart;
        private SsmsConnection _connection;
        private string _caption;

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
            // Warm the cache for the window that is being opened.
            _view.VisualElement.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)Prefetch);
        }

        private static CompletionSettings Settings => QuillHost.Engine.Settings.Completion;

        public bool Enabled => Settings.Enabled && _broker != null;

        private bool Active => _session != null && !_session.IsDismissed;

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
                    Dismiss();
                    Show(explicitRequest: true, completeUnique: id == Std2KCmd.CompleteWord);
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
                    if (Active) Dismiss();
                    _timer.Stop();
                    return false;
            }
            return false;
        }

        /// <summary>Before a character is inserted: a non-word character closes the list (nothing is committed).</summary>
        public void BeforeTypeChar(char ch)
        {
            if (Active && !IsWordChar(ch)) Dismiss();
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
            if (IsWordStartChar(ch))
            {
                int before = caret - 2;
                bool startsWord = before < 0 || !IsWordChar(snapshot[before]);
                if (startsWord) Schedule(Trigger.Word, caret - 1);
                return;
            }
            if (ch == ' ' && KeywordBefore(snapshot, caret - 1))
                Schedule(Trigger.Keyword, caret);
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
            _session.Filter();
            _set.SelectBestMatch();
            if (_set.Completions.Count == 0) Dismiss();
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
                Show(explicitRequest: false, completeUnique: false, afterKeyword: trigger == Trigger.Keyword);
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
        private static readonly string[] KeywordTriggerClauses = { "TableName", "JoinCondition", "ExecTarget", "AlterTarget", "Database" };

        private void Show(bool explicitRequest, bool completeUnique, bool afterKeyword = false)
        {
            var engine = QuillHost.Engine;
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            string text = snapshot.GetText();
            int caret = Caret;
            var md = Metadata(engine, text, caret);
            var list = engine.Complete(text, caret, md);
            if (list.IsEmpty)
            {
                if (explicitRequest) QuillHost.SetStatus(md == null ? "Quill: no suggestions (no connection)" : "Quill: no suggestions here");
                return;
            }
            if (afterKeyword && Array.IndexOf(KeywordTriggerClauses, list.Clause) < 0) return;

            int start = Math.Max(0, Math.Min(list.ReplaceStart, caret));
            var applicable = snapshot.CreateTrackingSpan(start, caret - start, SpanTrackingMode.EdgeInclusive);
            var set = new QuillCompletionSet(applicable, list.Items.Select(i => new QuillCompletion(i)).ToList(), Settings);
            if (set.Completions.Count == 0) return;

            var session = _broker.CreateCompletionSession(_view, snapshot.CreateTrackingPoint(caret, PointTrackingMode.Positive), true);
            session.Properties.AddProperty(typeof(QuillCompletionSet), set);
            session.Dismissed += OnSessionDismissed;
            _session = session;
            _set = set;
            _setWasPending = list.MetadataPending;
            session.Start();
            if (session.IsDismissed)
            {
                _session = null;
                _set = null;
                return;
            }
            if (session.SelectedCompletionSet != set) session.SelectedCompletionSet = set;
            set.SelectBestMatch();
            if (list.MetadataPending && md != null) QuillHost.SetStatus("Quill: loading database objects...");

            if (completeUnique && set.Completions.Count == 1 && set.Typed.Length > 0) Commit(viaEnter: false, out _);
        }

        private void OnSessionDismissed(object sender, EventArgs e)
        {
            if (sender is ICompletionSession s) s.Dismissed -= OnSessionDismissed;
            if (ReferenceEquals(sender, _session))
            {
                _session = null;
                _set = null;
            }
        }

        private void Dismiss()
        {
            var s = _session;
            _session = null;
            _set = null;
            if (s != null && !s.IsDismissed) s.Dismiss();
        }

        // ---------------------------------------------------------------- commit and expand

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
            Replace(span.Start.Position, end - span.Start.Position, item.InsertText, span.Start.Position + (item.CaretOffset ?? item.InsertText.Length), "Quill completion");
            newLine = viaEnter && Settings.NewLineOnEnterAfterFullWord &&
                (string.Equals(typed, item.InsertText, StringComparison.OrdinalIgnoreCase) || string.Equals(typed, item.Label, StringComparison.OrdinalIgnoreCase));
            if (item.ExpandsDefinition && !viaEnter) TryExpand();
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

        private ICompletionMetadata Metadata(Quill.Core.QuillEngine engine, string text, int caret)
        {
            var c = SsmsConnection.Current() ?? _connection;
            if (c == null) return null;
            _connection = c;
            if (!c.Supported)
            {
                QuillHost.LogOnce("auth" + c.AuthenticationType, $"Completion: {c} - this authentication type is not supported yet; only keywords and script names are listed");
                return null;
            }
            string db = engine.DatabaseInUse(text, caret) ?? CurrentDatabase(c) ?? c.InitialDatabase;
            if (string.IsNullOrEmpty(db)) db = "master";
            return MetadataService.For(c, db);
        }

        /// <summary>The database selected for the window (from its caption, which follows the toolbar database box).</summary>
        private string CurrentDatabase(SsmsConnection c)
        {
            try
            {
                var dte = SsmsConnection.Dte();
                var window = SsmsConnection.Prop(dte, "ActiveWindow");
                var caption = SsmsConnection.Prop(window, "Caption") as string;
                if (caption != null && caption != _caption)
                {
                    _caption = caption;
                    QuillHost.LogOnce("caption:" + caption, "Completion: window caption '" + caption + "'");
                }
                return SsmsConnection.DatabaseFromCaption(caption, c.Server);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("caption-err", "Completion: reading the window caption failed: " + ex.Message);
                return null;
            }
        }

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
            _view.VisualElement.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)Prefetch);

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
                if (!Active || !_setWasPending) return;
                // The open list was built without the database: rebuild it now that it is here.
                Dismiss();
                Show(explicitRequest: false, completeUnique: false);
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
