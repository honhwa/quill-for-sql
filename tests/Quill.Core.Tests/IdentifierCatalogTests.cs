using System.Linq;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Formatting;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Text case "Identifier: as in database" with an <see cref="IdentifierCatalog"/> (invented schema).</summary>
    public class IdentifierCatalogTests
    {
        private static DbColumn Col(string name) => new DbColumn { Name = name, DataType = "int" };

        private static DbObject Table(string schema, string name, params string[] cols) =>
            new DbObject { Schema = schema, Name = name, Kind = DbObjectKind.Table, Columns = cols.Select(Col).ToList() };

        private static readonly DatabaseModel Model = new DatabaseModel
        {
            Name = "Shop",
            DefaultSchema = "dbo",
            Schemas = { "dbo", "Sales" },
            Objects =
            {
                Table("Sales", "Customer", "CustomerID", "FirstName", "Status"),
                Table("dbo", "OrderHeader", "OrderID", "CustomerID", "OrderDate", "Status"),
                Table("dbo", "OrderLine", "OrderID", "LineNum", "Qty"),
                Table("dbo", "Audit", "AuditId", "status"),
                new DbObject { Schema = "dbo", Name = "ufnTotal", Kind = DbObjectKind.ScalarFunction },
                new DbObject { Schema = "dbo", Name = "uspGetOrder", Kind = DbObjectKind.Procedure },
            },
        }.Seal();

        private static readonly IdentifierCatalog Names = IdentifierCatalog.For(Model);

        private static QuillEngine Engine(CaseStyle identifier = CaseStyle.AsDeclared)
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.TextCase.Identifier = identifier;
            return new QuillEngine(new QuillSettings(), p);
        }

        private static string Format(string sql, QuillEngine e = null)
        {
            var r = (e ?? Engine()).FormatDocument(sql, Names);
            Assert.DoesNotContain(r.Diagnostics, d => d.Message.StartsWith("Formatter self-check"));
            return r.ApplyTo(sql);
        }

        [Fact]
        public void TablesSchemasAndColumnsTakeTheDatabaseSpelling()
        {
            Assert.Equal(
                "select\n\tc.CustomerID\n\t,c.FirstName\nfrom\n\tSales.Customer c\nwhere\n\tc.Status = 1",
                Format("select c.customerid, c.FIRSTNAME from sales.customer c where c.status = 1"));
        }

        [Fact]
        public void UnqualifiedColumnsResolveAgainstTheQuerysTables()
        {
            Assert.Equal(
                "select\n\tOrderID\n\t,OrderDate\nfrom\n\tdbo.OrderHeader",
                Format("select orderid, orderdate from DBO.orderheader"));
        }

        [Fact]
        public void ColumnsSpelledDifferentlyInTwoTablesAreLeftAlone()
        {
            // Status in OrderHeader, status in Audit: an unqualified "STATUS" could be either.
            var once = Format("select STATUS from dbo.orderheader cross join dbo.audit");
            Assert.Contains("\tSTATUS\n", once);
            Assert.Contains("dbo.OrderHeader", once);
            Assert.Contains("dbo.Audit", once);
        }

        [Fact]
        public void TempTablesDerivedTablesAndCtesStopTheSearch()
        {
            Assert.Contains("\torderdate\n", Format("select orderdate from #orders"));
            Assert.Contains("\torderdate\n", Format("select orderdate from dbo.orderline cross join #x"));
            var cte = Format("with orderheader as (select 1 as orderdate) select orderdate from orderheader");
            Assert.Contains("from\n\torderheader", cte);
            Assert.Contains("\torderdate\nfrom\n\torderheader", cte);
            Assert.Contains("d.orderdate", Format("select d.orderdate from (select 1 as orderdate) d"));
        }

        [Fact]
        public void CorrelatedSubqueriesSeeTheOuterQuery()
        {
            var once = Format("select h.orderid from dbo.orderheader h where exists (select 1 from dbo.orderline l where l.orderid = h.orderid and qty > 1)");
            Assert.Contains("h.OrderID", once);
            Assert.Contains("l.OrderID", once);
            Assert.Contains("Qty > 1", once);
        }

        [Fact]
        public void SelectListAliasesInOrderByAreNotColumns()
        {
            var once = Format("select qty as status from dbo.orderline order by status");
            Assert.Contains("Qty as status", once);
            Assert.EndsWith("order by\n\tstatus", once);
        }

        [Fact]
        public void ProceduresFunctionsAndDmlTargets()
        {
            Assert.StartsWith("exec dbo.uspGetOrder", Format("exec DBO.USPGETORDER 1"));
            Assert.Contains("dbo.ufnTotal(OrderID)", Format("select dbo.UFNTOTAL(orderid) from dbo.orderheader"));
            var update = Format("update h set status = 2 from dbo.orderheader h where h.orderid = 1");
            Assert.Contains("Status = 2", update);
            Assert.Contains("dbo.OrderHeader h", update);
            var insert = Format("insert into dbo.orderline (orderid, linenum, qty) values (1, 1, 2)");
            Assert.Contains("dbo.OrderLine", insert);
            Assert.Contains("OrderID", insert);
            Assert.Contains("LineNum", insert);
        }

        [Fact]
        public void XmlMethodsAndOtherDatabasesAreLeftAlone()
        {
            Assert.Contains("x.VALUE('a', 'int')", Format("select x.VALUE('a', 'int') from dbo.orderheader"));
            Assert.Contains("Other.dbo.orderheader", Format("select 1 from Other.dbo.orderheader"));
            Assert.Contains("Shop.dbo.OrderHeader", Format("select 1 from Shop.dbo.orderheader"));
        }

        [Fact]
        public void CreateAndAlterTableColumnsOfKnownTables()
        {
            var once = Format("alter table dbo.orderline alter column QTY bigint");
            Assert.Contains("dbo.OrderLine", once);
            Assert.Contains("Qty", once);
        }

        [Fact]
        public void BracketedNamesKeepTheirBrackets()
        {
            Assert.Contains("[Sales].[Customer]", Format("select 1 from [sales].[customer]"));
        }

        [Fact]
        public void WithoutACatalogOrWithAnotherIdentifierCaseNothingChanges()
        {
            const string sql = "select c.customerid from sales.customer c";
            Assert.Equal("select\n\tc.customerid\nfrom\n\tsales.customer c", Engine().FormatDocument(sql).ApplyTo(sql));
            Assert.Equal("select\n\tc.customerid\nfrom\n\tsales.customer c", Engine().FormatDocument(sql, null).ApplyTo(sql));
            Assert.Equal("select\n\tc.customerid\nfrom\n\tsales.customer c", Engine(CaseStyle.DoNotChange).FormatDocument(sql, Names).ApplyTo(sql));
        }

        [Fact]
        public void RangeAndStatementOverloadsUseTheCatalog()
        {
            const string sql = "select orderid from dbo.orderheader;\nselect qty from dbo.orderline;";
            var e = Engine();
            var r = e.FormatStatementAt(sql, sql.Length - 3, Names);
            Assert.EndsWith("select\n\tQty\nfrom\n\tdbo.OrderLine;", r.ApplyTo(sql));
            Assert.StartsWith("select orderid from dbo.orderheader;", r.ApplyTo(sql));
            var all = e.FormatRange(sql, 0, sql.Length, Names).ApplyTo(sql);
            Assert.Contains("OrderID", all);
            var semi = e.FormatCompletedStatement(sql, sql.IndexOf(';'), Names).ApplyTo(sql);
            Assert.StartsWith("select\n\tOrderID\nfrom\n\tdbo.OrderHeader;", semi);
        }

        [Fact]
        public void CatalogIsCachedPerModel()
        {
            Assert.Same(Names, IdentifierCatalog.For(Model));
            Assert.Null(IdentifierCatalog.For(null));
            Assert.Equal("Shop", Names.DatabaseName);
        }
    }
}
