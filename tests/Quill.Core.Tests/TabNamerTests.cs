using Quill.Core.Settings;
using Quill.Core.Tabs;
using Xunit;

namespace Quill.Core.Tests
{
    public class TabNamerTests
    {
        [Theory]
        [InlineData("select * from dbo.Orders", "Orders")]
        [InlineData("select o.Id from dbo.Orders o join dbo.Customers c on c.Id = o.CustomerId", "Orders, Customers")]
        [InlineData("select * from [Sales].[Order Lines] as l", "Order Lines")]
        [InlineData("SELECT * FROM a JOIN b ON 1 = 1 LEFT JOIN c ON 1 = 1 CROSS JOIN d", "a, b, c, d")]
        [InlineData("select * from Orders, Customers where 1 = 1", "Orders, Customers")]
        [InlineData("select * from (select Id from Orders) x join Customers c on c.Id = x.Id", "Orders, Customers")]
        [InlineData("with recent as (select * from Orders) select * from recent join Customers c on 1 = 1", "Orders, Customers")]
        [InlineData(";with a (x) as (select 1 from T1), b as (select 1 from T2) select * from a, b", "T1, T2")]
        [InlineData("select * from Orders with (nolock)", "Orders")]
        [InlineData("select * from dbo.fnOrders(1) f join Customers c on 1 = 1", "Customers")]
        [InlineData("select * from #work w", "#work")]
        [InlineData("select * from Server1.Sales.dbo.Orders", "Orders")]
        [InlineData("select * from Sales..Orders", "Orders")]
        public void Select_NamedByItsTables(string sql, string expected) => Assert.Equal(expected, TabNamer.Suggest(sql));

        [Theory]
        [InlineData("update Customers set Name = 'x'", "UPDATE Customers")]
        [InlineData("update c set c.Name = 'x' from dbo.Customers as c join Orders o on o.CustomerId = c.Id", "UPDATE Customers, Orders")]
        [InlineData("update top (10) dbo.Customers set Name = ''", "UPDATE Customers")]
        [InlineData("delete from dbo.Orders where Id = 1", "DELETE Orders")]
        [InlineData("delete o from Orders o where o.Id = 1", "DELETE Orders")]
        [InlineData("insert into dbo.Audit (a) values (1)", "INSERT Audit")]
        [InlineData("insert dbo.Audit select * from Staging", "INSERT Audit, Staging")]
        [InlineData("merge into dbo.Target as t using Source s on 1 = 1 when matched then update set a = 1;", "MERGE Target, Source")]
        [InlineData("truncate table dbo.Staging", "TRUNCATE Staging")]
        [InlineData("exec dbo.GetOrders @Id = 1", "EXEC GetOrders")]
        [InlineData("execute @rc = dbo.GetOrders", "EXEC GetOrders")]
        [InlineData("create procedure dbo.GetOrders as select 1", "SP GetOrders")]
        [InlineData("create or alter proc dbo.GetOrders as begin select 1 from Orders end", "SP GetOrders")]
        [InlineData("alter view dbo.vOrders as select * from Orders", "VIEW vOrders")]
        [InlineData("create table #work (Id int)", "TABLE #work")]
        [InlineData("create nonclustered index IX_Orders_Date on dbo.Orders (OrderDate)", "INDEX IX_Orders_Date")]
        public void OtherStatements_VerbAndTarget(string sql, string expected) => Assert.Equal(expected, TabNamer.Suggest(sql));

        [Fact]
        public void TheTypeIsALabelInCapitals()
        {
            // The type is a label: capitals, whatever case the SQL is in.
            Assert.Equal("UPDATE Customers", TabNamer.Suggest("update Customers set a = 1"));
            Assert.Equal("EXEC GetOrders", TabNamer.Suggest("Exec GetOrders"));
            Assert.Equal("TRG Audit", TabNamer.Suggest("create trigger dbo.Audit on T after insert as select 1"));
        }

        [Theory]
        [InlineData("-- month-end totals\nselect * from Orders", "month-end totals")]
        [InlineData("------------------\n-- Fix the dupes --\n------------------\ndelete from T", "Fix the dupes")]
        [InlineData("/*\n  Reconcile payments\n  2026-12-01\n*/\nselect 1", "Reconcile payments")]
        [InlineData("  \n\n-- trailing spaces   \nselect 1", "trailing spaces")]
        public void LeadingComment_IsTheName(string sql, string expected) => Assert.Equal(expected, TabNamer.Suggest(sql.Replace("\n", "\r\n")));

