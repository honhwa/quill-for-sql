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

        [Fact]
        public void Urn_TableAndModule()
        {
            var table = new SearchHit { Database = "Shop", Schema = "Sales", Name = "Orders", Type = "U " };
            Assert.Equal(new[]
            {
                Server + "/Database[@Name='Shop']/Table[@Name='Orders' and @Schema='Sales']",
                Server + "/Database[@Name='Shop']",
            }, ObjectExplorerPath.For(table, Server));

            var proc = new SearchHit { Database = "O'Brien", Schema = "dbo", Name = "Get'Cart", Type = "P " };
            Assert.Equal(Server + "/Database[@Name='O''Brien']/StoredProcedure[@Name='Get''Cart' and @Schema='dbo']", ObjectExplorerPath.For(proc, Server)[0]);

            var function = new SearchHit { Database = "Shop", Schema = "Sales", Name = "CartTotal", Type = "IF" };
            Assert.Equal(Server + "/Database[@Name='Shop']/UserDefinedFunction[@Name='CartTotal' and @Schema='Sales']", ObjectExplorerPath.For(function, Server)[0]);
        }

        [Fact]
        public void Urn_KeysTriggersAndDefaults_FallBackToTheirTable()
        {
            var check = new SearchHit { Database = "Shop", Schema = "Sales", Name = "CK_Orders_Total", Type = "C ", ParentSchema = "Sales", ParentName = "Orders" };
            Assert.Equal(new[]
            {
                Server + "/Database[@Name='Shop']/Table[@Name='Orders' and @Schema='Sales']/Check[@Name='CK_Orders_Total']",
                Server + "/Database[@Name='Shop']/Table[@Name='Orders' and @Schema='Sales']",
                Server + "/Database[@Name='Shop']",
            }, ObjectExplorerPath.For(check, Server));

            var key = new SearchHit { Database = "Shop", Schema = "Sales", Name = "PK_Orders", Type = "PK", ParentSchema = "Sales", ParentName = "Orders" };
            Assert.EndsWith("/Index[@Name='PK_Orders']", ObjectExplorerPath.For(key, Server)[0]);

            var dflt = new SearchHit { Database = "Shop", Schema = "Sales", Name = "DF_Orders_Status", Type = "D ", ParentSchema = "Sales", ParentName = "Orders" };
            Assert.Equal(Server + "/Database[@Name='Shop']/Table[@Name='Orders' and @Schema='Sales']", ObjectExplorerPath.For(dflt, Server)[0]);

            var trigger = new SearchHit { Database = "Shop", Schema = "Sales", Name = "Orders_Audit", Type = "TR", ParentSchema = "Sales", ParentName = "Orders" };
            var urns = ObjectExplorerPath.For(trigger, Server);
            Assert.EndsWith("/Table[@Name='Orders' and @Schema='Sales']/Trigger[@Name='Orders_Audit']", urns[0]);
            Assert.EndsWith("/View[@Name='Orders' and @Schema='Sales']/Trigger[@Name='Orders_Audit']", urns[1]);

            var ddl = new SearchHit { Database = "Shop", Name = "TrackChanges", Type = "TR" };
            Assert.Equal(Server + "/Database[@Name='Shop']/DatabaseDdlTrigger[@Name='TrackChanges']", ObjectExplorerPath.For(ddl, Server)[0]);
        }

        [Fact]
        public void Urn_Job_ThenTheAgent()
        {
            var job = new SearchHit { Database = "msdb", Name = "Nightly load", Type = "JOB", JobId = "x", JobCategoryId = 3 };
            Assert.Equal(new[]
            {
                Server + "/JobServer/Job[@Name='Nightly load' and @CategoryID='3']",
                Server + "/JobServer",
            }, ObjectExplorerPath.For(job, Server));
        }
    }
}
