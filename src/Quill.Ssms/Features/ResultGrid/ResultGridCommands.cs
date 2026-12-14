using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Quill.Core.Results;

namespace Quill.Ssms.Features.ResultGrid
{
    /// <summary>
    /// Copy Results as CSV (the Quill menu, and the results grid context menu): the selected cells of the active
    /// results grid go to the clipboard as CSV, with the options of settings.csvExport (header row, quote
    /// character, force quote, separator). Several selected blocks with the same columns share one header;
    /// blocks of different shapes are written one after the other, separated by an empty line.
    /// </summary>
    internal static class ResultGridCommands
    {
        public static void CopyAsCsv()
        {
            var grid = ResultGridFeature.ActiveGrid();
            if (grid == null)
            {
                QuillHost.SetStatus("Quill: select cells in a results grid first");
                return;
            }
            if (!GridAccess.Available)
            {
                QuillHost.SetStatus("Quill: copy as CSV is not available in this SSMS version (see the Quill log)");
                return;
            }
            var snapshot = GridAccess.Snapshot(grid);
            if (snapshot == null)
            {
                QuillHost.SetStatus("Quill: the results grid could not be read (see the Quill log)");
                return;
            }
            if (snapshot.CellCount == 0)
            {
                QuillHost.SetStatus("Quill: no cells selected");
                return;
            }

            var options = CsvOptions.From(QuillHost.Engine.Settings.CsvExport);
            // Header text comes from the grid control, so read it here on the UI thread.
            var headers = new Dictionary<int, string>();
            foreach (var table in snapshot.Tables)
                foreach (int column in table.Columns)
                    if (!headers.ContainsKey(column)) headers[column] = snapshot.Header(column);

            string csv;
            var cursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                csv = SelectionExport.ToCsv(snapshot.Tables, c => headers[c], snapshot.Reader, options);
            }
            finally
            {
                Cursor.Current = cursor;
            }

            Clipboard.SetDataObject(csv, true, 5, 100);
            long rows = snapshot.Tables.Sum(t => t.RowCount);
            int columns = snapshot.Tables.Max(t => t.Columns.Count);
            QuillHost.SetStatus($"Quill: copied {rows:N0} row{(rows == 1 ? "" : "s")} x {columns} column{(columns == 1 ? "" : "s")} as CSV" +
                (snapshot.Tables.Count > 1 ? $" ({snapshot.Tables.Count} blocks)" : ""));
        }
    }
}
