using System;
using System.Linq;
using Quill.Core.Search;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Find in Database: the searches it remembers, and where results are in Object Explorer.</summary>
    public class SearchHistoryTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        private static RecentSearch S(string text, int seconds, bool wholeWord = false) =>
            new RecentSearch { Text = text, WholeWord = wholeWord, WhenUtc = T0.AddSeconds(seconds) };

        [Fact]
        public void Newest_First_SearchingAgainMovesToTheTop()
        {
            var h = new SearchHistory();
            h.Add(S("Total", 0));
            h.Add(S("CustomerId", 600));
            h.Add(S("Total", 1200));
            Assert.Equal(new[] { "Total", "CustomerId" }, h.Entries.Select(e => e.Text));
        }

        [Fact]
        public void TypingOn_ReplacesTheNewest_SoonAfterOnly()
        {
            var h = new SearchHistory();
            h.Add(S("Tot", 0));
            h.Add(S("Total", 5));
            Assert.Equal(new[] { "Total" }, h.Entries.Select(e => e.Text));

            // Back to a shorter one, still refining.
            h.Add(S("Tota", 10));
            Assert.Equal(new[] { "Tota" }, h.Entries.Select(e => e.Text));

            // Much later it is a search of its own.
            h.Add(S("Total", 1000));
            Assert.Equal(new[] { "Total", "Tota" }, h.Entries.Select(e => e.Text));

            // Other options: another search.
            h.Add(S("Totals", 1005, wholeWord: true));
            Assert.Equal(3, h.Entries.Count);
        }

        [Fact]
        public void SameOptionsAndText_AreOneEntry_OtherOptionsAnother()
        {
            var h = new SearchHistory();
            h.Add(S("Total", 0));
            h.Add(S("Total", 1000, wholeWord: true));
            h.Add(S("Orders", 2000));
            h.Add(S("Total", 3000, wholeWord: true));
            Assert.Equal(new[] { "Total", "Orders", "Total" }, h.Entries.Select(e => e.Text));
            Assert.True(h.Entries[0].WholeWord);
            Assert.False(h.Entries[2].WholeWord);
            Assert.Equal("Whole word", h.Entries[0].OptionsText);
            Assert.Equal("", h.Entries[2].OptionsText);
        }

        [Fact]
        public void Text_IsTrimmedToOneLine_EmptyIsIgnored()
        {
            var h = new SearchHistory();
            Assert.False(h.Add(S("   ", 0)));
            h.Add(S("  where\r\n  o.Total  ", 0));
            Assert.Equal("where o.Total", h.Entries.Single().Text);
        }

        [Fact]
        public void KeepsAtMostFifty()
        {
            var h = new SearchHistory();
            for (int i = 0; i < 70; i++) h.Add(S("word" + (char)('a' + i % 26) + i, i * 1000));
            Assert.Equal(SearchHistory.MaxEntries, h.Entries.Count);
            Assert.Equal("word" + (char)('a' + 69 % 26) + 69, h.Entries[0].Text);
        }

        [Fact]
        public void File_RoundTrips()
        {
            var h = new SearchHistory();
            h.Add(new RecentSearch { Text = "Sales.Get*\tCart", Wildcards = true, MatchCase = true, WhenUtc = T0 });
            h.Add(S("Total", 1000, wholeWord: true));
            string file = h.Serialize();
            Assert.StartsWith("2026-12-01T09:16:40Z\tw\tTotal\n", file);

            var back = SearchHistory.Parse(file + "junk line\n\n");
            Assert.Equal(2, back.Entries.Count);
            Assert.Equal("Total", back.Entries[0].Text);
            Assert.True(back.Entries[0].WholeWord);
            Assert.Equal("Sales.Get*\tCart", back.Entries[1].Text);
            Assert.True(back.Entries[1].Wildcards && back.Entries[1].MatchCase && !back.Entries[1].WholeWord);
            Assert.Equal(T0, back.Entries[1].WhenUtc);
            Assert.Equal(DateTimeKind.Utc, back.Entries[1].WhenUtc.Kind);
        }

        [Fact]
        public void Ago_ReadsNaturally()
        {
            var now = new DateTime(2026, 12, 16, 15, 0, 0, DateTimeKind.Local).ToUniversalTime();
            Assert.Equal("just now", SearchHistory.Ago(now.AddSeconds(-20), now));
            Assert.Equal("5 min ago", SearchHistory.Ago(now.AddMinutes(-5), now));
            Assert.Equal("3 h ago", SearchHistory.Ago(now.AddHours(-3), now));
            Assert.Equal("yesterday", SearchHistory.Ago(now.AddDays(-1), now));
        }

        // ---------------------------------------------------------------- Object Explorer

        private const string Server = "Server[@Name='sql-test-01']";

        private static string Labels(ObjectExplorerStep[] path) => string.Join(" > ", path.Select(p => p.Label));

        [Fact]
        public void Path_TablesViewsAndProgrammability()
        {
            var table = new SearchHit { Database = "Shop", Schema = "Sales", Name = "Orders", Type = "U " };
            var path = ObjectExplorerPath.Paths(table, Server).Single();
            Assert.Equal("Sales > Tables > Sales.Orders", Labels(path));
            Assert.True(path[0].Optional);
            Assert.Equal(Server + "/Database[@Name='Shop']/Schema[@Name='Sales']", path[0].Urn);
            Assert.Null(path[1].Urn);
            Assert.Equal(Server + "/Database[@Name='Shop']/Table[@Name='Orders' and @Schema='Sales']", path[2].Urn);

            var proc = new SearchHit { Database = "O'Brien", Schema = "dbo", Name = "Get'Cart", Type = "P " };
            path = ObjectExplorerPath.Paths(proc, Server).Single();
            Assert.Equal("dbo > Programmability > Stored Procedures > dbo.Get'Cart", Labels(path));
            Assert.Equal(Server + "/Database[@Name='O''Brien']/StoredProcedure[@Name='Get''Cart' and @Schema='dbo']", path.Last().Urn);

            var function = new SearchHit { Database = "Shop", Schema = "Sales", Name = "CartTotal", Type = "IF" };
            path = ObjectExplorerPath.Paths(function, Server).Single();
            Assert.Equal("Sales > Programmability > Functions > Table-valued Functions > Sales.CartTotal", Labels(path));
            Assert.Equal(Server + "/Database[@Name='Shop']/UserDefinedFunction[@Name='CartTotal' and @Schema='Sales']", path.Last().Urn);

            var scalar = new SearchHit { Database = "Shop", Schema = "dbo", Name = "Tax", Type = "FN" };
            Assert.Equal("dbo > Programmability > Functions > Scalar-valued Functions > dbo.Tax", Labels(ObjectExplorerPath.Paths(scalar, Server).Single()));

            var type = new SearchHit { Database = "Shop", Schema = "dbo", Name = "IdList", Type = "TT" };
            Assert.Equal("dbo > Programmability > Types > User-Defined Table Types > dbo.IdList", Labels(ObjectExplorerPath.Paths(type, Server).Single()));
        }

        [Fact]
        public void Path_KeysTriggersAndDefaults_GoThroughTheirTable()
        {
            var check = new SearchHit { Database = "Shop", Schema = "Sales", Name = "CK_Orders_Total", Type = "C ", ParentSchema = "Sales", ParentName = "Orders" };
            var path = ObjectExplorerPath.Paths(check, Server).Single();
            Assert.Equal("Sales > Tables > Sales.Orders > Constraints > CK_Orders_Total", Labels(path));
            Assert.Equal(Server + "/Database[@Name='Shop']/Table[@Name='Orders' and @Schema='Sales']/Check[@Name='CK_Orders_Total']", path.Last().Urn);

            var key = new SearchHit { Database = "Shop", Schema = "Sales", Name = "PK_Orders", Type = "PK", ParentSchema = "Sales", ParentName = "Orders" };
            path = ObjectExplorerPath.Paths(key, Server).Single();
            Assert.Equal("Keys", path[3].Label);
            Assert.EndsWith("/Index[@Name='PK_Orders']", path.Last().Urn);

            var dflt = new SearchHit { Database = "Shop", Schema = "Sales", Name = "DF_Orders_Status", Type = "D ", ParentSchema = "Sales", ParentName = "Orders" };
            path = ObjectExplorerPath.Paths(dflt, Server).Single();
            Assert.Equal("Constraints", path[3].Label);
            Assert.Null(path.Last().Urn);
            Assert.True(path.Last().IsObject);

            var trigger = new SearchHit { Database = "Shop", Schema = "Sales", Name = "Orders_Audit", Type = "TR", ParentSchema = "Sales", ParentName = "Orders" };
            var paths = ObjectExplorerPath.Paths(trigger, Server);
            Assert.Equal("Sales > Tables > Sales.Orders > Triggers > Orders_Audit", Labels(paths[0]));
            Assert.Equal("Sales > Views > Sales.Orders > Triggers > Orders_Audit", Labels(paths[1]));
            Assert.EndsWith("/View[@Name='Orders' and @Schema='Sales']/Trigger[@Name='Orders_Audit']", paths[1].Last().Urn);

            var ddl = new SearchHit { Database = "Shop", Name = "TrackChanges", Type = "TR" };
            path = ObjectExplorerPath.Paths(ddl, Server).Single();
            Assert.Equal("Programmability > Database Triggers > TrackChanges", Labels(path));
            Assert.Equal(Server + "/Database[@Name='Shop']/DatabaseDdlTrigger[@Name='TrackChanges']", path.Last().Urn);
        }

        [Fact]
        public void Path_Job_ThroughTheAgent()
        {
            var job = new SearchHit { Database = "msdb", Name = "Nightly load", Type = "JOB", JobId = "x", JobCategoryId = 3 };
            var path = ObjectExplorerPath.Paths(job, Server).Single();
            Assert.Equal("SQL Server Agent > Jobs > Nightly load", Labels(path));
            Assert.Equal(Server + "/JobServer", path[0].Urn);
            Assert.Equal(Server + "/JobServer/Job[@Name='Nightly load' and @CategoryID='3']", path.Last().Urn);
        }

        [Fact]
        public void Step_MatchesByUrnThenInvariantNameThenText()
        {
            var table = ObjectExplorerPath.Paths(new SearchHit { Database = "Shop", Schema = "Sales", Name = "Orders", Type = "U" }, Server).Single();
            var folder = table[1];
            Assert.Equal(2, folder.Match(Server + "/Database[@Name='Shop']", "UserTables", "Tables"));
            Assert.Equal(1, folder.Match(Server + "/Database[@Name='Shop']", "Something", "Tables"));
            Assert.Equal(0, folder.Match(Server + "/Database[@Name='Shop']", "Views", "Views"));

            var own = table[2];
            Assert.Equal(3, own.Match(Server.ToUpperInvariant() + "/Database[@Name='Shop']/Table[@Name='Orders' and @Schema='Sales']", null, null));
            Assert.Equal(1, own.Match(null, null, "Sales.Orders (System-Versioned)"));
            Assert.Equal(0, own.Match(null, null, "Sales.OrdersArchive"));
            Assert.Equal(1, folder.Match(null, null, "Tables (filtered)"));
            Assert.Equal(0, folder.Match(null, null, "Tables2"));
        }
    }
}