        private const string Header =
            "-- =============================================\n" +
            "-- Created By  : Sam Doe\n" +
            "-- Created On  : 27 Apr 2021\n" +
            "-- Description : Shipment header for the portal\n" +
            "-- EXEC [dbo].[Shipment_GetHeader] 'abc'\n" +
            "-- =============================================\n" +
            "-- Updated By  : Lee Park\n" +
            "-- Updated On  : 09 Sep 2022\n" +
            "-- =============================================\n";

        [Theory]
        // A procedure, view, function or trigger names the window, whatever comment comes first.
        [InlineData(Header + "alter PROCEDURE [dbo].[Shipment_GetHeader] @Id int AS SELECT 1", "SP Shipment_GetHeader")]
        [InlineData("-- fix for the totals\nCREATE OR ALTER VIEW sales.OpenOrders AS SELECT * FROM Orders", "VIEW OpenOrders")]
        [InlineData("SET ANSI_NULLS ON\nGO\n" + Header + "CREATE FUNCTION dbo.Margin (@x int) RETURNS int AS BEGIN RETURN @x END", "FN Margin")]
        // Otherwise a header block gives its description, past the fields and commented-out code.
        [InlineData(Header + "select * from Shipments", "Shipment header for the portal")]
        [InlineData("-- Author: Sam Doe\n-- Date: 2026-01-02\n-- EXEC dbo.Rebuild 1\nselect * from Shipments s join Carriers c on c.Id = s.CarrierId", "Shipments, Carriers")]
        [InlineData("-- SELECT * FROM dbo.Old\n-- Update customer emails\nupdate Customers set Email = ''", "Update customer emails")]
        // A title still wins over the query's tables, and a table is not a module.
        [InlineData("-- month-end totals\nCREATE TABLE dbo.Totals (Id int)", "month-end totals")]
        [InlineData("-- Notes - month end\nselect * from Totals", "Notes - month end")]
        public void HeaderComments_PassedOverForWhatMatters(string sql, string expected) => Assert.Equal(expected, TabNamer.Suggest(sql.Replace("\n", "\r\n")));

        [Theory]
        [InlineData("declare @x int = 1; set @x = 2; select * from Orders", "Orders")]
        [InlineData("use Sales\ngo\nselect * from Orders", "Orders")]
        [InlineData("select @x = 1\nselect * from Customers", "Customers")]
        [InlineData("set @n = (select count(*) from Orders)", "Orders")]
        [InlineData("if exists (select 1 from Orders where Id = 1) print 'x'", "Orders")]
        [InlineData("select * from Orders\nselect * from Customers", "Orders, Customers")]
        [InlineData("select * from Orders union all select * from Archive", "Orders, Archive")]
        public void StatementsThatDoSomething(string sql, string expected) => Assert.Equal(expected, TabNamer.Suggest(sql));

        [Theory]
        [InlineData("")]
        [InlineData("   \r\n  ")]
        [InlineData("select 1")]
        [InlineData("select getdate()")]
        [InlineData("declare @x int")]
        [InlineData("exec (@sql)")]
        [InlineData("exec sp_executesql @sql")]
        [InlineData("-- ------\n")]
        public void NothingToNameItBy_Null(string sql)
        {
            var name = TabNamer.Suggest(sql);
            if (sql.Contains("sp_executesql")) Assert.Equal("EXEC sp_executesql", name);
            else Assert.Null(name);
        }

        [Theory]
        [InlineData("select * from Ord", "Ord")]
        [InlineData("select a, b from Orders o join", "Orders")]
        [InlineData("update Customers set", "UPDATE Customers")]
        [InlineData("select * from Orders where Name = 'unclosed", "Orders")]
        public void HalfTyped_StillNamed(string sql, string expected) => Assert.Equal(expected, TabNamer.Suggest(sql));

        [Fact]
        public void LongNames_AreClipped()
        {
            var name = TabNamer.Suggest("-- " + new string('x', 100), maxLength: 20);
            Assert.Equal(20, name.Length);
            Assert.EndsWith("…", name);
        }

        [Theory]
        [InlineData("SP GetOrders", "SP", "GetOrders", TabBadge.Defines)]
        [InlineData("EXEC GetOrders", "EXEC", "GetOrders", TabBadge.Runs)]
        [InlineData("UPDATE Customers", "UPDATE", "Customers", TabBadge.Changes)]
        [InlineData("TRUNCATE TABLE x", "TRUNCATE", "TABLE x", TabBadge.Removes)]
        public void SplitBadge_TheLabelAndTheName(string name, string badge, string rest, TabBadge kind)
        {
            Assert.True(TabNamer.SplitBadge(name, out var b, out var r, out var k));
            Assert.Equal((badge, rest, kind), (b, r, k));
        }

