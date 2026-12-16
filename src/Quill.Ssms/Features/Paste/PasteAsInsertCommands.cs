using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core.Results;

namespace Quill.Ssms.Features.Paste
{
    /// <summary>
    /// Paste as INSERT and Paste as INSERT into #Temp (SQL editor context menu): rows copied from a results grid
    /// (Copy with Headers, or Copy) go into the editor as INSERT statements, the table's name selected so typing
    /// names it. The commands show only while the clipboard holds rows; that is worked out once per clipboard change.
    /// </summary>
    internal static class PasteAsInsertCommands
    {
        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        private static uint _checkedSequence;
        private static bool _hasRows;

        /// <summary>True when the clipboard holds rows to paste and a SQL editor is active.</summary>
        public static bool CanPaste()
        {
            try
            {
                if (ActiveView() == null) return false;
                uint sequence = GetClipboardSequenceNumber();
                if (sequence != _checkedSequence || sequence == 0)
                {
                    _checkedSequence = sequence;
                    _hasRows = CopiedRows.Parse(ClipboardText()) != null;
                }
                return _hasRows;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void Paste(bool tempTable)
        {
            var view = ActiveView();
            if (view == null) return;
            string clipboard = ClipboardText();
            if (string.IsNullOrEmpty(clipboard))
            {
                QuillHost.SetStatus("Quill: the clipboard holds no text");
                return;
            }

            var snapshot = view.TextBuffer.CurrentSnapshot;
            var selection = view.Selection.IsEmpty ? new Span(view.Caret.Position.BufferPosition.Position, 0) : view.Selection.StreamSelectionSpan.SnapshotSpan.Span;
            Core.Completion.SnippetExpansion expansion;
            var cursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                expansion = QuillHost.Engine.PasteAsInsert(clipboard, tempTable, snapshot.GetText(), selection.Start, selection.Length);
            }
            finally
            {
                Cursor.Current = cursor;
            }
            if (expansion == null)
            {
                QuillHost.SetStatus("Quill: the clipboard does not hold rows copied from a results grid");
                return;
            }
            if (Snippets.SnippetSession.Insert(view, expansion))
                QuillHost.SetStatus("Quill: pasted as INSERT - type the table's name, then Tab");
        }

        private static string ClipboardText()
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (ExternalException)
            {
                return null; // another program has the clipboard open
            }
        }

        private static IWpfTextView ActiveView() => QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView;
    }
}
