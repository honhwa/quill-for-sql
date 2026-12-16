using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Results;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms.Features.Paste
{
    /// <summary>
    /// Paste as INSERT and Paste as INSERT into #Temp (SQL editor context menu): rows copied from a results grid
    /// (Copy with Headers, or Copy) or a spreadsheet go into the editor as INSERT statements, after a window for the
    /// table and each column's name and type. Without a table named there, its name is a placeholder to type. The
    /// commands show only while the clipboard holds text that reads as rows; that is worked out once per clipboard
    /// change (again when the clipboard was busy).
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
                    string text = ClipboardText(out bool locked);
                    // Another program had the clipboard open: ask again next time rather than remember "no rows".
                    if (locked) return false;
                    _checkedSequence = sequence;
                    _hasRows = CopiedRows.Parse(text) != null;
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
            string clipboard = ClipboardText(out _);
            if (string.IsNullOrEmpty(clipboard))
            {
                QuillHost.SetStatus("Quill: the clipboard holds no text");
                return;
            }

            var engine = QuillHost.Engine;
            PastePlan plan;
            var cursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                plan = engine.PlanPaste(clipboard);
            }
            finally
            {
                Cursor.Current = cursor;
            }
            if (plan == null)
            {
                QuillHost.SetStatus("Quill: the clipboard does not hold rows copied from a results grid");
                return;
            }

            var snapshot = view.TextBuffer.CurrentSnapshot;
            string text = snapshot.GetText();
            int caret = view.Caret.Position.BufferPosition.Position;
            if (!PasteWindow.Ask(plan, tempTable, tempTable ? null : Tables(engine, text, caret, view))) return;

            var selection = view.Selection.IsEmpty ? new Span(caret, 0) : view.Selection.StreamSelectionSpan.SnapshotSpan.Span;
            Core.Completion.SnippetExpansion expansion;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                expansion = engine.PasteAsInsert(plan, tempTable, text, selection.Start, selection.Length);
            }
            finally
            {
                Cursor.Current = cursor;
            }
            if (expansion == null)
            {
                QuillHost.SetStatus("Quill: could not paste the rows as INSERT");
                return;
            }
            if (Snippets.SnippetSession.Insert(view, expansion))
                QuillHost.SetStatus(plan.Table.Length > 0 ? "Quill: pasted as INSERT into " + plan.Table : "Quill: pasted as INSERT - type the table's name, then Tab");
        }

        /// <summary>The query window's database's tables and views, when it is connected and they are loaded; else null.</summary>
        private static IList<DbObject> Tables(QuillEngine engine, string text, int caret, IWpfTextView view)
        {
            try
            {
                SsmsConnection connection = null;
                string caption = null;
                var metadata = QueryWindowMetadata.Resolve(engine, text, caret, ref connection, ref caption, out _, view);
                return metadata?.Current?.Objects;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("paste-tables", "Paste as INSERT: table names - " + ex.Message);
                return null;
            }
        }

        private static string ClipboardText(out bool locked)
        {
            locked = false;
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (ExternalException)
            {
                locked = true; // another program has the clipboard open
                return null;
            }
        }

        private static IWpfTextView ActiveView() => QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView;
    }
}
