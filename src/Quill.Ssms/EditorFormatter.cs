using System;
using System.Diagnostics;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Quill.Core;

namespace Quill.Ssms
{
    /// <summary>
    /// Runs a Quill engine operation on a text view and applies the result: one buffer edit inside an undo
    /// transaction named "Quill: Format", caret (and selection) kept on the same tokens via
    /// <see cref="FormatResult.MapOffset"/>, message in the status bar, syntax errors in the "Quill" pane.
    /// Runs on the UI thread (called from command handlers).
    /// </summary>
    internal static class EditorFormatter
    {
        private const string UndoName = "Quill: Format";

        public static void FormatDocument(ITextView view, string file) =>
            Run(view, file, "Format Document", (engine, text) => engine.FormatDocument(text, FormatNames.For(engine, text, 0, text.Length)), quiet: false);

        /// <summary>Format Selection; an empty selection formats the statement at the caret (Core widens ranges to statements).</summary>
        public static void FormatSelection(ITextView view, string file)
        {
            int start, length;
            if (view.Selection.IsEmpty)
            {
                start = view.Caret.Position.BufferPosition.Position;
                length = 0;
            }
            else
            {
                var span = view.Selection.StreamSelectionSpan.SnapshotSpan;
                start = span.Start.Position;
                length = span.Length;
            }
            Run(view, file, "Format Selection", (engine, text) => engine.FormatRange(text, start, length, FormatNames.For(engine, text, start, start + length)), quiet: false);
        }

        public static void FormatStatement(ITextView view, string file)
        {
            int caret = view.Caret.Position.BufferPosition.Position;
            Run(view, file, "Format Current Statement", (engine, text) => engine.FormatStatementAt(text, caret, FormatNames.For(engine, text, caret, caret)), quiet: false);
        }

        public static void FormatCompletedStatement(ITextView view, string file, int semicolonOffset) =>
            Run(view, file, "Format on ;", (engine, text) => engine.FormatCompletedStatement(text, semicolonOffset, FormatNames.For(engine, text, semicolonOffset, semicolonOffset)), quiet: true);

        public static void FormatPasted(ITextView view, string file, int start, int length) =>
            Run(view, file, "Format on paste", (engine, text) => engine.FormatRange(text, start, length, FormatNames.For(engine, text, start, start + length)), quiet: true);

        private static void Run(ITextView view, string file, string operation, Func<QuillEngine, string, FormatResult> format, bool quiet)
        {
            var engine = QuillHost.Engine;
            var snapshot = view.TextBuffer.CurrentSnapshot;
            string text = snapshot.GetText();

            var clock = Stopwatch.StartNew();
            var result = format(engine, text) ?? throw new InvalidOperationException("The engine returned no result.");
            long formatMs = clock.ElapsedMilliseconds;
            QuillHost.LogOnce("assemblies", "Loaded " + AssemblyResolver.Describe());

            string problem = null;
            bool applied = false;
            if (result.Edit.HasValue)
            {
                var e = result.Edit.Value;
                if (e.Start < 0 || e.Length < 0 || e.End > snapshot.Length) problem = $"edit {e} is outside the document ({snapshot.Length} chars)";
                else applied = Apply(view, snapshot, result, out problem);
            }

            Report(engine, operation, file, result, applied, problem, quiet, formatMs);
        }

        private static bool Apply(ITextView view, ITextSnapshot snapshot, FormatResult result, out string problem)
        {
            problem = null;
            var buffer = view.TextBuffer;
            var edit = result.Edit.Value;
            var span = new Span(edit.Start, edit.Length);

            if (buffer.CurrentSnapshot.Version.VersionNumber != snapshot.Version.VersionNumber)
            {
                problem = "the document changed while formatting";
                return false;
            }
            if (buffer.IsReadOnly(span))
            {
                problem = "the document is read-only";
                return false;
            }

            // Remember the caret and selection as offsets in the original text.
            var selection = view.Selection;
            bool hadSelection = !selection.IsEmpty;
            int anchor = selection.AnchorPoint.Position.Position;
            int active = selection.ActivePoint.Position.Position;
            int caret = view.Caret.Position.BufferPosition.Position;

            var history = GetUndoHistory(buffer);
            using (var transaction = history?.CreateTransaction(UndoName))
            {
                using (var textEdit = buffer.CreateEdit())
                {
                    textEdit.Replace(span, edit.NewText);
                    textEdit.Apply();
                    if (textEdit.Canceled)
                    {
                        problem = "the edit was rejected by the editor";
                        transaction?.Cancel();
                        return false;
                    }
                }
                transaction?.Complete();
            }

            try
            {
                var now = buffer.CurrentSnapshot;
                int Map(int offset) => Math.Max(0, Math.Min(result.MapOffset(offset), now.Length));
                if (hadSelection)
                {
                    selection.Select(new VirtualSnapshotPoint(now, Map(anchor)), new VirtualSnapshotPoint(now, Map(active)));
                    view.Caret.MoveTo(new SnapshotPoint(now, Map(active)));
                }
                else
                {
                    view.Caret.MoveTo(new SnapshotPoint(now, Map(caret)));
                }
                view.Caret.EnsureVisible();
            }
            catch (Exception ex)
            {
                // The text is formatted; only the caret could not be restored.
                Log.Error("restore caret", ex);
            }
            return true;
        }

        internal static ITextUndoHistory GetUndoHistory(ITextBuffer buffer)
        {
            try
            {
                var manager = QuillHost.UndoManagerProvider?.GetTextBufferUndoManager(buffer);
                if (manager?.TextBufferUndoHistory != null) return manager.TextBufferUndoHistory;
                if (QuillHost.UndoHistoryRegistry != null && QuillHost.UndoHistoryRegistry.TryGetHistory(buffer, out var history)) return history;
            }
            catch (Exception ex)
            {
                Log.Error("undo history", ex);
            }
            return null;
        }

        private static void Report(QuillEngine engine, string operation, string file, FormatResult result, bool applied, string problem, bool quiet, long formatMs)
        {
            string message = !string.IsNullOrEmpty(result.Message)
                ? result.Message
                : applied ? "formatted" : result.Success ? "already formatted" : "not formatted";
            if (problem != null) message += " (not applied: " + problem + ")";

            if (!quiet || applied || problem != null)
            {
                Log.Write($"{operation} '{file}': success={result.Success} changed={result.Changed} applied={applied} diagnostics={result.Diagnostics.Count} {formatMs} ms - {message}");
            }

            // Format-on-type/paste stays silent unless it actually changed something.
            if (quiet && !applied && problem == null) return;
            QuillHost.SetStatus("Quill: " + message);

            if (quiet || !engine.Settings.Formatting.ReportSyntaxErrors) return;
            if (result.Success && result.Diagnostics.Count == 0 && problem == null) return;
            string name = string.IsNullOrEmpty(file) ? "(query)" : System.IO.Path.GetFileName(file);
            QuillHost.WriteOutput($"[{DateTime.Now:HH:mm:ss}] {operation} {name}: {message}");
            foreach (var d in result.Diagnostics)
                QuillHost.WriteOutput($"    {name}({d.Line},{d.Column}): {d.Message}");
        }
    }
}
