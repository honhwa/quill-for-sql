using System;
using System.IO;
using System.Linq;
using Quill.Core.Tabs;
using Xunit;

namespace Quill.Core.Tests
{
    public sealed class TabStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "quill-tabs-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                Directory.Delete(_dir, true);
            }
            catch (Exception)
            {
                // Best effort.
            }
        }

        private static readonly DateTime Now = new DateTime(2026, 12, 14, 18, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void RecordAndText_RoundTrip()
        {
            var store = new TabStore(_dir);
            var r = new TabRecord
            {
                Session = "s1", Name = "Orders, Customers", SsmsName = "SQLQuery4.sql", Server = "DEV1", Database = "Sales",
                CreatedUtc = Now.AddHours(-2), LastEditUtc = Now.AddMinutes(-5), LastExecUtc = Now.AddMinutes(-1),
            };
            store.Save(r, "select * from Orders\r\njoin Customers");
            var back = store.Load().Single();
            Assert.Equal(r.Id, back.Id);
            Assert.Equal("Orders, Customers", back.Name);
            Assert.Null(back.CustomName);
            Assert.Equal(Now.AddMinutes(-5), back.LastEditUtc);
            Assert.Equal(Now.AddMinutes(-1), back.LastWorkedUtc);
            Assert.Null(back.ClosedUtc);
            Assert.True(back.IsOpen);
            Assert.Equal("select * from Orders\r\njoin Customers", store.ReadText(r.Id));
            Assert.Equal(36, back.Length);

            back.CustomName = "month end";
            back.ClosedUtc = Now;
            back.Ended = true;
            store.Save(back);
            var again = store.LoadOne(r.Id);
            Assert.Equal("month end", again.CustomName);
            Assert.True(again.Ended);
            Assert.Equal(Now, again.ClosedUtc);
            Assert.Equal("select * from Orders\r\njoin Customers", store.ReadText(r.Id)); // null text keeps it
        }

        [Fact]
        public void EmptyText_RemovesTheTextFile()
        {
            var store = new TabStore(_dir);
            var r = new TabRecord();
            store.Save(r, "select 1");
            store.Save(r, "");
            Assert.Null(store.ReadText(r.Id));
            Assert.Single(store.Load());
        }

        [Fact]
        public void DamagedRecords_AreSkipped()
        {
            var store = new TabStore(_dir);
            store.Save(new TabRecord(), "x");
            File.WriteAllText(Path.Combine(_dir, "broken.json"), "{ \"id\": ");
            Assert.Single(store.Load());
        }

        [Fact]
        public void Sessions_AliveWhileOpen()
        {
            var store = new TabStore(_dir);
            var session = store.OpenSession();
            Assert.True(store.IsAlive(session.Id));
            session.Dispose();
            Assert.False(store.IsAlive(session.Id));
            Assert.False(store.IsAlive("never-was"));
        }

        [Fact]
        public void Cleanup_ByAgeAndState()
        {
            var store = new TabStore(_dir);
            var live = store.OpenSession();
            var oldClosed = new TabRecord { Session = "gone", ClosedUtc = Now.AddDays(-40), CreatedUtc = Now.AddDays(-41) };
            var newClosed = new TabRecord { Session = "gone", ClosedUtc = Now.AddDays(-2), CreatedUtc = Now.AddDays(-3) };
            var leftOld = new TabRecord { Session = "gone", CreatedUtc = Now.AddDays(-60) };       // SSMS ended long ago
            var leftNew = new TabRecord { Session = "gone", CreatedUtc = Now.AddDays(-1) };        // SSMS ended yesterday
            var stillOpen = new TabRecord { Session = live.Id, CreatedUtc = Now.AddDays(-90) };   // a run still going
            foreach (var r in new[] { oldClosed, newClosed, leftOld, leftNew, stillOpen }) store.Save(r, "select 1");
            File.WriteAllText(Path.Combine(_dir, "orphan.sql"), "select 2");

            int removed = store.Cleanup(30, Now);

            Assert.Equal(2, removed);
            var ids = store.Load().Select(r => r.Id).ToList();
            Assert.DoesNotContain(oldClosed.Id, ids);
            Assert.DoesNotContain(leftOld.Id, ids);
            Assert.Contains(newClosed.Id, ids);
            Assert.Contains(leftNew.Id, ids);
            Assert.Contains(stillOpen.Id, ids);
            Assert.False(File.Exists(Path.Combine(_dir, "orphan.sql")));
            Assert.Null(store.ReadText(oldClosed.Id));
            live.Dispose();
        }

        [Fact]
        public void Cleanup_ZeroDaysKeepsEverything()
        {
            var store = new TabStore(_dir);
            store.Save(new TabRecord { ClosedUtc = Now.AddYears(-5), CreatedUtc = Now.AddYears(-5) }, "x");
            Assert.Equal(0, store.Cleanup(0, Now));
            Assert.Single(store.Load());
        }

        [Fact]
        public void Search_EveryWordSomewhere()
        {
            var r = new TabRecord { Name = "UPDATE Customers", Server = "PROD1", Database = "Sales" };
            string text = "update Customers set Region = 'West' where Id = 4";
            Assert.True(TabSearch.Matches(TabSearch.Terms(""), r, text));
            Assert.True(TabSearch.Matches(TabSearch.Terms("customers"), r, text));
            Assert.True(TabSearch.Matches(TabSearch.Terms("prod1 west"), r, text));
            Assert.False(TabSearch.Matches(TabSearch.Terms("prod1 orders"), r, text));
            Assert.True(TabSearch.Matches(TabSearch.Terms("region"), r, text));
            Assert.Equal(text.IndexOf("Region"), TabSearch.FirstMatch(text, TabSearch.Terms("west region")));
        }

        [Fact]
        public void Ago_ReadsNaturally()
        {
            var now = DateTime.UtcNow;
            Assert.Equal("just now", TabSearch.Ago(now.AddSeconds(-20), now));
            Assert.Equal("5 min ago", TabSearch.Ago(now.AddMinutes(-5), now));
            Assert.StartsWith("yesterday ", TabSearch.Ago(now.ToLocalTime().Date.AddDays(-1).AddHours(9).ToUniversalTime(), now));
        }
    }
}