        [Theory]
        [InlineData("Orders, Customers")]
        [InlineData("month-end totals")]
        [InlineData("Update customer emails")] // a title, not the label
        [InlineData("SP")]
        public void SplitBadge_NoLabel(string name)
        {
            Assert.False(TabNamer.SplitBadge(name, out _, out var rest, out _));
            Assert.Equal(name, rest);
        }

        [Theory]
        // Every statement counts, the most telling first: a module, then what removes, changes, runs, reads.
        [InlineData("select * from Orders\ngo\nalter function dbo.Margin () returns int as begin return 1 end", "FN Margin, Orders", "ALTER FN|SELECT")]
        [InlineData("select * from Notes as n\n\ndelete from Notes where NoteId = 3", "DELETE Notes", "DELETE|SELECT")]
        [InlineData("select * from Orders; update Customers set a = 1; exec dbo.Rebuild", "UPDATE Customers, Rebuild, Orders", "UPDATE|EXEC|SELECT")]
        [InlineData("drop table if exists dbo.Old, dbo.Older; select * from Orders", "DROP Old, Older, Orders", "DROP TABLE|SELECT")]
        // A module's body is its own: its statements add nothing.
        [InlineData("create proc dbo.Purge as delete from Orders\ngo\nexec dbo.Purge", "SP Purge", "CREATE SP|EXEC")]
        // #temp tables and table variables: scratch work, unless that is all there is.
        [InlineData("create table #work (Id int); insert #work select Id from Orders; select * from #work w join Customers c on 1 = 1", "Orders, Customers", "SELECT")]
        [InlineData("declare @t table (Id int); insert @t select Id from Orders", "Orders", "SELECT")]
        [InlineData("drop table #work", "DROP #work", "DROP TABLE")]
        // INSERT ... SELECT and UNION'd SELECTs are one statement.
        [InlineData("insert Archive select * from Orders union all select * from OldOrders", "INSERT Archive, Orders, OldOrders", "INSERT")]
        // Definitions say how: CREATE, ALTER, CREATE OR ALTER (CREATE/ALTER), DROP.
        [InlineData("create or alter view dbo.Open as select 1 from Orders\ngo\ndrop procedure if exists dbo.Old\ngo\nalter table dbo.Orders add Note int", "VIEW Open, Old, Orders", "CREATE/ALTER VIEW|DROP SP|ALTER TABLE")]
        [InlineData("create trigger dbo.Audit on T after insert as select 1", "TRG Audit", "CREATE TRG")]
        // A title comment still names it; the tags say what it does.
        [InlineData("-- clean up the dupes\nselect * from Orders\ndelete from Orders where Id = 1", "clean up the dupes", "DELETE|SELECT")]
        public void EveryStatement_NameAndTags(string sql, string name, string tags)
        {
            var summary = TabNamer.Describe(sql.Replace("\n", "\r\n"));
            Assert.Equal(name, summary.Name);
            Assert.Equal(tags, string.Join("|", summary.Tags));
        }

        [Fact]
        public void ManyObjects_AsManyAsFit()
        {
            var name = TabNamer.Suggest("select * from Alpha a join Bravo b on 1 = 1 join Charlie c on 1 = 1 join Delta d on 1 = 1 join Echo e on 1 = 1", maxLength: 30);
            Assert.Equal("Alpha, Bravo, Charlie +2", name); // with Delta, " +1" would not fit in 30
        }

        [Theory]
        [InlineData("2026-12-16 09:00", "Today", true)]
        [InlineData("2026-12-15 23:00", "Yesterday", true)]
        [InlineData("2026-12-14 10:00", "Monday, Dec 14", false)]
        [InlineData("2026-12-10 10:00", "Thursday, Dec 10", false)]
        [InlineData("2026-12-09 10:00", "Week of Dec 6", false)]
        [InlineData("2026-11-20 10:00", "Week of Nov 15", false)]
        [InlineData("2026-11-01 10:00", "November", false)]
        [InlineData("2026-01-15 10:00", "January", false)]
        [InlineData("2025-12-31 10:00", "2025", false)]
        public void ClosedWindows_GroupedByWhen(string when, string label, bool recent)
        {
            var saved = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("en-US");
            try
            {
                var now = new System.DateTime(2026, 12, 16, 15, 0, 0);
                var period = TabPeriod.Of(System.DateTime.Parse(when, System.Globalization.CultureInfo.InvariantCulture), now);
                Assert.Equal((label, recent), (period.Label, period.Recent));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = saved;
            }
        }
    }
}
