using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core.Completion;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Snippets
{
    /// <summary>
    /// Snippets in one SQL editor view: inserts an expanded snippet (one undo unit, first placeholder selected) and
    /// then lets Tab move to the next placeholder (the last Tab goes to $end$), Shift+Tab to the previous one; Esc or
    /// moving the caret out of the snippet ends that (Esc after filling the placeholder's twins). Leaving a placeholder copies its text into the other
    /// placeholders with the same name, so "cursor_name" typed once fills every occurrence.
    /// Runs as a command handler after completion: Tab still commits an open list first.
    /// </summary>
    internal sealed class SnippetSession : IViewCommandHandler
    {
        /// <summary>VSStd2K ECMD_BACKTAB (Shift+Tab).</summary>
        private const uint BackTab = 5;

        private sealed class Field
        {
            public string Name;
            public ITrackingSpan Span;
        }

        private readonly IWpfTextView _view;
        private List<Field> _fields;
        private List<string> _stops;
        private ITrackingPoint _end;
        private ITrackingSpan _whole;
        private bool _moving;

        private SnippetSession(IWpfTextView view)
        {
            _view = view;
            _view.Caret.PositionChanged += OnCaretMoved;
            _view.Closed += OnClosed;
        }

        private bool Active => _fields != null;

        /// <summary>Hooks a SQL editor view (from FeatureHub.AttachView).</summary>
        public static void Attach(IWpfTextView view, SqlCommandFilter filter)
        {
            if (view == null || filter == null || view.Properties.ContainsProperty(typeof(SnippetSession))) return;
            var session = new SnippetSession(view);
            view.Properties.AddProperty(typeof(SnippetSession), session);
            filter.AddHandler(session);
        }

        /// <summary>
        /// Replaces the shortcut with the expansion as one undo unit, selects the first placeholder (or puts the caret
        /// at $end$), and starts placeholder navigation when the view has a session. False when the edit was refused.
        /// </summary>
        public static bool Insert(IWpfTextView view, SnippetExpansion e)
        {
            if (view == null || e == null) return false;
            var buffer = view.TextBuffer;
            ITextSnapshot after;
            var history = EditorFormatter.GetUndoHistory(buffer);
            using (var transaction = history?.CreateTransaction("Quill snippet"))
            {
                using (var edit = buffer.CreateEdit())
                {
                    edit.Replace(new Span(e.Start, e.Length), e.NewText);
                    after = edit.Apply();
                    if (edit.Canceled)
                    {
                        transaction?.Cancel();
                        return false;
                    }
                }
                transaction?.Complete();
            }

            SnippetSession session = null;
            view.Properties.TryGetProperty(typeof(SnippetSession), out session);
            session?.Stop();
            var now = buffer.CurrentSnapshot;
            var caret = new SnapshotPoint(after, Clamp(e.Caret, after)).TranslateTo(now, PointTrackingMode.Positive);
            if (e.SelectionLength > 0)
            {
                var span = new SnapshotSpan(after, Clamp(e.Caret, after), Math.Min(e.SelectionLength, after.Length - Clamp(e.Caret, after)));
                Select(view, span.TranslateTo(now, SpanTrackingMode.EdgeInclusive));
            }
            else
            {
                ClearSelection(view);
                view.Caret.MoveTo(caret);
                view.Caret.EnsureVisible();
            }
            session?.Begin(e, after);
            return true;
        }

        // ---------------------------------------------------------------- IViewCommandHandler

        public bool TryExec(Guid group, uint id, IntPtr pvaIn, Func<int> next, out int hr)
        {
            hr = HResult.S_OK;
            if (!Active || group != Guids.VSStd2K) return false;
            switch (id)
            {
                case Std2KCmd.Tab:
                    return Move(+1);
                case BackTab:
                    return Move(-1);
                case Std2KCmd.Cancel:
                    // Esc keeps what was typed: the placeholder's twins get it too, as with Tab.
                    var field = FieldAt(_view.TextBuffer.CurrentSnapshot, _view.Caret.Position.BufferPosition.Position);
                    if (field != null) Sync(field);
                    Stop();
                    return false;
            }
            return false;
        }

        public void AfterTypeChar(char ch)
        {
        }

        public bool QueryStatus(Guid group, ref OLECMD cmd) => false;

        // ---------------------------------------------------------------- navigation

        private void Begin(SnippetExpansion e, ITextSnapshot after)
        {
            Stop();
            if (e.Fields == null || e.Fields.Count == 0) return;
            _fields = e.Fields.Select(f => new Field
            {
                Name = f.Name,
                Span = after.CreateTrackingSpan(Clamp(f.Start, after), Math.Max(0, Math.Min(f.Length, after.Length - Clamp(f.Start, after))), SpanTrackingMode.EdgeInclusive),
            }).ToList();
            _stops = _fields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _end = after.CreateTrackingPoint(Clamp(e.End, after), PointTrackingMode.Positive);
            int start = Clamp(e.Start, after);
            _whole = after.CreateTrackingSpan(start, Math.Min(e.NewText.Length, after.Length - start), SpanTrackingMode.EdgeInclusive);
        }

        private void Stop()
        {
            _fields = null;
            _stops = null;
            _end = null;
            _whole = null;
        }

        /// <summary>Tab / Shift+Tab: copies the current placeholder into its twins, then selects the next or previous one.</summary>
        private bool Move(int delta)
        {
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            int caret = _view.Caret.Position.BufferPosition.Position;
            var whole = _whole.GetSpan(snapshot);
            if (caret < whole.Start.Position || caret > whole.End.Position)
            {
                Stop();
                return false;
            }
            var current = FieldAt(snapshot, caret);
            int index = current != null ? _stops.FindIndex(n => string.Equals(n, current.Name, StringComparison.OrdinalIgnoreCase)) : -1;
            if (current != null) Sync(current);

            _moving = true;
            try
            {
                snapshot = _view.TextBuffer.CurrentSnapshot;
                int next = index < 0 ? (delta > 0 ? 0 : _stops.Count - 1) : index + delta;
                if (next < 0) next = 0;
                if (next >= _stops.Count)
                {
                    var end = _end.GetPoint(snapshot);
                    ClearSelection(_view);
                    _view.Caret.MoveTo(end);
                    _view.Caret.EnsureVisible();
                    Stop();
                    return true;
                }
                var field = _fields.First(f => string.Equals(f.Name, _stops[next], StringComparison.OrdinalIgnoreCase));
                Select(_view, field.Span.GetSpan(snapshot));
                return true;
            }
            finally
            {
                _moving = false;
            }
        }

        /// <summary>The placeholder occurrence the caret is in (or at an edge of).</summary>
        private Field FieldAt(ITextSnapshot snapshot, int caret)
        {
            foreach (var f in _fields)
            {
                var span = f.Span.GetSpan(snapshot);
                if (caret >= span.Start.Position && caret <= span.End.Position) return f;
            }
            return null;
        }

        /// <summary>Gives every other occurrence of the placeholder's name the same text (one undo unit).</summary>
        private void Sync(Field source)
        {
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            string text = source.Span.GetText(snapshot);
            var twins = _fields.Where(f => f != source && string.Equals(f.Name, source.Name, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Span.GetSpan(snapshot))
                .Where(s => s.GetText() != text)
                .ToList();
            if (twins.Count == 0) return;
            var buffer = _view.TextBuffer;
            var history = EditorFormatter.GetUndoHistory(buffer);
            _moving = true;
            try
            {
                using (var transaction = history?.CreateTransaction("Quill snippet placeholder"))
                {
                    using (var edit = buffer.CreateEdit())
                    {
                        foreach (var span in twins) edit.Replace(span.Span, text);
                        edit.Apply();
                        if (edit.Canceled)
                        {
                            transaction?.Cancel();
                            return;
                        }
                    }
                    transaction?.Complete();
                }
            }
            finally
            {
                _moving = false;
            }
        }

        private static void Select(ITextView view, SnapshotSpan span)
        {
            if (span.Length == 0)
            {
                ClearSelection(view);
                view.Caret.MoveTo(span.Start);
            }
            else
            {
                view.Selection.Select(span, false);
                view.Caret.MoveTo(span.End);
            }
            view.Caret.EnsureVisible();
        }

        /// <summary>
        /// Clears only a real selection. ViEmu treats any selection change it did not make as an outside edit
        /// and resets its caret, so an empty selection is left alone.
        /// </summary>
        private static void ClearSelection(ITextView view)
        {
            if (!view.Selection.IsEmpty) view.Selection.Clear();
        }

        private static int Clamp(int offset, ITextSnapshot snapshot) => Math.Max(0, Math.Min(offset, snapshot.Length));

        // ---------------------------------------------------------------- events

        /// <summary>The caret left the snippet (click, arrow keys, ViEmu motion): stop treating Tab specially.</summary>
        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            try
            {
                if (!Active || _moving) return;
                var whole = _whole.GetSpan(e.NewPosition.BufferPosition.Snapshot);
                int caret = e.NewPosition.BufferPosition.Position;
                if (caret < whole.Start.Position || caret > whole.End.Position) Stop();
            }
            catch (Exception ex)
            {
                Log.Error("snippet caret moved", ex);
                Stop();
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            Stop();
            _view.Caret.PositionChanged -= OnCaretMoved;
            _view.Closed -= OnClosed;
        }
    }
}
