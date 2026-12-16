using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Quill.Core;
using Quill.Core.Results;
using Quill.Core.Settings;
using Xunit;
using Xunit.Abstractions;

namespace Quill.Core.Tests
{
    public class RowsAsInsertTests
    {
        private readonly ITestOutputHelper _out;
        public RowsAsInsertTests(ITestOutputHelper output) { _out = output; }

        private const string Copied =
            "OrderId\tCustomer\tTotal\tShippedAt\tNote\r\n" +
            "1\tAlpha Shop\t12.50\t2026-01-05 10:30:00.000\tNULL\r\n" +
            "2\tO'Brien & Co\t7.25\tNULL\tfirst order\r\n";

        private static QuillEngine Engine() => new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());

        [Fact]
        public void Parse_ReadsHeaderAndRows()
        {
            var rows = CopiedRows.Parse(Copied, CultureInfo.InvariantCulture);
            Assert.True(rows.HasHeader);
            Assert.Equal(new[] { "OrderId", "Customer", "Total", "ShippedAt", "Note" }, rows.Columns);
            Assert.Equal(2, rows.Rows.Count);
        }

        [Fact]
        public void Parse_GridCopyWithHeaders()
        {
            // As SSMS's Copy with Headers writes it: tabs, CRLF, a line break after the last row.
            string copied =
                "Id\tStepName\tPath\tParentId\tIsOn\tSortOrder\tIsPinned\tOwnerId\r\n" +
                "201\tReview\tTasks -> Review\t13\t1\t201\t0\t0\r\n" +
                "202\tApprove Later\tTasks -> People -> Approve Later\t61\t1\t202\t0\t0\r\n" +
                "203\tNotes\tNotes\t0\t1\t203\t1\t0\r\n" +
                "204\tExport Jobs\tReports -> Export Jobs (CSV)\t36\t1\t204\t0\t0\r\n";
            var rows = CopiedRows.Parse(copied);
            Assert.NotNull(rows);
            Assert.True(rows.HasHeader);
            Assert.Equal(4, rows.Rows.Count);
        }

        [Theory]
        // Spaces where the tabs were, and one row with a single space in it.
        [InlineData("Id    Name    Age    Active\r\n0    Ann    48    1\r\n1    Ben    23    0\r\n2 Cat    43    0\r\n\r\n")]
        // Tabs, and the same row.
        [InlineData("Id\tName\tAge\tActive\r\n0\tAnn\t48\t1\r\n1\tBen\t23\t0\r\n2 Cat\t43\t0\r\n")]
        public void Parse_TextFromAnEditor(string text)
        {
            var rows = CopiedRows.Parse(text, CultureInfo.InvariantCulture);
            Assert.NotNull(rows);
            Assert.Equal(new[] { "Id", "Name", "Age", "Active" }, rows.Columns);
            Assert.Equal(new[] { "2", "Cat", "43", "0" }, rows.Rows[2]);
        }

        [Fact]
        public void Parse_ColumnsLinedUpWithSpacesKeepSingleSpacesInValues()
        {
            var rows = CopiedRows.Parse("  Id   Customer      Total\r\n  1    Alpha Shop    12.50\r\n  2    Beta Ltd      7.25\r\n", CultureInfo.InvariantCulture);
            Assert.Equal(new[] { "Id", "Customer", "Total" }, rows.Columns);
            Assert.Equal(new[] { "1", "Alpha Shop", "12.50" }, rows.Rows[0]);
        }

