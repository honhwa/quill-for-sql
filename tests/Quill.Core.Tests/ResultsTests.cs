using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Quill.Core.Results;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class AggregateTests
    {
        private static CellAggregates Aggregate(params string[] cells) => Aggregate(CultureInfo.InvariantCulture, cells);

        private static CellAggregates Aggregate(CultureInfo culture, params string[] cells)
        {
            var agg = new CellAggregator(culture);
            foreach (var c in cells) agg.Add(c);
            return agg.Result();
        }

        private static string Summary(params string[] cells) => SummaryFormatter.Format(Aggregate(cells), 2);

        [Fact]
        public void Matches_the_sql_complete_example()
        {
            // 25 values of AssignedTo: MAX 55, MIN 2, AVG 24.56, SUM 614, COUNT 25, DISTINCT 18.
            var values = new[] { 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 33, 40, 55, 6, 40, 40, 40, 40, 40, 40 };
            Assert.Equal(614, values.Sum());
            var a = Aggregate(values.Select(v => v.ToString(CultureInfo.InvariantCulture)).ToArray());
            Assert.Equal(CellValueKind.Number, a.Kind);
            Assert.Equal(25, a.Count);
            Assert.Equal(18, a.DistinctCount);
            Assert.Equal("MAX 55     MIN 2     AVG 24.56     SUM 614     COUNT 25     DISTINCT 18", SummaryFormatter.Format(a, 2));
        }

        [Fact]
        public void Nulls_are_not_counted()
        {
            var a = Aggregate("10", "NULL", "20", null, "30");
            Assert.Equal(5, a.CellCount);
            Assert.Equal(2, a.NullCount);
            Assert.Equal(3, a.Count);
            Assert.Equal(20m, a.Average);
            Assert.Equal("MAX 30     MIN 10     AVG 20     SUM 60     COUNT 3     DISTINCT 3     NULL 2", SummaryFormatter.Format(a, 2));
        }

        [Fact]
        public void A_null_string_is_a_value_when_the_host_knows_nulls()
        {
            var agg = new CellAggregator(CultureInfo.InvariantCulture);
            agg.Add("NULL", isNull: false);
            agg.Add("x", isNull: false);
            agg.Add("NULL", isNull: true);
            var a = agg.Result();
            Assert.Equal(CellValueKind.Text, a.Kind);
            Assert.Equal(2, a.Count);
            Assert.Equal(1, a.NullCount);
            Assert.Equal(2, a.DistinctCount);
        }

        [Fact]
        public void Only_nulls()
        {
            var a = Aggregate("NULL", "NULL");
            Assert.Equal(CellValueKind.None, a.Kind);
            Assert.Equal("COUNT 0     DISTINCT 0     NULL 2", SummaryFormatter.Format(a, 2));
        }

        [Fact]
        public void Empty_selection_has_no_text()
        {
            Assert.Equal("", SummaryFormatter.Format(Aggregate(), 2));
            Assert.Equal("", SummaryFormatter.Format(null, 2));
        }

        [Fact]
        public void Decimals_are_rounded_to_the_limit_and_trailing_zeros_dropped()
        {
            var a = Aggregate("1.0000", "2.5000", "0.3333");
            Assert.Equal(3.8333m, a.Sum);
            Assert.Equal("MAX 2.5     MIN 0.33     AVG 1.28     SUM 3.83     COUNT 3     DISTINCT 3", SummaryFormatter.Format(a, 2));
            Assert.Equal("MAX 3     MIN 0     AVG 1     SUM 4     COUNT 3     DISTINCT 3", SummaryFormatter.Format(a, 0));
            Assert.Equal("MAX 2.5     MIN 0.3333     AVG 1.2778     SUM 3.8333     COUNT 3     DISTINCT 3", SummaryFormatter.Format(a, 4));
        }

        [Fact]
        public void Rounding_is_away_from_zero_and_never_negative_zero()
        {
            Assert.Equal("0.13", SummaryFormatter.FormatNumber(0.125m, 2));
            Assert.Equal("-0.13", SummaryFormatter.FormatNumber(-0.125m, 2));
            Assert.Equal("0", SummaryFormatter.FormatNumber(-0.001m, 2));
            Assert.Equal("0", SummaryFormatter.FormatNumber(-0.001d, 2));
            Assert.Equal("1234567.5", SummaryFormatter.FormatNumber(1234567.5m, 2));
        }

        [Fact]
        public void Equal_numbers_written_differently_are_one_distinct_value()
        {
            var a = Aggregate("1", "1.0", "1.00", "2");
            Assert.Equal(2, a.DistinctCount);
        }

        [Fact]
        public void Negative_numbers_and_exponents()
        {
            var a = Aggregate("-5", "1E+2", "2.5e-1", "+3");
            Assert.Equal(CellValueKind.Number, a.Kind);
            Assert.Equal(98.25m, a.Sum);
            Assert.Equal(-5m, a.Min);
            Assert.Equal(100m, a.Max);
        }

        [Fact]
        public void Huge_floats_fall_back_to_double()
        {
            var a = Aggregate("1E+300", "2E+300");
            Assert.Equal(CellValueKind.Number, a.Kind);
            Assert.True(a.IsApproximate);
            Assert.Equal(3e300, a.SumApproximate, 3);
            Assert.Equal("MAX 2E+300     MIN 1E+300     AVG 1.5E+300     SUM 3E+300     COUNT 2     DISTINCT 2", SummaryFormatter.Format(a, 2));
        }

        [Fact]
        public void Decimal_overflow_switches_to_double()
        {
            string big = "79228162514264337593543950335"; // decimal.MaxValue
            var a = Aggregate(big, big);
            Assert.True(a.IsApproximate);
            Assert.Equal(2 * 7.9228162514264337593543950335e28, a.SumApproximate, 3);
        }

        [Fact]
        public void Current_culture_numbers_are_accepted_after_invariant()
        {
            var german = new CultureInfo("de-DE");
            var a = Aggregate(german, "1,5", "2,25", "3.5");
            Assert.Equal(CellValueKind.Number, a.Kind);
            Assert.Equal(7.25m, a.Sum);
        }

        [Fact]
        public void Thousands_separators_and_specials_are_text()
        {
            Assert.Equal(CellValueKind.Text, Aggregate("1,234", "5").Kind);
            Assert.Equal(CellValueKind.Text, Aggregate("NaN").Kind);
            Assert.Equal(CellValueKind.Text, Aggregate("Infinity").Kind);
            Assert.Equal(CellValueKind.Text, Aggregate("0x1F").Kind);
            Assert.Equal(CellValueKind.Text, Aggregate("$5").Kind);
            Assert.Equal(CellValueKind.Text, Aggregate("").Kind);
        }

        [Fact]
        public void Mixed_numbers_and_text_only_count()
        {
            var a = Aggregate("1", "abc", "2", "abc");
            Assert.Equal(CellValueKind.Text, a.Kind);
            Assert.Equal("COUNT 4     DISTINCT 3", SummaryFormatter.Format(a, 2));
        }

        [Fact]
        public void Dates_give_min_and_max_as_shown()
        {
            var a = Aggregate("2024-03-01 00:00:00.000", "2023-12-31 23:59:59.997", "2024-01-15 10:30:00.000", "2024-03-01 00:00:00.000");
            Assert.Equal(CellValueKind.Date, a.Kind);
            Assert.Equal("MAX 2024-03-01 00:00:00.000     MIN 2023-12-31 23:59:59.997     COUNT 4     DISTINCT 3", SummaryFormatter.Format(a, 2));
        }

        [Fact]
        public void Date_only_datetime2_and_offset_values()
        {
            Assert.Equal(CellValueKind.Date, Aggregate("2024-01-15", "2023-02-01").Kind);
            Assert.Equal(CellValueKind.Date, Aggregate("2024-01-15 10:30:00.1234567").Kind);
            var a = Aggregate("2024-01-15 10:30:00.0000000 +02:00", "2024-01-15 09:00:00.0000000 +00:00");
            Assert.Equal(CellValueKind.Date, a.Kind);
            // 10:30 +02:00 is 08:30 UTC, earlier than 09:00 UTC.
            Assert.Equal("2024-01-15 10:30:00.0000000 +02:00", a.MinText);
        }

        [Fact]
        public void Time_of_day_values()
        {
            var a = Aggregate("10:30:00.1234567", "08:15:00.0000000", "23:00:00");
            Assert.Equal(CellValueKind.Date, a.Kind);
            Assert.Equal("08:15:00.0000000", a.MinText);
            Assert.Equal("23:00:00", a.MaxText);
        }

        [Fact]
        public void Text_that_only_looks_like_a_date_is_text()
        {
            Assert.Equal(CellValueKind.Text, Aggregate("Jan 5").Kind);
            Assert.Equal(CellValueKind.Text, Aggregate("1/2").Kind);
        }

        [Fact]
        public void Bit_columns_are_numbers()
        {
            var a = Aggregate("1", "0", "1");
            Assert.Equal(2m, a.Sum);
        }

        [Fact]
        public void Truncated_results_say_so()
        {
            var table = new CellTable(new[] { 0 }, new[] { new RowRange(0, 10) });
            var a = SelectionExport.Summarize(new[] { table }, (r, c) => (r + 1).ToString(CultureInfo.InvariantCulture), maxCells: 4);
            Assert.True(a.Truncated);
            Assert.Equal(4, a.CellCount);
            Assert.Equal(10m, a.Sum);
            Assert.EndsWith("(first 4 cells)", SummaryFormatter.Format(a, 2));
        }

        [Fact]
        public void Summarize_respects_known_nulls_and_cancellation()
        {
            var table = new CellTable(new[] { 0, 1 }, new[] { new RowRange(0, 2) });
            var cells = new Dictionary<(long, int), string> { [(0, 0)] = "NULL", [(0, 1)] = null, [(1, 0)] = "5", [(1, 1)] = "6" };
            var exact = SelectionExport.Summarize(new[] { table }, (r, c) => cells[(r, c)], 0, nullTextIsNull: false);
            Assert.Equal(1, exact.NullCount);
            Assert.Equal(CellValueKind.Text, exact.Kind);
            var loose = SelectionExport.Summarize(new[] { table }, (r, c) => cells[(r, c)], 0);
            Assert.Equal(2, loose.NullCount);
            Assert.Equal(11m, loose.Sum);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.Null(SelectionExport.Summarize(new[] { table }, (r, c) => cells[(r, c)], 0, cancel: cts.Token));
            }
        }
    }

    public class SelectionLayoutTests
    {
        private static CellBlock B(long row, int col, long rows, int cols) => new CellBlock(row, col, rows, cols);

        private static string Describe(IReadOnlyList<CellTable> tables) =>
            string.Join(" | ", tables.Select(t => "cols " + string.Join(",", t.Columns) + " rows " + string.Join(",", t.Rows)));

        [Fact]
        public void One_block_is_one_table()
        {
            var tables = SelectionLayout.Tables(new[] { B(2, 1, 3, 2) });
            Assert.Equal("cols 1,2 rows 2+3", Describe(tables));
            Assert.Equal(6, tables[0].CellCount);
            Assert.Equal(new long[] { 2, 3, 4 }, tables[0].RowIndexes().ToArray());
        }

        [Fact]
        public void Ctrl_clicked_rows_of_the_same_columns_share_a_header()
        {
            var tables = SelectionLayout.Tables(new[] { B(5, 1, 1, 3), B(0, 1, 2, 3), B(2, 1, 1, 3) });
            Assert.Equal("cols 1,2,3 rows 0+3,5+1", Describe(tables));
        }

        [Fact]
        public void Ctrl_clicked_whole_columns_become_one_table()
        {
            var tables = SelectionLayout.Tables(new[] { B(0, 1, 100, 1), B(0, 4, 100, 1) });
            Assert.Equal("cols 1,4 rows 0+100", Describe(tables));
        }

        [Fact]
        public void Overlapping_blocks_count_each_cell_once()
        {
            var blocks = new[] { B(0, 0, 3, 3), B(1, 1, 3, 3) };
            Assert.Equal(9 + 9 - 4, SelectionLayout.CellCount(blocks));
            var tables = SelectionLayout.Tables(blocks);
            Assert.Equal("cols 0,1,2 rows 0+1 | cols 0,1,2,3 rows 1+2 | cols 1,2,3 rows 3+1", Describe(tables));
        }

        [Fact]
        public void Different_shapes_stay_separate_tables_in_row_order()
        {
            var tables = SelectionLayout.Tables(new[] { B(10, 2, 1, 1), B(0, 1, 2, 2) });
            Assert.Equal("cols 1,2 rows 0+2 | cols 2 rows 10+1", Describe(tables));
        }

        [Fact]
        public void Empty_and_invalid_blocks_are_ignored()
        {
            Assert.Empty(SelectionLayout.Tables(null));
            Assert.Empty(SelectionLayout.Tables(new[] { B(0, 0, 0, 5), B(-1, 0, 1, 1), B(0, 0, 1, 0) }));
            Assert.Equal(0, SelectionLayout.CellCount(new CellBlock[0]));
        }

        [Fact]
        public void Huge_selections_cost_nothing_to_lay_out()
        {
            var tables = SelectionLayout.Tables(new[] { B(0, 1, 50_000_000, 20) });
            Assert.Equal(1_000_000_000, tables[0].CellCount);
        }
    }

    public class CsvTests
    {
        private static IReadOnlyList<string> Row(params string[] values) => values;

        [Fact]
        public void Default_options_quote_only_when_needed()
        {
            string csv = CsvWriter.Write(Row("Id", "Name", "City"), new[] { Row("16", "Smith, Jane", "Denver") }, new CsvOptions());
            Assert.Equal("Id,Name,City\r\n16,\"Smith, Jane\",Denver\r\n", csv);
        }

        [Fact]
        public void Force_quote_quotes_everything_but_null()
        {
            var options = new CsvOptions { ForceQuote = true };
            string csv = CsvWriter.Write(Row("Id", "Name", "City"), new[] { Row("16", "Smith, Jane", "Denver"), Row("17", "", null) }, options);
            Assert.Equal("\"Id\",\"Name\",\"City\"\r\n\"16\",\"Smith, Jane\",\"Denver\"\r\n\"17\",\"\",\r\n", csv);
        }

        [Fact]
        public void Quotes_and_line_breaks_are_escaped()
        {
            var options = new CsvOptions();
            Assert.Equal("\"say \"\"hi\"\"\"", CsvWriter.Field("say \"hi\"", options));
            Assert.Equal("\"a\r\nb\"", CsvWriter.Field("a\r\nb", options));
            Assert.Equal("\"a\nb\"", CsvWriter.Field("a\nb", options));
            Assert.Equal("\" padded \"", CsvWriter.Field(" padded ", options));
            Assert.Equal("plain", CsvWriter.Field("plain", options));
            Assert.Equal("", CsvWriter.Field("", options));
        }

        [Fact]
        public void Custom_quote_and_separator()
        {
            var options = new CsvOptions { Quote = "'", Separator = ";" };
            Assert.Equal("'O''Brien'", CsvWriter.Field("O'Brien", options));
            Assert.Equal("'1;2'", CsvWriter.Field("1;2", options));
            Assert.Equal("1,2", CsvWriter.Field("1,2", options));
            Assert.Equal("a \"b\"", CsvWriter.Field("a \"b\"", options));
        }

        [Fact]
        public void Tab_and_space_separators()
        {
            var tab = new CsvOptions { Separator = "\t" };
            Assert.Equal("a\tb c\r\n", CsvWriter.Write(null, new[] { Row("a", "b c") }, tab));
            var space = new CsvOptions { Separator = " " };
            Assert.Equal("a \"b c\"\r\n", CsvWriter.Write(null, new[] { Row("a", "b c") }, space));
        }

        [Fact]
        public void No_quote_character_disables_quoting()
        {
            var options = new CsvOptions { Quote = "", ForceQuote = true };
            Assert.Equal("a,b\r\n", CsvWriter.Write(null, new[] { Row("a,b") }, new CsvOptions { Quote = "" }));
            Assert.Equal("x", CsvWriter.Field("x", options));
        }

        [Fact]
        public void Header_can_be_turned_off_and_null_text_set()
        {
            var options = new CsvOptions { Header = false, NullText = "NULL" };
            Assert.Equal("1,NULL\r\n", CsvWriter.Write(Row("A", "B"), new[] { Row("1", null) }, options));
        }

        [Fact]
        public void Options_come_from_settings()
        {
            var o = CsvOptions.From(new CsvExportSettings { Separator = "tab", Quote = "'", ForceQuote = true, Header = false, Unicode = false });
            Assert.Equal("\t", o.Separator);
            Assert.Equal("'", o.Quote);
            Assert.True(o.ForceQuote);
            Assert.False(o.Header);
            Assert.False(o.Unicode);
            Assert.Equal(",", CsvOptions.From(new CsvExportSettings()).Separator);
            Assert.Equal(";", CsvOptions.NormalizeSeparator("semicolon"));
            Assert.Equal(" ", CsvOptions.NormalizeSeparator("space"));
            Assert.Equal("\t", CsvOptions.NormalizeSeparator("\\t"));
            Assert.Equal("|", CsvOptions.NormalizeSeparator("|"));
            Assert.Equal(",", CsvOptions.NormalizeSeparator(""));
        }

        [Fact]
        public void Defaults_match_the_sql_complete_settings()
        {
            var s = new CsvExportSettings();
            Assert.True(s.Unicode);
            Assert.True(s.Header);
            Assert.Equal("\"", s.Quote);
            Assert.False(s.ForceQuote);
            Assert.Equal(",", s.Separator);
            var g = new ResultGridSettings();
            Assert.Equal(SummaryPanelVisibility.Always, g.SummaryPanel);
            Assert.Equal(2, g.DecimalPlaces);
        }

        [Fact]
        public void Unicode_files_get_a_bom()
        {
            var bytes = CsvWriter.ToFileBytes("é", new CsvOptions { Unicode = true });
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF, 0xC3, 0xA9 }, bytes);
            var plain = CsvWriter.ToFileBytes("a", new CsvOptions { Unicode = false });
            Assert.Equal((byte)'a', plain[plain.Length - 1]);
            Assert.False(plain.Length > 1 && plain[0] == 0xEF);
        }

        [Fact]
        public void Selection_to_csv_writes_one_block_per_table()
        {
            var headers = new Dictionary<int, string> { [1] = "Id", [2] = "Name", [3] = "Notes" };
            CellReader read = (r, c) => c == 1 ? (r + 1).ToString(CultureInfo.InvariantCulture) : c == 2 ? "N" + r : r == 0 ? null : "x, y";
            var tables = SelectionLayout.Tables(new[] { new CellBlock(0, 1, 2, 3), new CellBlock(5, 2, 1, 1) });
            string csv = SelectionExport.ToCsv(tables, c => headers[c], read, new CsvOptions());
            Assert.Equal("Id,Name,Notes\r\n1,N0,\r\n2,N1,\"x, y\"\r\n\r\nName\r\nN5\r\n", csv);
        }

        [Fact]
        public void Selection_to_csv_without_header()
        {
            var tables = SelectionLayout.Tables(new[] { new CellBlock(0, 0, 2, 1) });
            string csv = SelectionExport.ToCsv(tables, c => "A", (r, c) => "v" + r, new CsvOptions { Header = false });
            Assert.Equal("v0\r\nv1\r\n", csv);
        }

        [Fact]
        public void Json_settings_round_trip()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "quill-results-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "settings.json"),
                    "{ \"resultGrid\": { \"summaryPanel\": \"WhenMultipleCellsSelected\", \"decimalPlaces\": 4, \"maxSummaryCells\": 500 }, \"csvExport\": { \"separator\": \";\", \"forceQuote\": true } }",
                    Encoding.UTF8);
                using (var store = new SettingsStore(dir))
                {
                    var s = store.LoadSettings();
                    Assert.Equal(SummaryPanelVisibility.WhenMultipleCellsSelected, s.ResultGrid.SummaryPanel);
                    Assert.Equal(4, s.ResultGrid.DecimalPlaces);
                    Assert.Equal(500, s.ResultGrid.MaxSummaryCells);
                    Assert.Equal(";", s.CsvExport.Separator);
                    Assert.True(s.CsvExport.ForceQuote);
                    Assert.True(s.CsvExport.Header);
                }
            }
            finally
            {
                System.IO.Directory.Delete(dir, true);
            }
        }
    }
}
