using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Quill.Core.Results
{
    /// <summary>
    /// Reads one cell of a results grid: the text the grid shows, or null for SQL NULL.
    /// Hosts that cannot tell NULL from the text 'NULL' return the text (see <see cref="SelectionExport.Summarize"/>).
    /// </summary>
    public delegate string CellReader(long row, int column);

    /// <summary>The host-neutral half of the results grid features: summary aggregates and Copy as CSV.</summary>
    public static class SelectionExport
    {
        /// <summary>
        /// Aggregates the selected cells, reading at most <paramref name="maxCells"/> of them (the result is then
        /// marked truncated). <paramref name="nullTextIsNull"/>: treat the text "NULL" as NULL, for hosts whose
        /// reader cannot tell. Stops early (returning null) when <paramref name="cancel"/> fires.
        /// </summary>
        public static CellAggregates Summarize(IReadOnlyList<CellTable> tables, CellReader read, long maxCells,
            bool nullTextIsNull = true, CultureInfo culture = null, CancellationToken cancel = default)
        {
            var agg = new CellAggregator(culture);
            if (tables == null || read == null) return agg.Result();
            if (maxCells <= 0) maxCells = long.MaxValue;
            foreach (var table in tables)
            {
                foreach (long row in table.RowIndexes())
                {
                    if (cancel.IsCancellationRequested) return null;
                    foreach (int column in table.Columns)
                    {
                        if (agg.CellCount >= maxCells)
                        {
                            agg.Truncated = true;
                            return agg.Result();
                        }
                        string text = read(row, column);
                        if (nullTextIsNull) agg.Add(text);
                        else agg.Add(text, text == null);
                    }
                }
            }
            return agg.Result();
        }

        /// <summary>
        /// The selection as CSV: one block per table (header first when enabled), tables separated by an empty
        /// line. <paramref name="header"/> gives a column's name.
        /// </summary>
        public static string ToCsv(IReadOnlyList<CellTable> tables, Func<int, string> header, CellReader read, CsvOptions options,
            CancellationToken cancel = default)
        {
            options = options ?? new CsvOptions();
            var sw = new StringWriter(CultureInfo.InvariantCulture);
            if (tables == null || read == null) return "";
            for (int t = 0; t < tables.Count; t++)
            {
                var table = tables[t];
                if (t > 0) sw.Write(options.NewLine);
                var columns = table.Columns;
                if (options.Header)
                {
                    var names = new string[columns.Count];
                    for (int i = 0; i < columns.Count; i++) names[i] = header?.Invoke(columns[i]) ?? "";
                    CsvWriter.WriteRow(sw, names, options, isHeader: true);
                }
                var values = new string[columns.Count];
                foreach (long row in table.RowIndexes())
                {
                    cancel.ThrowIfCancellationRequested();
                    for (int i = 0; i < columns.Count; i++) values[i] = read(row, columns[i]);
                    CsvWriter.WriteRow(sw, values, options);
                }
            }
            return sw.ToString();
        }
    }
}
