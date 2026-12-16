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

    public enum ValueKind { Null, Empty, Int, Decimal, Float, Bool, Hex, Guid, Date, DateTime, DateTimeOffset, Time, Text }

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

        private static readonly HashSet<string> NumericTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "bit", "tinyint", "smallint", "int", "bigint", "decimal", "numeric", "float", "real", "money", "smallmoney" };
        private static readonly HashSet<string> BinaryTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "binary", "varbinary", "image" };
        private static readonly HashSet<string> UnicodeTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "nvarchar", "nchar", "ntext" };

        /// <summary>
        /// The kind of one cell's text. A number with a leading zero ("007") is text (a code, not a number). With a
        /// comma decimal separator in <paramref name="culture"/>, "12,5" is a decimal too (the grid writes decimal and
        /// float in the current culture). True and False (as a spreadsheet copies them) are yes/no values.
        /// </summary>
        public static ValueKind KindOf(string v, CultureInfo culture = null)
        {
            if (v == null || v == "NULL") return ValueKind.Null;
            if (v.Length == 0) return ValueKind.Empty;
            if (Int.IsMatch(v)) return ValueKind.Int;
            if (Decimal.IsMatch(v) || (CommaDecimals(culture) && DecimalComma.IsMatch(v))) return ValueKind.Decimal;
            if (Float.IsMatch(v)) return ValueKind.Float;
            if (string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase)) return ValueKind.Bool;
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

        /// <summary>"decimal(10, 2)" -> "decimal"; "dbo.Flag" -> "Flag".</summary>
        public static string BaseType(string sqlType)
        {
            string t = (sqlType ?? "").Trim();
            int open = t.IndexOf('(');
            if (open >= 0) t = t.Substring(0, open);
            int dot = t.LastIndexOf('.');
            if (dot >= 0) t = t.Substring(dot + 1);
            return Identifiers.Unquote(t.Trim());
        }

        /// <summary>
        /// One cell as a SQL literal for a column of <paramref name="sqlType"/>: numbers unquoted in a number column
        /// (True/False as 1/0), binary unquoted in a binary column, the rest quoted (N'' in a Unicode column or when
        /// the text needs it), NULL as null.
        /// </summary>
        public static string Literal(string v, string sqlType, CultureInfo culture = null, Func<string, string> keyword = null)
        {
            if (v == null || v == "NULL") return keyword == null ? "null" : keyword("null");
            string name = BaseType(sqlType);
            var k = KindOf(v, culture);
            if (NumericTypes.Contains(name))
            {
                if (k == ValueKind.Int) return v;
                if (k == ValueKind.Decimal || k == ValueKind.Float) return v.Replace(',', '.');
                if (k == ValueKind.Bool) return string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) ? "1" : "0";
            }
            else if (BinaryTypes.Contains(name) && k == ValueKind.Hex) return v;
            bool unicode = UnicodeTypes.Contains(name) || v.Any(ch => ch > 127);
            return (unicode ? "N'" : "'") + v.Replace("'", "''") + "'";
        }

        /// <summary>A column: its kind over every row, and what its SQL type needs.</summary>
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
            public long MinInt = long.MaxValue;
            public long MaxInt = long.MinValue;

            /// <summary>Whole numbers, all 0 or 1: a yes/no (bit) or a number.</summary>
            public bool ZeroOne => Kind == ValueKind.Int && !BeyondBigint && MinInt >= 0 && MaxInt <= 1;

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
                            else
                            {
                                if (n < int.MinValue || n > int.MaxValue) c.BeyondInt = true;
                                c.MinInt = Math.Min(c.MinInt, n);
                                c.MaxInt = Math.Max(c.MaxInt, n);
                            }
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

            private string TextType(int length)
            {
                int n = Math.Max(1, length);
                return Unicode ? (n > 4000 ? "nvarchar(max)" : $"nvarchar({n})") : (n > 8000 ? "varchar(max)" : $"varchar({n})");
            }

            /// <summary>The type for a table holding the column (CREATE TABLE): Quill's guess.</summary>
            public string SqlType
            {
                get
                {
                    switch (Kind)
                    {
                        case ValueKind.Int:
                            return BeyondBigint ? (MaxIntDigits <= 38 ? $"decimal({MaxIntDigits}, 0)" : "float") : BeyondInt ? "bigint" : "int";
                        case ValueKind.Decimal:
                            return DecimalType(MaxIntDigits, MaxScale);
                        case ValueKind.Float: return "float";
                        case ValueKind.Bool: return "bit";
                        case ValueKind.Hex:
                            int bytes = Math.Max(1, (MaxLength - 2 + 1) / 2);
                            return bytes > 8000 ? "varbinary(max)" : $"varbinary({bytes})";
                        case ValueKind.Guid: return "uniqueidentifier";
                        case ValueKind.Date: return "date";
                        case ValueKind.DateTime: return $"datetime2({MaxFraction})";
                        case ValueKind.DateTimeOffset: return $"datetimeoffset({MaxFraction})";
                        case ValueKind.Time: return $"time({MaxFraction})";
                        case ValueKind.Null: return "nvarchar(100)"; // only NULLs: nothing to go by
                        default: return TextType(MaxLength);
                    }
                }
            }

            private static string DecimalType(int intDigits, int scale)
            {
                scale = Math.Min(scale, 38);
                int precision = Math.Min(38, Math.Max(1, intDigits + scale));
                return $"decimal({precision}, {Math.Min(scale, precision)})";
            }

            /// <summary>Types worth offering for the column, <paramref name="guess"/> first.</summary>
            public List<string> Choices(string guess)
            {
                var list = new List<string> { guess };
                switch (Kind)
                {
                    case ValueKind.Int:
                        if (ZeroOne) list.Add("bit");
                        if (!BeyondBigint && MinInt >= 0 && MaxInt <= 255) list.Add("tinyint");
                        if (!BeyondBigint && MinInt >= short.MinValue && MaxInt <= short.MaxValue) list.Add("smallint");
                        if (!BeyondInt) list.Add("int");
                        if (!BeyondBigint) list.Add("bigint");
                        list.Add($"decimal({Math.Min(38, Math.Max(MaxIntDigits, 1))}, 0)");
                        list.Add(TextType(MaxLength));
                        break;
                    case ValueKind.Decimal:
                        list.Add(DecimalType(MaxIntDigits, MaxScale));
                        list.Add(DecimalType(Math.Max(MaxIntDigits, 18 - MaxScale), MaxScale));
                        if (MaxScale <= 4) list.Add("money");
                        list.Add("float");
                        list.Add(TextType(MaxLength));
                        break;
                    case ValueKind.Float:
                        list.AddRange(new[] { "float", "real", TextType(MaxLength) });
                        break;
                    case ValueKind.Bool:
                        list.AddRange(new[] { "bit", "varchar(5)" });
                        break;
                    case ValueKind.Hex:
                        list.Add("varbinary(max)");
                        break;
                    case ValueKind.Guid:
                        list.AddRange(new[] { "uniqueidentifier", "char(36)", "varchar(36)" });
                        break;
                    case ValueKind.Date:
                        list.AddRange(new[] { "date", "datetime2(0)", "datetime", "varchar(10)" });
                        break;
                    case ValueKind.DateTime:
                        list.AddRange(new[] { $"datetime2({MaxFraction})", "datetime2(7)", "datetime", "smalldatetime", "date", TextType(MaxLength) });
                        break;
                    case ValueKind.DateTimeOffset:
                        list.AddRange(new[] { $"datetimeoffset({MaxFraction})", $"datetime2({MaxFraction})", TextType(MaxLength) });
                        break;
                    case ValueKind.Time:
                        list.AddRange(new[] { $"time({MaxFraction})", "time(7)", TextType(MaxLength) });
                        break;
                    case ValueKind.Null:
                        list.AddRange(new[] { "int", "bigint", "bit", "decimal(18, 2)", "float", "date", "datetime2(3)", "uniqueidentifier", "varchar(100)", "nvarchar(100)", "nvarchar(max)" });
                        break;
                    default:
                        list.AddRange(new[] { TextType(MaxLength), "nvarchar(" + Math.Min(4000, Math.Max(1, MaxLength)) + ")", "varchar(max)", "nvarchar(max)" });
                        break;
                }
                return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    /// <summary>A pasted column: its name, whether it is inserted, and its type (a guess from its values, or the table's).</summary>
    public sealed class PasteColumn
    {
        /// <summary>The column's name: from the copied header, or Column1, Column2 ...</summary>
        public string Name { get; set; } = "";
        /// <summary>The type: the temp table's column type, and what decides how values are written.</summary>
        public string Type { get; set; } = "";
        public bool Include { get; set; } = true;
        /// <summary>Quill's guess from the values.</summary>
        public string Guess { get; internal set; } = "";
        public IReadOnlyList<string> Choices { get; internal set; } = Array.Empty<string>();
        /// <summary>Why the guess is only a guess (the values fit more than one type), or null.</summary>
        public string Question { get; internal set; }
        /// <summary>About the column in the table pasted into (not in it, an identity, computed), or null.</summary>
        public string Note { get; internal set; }
        /// <summary>The type is the table's (a column of the table pasted into), not a guess.</summary>
        public bool FromTable { get; internal set; }
        /// <summary>An identity column of the table pasted into: inserting it needs identity_insert.</summary>
        public bool IsIdentity { get; internal set; }

        internal string PastedName = "";
    }

    /// <summary>
    /// Rows to paste as INSERT, and the choices about them: the table (a placeholder while empty), and for each column
    /// its name, its type and whether it goes in. Starts from guesses; <see cref="UseTable"/> takes what an existing
    /// table says.
    /// </summary>
    public sealed class PastePlan
    {
        private static readonly HashSet<string> YesNoFirst = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "is", "has", "can", "should", "allow", "allows", "enable", "use", "show", "include", "need", "needs", "was", "did" };
        private static readonly HashSet<string> YesNoLast = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "active", "enabled", "disabled", "deleted", "visible", "hidden", "flag", "locked", "archived", "approved" };

        private PastePlan(CopiedRows rows, CultureInfo culture)
        {
            Rows = rows;
            Culture = culture;
        }

        public CopiedRows Rows { get; }
        public CultureInfo Culture { get; }
        public List<PasteColumn> Columns { get; } = new List<PasteColumn>();
        /// <summary>The table's name as typed (schema.table, a #temp); empty: a placeholder to type in the editor.</summary>
        public string Table { get; set; } = "";
        /// <summary>The table is a temp table (#name, ##name): it is created for the rows.</summary>
        public bool TempTable => IsTempName(Table);

        public static bool IsTempName(string name)
        {
            string n = (name ?? "").Trim();
            return n.StartsWith("#") || n.StartsWith("[#");
        }

        /// <summary>Some guess is only a guess: worth a look before pasting.</summary>
        public bool NeedsReview => Columns.Any(c => c.Question != null && !c.FromTable);

        public static PastePlan From(CopiedRows rows, CultureInfo culture = null)
        {
            if (rows == null) return null;
            var plan = new PastePlan(rows, culture);
            for (int i = 0; i < rows.Columns.Count; i++)
            {
                var values = RowValues.Column.Of(rows.Rows.Select(r => r[i]), culture);
                string name = rows.Columns[i];
                string guess = values.ZeroOne && LooksYesNo(name) ? "bit" : values.SqlType;
                string question = values.ZeroOne ? "Only 0s and 1s: bit, or a number?"
                    : values.Kind == ValueKind.Null ? "Only NULLs: nothing to go by." : null;
                plan.Columns.Add(new PasteColumn
                {
                    Name = name,
                    PastedName = name,
                    Type = guess,
                    Guess = guess,
                    Choices = values.Choices(guess),
                    Question = question,
                });
            }
            return plan;
        }

        /// <summary>A name that reads as a yes/no: IsOnSale, has_coupon, Deleted, ...</summary>
        public static bool LooksYesNo(string name)
        {
            var words = AliasGenerator.Words(name ?? "");
            if (words.Count == 0) return false;
            return (words.Count > 1 && YesNoFirst.Contains(words[0])) || YesNoLast.Contains(words[words.Count - 1]);
        }

        /// <summary>
        /// The rows go into <paramref name="table"/>: copied names match its columns (without names, they are its
        /// columns in order), which give the types. Columns it lacks are left out, so are computed ones and identity
        /// columns (an identity can be ticked back in: the insert then turns identity_insert on).
        /// </summary>
        public void UseTable(DbObject table)
        {
            if (table == null)
            {
                ForgetTable();
                return;
            }
            string label = table.Schema + "." + table.Name;
            for (int i = 0; i < Columns.Count; i++)
            {
                var c = Columns[i];
                var match = Rows.HasHeader
                    ? table.Columns.FirstOrDefault(t => string.Equals(t.Name, c.PastedName, StringComparison.OrdinalIgnoreCase))
                    : i < table.Columns.Count ? table.Columns[i] : null;
                c.IsIdentity = false;
                c.FromTable = match != null && !string.IsNullOrEmpty(match.DataType);
                if (match == null)
                {
                    c.Name = c.PastedName;
                    c.Type = c.Guess;
                    c.Include = false;
                    c.Note = Rows.HasHeader ? "Not a column of " + label + "." : label + " has no column " + (i + 1) + ".";
                    continue;
                }
                c.Name = match.Name;
                c.Type = string.IsNullOrEmpty(match.DataType) ? c.Guess : match.DataType;
                c.Include = !match.IsComputed && !match.IsIdentity;
                c.IsIdentity = match.IsIdentity;
                c.Note = match.IsComputed ? "Computed: left out."
                    : match.IsIdentity ? "Identity: left out. Tick it to insert the values (identity_insert)."
                    : null;
            }
        }

        /// <summary>
        /// Tables and views that have a column of every copied name, closest first (fewest columns besides those).
        /// Empty without copied names.
        /// </summary>
        public List<DbObject> TablesWithAllColumns(IEnumerable<DbObject> objects)
        {
            if (!Rows.HasHeader || objects == null) return new List<DbObject>();
            var pasted = Columns.Select(c => c.PastedName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return objects
                .Where(o => o != null && (o.Kind == DbObjectKind.Table || o.Kind == DbObjectKind.View) && o.Columns.Count > 0)
                .Where(o => pasted.All(n => o.Columns.Any(c => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase))))
                .OrderBy(o => o.Columns.Count - pasted.Count)
                .ThenBy(o => o.Kind)
                .ThenBy(o => o.Schema + "." + o.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Back to the guesses: no table, every column in.</summary>
        public void ForgetTable()
        {
            foreach (var c in Columns)
            {
                c.Name = c.PastedName;
                c.Type = c.Guess;
                c.Include = true;
                c.Note = null;
                c.IsIdentity = false;
                c.FromTable = false;
            }
        }
    }

    /// <summary>
    /// Paste as INSERT: copied rows as INSERT ... VALUES statements (a thousand rows each, SQL Server's limit for one
    /// VALUES list) into a table, or into a temp table created for them with a type per column. A table not named yet
    /// is a snippet placeholder ($table$), selected after the paste, so typing it once names every use.
    /// </summary>
    public static class RowsAsInsert
    {
        public const int RowsPerInsert = 1000;
        public const string TableDefault = "TableName";
        public const string TempTableDefault = "#Pasted";

        /// <summary>Stands for the table's name until the SQL is formatted; then it becomes the name or the placeholder.</summary>
        internal const string Marker = "QuillPastedTable";

        /// <summary>The SQL for rows as guessed, with <see cref="Marker"/> for the table's name ("#" + marker for a temp table).</summary>
        public static string Sql(CopiedRows rows, bool tempTable, IdentifierBracketing bracketing = IdentifierBracketing.IfRequired, int sqlVersion = 170, CultureInfo culture = null,
            Func<string, string> keyword = null, Func<string, string> type = null) =>
            Sql(PastePlan.From(rows, culture), tempTable, bracketing, sqlVersion, keyword, type);

        /// <summary>The SQL for a plan, with <see cref="Marker"/> for the table's name ("#" + marker for a temp table).</summary>
        /// <remarks>
        /// <paramref name="keyword"/> and <paramref name="type"/> give keywords and type names their case (for pastes
        /// too big to format); lower case when null.
        /// </remarks>
        public static string Sql(PastePlan plan, bool tempTable, IdentifierBracketing bracketing = IdentifierBracketing.IfRequired, int sqlVersion = 170,
            Func<string, string> keyword = null, Func<string, string> type = null)
        {
            string K(string k) => keyword == null ? k : keyword(k);
            string T(string t) => type == null ? t : type(t);
            var rows = plan.Rows;
            var included = Enumerable.Range(0, plan.Columns.Count).Where(i => plan.Columns[i].Include).ToList();
            if (included.Count == 0) included = Enumerable.Range(0, plan.Columns.Count).ToList();
            var names = included.Select(i => Identifiers.Unquote((plan.Columns[i].Name ?? "").Trim())).Select((n, k) => n.Length > 0 ? n : "Column" + (included[k] + 1)).ToList();
            if (tempTable) names = Unique(names);
            var quoted = names.Select(n => Identifiers.Format(n, bracketing)).ToList();
            var types = included.Select(i => string.IsNullOrWhiteSpace(plan.Columns[i].Type) ? plan.Columns[i].Guess : plan.Columns[i].Type.Trim()).ToList();
            string table = tempTable ? "#" + Marker : Marker;
            bool identity = !tempTable && included.Any(i => plan.Columns[i].IsIdentity);
            var sb = new StringBuilder();
            if (tempTable)
            {
                if (sqlVersion >= 130) sb.Append(K("drop table if exists ")).Append(table).Append(";\n\n");
                else sb.Append(K("if ")).Append("object_id('tempdb..").Append(table).Append("')").Append(K(" is not null drop table ")).Append(table).Append(";\n\n");
                sb.Append(K("create table ")).Append(table).Append("\n(\n");
                for (int i = 0; i < quoted.Count; i++)
                    sb.Append("    ").Append(quoted[i]).Append(' ').Append(TypeCase(types[i], T)).Append(i < quoted.Count - 1 ? ",\n" : "\n");
                sb.Append(");\n\n");
            }
            if (identity) sb.Append(K("set identity_insert ")).Append(table).Append(K(" on")).Append(";\n\n");
            // Without copied names, the columns have names only once a table gave them or they were typed.
            bool named = rows.HasHeader || plan.Columns.Any(c => !string.Equals(c.Name, c.PastedName, StringComparison.Ordinal));
            bool list = tempTable || named || included.Count < plan.Columns.Count;
            string columnList = list ? " (" + string.Join(", ", quoted) + ")" : "";
            for (int start = 0; start < rows.Rows.Count; start += RowsPerInsert)
            {
                if (start > 0) sb.Append("\n\n");
                sb.Append(K("insert into ")).Append(table).Append(columnList).Append('\n').Append(K("values")).Append('\n');
                int end = Math.Min(rows.Rows.Count, start + RowsPerInsert);
                for (int r = start; r < end; r++)
                {
                    var row = rows.Rows[r];
                    sb.Append("    (").Append(string.Join(", ", included.Select((c, k) => RowValues.Literal(row[c], types[k], plan.Culture, K)))).Append(r < end - 1 ? "),\n" : ");");
                }
            }
            if (identity) sb.Append("\n\n").Append(K("set identity_insert ")).Append(table).Append(K(" off")).Append(';');
            return sb.ToString();
        }

        /// <summary>
        /// The formatted SQL as a snippet body: dollar signs doubled (literal in a snippet), the marker, bracketed or
        /// not, turned into <paramref name="table"/> (a temp table's name gets its #), or into the $table$ placeholder
        /// when no name is given.
        /// </summary>
        public static string SnippetBody(string sql, bool tempTable, string table = null)
        {
            string body = sql.Replace("$", "$$");
            string name = (table ?? "").Trim();
            if (tempTable && name.Length > 0 && !name.StartsWith("#") && !name.StartsWith("[#")) name = "#" + name;
            string replacement = name.Length > 0 ? name.Replace("$", "$$") : "$table:" + (tempTable ? TempTableDefault : TableDefault) + "$";
            var marker = new Regex(@"\[?" + (tempTable ? "#" : "") + Marker + @"\]?", RegexOptions.IgnoreCase);
            return marker.Replace(body, _ => replacement);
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
