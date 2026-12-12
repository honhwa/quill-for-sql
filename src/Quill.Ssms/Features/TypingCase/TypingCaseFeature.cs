using System;
using System.Windows.Threading;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.TypingCase
{
    /// <summary>
    /// Keyword case while typing (formatting.formatWordsWhileTyping): when a space, tab, line break, '(', ')',
    /// ',' or ';' finishes a keyword, function or type name, the word gets the profile's case. The decision is
    /// Core's (<see cref="QuillEngine.CaseWordBeforeCaret"/>); this class only applies it, as its own undo
    /// step ("Quill: Keyword case"), so one Undo restores the word as typed.
    /// </summary>
    internal static class TypingCaseFeature
    {
        public static void Attach(IWpfTextView view, SqlCommandFilter filter)
        {
            if (view == null || filter == null) return;
            filter.AddHandler(new TypingCaseHandler(view));
        }
    }

    /// <summary>One editor's typing-case hook. Everything is caught: on an error it logs once and turns itself off.</summary>
    internal sealed class TypingCaseHandler : IViewCommandHandler
    {
        private const string UndoName = "Quill: Keyword case";
        /// <summary>How far back (characters) the word may be from the caret; the gap is whitespace only.</summary>
        private const int MaxGap = 400;

        private readonly IWpfTextView _view;
        private bool _disabled;

        // The buffer's last change, recorded so AfterTypeChar can tell a real insertion from a TYPECHAR that
        // inserted nothing (ViEmu normal mode sends motions as TYPECHAR) or that something else rewrote.
        private int _lastVersion = -1;
        private int _lastPosition;
        private char _lastFirstChar;

        public TypingCaseHandler(IWpfTextView view)
        {
            _view = view;
            _view.TextBuffer.Changed += OnChanged;
            _view.Closed += OnClosed;
        }

        private static QuillEngine Engine => QuillHost.Engine;

        private bool On => !_disabled && !_view.IsClosed && Engine.Settings.Formatting.FormatWordsWhileTyping;

        private int Caret => _view.Caret.Position.BufferPosition.Position;

        // ---------------------------------------------------------------- IViewCommandHandler

        public bool TryExec(Guid group, uint id, IntPtr pvaIn, Func<int> next, out int hr)
        {
            hr = HResult.S_OK;
            if (group != Guids.VSStd2K || (id != Std2KCmd.Return && id != Std2KCmd.Tab)) return false;
            try
            {
                if (!On || !_view.Selection.IsEmpty) return false;
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                int caret = Caret;
                int wordEnd = WordEnd(snapshot, caret);
                if (wordEnd < 0 || !Engine.MayRecaseWord(WordBefore(snapshot, wordEnd))) return false;

                // Enter and Tab are not TYPECHAR: let the command run untouched (completion, snippets and smart
                // indent see it as usual) and look at what it inserted once it has finished.
                var point = snapshot.CreateTrackingPoint(wordEnd, PointTrackingMode.Negative);
                int version = snapshot.Version.VersionNumber;
                bool newline = id == Std2KCmd.Return;
                _view.VisualElement.Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)(() => AfterCommand(point, version, newline)));
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            return false;
        }

        public void AfterTypeChar(char ch)
        {
            try
            {
                if (!On || !QuillEngine.IsWordDelimiter(ch)) return;
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                int version = _lastVersion;
                _lastVersion = -1;
                // The newest change must be this character going in, with the caret right after it.
                if (version != snapshot.Version.VersionNumber || _lastFirstChar != ch) return;
                int caret = Caret;
                if (caret != _lastPosition + 1 || caret > snapshot.Length) return;
                Recase(snapshot, caret);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        public bool QueryStatus(Guid group, ref OLECMD cmd) => false;

        // ---------------------------------------------------------------- work

        private void OnChanged(object sender, TextContentChangedEventArgs e)
        {
            if (e.Changes.Count == 1 && e.Changes[0].NewLength > 0)
            {
                _lastVersion = e.AfterVersion.VersionNumber;
                _lastPosition = e.Changes[0].NewPosition;
                _lastFirstChar = e.Changes[0].NewText[0];
            }
            else
            {
                _lastVersion = -1;
            }
        }

        /// <summary>After Enter or Tab: recase when the command inserted whitespace right after the word.</summary>
        private void AfterCommand(ITrackingPoint wordEndPoint, int versionBefore, bool newline)
        {
            try
            {
                if (!On) return;
                var now = _view.TextBuffer.CurrentSnapshot;
                if (now.Version.VersionNumber == versionBefore) return; // nothing was inserted (vi motion, snippet field jump)
                int wordEnd = wordEndPoint.GetPosition(now);
                int caret = Caret;
                if (caret <= wordEnd || caret - wordEnd > MaxGap) return;
                var gap = now.GetText(wordEnd, caret - wordEnd);
                foreach (var c in gap)
                    if (!char.IsWhiteSpace(c)) return;
                if (newline != (gap.IndexOf('\n') >= 0)) return;
                Recase(now, caret);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private void Recase(ITextSnapshot snapshot, int caret)
        {
            int wordEnd = WordEnd(snapshot, caret);
            if (wordEnd < 0) return;
            var engine = Engine;
            if (!engine.MayRecaseWord(WordBefore(snapshot, wordEnd))) return; // cheap: no document text needed
            var edit = engine.CaseWordBeforeCaret(snapshot.GetText(0, caret), caret);
            if (!edit.HasValue) return;
            Apply(snapshot, edit.Value);
        }

        private void Apply(ITextSnapshot snapshot, TextEdit e)
        {
            var buffer = _view.TextBuffer;
            if (buffer.CurrentSnapshot.Version.VersionNumber != snapshot.Version.VersionNumber) return;
            if (e.Start < 0 || e.End > snapshot.Length || e.NewText.Length != e.Length) return;
            var span = new Span(e.Start, e.Length);
            // Only ever a change of case.
            if (!string.Equals(snapshot.GetText(span), e.NewText, StringComparison.OrdinalIgnoreCase)) return;
            if (buffer.IsReadOnly(span)) return;

            var history = EditorFormatter.GetUndoHistory(buffer);
            using (var transaction = history?.CreateTransaction(UndoName))
            {
                using (var edit = buffer.CreateEdit())
                {
                    edit.Replace(span, e.NewText);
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

        /// <summary>
        /// The end of the word before the caret: skips the character just typed when it is not whitespace,
        /// then any whitespace. -1 when there is no word character there.
        /// </summary>
        private static int WordEnd(ITextSnapshot snapshot, int caret)
        {
            if (caret <= 0 || caret > snapshot.Length) return -1;
            int end = caret;
            if (!char.IsWhiteSpace(snapshot[end - 1]) && QuillEngine.IsWordDelimiter(snapshot[end - 1])) end--;
            int limit = Math.Max(0, caret - MaxGap);
            while (end > limit && char.IsWhiteSpace(snapshot[end - 1])) end--;
            return end > 0 && IsWordChar(snapshot[end - 1]) ? end : -1;
        }

        private static string WordBefore(ITextSnapshot snapshot, int end)
        {
            int start = end;
            while (start > 0 && end - start <= 64 && IsWordChar(snapshot[start - 1])) start--;
            return snapshot.GetText(start, end - start);
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';

        private void Fail(Exception ex)
        {
            _disabled = true;
            Log.Error("keyword case while typing (turned off for this window)", ex);
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _view.TextBuffer.Changed -= OnChanged;
            _view.Closed -= OnClosed;
        }
    }
}