        [Theory]
        [InlineData("select a\r\nfrom b\r\n")]                // as many words a line, but no values
        [InlineData("Id Name\r\n")]                             // one line
        [InlineData("Id Name\r\n1 Ann\r\n2 Ben Cole Davis\r\n")] // ragged
        public void Parse_WordsAreNotRows(string text)
        {
            Assert.Null(CopiedRows.Parse(text, CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Parse_FirstLineWithValuesIsARow()
        {
            var rows = CopiedRows.Parse("1\tAlpha\r\n2\tBeta\r\n", CultureInfo.InvariantCulture);
            Assert.False(rows.HasHeader);
            Assert.Equal(new[] { "Column1", "Column2" }, rows.Columns);
            Assert.Equal(2, rows.Rows.Count);
        }

        [Fact]
        public void Parse_JoinsACellThatHeldALineBreak()
        {
            var rows = CopiedRows.Parse("Id\tNote\r\n1\tfirst line\r\nsecond line\r\n2\tshort\r\n", CultureInfo.InvariantCulture);
            Assert.Equal(2, rows.Rows.Count);
            Assert.Equal("first line\nsecond line", rows.Rows[0][1]);
        }

        [Theory]
        [InlineData("select *\r\nfrom Orders\r\n")]          // plain text: no tabs, words
        [InlineData("Id\tName\r\n")]                          // names only
        [InlineData("a\tb\r\n1\t2\t3\r\n")]                   // more cells than names
        [InlineData("")]
        public void Parse_NotRows(string text)
        {
            Assert.Null(CopiedRows.Parse(text, CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Parse_OneColumnOfNumbers()
        {
            var rows = CopiedRows.Parse("OrderId\r\n1\r\n2\r\n", CultureInfo.InvariantCulture);
            Assert.Equal(new[] { "OrderId" }, rows.Columns);
            Assert.Equal(2, rows.Rows.Count);
        }

        [Theory]
        [InlineData("42", ValueKind.Int)]
        [InlineData("007", ValueKind.Text)]
        [InlineData("-3.75", ValueKind.Decimal)]
        [InlineData("1.5E+20", ValueKind.Float)]
        [InlineData("0x1F2E", ValueKind.Hex)]
        [InlineData("6F9619FF-8B86-D011-B42D-00C04FC964FF", ValueKind.Guid)]
        [InlineData("2026-01-05", ValueKind.Date)]
        [InlineData("2026-01-05 10:30:00.123", ValueKind.DateTime)]
        [InlineData("2026-01-05 10:30:00.1234567 +02:00", ValueKind.DateTimeOffset)]
        [InlineData("10:30:00", ValueKind.Time)]
        [InlineData("NULL", ValueKind.Null)]
        [InlineData("", ValueKind.Empty)]
        [InlineData("Alpha", ValueKind.Text)]
        public void Values_Kinds(string value, ValueKind kind)
        {
            Assert.Equal(kind, RowValues.KindOf(value, CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Values_CommaDecimalsInACommaCulture()
        {
            Assert.Equal(ValueKind.Decimal, RowValues.KindOf("12,5", new CultureInfo("de-DE")));
            Assert.Equal(ValueKind.Text, RowValues.KindOf("12,5", CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Sql_InsertIntoATableToBeNamed()
        {
            var sql = RowsAsInsert.Sql(CopiedRows.Parse(Copied, CultureInfo.InvariantCulture), tempTable: false, culture: CultureInfo.InvariantCulture);
            Assert.Equal(
                "insert into QuillPastedTable (OrderId, Customer, Total, ShippedAt, Note)\nvalues\n" +
                "    (1, 'Alpha Shop', 12.50, '2026-01-05 10:30:00.000', null),\n" +
                "    (2, 'O''Brien & Co', 7.25, null, 'first order');", sql);
        }

        [Fact]
        public void Sql_TempTableWithATypePerColumn()
        {
            var sql = RowsAsInsert.Sql(CopiedRows.Parse(Copied, CultureInfo.InvariantCulture), tempTable: true, culture: CultureInfo.InvariantCulture);
            Assert.StartsWith("drop table if exists #QuillPastedTable;\n\ncreate table #QuillPastedTable\n(\n" +
                "    OrderId int,\n    Customer varchar(12),\n    Total decimal(4, 2),\n    ShippedAt datetime2(3),\n    Note varchar(11)\n);\n\n" +
                "insert into #QuillPastedTable (OrderId, Customer, Total, ShippedAt, Note)\nvalues\n", sql);
        }

        [Fact]
        public void Sql_OldServersDropTheTempTableTheOldWay()
        {
            var sql = RowsAsInsert.Sql(CopiedRows.Parse(Copied, CultureInfo.InvariantCulture), tempTable: true, sqlVersion: 120, culture: CultureInfo.InvariantCulture);
            Assert.StartsWith("if object_id('tempdb..#QuillPastedTable') is not null drop table #QuillPastedTable;", sql);
        }

        [Fact]
        public void Sql_UnicodeTextGetsN_AndTypesWiden()
        {
            var rows = CopiedRows.Parse("Id\tName\tAmount\r\n1\tZoë\t3\r\n5000000000\tAl\t2.5\r\n", CultureInfo.InvariantCulture);
            var sql = RowsAsInsert.Sql(rows, tempTable: true, culture: CultureInfo.InvariantCulture);
            Assert.Contains("Id bigint,", sql);
            Assert.Contains("Name nvarchar(3),", sql);
            Assert.Contains("Amount decimal(2, 1)", sql);
            Assert.Contains("(1, N'Zoë', 3)", sql);
        }

        [Fact]
        public void Sql_DuplicateNamesInATempTableAreNumbered()
        {
            var rows = CopiedRows.Parse("Id\tId\r\n1\t2\r\n", CultureInfo.InvariantCulture);
            Assert.Contains("(Id, Id2)", RowsAsInsert.Sql(rows, tempTable: true, culture: CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Sql_AThousandRowsAnInsert()
        {
            var sb = new StringBuilder("Id\r\n");
            for (int i = 1; i <= 2500; i++) sb.Append(i).Append("\r\n");
            var sql = RowsAsInsert.Sql(CopiedRows.Parse(sb.ToString(), CultureInfo.InvariantCulture), tempTable: false);
            Assert.Equal(3, sql.Split(new[] { "insert into" }, System.StringSplitOptions.None).Length - 1);
        }

        [Fact]
        public void Engine_TableNameIsTheSelectedPlaceholder()
        {
            var e = Engine().PasteAsInsert(Copied, tempTable: false, text: "", start: 0, length: 0, culture: CultureInfo.InvariantCulture);
            Assert.NotNull(e);
            _out.WriteLine(e.NewText);
            Assert.Equal(RowsAsInsert.TableDefault, e.NewText.Substring(e.Caret, e.SelectionLength));
            Assert.DoesNotContain(RowsAsInsert.Marker, e.NewText, System.StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Engine_TempTableNameIsLinkedEverywhere()
        {
            var e = Engine().PasteAsInsert(Copied, tempTable: true, text: "", start: 0, length: 0, culture: CultureInfo.InvariantCulture);
            _out.WriteLine(e.NewText);
            Assert.Equal(3, e.Fields.Count(f => f.Name == "table"));
            Assert.All(e.Fields, f => Assert.Equal(RowsAsInsert.TempTableDefault, e.NewText.Substring(f.Start, f.Length)));
        }

        [Fact]
        public void Engine_EachRowOnOneLine()
        {
            foreach (var profile in new[] { new FormatProfile(), TestProfiles.LowerCaseLeadingCommas() })
            {
                var e = new QuillEngine(new QuillSettings(), profile).PasteAsInsert(Copied, tempTable: true, text: "", start: 0, length: 0, culture: CultureInfo.InvariantCulture);
                _out.WriteLine(e.NewText);
                _out.WriteLine("----");
                Assert.Contains("(1, 'Alpha Shop', 12.50, '2026-01-05 10:30:00.000', null)", e.NewText, System.StringComparison.OrdinalIgnoreCase);
                Assert.Contains("(2, 'O''Brien & Co', 7.25, null, 'first order')", e.NewText, System.StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void Engine_TooManyRowsToFormatStillFollowTheCase()
        {
            var sb = new StringBuilder("Id\tName\r\n");
            for (int i = 1; i <= QuillEngine.MaxFormattedPasteRows + 1; i++) sb.Append(i).Append("\tNULL\r\n");
            var e = new QuillEngine(new QuillSettings(), new FormatProfile()).PasteAsInsert(sb.ToString(), tempTable: true, text: "", start: 0, length: 0, culture: CultureInfo.InvariantCulture);
            Assert.StartsWith("DROP TABLE IF EXISTS #Pasted;", e.NewText);
            Assert.Contains("Id INT,", e.NewText);
            Assert.Contains("Name NVARCHAR(100)", e.NewText);
            Assert.Contains("(1, NULL)", e.NewText);
            Assert.Contains("INSERT INTO #Pasted (Id, Name)", e.NewText);
        }

        [Fact]
        public void Engine_DollarSignsInValuesStayLiteral()
        {
            var e = Engine().PasteAsInsert("Price\tLabel\r\n1\t$5 off\r\n", tempTable: false, text: "", start: 0, length: 0, culture: CultureInfo.InvariantCulture);
            Assert.Contains("'$5 off'", e.NewText);
        }

        [Fact]
        public void Engine_LargePasteTime()
        {
            var sb = new StringBuilder("Id\tName\tAmount\tCreated\tCode\tNote\r\n");
            for (int i = 1; i <= 2000; i++) sb.Append(i).Append("\tCustomer ").Append(i).Append('\t').Append(i * 1.25m).Append("\t2026-01-05 10:30:00.000\t").Append(System.Guid.NewGuid()).Append("\tNULL\r\n");
            var watch = Stopwatch.StartNew();
            var e = Engine().PasteAsInsert(sb.ToString(), tempTable: true, text: "", start: 0, length: 0, culture: CultureInfo.InvariantCulture);
            _out.WriteLine($"2000 rows: {watch.ElapsedMilliseconds} ms, {e.NewText.Length} chars");
            Assert.NotNull(e);
        }
    }
}
