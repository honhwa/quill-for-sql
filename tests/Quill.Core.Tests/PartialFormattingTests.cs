using System;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>
    /// Format Selection on one syntactic unit inside a larger statement formats only that unit. Everything
    /// here uses invented schemas.
    /// </summary>
    public class PartialFormattingTests
    {
        private static readonly QuillEngine Engine = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());

        /// <summary>The old behavior: every whole statement the selection touches.</summary>
        private static readonly QuillEngine WholeStatements =
            new QuillEngine(new QuillSettings { Formatting = { RangeMode = RangeFormatMode.WholeStatements } }, TestProfiles.LowerCaseLeadingCommas());

        /// <summary>Formats exactly <paramref name="selection"/>, which must occur once in <paramref name="sql"/>.</summary>
        private static FormatResult Select(QuillEngine engine, string sql, string selection)
        {
            int at = sql.IndexOf(selection, StringComparison.Ordinal);
            Assert.True(at >= 0, "selection not found");
            Assert.Equal(at, sql.LastIndexOf(selection, StringComparison.Ordinal));
            return engine.FormatRange(sql, at, selection.Length);
        }

        /// <summary>Formats the whole line holding <paramref name="onLine"/>, newline included, as vim's == does.</summary>
        private static FormatResult Line(QuillEngine engine, string sql, string onLine)
        {
            int at = sql.IndexOf(onLine, StringComparison.Ordinal);
            Assert.True(at >= 0, "line not found");
            int start = sql.LastIndexOf('\n', at) + 1;
            int end = sql.IndexOf('\n', at) + 1;
            return engine.FormatRange(sql, start, end - start);
        }

        /// <summary>The selection is not a unit: the result is exactly today's whole-statement formatting.</summary>
        private static void AssertFallsBack(string sql, Func<QuillEngine, FormatResult> format)
        {
            var now = format(Engine);
            var before = format(WholeStatements);
            Assert.Equal(before.Success, now.Success);
            Assert.Equal(before.Message, now.Message);
            Assert.Equal(before.ApplyTo(sql), now.ApplyTo(sql));
        }

        // ---------------------------------------------------------------- units

        private const string View =
            "alter view dbo.vw_ShipmentCharges\n" +
            "as\n" +
            "select s.Id, x.Category, x.Total\n" +
            "from Shipment as s\n" +
            "cross apply (\n" +
            "    -- charges by kind\n" +
            "    select 'Freight' as Category,\n" +
            "        sum(case when sc.Kind = 1 then round(sc.Amount, 2) else 0 end) as Total\n" +
            "    from ShipmentCharge as sc where sc.ShipmentId = s.Id\n" +
            "    union all\n" +
            "    select 'Fuel' as Category, sum(sc.Amount) as Total from ShipmentCharge as sc where sc.ShipmentId = s.Id and sc.Kind = 2\n" +
            ") as x\n";

        private const string FreightMember =
            "    select 'Freight' as Category,\n" +
            "        sum(case when sc.Kind = 1 then round(sc.Amount, 2) else 0 end) as Total\n" +
            "    from ShipmentCharge as sc where sc.ShipmentId = s.Id\n";

        private const string FreightFormatted =
            "    select\n" +
            "\t\t'Freight' as Category\n" +
            "\t\t,sum(case\n" +
            "\t\t\twhen sc.Kind = 1 then\n" +
            "\t\t\t\tround(sc.Amount, 2)\n" +
            "\t\t\telse\n" +
            "\t\t\t\t0\n" +
            "\t\tend) as Total\n" +
            "\tfrom\n" +
            "\t\tShipmentCharge as sc\n" +
            "\twhere\n" +
            "\t\tsc.ShipmentId = s.Id\n";

        [Fact]
        public void UnionMemberInsideCrossApplyFormatsAlone()
        {
            var r = Select(Engine, View, FreightMember);
            Assert.Equal("Formatted the selection", r.Message);
            Assert.Equal(View.Replace(FreightMember, FreightFormatted), r.ApplyTo(View));
        }

        [Fact]
        public void WholeStatementsSettingKeepsTheOldBehavior()
        {
            var r = Select(WholeStatements, View, FreightMember);
            Assert.Equal("Formatted 1 statement", r.Message);
            Assert.StartsWith("alter view dbo.vw_ShipmentCharges\nas\nselect\n\ts.Id\n", r.ApplyTo(View));
        }

        [Fact]
        public void CrLfIsPreservedInAFragment()
        {
            var sql = View.Replace("\n", "\r\n");
            var r = Select(Engine, sql, FreightMember.Replace("\n", "\r\n"));
            var output = r.ApplyTo(sql);
            Assert.Equal(View.Replace(FreightMember, FreightFormatted).Replace("\n", "\r\n"), output);
            Assert.DoesNotContain("\n", output.Replace("\r\n", ""));
        }

        [Fact]
        public void CaretStaysOnItsTokenInAFragment()
        {
            var r = Select(Engine, View, FreightMember);
            var output = r.ApplyTo(View);
            int round = View.IndexOf("round(", StringComparison.Ordinal);
            Assert.Equal("round(", output.Substring(r.MapOffset(round), 6));
            int fuel = View.IndexOf("'Fuel'", StringComparison.Ordinal);
            Assert.Equal("'Fuel'", output.Substring(r.MapOffset(fuel), 6));
        }

        [Fact]
        public void CommentsInsideTheFragmentAreKept()
        {
            var sql =
                "select s.Id, x.Total\n" +
                "from Shipment as s\n" +
                "cross apply (\n" +
                "    select sum(sc.Amount) as Total -- before tax\n" +
                "    from ShipmentCharge as sc\n" +
                "    /* only this shipment */ where sc.ShipmentId = s.Id\n" +
                ") as x\n";
            var selection =
                "select sum(sc.Amount) as Total -- before tax\n" +
                "    from ShipmentCharge as sc\n" +
                "    /* only this shipment */ where sc.ShipmentId = s.Id";
            var r = Select(Engine, sql, selection);
            var output = r.ApplyTo(sql);
            Assert.Equal("Formatted the selection", r.Message);
            Assert.Contains("-- before tax", output);
            Assert.Contains("/* only this shipment */", output);
            Assert.StartsWith("select s.Id, x.Total\nfrom Shipment as s\ncross apply (\n    select\n", output);
            Assert.EndsWith("\t\tsc.ShipmentId = s.Id\n) as x\n", output);
        }

        [Fact]
        public void CteBodyFormatsAlone()
        {
            var sql =
                "with Recent as (\n" +
                "    select o.CustomerId, max(o.PlacedOn) as LastOrder\n" +
                "    from Orders as o\n" +
                "    where o.Status <> 'X'\n" +
                "    group by o.CustomerId\n" +
                ")\n" +
                "select c.Name, r.LastOrder from Customer as c join Recent as r on r.CustomerId = c.Id\n";
            var body =
                "    select o.CustomerId, max(o.PlacedOn) as LastOrder\n" +
                "    from Orders as o\n" +
                "    where o.Status <> 'X'\n" +
                "    group by o.CustomerId\n";
            var r = Select(Engine, sql, body);
            Assert.Equal(sql.Replace(body,
                "    select\n" +
                "\t\to.CustomerId\n" +
                "\t\t,max(o.PlacedOn) as LastOrder\n" +
                "\tfrom\n" +
                "\t\tOrders as o\n" +
                "\twhere\n" +
                "\t\to.Status <> 'X'\n" +
                "\tgroup by\n" +
                "\t\to.CustomerId\n"), r.ApplyTo(sql));
        }

        [Fact]
        public void CaseExpressionStaysAtItsColumn()
        {
            var sql = "select c.Name, case when c.Tier = 1 then 'Gold' else 'Basic' end as Level from Customer as c\n";
            var r = Select(Engine, sql, "case when c.Tier = 1 then 'Gold' else 'Basic' end");
            // "case" starts at column 15: three tabs and three spaces.
            Assert.Equal(
                "select c.Name, case\n" +
                "\t\t\t\t   when c.Tier = 1 then\n" +
                "\t\t\t\t\t   'Gold'\n" +
                "\t\t\t\t   else\n" +
                "\t\t\t\t\t   'Basic'\n" +
                "\t\t\t   end as Level from Customer as c\n", r.ApplyTo(sql));
        }

        [Fact]
        public void SearchConditionFormatsAlone()
        {
            var sql = "select c.Name\nfrom Customer as c\nwhere c.Region = 'West' and (c.Tier = 1 or c.Tier = 2)\norder by c.Name\n";
            var r = Select(Engine, sql, "c.Region = 'West' and (c.Tier = 1 or c.Tier = 2)");
            Assert.Equal(
                "select c.Name\nfrom Customer as c\n" +
                "where c.Region = 'West'\n" +
                "\t  and (c.Tier = 1\n" +
                "\t\t  or c.Tier = 2)\n" +
                "order by c.Name\n", r.ApplyTo(sql));
        }

        [Fact]
        public void SelectListFormatsAlone()
        {
            var sql = "select c.Id, c.Name, c.Region from Customer as c where c.Id > 10\n";
            var r = Select(Engine, sql, "c.Id, c.Name, c.Region");
            Assert.Equal("select c.Id\n\t   ,c.Name\n\t   ,c.Region from Customer as c where c.Id > 10\n", r.ApplyTo(sql));
        }

        // ---------------------------------------------------------------- vim ==

        private const string Filter =
            "select c.Id, c.Name\n" +
            "from Customer as c\n" +
            "where c.Id in (\n" +
            "    select o.CustomerId from Orders as o where o.Total > 100\n" +
            ")\n" +
            "and c.Active = 1\n";

        [Fact]
        public void DoubleEqualsOnAOneLineSubqueryFormatsTheSubquery()
        {
            var r = Line(Engine, Filter, "select o.CustomerId");
            Assert.Equal("Formatted the selection", r.Message);
            Assert.Equal(
                "select c.Id, c.Name\n" +
                "from Customer as c\n" +
                "where c.Id in (\n" +
                "    select\n" +
                "\t\to.CustomerId\n" +
                "\tfrom\n" +
                "\t\tOrders as o\n" +
                "\twhere\n" +
                "\t\to.Total > 100\n" +
                ")\n" +
                "and c.Active = 1\n", r.ApplyTo(Filter));
        }

        [Theory]
        [InlineData("from Customer as c",
            "select c.Id, c.Name\nfrom\n\tCustomer as c\nwhere c.Id in (\n    select o.CustomerId from Orders as o where o.Total > 100\n)\nand c.Active = 1\n")]
        [InlineData("and c.Active = 1",
            "select c.Id, c.Name\nfrom Customer as c\nwhere c.Id in (\n    select o.CustomerId from Orders as o where o.Total > 100\n)\n\tand c.Active = 1\n")]
        [InlineData("select c.Id, c.Name",
            "select\n\tc.Id\n\t,c.Name\nfrom Customer as c\nwhere c.Id in (\n    select o.CustomerId from Orders as o where o.Total > 100\n)\nand c.Active = 1\n")]
        public void DoubleEqualsOnALineThatIsNotAUnitFormatsJustThatLine(string line, string expected)
        {
            var r = Line(Engine, Filter, line);
            Assert.Equal("Formatted the selection", r.Message);
            Assert.Equal(expected, r.ApplyTo(Filter));
        }

        [Fact]
        public void DoubleEqualsOnAClauseWithATrailingCommentFormatsJustThatLine()
        {
            var sql = "select c.Id\nfrom Customer as c\nwhere c.Id > 10 -- recent ones\n";
            Assert.Equal("select c.Id\nfrom Customer as c\nwhere\n\tc.Id > 10 -- recent ones\n", Line(Engine, sql, "where c.Id").ApplyTo(sql));
        }

        [Fact]
        public void DoubleEqualsWithWholeStatementsFormatsTheStatement()
        {
            var r = Line(WholeStatements, Filter, "from Customer as c");
            Assert.Equal("Formatted 1 statement", r.Message);
            Assert.Equal(WholeStatements.FormatDocument(Filter).ApplyTo(Filter), r.ApplyTo(Filter));
        }

        // ---------------------------------------------------------------- selected lines

        /// <summary>Formats the whole lines from the one holding <paramref name="from"/> to the one holding <paramref name="to"/>.</summary>
        private static FormatResult Lines(QuillEngine engine, string sql, string from, string to)
        {
            int a = sql.IndexOf(from, StringComparison.Ordinal);
            int b = sql.IndexOf(to, a, StringComparison.Ordinal);
            Assert.True(a >= 0 && b >= 0, "lines not found");
            int start = sql.LastIndexOf('\n', a) + 1;
            int end = sql.IndexOf('\n', b) + 1;
            return engine.FormatRange(sql, start, end - start);
        }

        [Fact]
        public void UnionMemberWithTheUnionAllAfterItFormatsJustThoseLines()
        {
            var sql =
                "select s.Id from Shipment as s\n" +
                "where s.Id in (select sc.ShipmentId from ShipmentCharge as sc\n" +
                "union all\n" +
                "select t.ShipmentId from Toll as t)\n";
            var r = Lines(Engine, sql, "where s.Id in", "union all");
            Assert.Equal("Formatted the selection", r.Message);
            Assert.Equal(
                "select s.Id from Shipment as s\n" +
                "where\n" +
                "\ts.Id in\n" +
                "\t(\n" +
                "\t\tselect\n" +
                "\t\t\tsc.ShipmentId\n" +
                "\t\tfrom\n" +
                "\t\t\tShipmentCharge as sc\n" +
                "\t\tunion all\n" +
                "select t.ShipmentId from Toll as t)\n", r.ApplyTo(sql));
        }

        [Fact]
        public void LinesOutsideTheSelectionAreUntouched()
        {
            // The Freight member and the union all after it: only those lines change.
            var r = Lines(Engine, View, "select 'Freight'", "union all");
            var after = r.ApplyTo(View);
            Assert.StartsWith(View.Substring(0, View.IndexOf("    select 'Freight'", StringComparison.Ordinal)), after);
            Assert.EndsWith(View.Substring(View.IndexOf("    select 'Fuel'", StringComparison.Ordinal)), after);
            Assert.Contains("\tunion all\n    select 'Fuel'", after);
        }

        [Fact]
        public void SelectedLinesKeepTheirComments()
        {
            var sql = "select c.Id\nfrom Customer as c -- every customer\nwhere c.Id > 10 /* recent */ and c.Active = 1\norder by c.Id\n";
            var after = Lines(Engine, sql, "from Customer", "where c.Id").ApplyTo(sql);
            Assert.Contains("-- every customer", after);
            Assert.Contains("/* recent */", after);
            Assert.StartsWith("select c.Id\n", after);
            Assert.EndsWith("order by c.Id\n", after);
        }

        // ---------------------------------------------------------------- fallbacks

        [Theory]
        // Parses on its own, but "and" binds tighter than "or", so it is no node of the statement.
        [InlineData("select c.Id from Customer as c where c.Active = 1 and c.Region = 'West' or c.Vip = 1\n", "c.Region = 'West' or c.Vip = 1")]
        // Union chains nest to the left: the first two members are a node, but not one anyone means.
        [InlineData("select a from T1 union all select b from T2 union all select c from T3\n", "select a from T1 union all select b from T2")]
        [InlineData("select a from T1 union all select b from T2 union all select c from T3\n", "select b from T2 union all select c from T3")]
        // "and" chains too.
        [InlineData("select c.Id from Customer as c where c.Active = 1 and c.Tier = 2 and c.Vip = 1\n", "c.Active = 1 and c.Tier = 2")]
        // Part of a select list.
        [InlineData("select c.Id, c.Name, c.Region from Customer as c\n", "c.Id, c.Name")]
        // The selection cuts a token.
        [InlineData("select c.Id from Customer as c where c.Id in (select o.CustomerId from Orders as o)\n", "elect o.CustomerId from Orders as o")]
        // A clause together with part of the next one.
        [InlineData("select c.Id from Customer as c where c.Id > 10 order by c.Id\n", "where c.Id > 10 order")]
        // The line it touches is the whole statement, so the statement is formatted as before.
        public void SelectionThatIsNotAUnitFormatsTheStatement(string sql, string selection)
        {
            AssertFallsBack(sql, e => Select(e, sql, selection));
            Assert.Equal("Formatted 1 statement", Select(Engine, sql, selection).Message);
        }

        [Fact]
        public void StatementThatDoesNotParseFallsBack()
        {
            var sql = "select d.b from (select b from T where) as d\n";
            AssertFallsBack(sql, e => Select(e, sql, "select b from T where"));
            Assert.False(Select(Engine, sql, "select b from T where").Changed);
        }

        [Fact]
        public void SeveralWholeStatementsAreFormattedAsBefore()
        {
            var sql = "create procedure dbo.P as\nbegin\n    select a, b from T1\n    select c, d from T2\nend\n";
            var selection = "    select a, b from T1\n    select c, d from T2\n";
            AssertFallsBack(sql, e => Select(e, sql, selection));
            Assert.Equal("Formatted 2 statements", Select(Engine, sql, selection).Message);
        }

        [Fact]
        public void WholeStatementInABlockIsFormattedAsBefore()
        {
            var sql = "create procedure dbo.P as\nbegin\n    select a, b from T1\n    select c, d from T2\nend\n";
            AssertFallsBack(sql, e => Select(e, sql, "select c, d from T2"));
            Assert.Equal("Formatted 1 statement", Select(Engine, sql, "select c, d from T2").Message);
        }
    }
}
