using System.Collections.Generic;
using System.Linq;
using Quill.Core.Search;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Find in Database: the pattern, what counts as a match, one hit per object, snippets and scripts.</summary>
    public class ObjectSearchTests
    {
        private static SearchPattern Pattern(string text, bool wholeWord = false, bool wildcards = false, bool matchCase = false) =>
            SearchPattern.Create(new SearchOptions { Text = text, WholeWord = wholeWord, Wildcards = wildcards, MatchCase = matchCase });

        private static List<string> Found(SearchPattern p, string text) =>
            p.Matches(text).Select(m => text.Substring(m.Key, m.Value)).ToList();

        // ---------------------------------------------------------------- the pattern

        [Fact]
        public void Literal_IsEscapedForLike()
        {
            var p = Pattern("a_b%c[d]");
            Assert.Equal("%a[_]b[%]c[[]d]%", p.Like);
            Assert.True(p.IsLiteral);
            Assert.Equal(new[] { "a_b%c[d]" }, Found(p, "x a_b%c[d] y"));
            Assert.Empty(Found(p, "axb%c[d]"));
        }

        [Fact]
        public void Empty_IsAnError()
        {
            Assert.False(Pattern("   ").IsValid);
            Assert.NotNull(Pattern("").Error);
        }

        [Fact]
        public void CaseIsIgnoredUnlessAsked()
        {
            Assert.Equal(new[] { "TOTAL", "total" }, Found(Pattern("Total"), "TOTAL total"));
            Assert.Equal(new[] { "Total" }, Found(Pattern("Total", matchCase: true), "TOTAL Total total"));
        }

        [Fact]
        public void WholeWord_KeepsWordsWhole()
        {
            var p = Pattern("Total", wholeWord: true);
            Assert.Equal(new[] { "Total", "Total", "Total" }, Found(p, "o.Total, @Total, [Total], SubTotal, Totals, Total_2"));
            // The server narrows with plain LIKE; whole words are kept afterwards.
            Assert.Equal("%Total%", p.Like);
        }

        [Fact]
        public void Wildcards_StarQuestionAndSets()
        {
            var star = Pattern("Order*Total", wildcards: true);
            Assert.Equal("%Order%Total%", star.Like);
            Assert.False(star.IsLiteral);
            Assert.Equal(new[] { "OrderId, o.Total" }, Found(star, "select OrderId, o.Total from x"));
            // * stays on its line.
            Assert.Empty(Found(star, "Order\nTotal"));

            Assert.Equal("%b_g%", Pattern("b?g", wildcards: true).Like);
            Assert.Equal(new[] { "bag", "big" }, Found(Pattern("b?g", wildcards: true), "bag big bg"));

            var set = Pattern("v[12]", wildcards: true);
            Assert.Equal("%v[12]%", set.Like);
            Assert.Equal(new[] { "v1", "v2" }, Found(set, "v1 v2 v3"));

            var range = Pattern("x[^0-9]", wildcards: true);
            Assert.Equal("%x[^0-9]%", range.Like);
            Assert.Equal(new[] { "xa" }, Found(range, "x1 xa"));
        }

        [Fact]
        public void Wildcards_BracketedCharacterIsLiteral()
        {
            var p = Pattern("[*]", wildcards: true);
            Assert.Equal("%*%", p.Like);
            Assert.Equal(new[] { "*" }, Found(p, "select * from"));
            // A literal % or _ typed with wildcards on.
            Assert.Equal("%50[%]%", Pattern("50%", wildcards: true).Like);
        }

        [Fact]
        public void Wildcards_WholeWordStar_FindsWordsStartingWith()
        {
            var p = Pattern("ship*", wholeWord: true, wildcards: true);
            Assert.Equal(new[] { "Shipped", "ShipDate" }, Found(p, "o.Shipped, o.ShipDate, Reshipped"));
        }

        // ---------------------------------------------------------------- the server's candidates

        [Fact]
        public void DatabaseSql_OnlyWhatWasAskedFor()
        {
            string all = ObjectSearch.DatabaseSql(SearchKinds.All, SearchMatch.All);
            Assert.Contains("sys.sql_modules", all);
            Assert.Contains("sys.columns", all);
            Assert.Contains("sys.check_constraints", all);
            Assert.Contains("sys.table_types", all);
            Assert.Contains("collate Latin1_General_100_CI_AS like @p", all);
            Assert.DoesNotContain("msdb", all);

            string names = ObjectSearch.DatabaseSql(SearchKinds.Procedures, SearchMatch.Name);
            Assert.Contains("o.type in ('P', 'PC', 'X', 'RF')", names);
            Assert.DoesNotContain("sys.sql_modules", names);
            Assert.DoesNotContain("sys.columns", names);

            // Columns belong to tables, views and functions: procedures alone have none.
            Assert.Null(ObjectSearch.DatabaseSql(SearchKinds.Procedures, SearchMatch.Column));
            Assert.Null(ObjectSearch.DatabaseSql(SearchKinds.None, SearchMatch.All));
            Assert.Null(ObjectSearch.DatabaseSql(SearchKinds.Jobs, SearchMatch.All));
        }

        // ---------------------------------------------------------------- what matched

        private static SearchRow Name(string schema, string name, string type, int id) =>
            new SearchRow { Match = 'N', ObjectId = id, Schema = schema, Name = name, Type = type };

        private static SearchRow Text(string schema, string name, string type, int id, string text) =>
            new SearchRow { Match = 'T', ObjectId = id, Schema = schema, Name = name, Type = type, Text = text };

        private static SearchRow Column(string schema, string table, int id, string column, string type, string computed = null) =>
            new SearchRow { Match = 'C', ObjectId = id, Schema = schema, Name = table, Type = "U", Column = column, ColumnType = type, Text = computed };

        [Fact]
        public void Refine_OneHitPerObject_WithEverythingItMatched()
        {
            var rows = new[]
            {
                Name("Sales", "OrderTotals", "V", 10),
                Text("Sales", "OrderTotals", "V", 10, "create view Sales.OrderTotals as\nselect o.OrderId, sum(o.Total) as Total\nfrom Sales.Orders o"),
                Column("Sales", "Orders", 20, "Total", "decimal(10, 2)"),
                Column("Sales", "Orders", 20, "TotalWithTax", "decimal(10, 2)", "([Total]*(1.2))"),
            };
            var hits = ObjectSearch.Refine("Shop", rows, Pattern("Total"));
            Assert.Equal(2, hits.Count);

            var view = hits.Single(h => h.Name == "OrderTotals");
            Assert.Equal(SearchMatch.Name | SearchMatch.Definition, view.Matches);
            Assert.Equal(3, view.DefinitionMatches);
            Assert.Equal("select o.OrderId, sum(o.Total) as Total", view.Snippet);
            Assert.Equal(2, view.SnippetMarks.Count);
            Assert.Equal("Name, 3 in definition", view.MatchSummary);
            Assert.Equal(ObjectKind.View, view.Kind);

            var table = hits.Single(h => h.Name == "Orders");
            Assert.Equal(SearchMatch.Column, table.Matches);
            Assert.Equal(new[] { "Total", "TotalWithTax" }, table.Columns.Select(c => c.Name));
            Assert.Equal("Total decimal(10, 2), TotalWithTax decimal(10, 2) = ([Total]*(1.2))", table.Snippet);
            Assert.Equal("2 columns", table.MatchSummary);
        }

        [Fact]
        public void Refine_DropsWhatOnlyLikeMatched()
        {
            // LIKE found "SubTotal"; whole words do not.
            var rows = new[]
            {
                Text("dbo", "GetCart", "P", 1, "select c.SubTotal from dbo.Carts c"),
                Text("dbo", "GetOrder", "P", 2, "select o.Total from dbo.Orders o"),
            };
            var hits = ObjectSearch.Refine("Shop", rows, Pattern("Total", wholeWord: true));
            Assert.Equal(new[] { "GetOrder" }, hits.Select(h => h.Name));
        }

        [Fact]
        public void Refine_ComputedColumnMatch()
        {
            var rows = new[] { Column("dbo", "Lines", 5, "Amount", "money", "([Qty]*[Price])") };
            var hit = ObjectSearch.Refine("Shop", rows, Pattern("Price")).Single();
            Assert.Equal("Amount", hit.Columns.Single().Name);
            Assert.Equal("([Qty]*[Price])", hit.Columns.Single().Computed);
        }

        [Fact]
        public void Refine_TriggerNamesItsTable()
        {
            var rows = new[] { new SearchRow { Match = 'N', ObjectId = 7, Schema = "Sales", Name = "Orders_Audit", Type = "TR", ParentSchema = "Sales", ParentName = "Orders" } };
            var hit = ObjectSearch.Refine("Shop", rows, Pattern("audit")).Single();
            Assert.Equal("on Sales.Orders", hit.Snippet);
            Assert.Equal(ObjectKind.Trigger, hit.Kind);
        }

        [Fact]
        public void Sort_ExactNameFirst()
        {
            var rows = new[]
            {
                Text("dbo", "AuditOrders", "P", 1, "exec dbo.Orders_Log"),
                Name("dbo", "OrdersArchive", "U", 2),
                Name("dbo", "Orders", "U", 3),
                Column("dbo", "Lines", 4, "Orders", "int"),
            };
            var sorted = ObjectSearch.Sort(ObjectSearch.Refine("Shop", rows, Pattern("orders")));
            Assert.Equal(new[] { "Orders", "OrdersArchive", "Lines", "AuditOrders" }, sorted.Select(h => h.Name));
            Assert.Equal(0, sorted[0].Rank);
        }

        [Fact]
        public void Snippet_LongLinesAreCutAroundTheMatch()
        {
            string line = new string('a', 300) + " Needle " + new string('b', 300);
            string text = "first line\n    " + line + "\nlast";
            int at = text.IndexOf("Needle");
            string snippet = ObjectSearch.Snippet(text, at, 6, out int matchAt, 100);
            Assert.StartsWith("...", snippet);
            Assert.EndsWith("...", snippet);
            Assert.Equal("Needle", snippet.Substring(matchAt, 6));
            Assert.True(snippet.Length <= 106);

            string where = "x\n\t  where o.Total > 0  \ny";
            string shortOne = ObjectSearch.Snippet(where, where.IndexOf("Total"), 5, out int start);
            Assert.Equal("where o.Total > 0", shortOne);
            Assert.Equal("Total", shortOne.Substring(start, 5));
        }

        // ---------------------------------------------------------------- jobs

        [Fact]
        public void Jobs_OneHitPerJob_StepsAsTheDefinition()
        {
            var rows = new[]
            {
                new JobStepRow { JobId = "A", Job = "Nightly load", Step = 2, StepName = "Totals", Subsystem = "TSQL", Database = "Shop", Command = "exec dbo.RefreshTotals" },
                new JobStepRow { JobId = "A", Job = "Nightly load", Step = 1, StepName = "Import", Subsystem = "TSQL", Database = "Shop", Command = "exec dbo.ImportOrders" },
                new JobStepRow { JobId = "B", Job = "Cleanup", Step = 1, StepName = "Purge", Subsystem = "TSQL", Database = "Shop", Command = "delete dbo.Log" },
            };
            var hits = ObjectSearch.RefineJobs(rows, Pattern("totals"));
            var job = hits.Single();
            Assert.Equal("Nightly load", job.Name);
            Assert.Equal(ObjectKind.Job, job.Kind);
            Assert.Equal(SearchMatch.Definition, job.Matches);
            Assert.Equal(2, job.DefinitionMatches);
            Assert.Equal("-- Step 1: Import (TSQL, database Shop)\nexec dbo.ImportOrders\n\n-- Step 2: Totals (TSQL, database Shop)\nexec dbo.RefreshTotals", job.Definition);
        }

        // ---------------------------------------------------------------- scripts

        [Fact]
        public void TableScript_ColumnsAndKeys()
        {
            var columns = new List<ScriptColumn>
            {
                new ScriptColumn { Name = "OrderId", Type = "int", Nullable = false, Identity = true },
                new ScriptColumn { Name = "Status", Type = "tinyint", Nullable = false, DefaultName = "DF_Orders_Status", Default = "((0))" },
                new ScriptColumn { Name = "Amount", Computed = "([Qty]*[Price])", Persisted = true },
                new ScriptColumn { Name = "Order", Type = "int" },
            };
            var keys = new List<ScriptConstraint>
            {
                new ScriptConstraint { Name = "PK_Orders", Type = "PK", Index = "CLUSTERED", Columns = { "OrderId" } },
                new ScriptConstraint { Name = "FK_Orders_Customers", Type = "F", Columns = { "CustomerId" }, ReferencedSchema = "Sales", ReferencedTable = "Customers", ReferencedColumns = { "CustomerId" } },
            };
            Assert.Equal(
                "create table Sales.Orders\n(\n" +
                "    OrderId int identity(1, 1) not null,\n" +
                "    Status tinyint not null constraint DF_Orders_Status default ((0)),\n" +
                "    Amount as ([Qty]*[Price]) persisted,\n" +
                "    [Order] int null,\n" +
                "    constraint PK_Orders primary key clustered (OrderId),\n" +
                "    constraint FK_Orders_Customers foreign key (CustomerId) references Sales.Customers (CustomerId)\n" +
                ");",
                ObjectPreview.TableScript(false, "Sales", "Orders", columns, keys));
        }

        [Fact]
        public void ConstraintScript_AltersItsTable()
        {
            var check = new ScriptConstraint { Name = "CK_Lines_Qty", Type = "C", Definition = "([Qty]>(0))" };
            Assert.Equal("alter table dbo.Lines add constraint CK_Lines_Qty check ([Qty]>(0));", ObjectPreview.ConstraintScript("dbo", "Lines", check));
            var def = new ScriptConstraint { Name = "DF_Lines_Qty", Type = "D", Definition = "((1))", Columns = { "Qty" } };
            Assert.Equal("alter table dbo.Lines add constraint DF_Lines_Qty default ((1)) for Qty;", ObjectPreview.ConstraintScript("dbo", "Lines", def));
            var key = new ScriptConstraint { Name = "UQ_Lines", Type = "UQ", Index = "NONCLUSTERED", Columns = { "OrderId", "Position desc" } };
            Assert.Equal("alter table dbo.Lines add constraint UQ_Lines unique nonclustered (OrderId, Position desc);", ObjectPreview.ConstraintScript("dbo", "Lines", key));
        }

        [Fact]
        public void TableTypeScript_HasNoConstraintNames()
        {
            var columns = new List<ScriptColumn> { new ScriptColumn { Name = "Id", Type = "int", Nullable = false } };
            var keys = new List<ScriptConstraint> { new ScriptConstraint { Name = "PK__x", Type = "PK", Index = "CLUSTERED", Columns = { "Id" } } };
            Assert.Equal("create type dbo.IdList as table\n(\n    Id int not null,\n    primary key clustered (Id)\n);",
                ObjectPreview.TableScript(true, "dbo", "IdList", columns, keys));
        }
    }
}
