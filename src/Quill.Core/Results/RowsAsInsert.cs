using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.Core.Results
{
    /// <summary>
    /// Rows copied from a results grid, or from anywhere else: tab-separated cells, one row a line, the column names
    /// first when they were copied with headers. NULL cells read "NULL". A cell holding a line break spans lines: a
    /// line without a tab continues the last cell of the row before it, and a row with too few cells is joined with
    /// the lines after it. Text without clean tabs (an editor that writes spaces for them, columns lined up by hand)
    /// is split at two or more spaces, else at any space, when that gives every line the same number of cells.
    /// </summary>
    public sealed class CopiedRows
    {
        /// <summary>Above this the clipboard is not looked at (Paste as INSERT is for a grid's worth of rows).</summary>
        public const int MaxLength = 20 * 1024 * 1024;

        private static readonly Regex Spaced = new Regex(@"\t| {2,}");
        private static readonly Regex Whitespace = new Regex(@"\s+");

        public List<string> Columns { get; } = new List<string>();
        /// <summary>The first line held column names (copied with headers), not a row.</summary>
        public bool HasHeader { get; private set; }
        public List<string[]> Rows { get; } = new List<string[]>();

        /// <summary>The rows in <paramref name="text"/>, or null when it does not read as rows.</summary>
        public static CopiedRows Parse(string text, CultureInfo culture = null)
        {
            if (string.IsNullOrEmpty(text) || text.Length > MaxLength) return null;
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count == 0) return null;
            return From(TabRows(lines), culture)
                ?? From(SplitRows(lines, Spaced), culture)
                ?? From(SplitRows(lines, Whitespace), culture, needValues: true);
        }

        private static List<string[]> TabRows(List<string> lines)
        {
            int width = lines[0].Split('\t').Length;
            var rows = new List<string[]>();
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (width > 1 && rows.Count > 0 && line.IndexOf('\t') < 0)
                {
                    // A line break in a row's last cell: the rest of that cell.
                    var last = rows[rows.Count - 1];
                    last[width - 1] += "\n" + line;
                    continue;
                }
                while (line.Split('\t').Length < width && i + 1 < lines.Count) line += "\n" + lines[++i];
                var cells = line.Split('\t');
                if (cells.Length != width) return null;
                rows.Add(cells);
            }
            return rows;
        }

        /// <summary>Every line split at <paramref name="separator"/> into the same number of cells: two or more, on two or more lines.</summary>
        private static List<string[]> SplitRows(List<string> lines, Regex separator)
        {
            if (lines.Count < 2) return null;
            var rows = new List<string[]>();
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) return null;
                var cells = separator.Split(line);
                if (cells.Length < 2 || (rows.Count > 0 && cells.Length != rows[0].Length)) return null;
                rows.Add(cells);
            }
            return rows;
        }

        /// <param name="needValues">Some cell below the first line must be more than text (a number, a date, NULL ...):
        /// lines that merely have as many words as each other are not rows.</param>
        private static CopiedRows From(List<string[]> rows, CultureInfo culture, bool needValues = false)
        {
            if (rows == null || rows.Count == 0) return null;
            int width = rows[0].Length;
            var result = new CopiedRows();
            // Column names are never NULL, empty, a number, a date or a GUID; a first line with any of those is a row.
            result.HasHeader = rows[0].All(c => RowValues.KindOf(c, culture) == ValueKind.Text);
            if (result.HasHeader && rows.Count == 1) return null; // names only
            for (int c = 0; c < width; c++)
            {
                string name = result.HasHeader ? rows[0][c].Trim() : "";
                if (name.Length == 0 || name == "(No column name)") name = "Column" + (c + 1);
                result.Columns.Add(name);
            }
            result.Rows.AddRange(result.HasHeader ? rows.Skip(1) : rows);

            // One column has no tabs to go by: only names and values plain text could not be (numbers, dates ...).
            if (width == 1 && (!result.HasHeader || result.Rows.Any(r => RowValues.KindOf(r[0], culture) == ValueKind.Text || r[0].Length == 0)))
                return null;
            if (needValues && result.Rows.All(r => r.All(c => RowValues.KindOf(c, culture) == ValueKind.Text)))
                return null;
            return result;
        }
    }

    public enum ValueKind { Null, Empty, Int, Decimal, Float, Hex, Guid, Date, DateTime, DateTimeOffset, Time, Text }

    /// <summary>What the grid's text of a cell holds, and how a column of such cells is written in SQL.</summary>
    public static class RowValues
    {
        private static readonly Regex Int = new Regex(@"^-?(0|[1-9][0-9]*)$");
        private static readonly Regex Decimal = new Regex(@"^-?(0|[1-9][0-9]*)\.[0-9]+$");
        private static readonly Regex DecimalComma = new Regex(@"^-?(0|[1-9][0-9]*),[0-9]+$");
        private static readonly Regex Float = new Regex(@"^-?(0|[1-9][0-9]*)([.,][0-9]+)?[eE][+-]?[0-9]+$");
        private static readonly Regex Hex = new Regex(@"^0x[0-9A-Fa-f]*$");
        private static readonly Regex Guid = new Regex(@"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$");
        private static readonly Regex Date = new Regex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}$");
        private static readonly Regex DateTime = new Regex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?$");
        private static readonly Regex DateTimeOffset = new Regex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})? [+-][0-9]{2}:[0-9]{2}$");
        private static readonly Regex Time = new Regex(@"^[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?$");

        /// <summary>
        /// The kind of one cell's text. A number with a leading zero ("007") is text (a code, not a number). With a
        /// comma decimal separator in <paramref name="culture"/>, "12,5" is a decimal too (the grid writes decimal and
        /// float in the current culture).
        /// </summary>
        public static ValueKind KindOf(string v, CultureInfo culture = null)
        {
            if (v == null || v == "NULL") return ValueKind.Null;
            if (v.Length == 0) return ValueKind.Empty;
            if (Int.IsMatch(v)) return ValueKind.Int;
            if (Decimal.IsMatch(v) || (CommaDecimals(culture) && DecimalComma.IsMatch(v))) return ValueKind.Decimal;
            if (Float.IsMatch(v)) return ValueKind.Float;
            if (Hex.IsMatch(v)) return ValueKind.Hex;
            if (Guid.IsMatch(v)) return ValueKind.Guid;
            if (Date.IsMatch(v)) return ValueKind.Date;
            if (DateTime.IsMatch(v)) return ValueKind.DateTime;
            if (DateTimeOffset.IsMatch(v)) return ValueKind.DateTimeOffset;
            if (Time.IsMatch(v)) return ValueKind.Time;
            return ValueKind.Text;
        }

        private static bool CommaDecimals(CultureInfo culture) => (culture ?? CultureInfo.CurrentCulture).NumberFormat.NumberDecimalSeparator == ",";

        /// <summary>The kind every value of a column fits: integers widen to decimals and floats, dates to date and time; anything else is text.</summary>
        public static ValueKind Merge(ValueKind a, ValueKind b)
        {
            if (a == ValueKind.Null) return b;
            if (b == ValueKind.Null || a == b) return a;
            bool Number(ValueKind k) => k == ValueKind.Int || k == ValueKind.Decimal || k == ValueKind.Float;
            if (Number(a) && Number(b)) return a == ValueKind.Float || b == ValueKind.Float ? ValueKind.Float : ValueKind.Decimal;
            if ((a == ValueKind.Date && b == ValueKind.DateTime) || (a == ValueKind.DateTime && b == ValueKind.Date)) return ValueKind.DateTime;
            return ValueKind.Text;
        }

        /// <summary>A column: its kind over every row, and what its SQL type and literals need.</summary>
        public sealed class Column
        {
            public ValueKind Kind = ValueKind.Null;
            public bool Unicode;
            public int MaxLength;
            public int MaxIntDigits;
            public int MaxScale;
            public int MaxFraction;
            public bool BeyondInt;
            public bool BeyondBigint;

            public static Column Of(IEnumerable<string> values, CultureInfo culture)
            {
                var c = new Column();
                foreach (var v in values)
                {
                    var k = KindOf(v, culture);
                    if (k == ValueKind.Null) continue;
                    c.Kind = Merge(c.Kind, k == ValueKind.Empty ? ValueKind.Text : k);
                    c.MaxLength = Math.Max(c.MaxLength, v.Length);
                    if (!c.Unicode && v.Any(ch => ch > 127)) c.Unicode = true;
                    if (k == ValueKind.Int || k == ValueKind.Decimal)
                    {
                        string digits = v.TrimStart('-');
                        int sep = digits.IndexOfAny(new[] { '.', ',' });
                        c.MaxIntDigits = Math.Max(c.MaxIntDigits, sep < 0 ? digits.Length : sep);
                        if (sep >= 0) c.MaxScale = Math.Max(c.MaxScale, digits.Length - sep - 1);
                        if (k == ValueKind.Int && !c.BeyondBigint)
                        {
                            if (!long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n)) c.BeyondBigint = c.BeyondInt = true;
                            else if (n < int.MinValue || n > int.MaxValue) c.BeyondInt = true;
                        }
                    }
                    int dot = v.IndexOf('.');
                    if ((k == ValueKind.DateTime || k == ValueKind.DateTimeOffset || k == ValueKind.Time) && dot >= 0)
                    {
                        int f = 0;
                        while (dot + 1 + f < v.Length && char.IsDigit(v[dot + 1 + f])) f++;
                        c.MaxFraction = Math.Max(c.MaxFraction, f);
                    }
                }
                return c;
            }

            /// <summary>The type for a table holding the column (CREATE TABLE).</summary>
            public string SqlType
            {
                get
                {
                    switch (Kind)
                    {
                        case ValueKind.Int:
                            return BeyondBigint ? (MaxIntDigits <= 38 ? $"decimal({MaxIntDigits}, 0)" : "float") : BeyondInt ? "bigint" : "int";
                        case ValueKind.Decimal:
                            int scale = Math.Min(MaxScale, 38);
                            int precision = Math.Min(38, Math.Max(1, MaxIntDigits + scale));
                            return $"decimal({precision}, {Math.Min(scale, precision)})";
                        case ValueKind.Float: return "float";
                        case ValueKind.Hex:
                            int bytes = Math.Max(1, (MaxLength - 2 + 1) / 2);
                            return bytes > 8000 ? "varbinary(max)" : $"varbinary({bytes})";
                        case ValueKind.Guid: return "uniqueidentifier";
                        case ValueKind.Date: return "date";
                        case ValueKind.DateTime: return $"datetime2({MaxFraction})";
                        case ValueKind.DateTimeOffset: return $"datetimeoffset({MaxFraction})";
                        case ValueKind.Time: return $"time({MaxFraction})";
                        case ValueKind.Null: return "nvarchar(100)"; // only NULLs: nothing to go by
                        default:
                            int n = Math.Max(1, MaxLength);
                            return Unicode ? (n > 4000 ? "nvarchar(max)" : $"nvarchar({n})") : (n > 8000 ? "varchar(max)" : $"varchar({n})");
                    }
                }
            }

            /// <summary>One cell as a SQL literal: numbers and binary as they are, the rest quoted, NULL as null.</summary>
            public string Literal(string v, Func<string, string> keyword = null)
            {
                if (v == null || v == "NULL") return keyword == null ? "null" : keyword("null");
                switch (Kind)
                {
                    case ValueKind.Int:
                    case ValueKind.Hex:
                        return v;
                    case ValueKind.Decimal:
                    case ValueKind.Float:
                        return v.Replace(',', '.');
                    case ValueKind.Text:
                        return (Unicode ? "N'" : "'") + v.Replace("'", "''") + "'";
                    default:
                        return "'" + v.Replace("'", "''") + "'";
                }
            }
        }
    }

    /// <summary>
    /// Paste as INSERT: copied grid rows as INSERT ... VALUES statements (a thousand rows each, SQL Server's limit
    /// for one VALUES list) into a table to be named, or into a temp table created for them with a type per column
    /// from what its values hold. The table's name is a snippet placeholder ($table$), so it is selected after the
    /// paste and typing it once names every use.
    /// </summary>
    public static class RowsAsInsert
    {
        public const int RowsPerInsert = 1000;
        public const string TableDefault = "TableName";
        public const string TempTableDefault = "#Pasted";

        /// <summary>Stands for the table's name until the SQL is formatted; then it becomes the placeholder.</summary>
        internal const string Marker = "QuillPastedTable";

        /// <summary>The SQL, with <see cref="Marker"/> for the table's name ("#" + marker for a temp table).</summary>
        /// <remarks>
        /// <paramref name="keyword"/> and <paramref name="type"/> give keywords and type names their case (for pastes
        /// too big to format); lower case when null.
        /// </remarks>
        public static string Sql(CopiedRows rows, bool tempTable, IdentifierBracketing bracketing = IdentifierBracketing.IfRequired, int sqlVersion = 170, CultureInfo culture = null,
            Func<string, string> keyword = null, Func<string, string> type = null)
        {
            string K(string k) => keyword == null ? k : keyword(k);
            string T(string t) => type == null ? t : type(t);
            var columns = Enumerable.Range(0, rows.Columns.Count).Select(i => RowValues.Column.Of(rows.Rows.Select(r => r[i]), culture)).ToList();
            var names = tempTable ? Unique(rows.Columns) : rows.Columns;
            var quoted = names.Select(n => Identifiers.Format(n, bracketing)).ToList();
            string table = tempTable ? "#" + Marker : Marker;
            var sb = new StringBuilder();
            if (tempTable)
            {
                if (sqlVersion >= 130) sb.Append(K("drop table if exists ")).Append(table).Append(";\n\n");
                else sb.Append(K("if ")).Append("object_id('tempdb..").Append(table).Append("')").Append(K(" is not null drop table ")).Append(table).Append(";\n\n");
                sb.Append(K("create table ")).Append(table).Append("\n(\n");
                for (int i = 0; i < quoted.Count; i++)
                    sb.Append("    ").Append(quoted[i]).Append(' ').Append(TypeCase(columns[i].SqlType, T)).Append(i < quoted.Count - 1 ? ",\n" : "\n");
                sb.Append(");\n\n");
            }
            string columnList = rows.HasHeader || tempTable ? " (" + string.Join(", ", quoted) + ")" : "";
            for (int start = 0; start < rows.Rows.Count; start += RowsPerInsert)
            {
                if (start > 0) sb.Append("\n\n");
                sb.Append(K("insert into ")).Append(table).Append(columnList).Append('\n').Append(K("values")).Append('\n');
                int end = Math.Min(rows.Rows.Count, start + RowsPerInsert);
                for (int r = start; r < end; r++)
                {
                    var row = rows.Rows[r];
                    sb.Append("    (").Append(string.Join(", ", row.Select((v, i) => columns[i].Literal(v, K)))).Append(r < end - 1 ? "),\n" : ");");
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// The formatted SQL as a snippet body: dollar signs doubled (literal in a snippet), the marker turned into
        /// the $table$ placeholder wherever it is, bracketed or not.
        /// </summary>
        public static string SnippetBody(string sql, bool tempTable)
        {
            string body = sql.Replace("$", "$$");
            string field = "$table:" + (tempTable ? TempTableDefault : TableDefault) + "$";
            var marker = new Regex(@"\[?" + (tempTable ? "#" : "") + Marker + @"\]?", RegexOptions.IgnoreCase);
            return marker.Replace(body, field);
        }

        /// <summary>"decimal(4, 2)" with the type's name in its case; "max" counts as part of the name.</summary>
        private static string TypeCase(string sqlType, Func<string, string> type)
        {
            int open = sqlType.IndexOf('(');
            if (open < 0) return type(sqlType);
            return type(sqlType.Substring(0, open)) + sqlType.Substring(open).Replace("max", type("max"));
        }

        /// <summary>Column names made unique for a table of their own (a join can give two "Id" columns).</summary>
        private static List<string> Unique(IEnumerable<string> names)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var name in names)
            {
                string n = name;
                for (int k = 2; !seen.Add(n); k++) n = name + k;
                result.Add(n);
            }
            return result;
        }
    }
}
