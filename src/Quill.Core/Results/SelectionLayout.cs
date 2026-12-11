using System;
using System.Collections.Generic;
using System.Linq;

namespace Quill.Core.Results
{
    /// <summary>
    /// One rectangle of selected cells in a results grid (a grid selection is a list of these: Ctrl+click
    /// adds blocks). Rows and columns are zero-based; the host decides what a column index means (the SSMS
    /// adapter passes display order with the row-number column already removed).
    /// </summary>
    public readonly struct CellBlock
    {
        public CellBlock(long row, int column, long rowCount, int columnCount)
        {
            Row = row;
            Column = column;
            RowCount = rowCount;
            ColumnCount = columnCount;
        }

        public long Row { get; }
        public int Column { get; }
        public long RowCount { get; }
        public int ColumnCount { get; }

        public bool IsEmpty => RowCount <= 0 || ColumnCount <= 0 || Row < 0 || Column < 0;

        /// <summary>One past the last row.</summary>
        public long RowEnd => Row + RowCount;

        /// <summary>One past the last column.</summary>
        public int ColumnEnd => Column + ColumnCount;

        public override string ToString() => $"rows {Row}+{RowCount}, columns {Column}+{ColumnCount}";
    }

    /// <summary>A run of consecutive rows, [Start, Start + Count).</summary>
    public readonly struct RowRange
    {
        public RowRange(long start, long count)
        {
            Start = start;
            Count = count;
        }

        public long Start { get; }
        public long Count { get; }
        public long End => Start + Count;

        public override string ToString() => $"{Start}+{Count}";
    }

    /// <summary>
    /// A rectangular table cut out of a selection: the same columns for every row. Copy as CSV writes one
    /// table per header; the aggregates walk every table.
    /// </summary>
    public sealed class CellTable
    {
        public CellTable(IReadOnlyList<int> columns, IReadOnlyList<RowRange> rows)
        {
            Columns = columns;
            Rows = rows;
        }

        /// <summary>Selected columns, ascending.</summary>
        public IReadOnlyList<int> Columns { get; }

        /// <summary>Selected rows as ascending, non-overlapping ranges.</summary>
        public IReadOnlyList<RowRange> Rows { get; }

        public long RowCount
        {
            get
            {
                long n = 0;
                foreach (var r in Rows) n += r.Count;
                return n;
            }
        }

        public long CellCount => RowCount * Columns.Count;

        /// <summary>Every row index, in order.</summary>
        public IEnumerable<long> RowIndexes()
        {
            foreach (var r in Rows)
                for (long row = r.Start; row < r.End; row++)
                    yield return row;
        }
    }

    /// <summary>
    /// Turns a grid selection (possibly several overlapping blocks) into non-overlapping rectangular tables,
    /// so every selected cell is counted once and CSV output stays rectangular:
    /// - rows are cut into bands wherever a block starts or ends; each band gets the union of the columns
    ///   selected in it;
    /// - bands with the same column set form one table (ctrl+clicked rows of the same columns become one
    ///   table with one header; ctrl+clicked whole columns become one table with both columns).
    /// Cost depends on the number of blocks only, never on the number of rows.
    /// </summary>
    public static class SelectionLayout
    {
        public static IReadOnlyList<CellTable> Tables(IEnumerable<CellBlock> blocks)
        {
            var list = (blocks ?? Enumerable.Empty<CellBlock>()).Where(b => !b.IsEmpty).ToList();
            if (list.Count == 0) return Array.Empty<CellTable>();

            // Row boundaries: every block start and end.
            var bounds = new SortedSet<long>();
            foreach (var b in list)
            {
                bounds.Add(b.Row);
                bounds.Add(b.RowEnd);
            }

            // Bands in row order, with their (sorted) column sets.
            var bands = new List<KeyValuePair<RowRange, int[]>>();
            long? previous = null;
            foreach (long bound in bounds)
            {
                if (previous.HasValue)
                {
                    long start = previous.Value;
                    var columns = new SortedSet<int>();
                    foreach (var b in list)
                    {
                        if (b.Row > start || b.RowEnd <= start) continue;
                        for (int c = b.Column; c < b.ColumnEnd; c++) columns.Add(c);
                    }
                    if (columns.Count > 0) bands.Add(new KeyValuePair<RowRange, int[]>(new RowRange(start, bound - start), columns.ToArray()));
                }
                previous = bound;
            }

            // Group bands by column set, keeping the order in which each set first appears.
            var tables = new List<KeyValuePair<int[], List<RowRange>>>();
            foreach (var band in bands)
            {
                List<RowRange> rows = null;
                foreach (var t in tables)
                {
                    if (t.Key.SequenceEqual(band.Value))
                    {
                        rows = t.Value;
                        break;
                    }
                }
                if (rows == null)
                {
                    rows = new List<RowRange>();
                    tables.Add(new KeyValuePair<int[], List<RowRange>>(band.Value, rows));
                }
                // Adjacent bands with the same columns merge into one range.
                if (rows.Count > 0 && rows[rows.Count - 1].End == band.Key.Start)
                    rows[rows.Count - 1] = new RowRange(rows[rows.Count - 1].Start, rows[rows.Count - 1].Count + band.Key.Count);
                else
                    rows.Add(band.Key);
            }
            return tables.Select(t => new CellTable(t.Key, t.Value)).ToList();
        }

        /// <summary>Number of distinct selected cells.</summary>
        public static long CellCount(IEnumerable<CellBlock> blocks)
        {
            long n = 0;
            foreach (var t in Tables(blocks)) n += t.CellCount;
            return n;
        }
    }
}
