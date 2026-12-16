using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Results;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class PastePlanTests
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private const string Pets =
            "Id\tPetName\tPetAge\tPetCollar\tIsFluffy\tNickname\r\n" +
            "0\tAnn\t48\t1\t0\tNULL\r\n" +
            "1\tBen\t23\t0\t1\tNULL\r\n";

        private static PastePlan Plan(string text = Pets) => PastePlan.From(CopiedRows.Parse(text, Inv), Inv);

        private static DbObject Table(string schema, string name, params DbColumn[] columns) =>
            new DbObject { Schema = schema, Name = name, Kind = DbObjectKind.Table, Columns = columns.ToList() };

        private static DbColumn Col(string name, string type, bool identity = false, bool computed = false) =>
            new DbColumn { Name = name, DataType = type, IsIdentity = identity, IsComputed = computed };

        [Fact]
        public void Guesses_ZeroOneAndNullColumnsAreQuestions()
        {
            var p = Plan();
            var hat = p.Columns[3];
            Assert.Equal("int", hat.Type);
            Assert.NotNull(hat.Question);
            Assert.Contains("bit", hat.Choices);
            Assert.Equal("bit", p.Columns[4].Type);          // IsFluffy reads as a yes/no
            Assert.NotNull(p.Columns[5].Question);           // only NULLs
            Assert.Null(p.Columns[1].Question);
            Assert.True(p.NeedsReview);
        }

        [Theory]
        [InlineData("IsOnSale", true)]
        [InlineData("has_hat", true)]
        [InlineData("Deleted", true)]
        [InlineData("PetCollar", false)]
        [InlineData("Is", false)]
        public void LooksYesNo(string name, bool expected)
        {
            Assert.Equal(expected, PastePlan.LooksYesNo(name));
        }

        [Fact]
        public void TrueAndFalseAreBits()
        {
            var p = Plan("Name\tActive\r\nAnn\tTRUE\r\nBen\tFalse\r\n");
            Assert.Equal("bit", p.Columns[1].Type);
            var sql = RowsAsInsert.Sql(p, tempTable: false);
            Assert.Contains("('Ann', 1)", sql);
            Assert.Contains("('Ben', 0)", sql);
        }

        [Fact]
        public void TheChosenTypeDecidesQuoting()
        {
            var p = Plan();
            p.Columns[2].Type = "varchar(3)";   // PetAge as text
            p.Columns[1].Type = "nvarchar(10)";
            var sql = RowsAsInsert.Sql(p, tempTable: true);
            Assert.Contains("PetAge varchar(3)", sql);
            Assert.Contains("(0, N'Ann', '48', 1, 0, null)", sql);
        }

        [Fact]
        public void LeftOutAndRenamedColumns()
        {
            var p = Plan();
            p.Columns[0].Include = false;
            p.Columns[1].Name = "[Full Name]";
            var sql = RowsAsInsert.Sql(p, tempTable: false);
            Assert.Contains("([Full Name], PetAge, PetCollar, IsFluffy, Nickname)", sql);
            Assert.Contains("('Ann', 48, 1, 0, null)", sql);
        }

        [Fact]
        public void UseTable_TypesFromTheTable_IdentityComputedAndMissingLeftOut()
        {
            var p = Plan();
            p.UseTable(Table("dbo", "Pets",
                Col("Id", "int", identity: true), Col("PetName", "nvarchar(50)"), Col("PetAge", "tinyint"),
                Col("PetCollar", "bit"), Col("IsFluffy", "bit", computed: true)));
            Assert.False(p.Columns[0].Include);
            Assert.True(p.Columns[0].IsIdentity);
            Assert.Equal("nvarchar(50)", p.Columns[1].Type);
            Assert.Equal("bit", p.Columns[3].Type);
            Assert.True(p.Columns[3].FromTable);
            Assert.False(p.Columns[4].Include);
            Assert.False(p.Columns[5].Include);                      // Nickname: not in the table
            Assert.Contains("dbo.Pets", p.Columns[5].Note);

            p.Table = "dbo.Pets";
            var sql = RowsAsInsert.Sql(p, tempTable: false);
            Assert.Contains("(PetName, PetAge, PetCollar)", sql);
            Assert.Contains("(N'Ann', 48, 1)", sql);
            Assert.DoesNotContain("identity_insert", sql);

            p.Columns[0].Include = true;
            sql = RowsAsInsert.Sql(p, tempTable: false);
            Assert.StartsWith("set identity_insert " + RowsAsInsert.Marker + " on;", sql);
            Assert.EndsWith("set identity_insert " + RowsAsInsert.Marker + " off;", sql);
        }

        [Fact]
        public void UseTable_WithoutNamesTakesTheColumnsInOrder()
        {
            var p = Plan("7\tAnn\r\n8\tBen\r\n");
            p.UseTable(Table("sales", "Reps", Col("RepId", "int"), Col("RepName", "varchar(20)")));
            p.Table = "sales.Reps";
            Assert.Equal(new[] { "RepId", "RepName" }, p.Columns.Select(c => c.Name));
            Assert.Contains("insert into " + RowsAsInsert.Marker + " (RepId, RepName)", RowsAsInsert.Sql(p, tempTable: false));
        }

        [Fact]
        public void WithoutNames_AnUnknownTableGetsNoColumnList()
        {
            var p = Plan("7\tAnn\r\n8\tBen\r\n");
            p.UseTable(null);
            p.Table = "dbo.NotLoaded";
            Assert.Contains("insert into " + RowsAsInsert.Marker + "\nvalues", RowsAsInsert.Sql(p, tempTable: false));
            p.Columns[1].Name = "RepName";
            Assert.Contains("(Column1, RepName)", RowsAsInsert.Sql(p, tempTable: false));
        }

        [Theory]
        [InlineData("Staging", "#Staging")]
        [InlineData("#Staging", "#Staging")]
        [InlineData("##Shared", "##Shared")]
        [InlineData("[#My Rows]", "[#My Rows]")]
        [InlineData("", "$table:#Pasted$")]
        public void SnippetBody_TempTableNames(string typed, string expected)
        {
            Assert.Equal("drop table if exists " + expected + ";", RowsAsInsert.SnippetBody("drop table if exists #" + RowsAsInsert.Marker + ";", tempTable: true, table: typed));
        }

        [Fact]
        public void ForgetTable_BackToTheGuesses()
        {
            var p = Plan();
            p.UseTable(Table("dbo", "Pets", Col("Id", "bigint")));
            p.ForgetTable();
            Assert.All(p.Columns, c => Assert.True(c.Include));
            Assert.Equal("int", p.Columns[0].Type);
            Assert.Equal("PetName", p.Columns[1].Name);
        }

        [Fact]
        public void TablesWithAllColumns_ClosestFirst()
        {
            var p = Plan("Id\tName\r\n1\tAnn\r\n");
            var tables = new List<DbObject>
            {
                Table("dbo", "Wide", Col("Id", "int"), Col("Name", "varchar(9)"), Col("Extra", "int"), Col("More", "int")),
                Table("dbo", "Exact", Col("ID", "int"), Col("NAME", "varchar(9)")),
                Table("dbo", "Partial", Col("Id", "int")),
                new DbObject { Schema = "dbo", Name = "GetPeople", Kind = DbObjectKind.Procedure },
            };
            Assert.Equal(new[] { "Exact", "Wide" }, p.TablesWithAllColumns(tables).Select(t => t.Name));
            Assert.Empty(Plan("1\tAnn\r\n2\tBen\r\n").TablesWithAllColumns(tables)); // no names to match
        }

        [Theory]
        [InlineData("#Staging", true)]
        [InlineData("  ##Shared", true)]
        [InlineData("[#My Rows]", true)]
        [InlineData("dbo.Staging", false)]
        [InlineData("", false)]
        public void TempTable_FromTheName(string name, bool temp)
        {
            var p = Plan();
            p.Table = name;
            Assert.Equal(temp, p.TempTable);
        }

        [Fact]
        public void Engine_AHashNameCreatesATempTable()
        {
            var e = new QuillEngine(new QuillSettings(), new FormatProfile());
            var p = e.PlanPaste(Pets, Inv);
            p.Table = "#Staging";
            var x = e.PasteAsInsert(p, text: "", start: 0, length: 0);
            Assert.Contains("CREATE TABLE #Staging", x.NewText);
            p.Table = "dbo.Staging";
            x = e.PasteAsInsert(p, text: "", start: 0, length: 0);
            Assert.DoesNotContain("CREATE TABLE", x.NewText);
            Assert.Contains("INSERT INTO dbo.Staging", x.NewText);
        }

        [Fact]
        public void Engine_NamedTableNeedsNoPlaceholder()
        {
            var e = new QuillEngine(new QuillSettings(), new FormatProfile());
            var p = e.PlanPaste(Pets, Inv);
            p.Table = "Staging";
            var x = e.PasteAsInsert(p, tempTable: true, text: "", start: 0, length: 0);
            Assert.Empty(x.Fields);
            Assert.Contains("CREATE TABLE #Staging", x.NewText);
            Assert.Equal(3, x.NewText.Split(new[] { "#Staging" }, System.StringSplitOptions.None).Length - 1);
            Assert.Equal(x.NewText.Length, x.Caret);
        }
    }
}
