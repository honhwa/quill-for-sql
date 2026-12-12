using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Quill.Core.History;
using Quill.Core.Settings;
using Xunit;
using Xunit.Abstractions;

namespace Quill.Core.Tests
{
    public sealed class HistoryStoreTests : IDisposable
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 11, 15, 30, 0, DateTimeKind.Utc);
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "quill-history-tests", Guid.NewGuid().ToString("N"));
        private readonly ITestOutputHelper _output;

        public HistoryStoreTests(ITestOutputHelper output)
        {
            _output = output;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
            }
            catch (IOException)
            {
            }
        }

        private HistoryStore NewStore(int retentionDays = 0) => new HistoryStore(_folder) { Clock = () => Now, RetentionDays = retentionDays };

        private static HistoryEntry Entry(string text, DateTime utc, string server = "SRV1", string database = "Shop", HistoryOutcome outcome = HistoryOutcome.Succeeded) =>
            new HistoryEntry
            {
                TimestampUtc = utc,
                Server = server,
                Database = database,
                User = "ian",
                Document = "SQLQuery1.sql",
                Duration = TimeSpan.FromMilliseconds(1234),
                Outcome = outcome,
                Text = text,
            };

        private static HistoryQuery All(string text = null) => new HistoryQuery { Range = HistoryRange.All, Text = text, Take = 0 };

        private string MonthPath(string month) => Path.Combine(_folder, month + ".jsonl");

        [Fact]
        public void Append_then_query_lists_newest_first_and_loads_text_on_demand()
        {
            var store = NewStore();
            store.Append(Entry("SELECT 1;", Now.AddHours(-3)));
            store.Append(Entry("\r\n\r\n  SELECT CustomerID\r\nFROM Sales.Customer;", Now.AddHours(-1), outcome: HistoryOutcome.Failed));
            store.Append(Entry("SELECT 2;", Now.AddHours(-2)));

            var page = store.Query(All());
            Assert.Equal(3, page.Total);
            Assert.Equal(new[] { "SELECT CustomerID", "SELECT 2;", "SELECT 1;" }, page.Entries.Select(e => e.Preview));
            Assert.All(page.Entries, e => Assert.Null(e.Text));

            var first = page.Entries[0];
            Assert.Equal("SRV1", first.Server);
            Assert.Equal("SRV1.Shop", first.Location);
            Assert.Equal("ian", first.User);
            Assert.Equal(HistoryOutcome.Failed, first.Outcome);
            Assert.Equal(TimeSpan.FromMilliseconds(1234), first.Duration);
            Assert.Equal(Now.AddHours(-1), first.TimestampUtc);
            Assert.Equal(DateTimeKind.Utc, first.TimestampUtc.Kind);
            Assert.Equal("\r\n\r\n  SELECT CustomerID\r\nFROM Sales.Customer;", store.LoadText(first));
            Assert.Equal(16, first.TextHash.Length);
            Assert.False(string.IsNullOrEmpty(first.Id));

            var got = store.Get(first.Id);
            Assert.Equal("\r\n\r\n  SELECT CustomerID\r\nFROM Sales.Customer;", got.Text);
            Assert.Null(store.Get("missing"));
        }

        [Fact]
        public void Entries_go_to_one_file_per_utc_month()
        {
            var store = NewStore();
            store.Append(Entry("SELECT 1;", new DateTime(2026, 11, 30, 23, 59, 0, DateTimeKind.Utc)));
            store.Append(Entry("SELECT 2;", new DateTime(2026, 12, 1, 0, 1, 0, DateTimeKind.Utc)));
            Assert.True(File.Exists(MonthPath("2026-11")));
            Assert.True(File.Exists(MonthPath("2026-12")));
            Assert.Equal(2, store.Count);
        }

        [Fact]
        public void Date_ranges_count_back_from_now()
        {
            var store = NewStore();
            store.Append(Entry("-- just now", Now));
            store.Append(Entry("-- three days ago", Now.AddDays(-3)));
            store.Append(Entry("-- twenty days ago", Now.AddDays(-20)));
            store.Append(Entry("-- a year ago", Now.AddDays(-365)));

            int Count(HistoryRange r) => store.Query(new HistoryQuery { Range = r }).Total;
            Assert.Equal(1, Count(HistoryRange.Today));
            Assert.Equal(2, Count(HistoryRange.LastWeek));
            Assert.Equal(3, Count(HistoryRange.LastMonth));
            Assert.Equal(4, Count(HistoryRange.All));

            var custom = store.Query(new HistoryQuery { Range = HistoryRange.Custom, FromUtc = Now.AddDays(-21), ToUtc = Now.AddDays(-2) });
            Assert.Equal(new[] { "-- three days ago", "-- twenty days ago" }, custom.Entries.Select(e => e.Preview));
        }

        [Fact]
        public void Text_search_ignores_case_and_handles_json_escapes()
        {
            var store = NewStore();
            store.Append(Entry("SELECT * FROM dbo.[Order] WHERE Note = 'say \"hi\"\\n';", Now.AddMinutes(-3)));
            store.Append(Entry("select name\r\n  from dbo.tblCustomerNote", Now.AddMinutes(-2)));
            store.Append(Entry("UPDATE dbo.Product SET Name = N'Ünïcode' WHERE ProductID = 1;", Now.AddMinutes(-1), server: "ORDERSRV"));

            Assert.Equal(1, store.Query(All("from DBO.[order]")).Total);
            Assert.Equal(1, store.Query(All("\"hi\"\\n")).Total);
            Assert.Equal(1, store.Query(All("name\r\n  FROM")).Total);
            Assert.Equal(1, store.Query(All("ÜNÏCODE")).Total);
            // "ORDERSRV" is the server, not the SQL: no match.
            Assert.Equal(0, store.Query(All("ordersrv")).Total);
            Assert.Equal(2, store.Query(All("FROM")).Total);
        }

        [Fact]
        public void Server_and_database_filters_and_lists()
        {
            var store = NewStore();
            store.Append(Entry("SELECT 1;", Now.AddMinutes(-3), "SRV1", "Shop"));
            store.Append(Entry("SELECT 2;", Now.AddMinutes(-2), "srv1", "Archive"));
            store.Append(Entry("SELECT 3;", Now.AddMinutes(-1), "SRV2", "Shop"));

            Assert.Equal(2, store.Query(new HistoryQuery { Range = HistoryRange.All, Server = "SRV1" }).Total);
            Assert.Equal(1, store.Query(new HistoryQuery { Range = HistoryRange.All, Server = "SRV1", Database = "shop" }).Total);
            Assert.Equal(2, store.Query(new HistoryQuery { Range = HistoryRange.All, Database = "Shop" }).Total);
            Assert.Equal(new[] { "SRV1", "SRV2" }, store.Servers(), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(new[] { "Archive", "Shop" }, store.Databases("SRV1"));
            Assert.Equal(new[] { "Archive", "Shop" }, store.Databases(null));
        }

        [Fact]
        public void Paging_returns_total_and_slices()
        {
            var store = NewStore();
            store.Import(Enumerable.Range(0, 25).Select(i => Entry("SELECT " + i + ";", Now.AddMinutes(-i))), out _);
            var page = store.Query(new HistoryQuery { Range = HistoryRange.All, Skip = 10, Take = 5 });
            Assert.Equal(25, page.Total);
            Assert.Equal(new[] { "SELECT 10;", "SELECT 11;", "SELECT 12;", "SELECT 13;", "SELECT 14;" }, page.Entries.Select(e => e.Preview));
        }

        [Fact]
        public void Long_scripts_are_cut_and_flagged()
        {
            var store = NewStore();
            store.MaxScriptSizeKb = 1;
            var text = "SELECT '" + new string('x', 3000) + "';";
            var stored = store.Append(Entry(text, Now));
            Assert.True(stored.Truncated);
            Assert.Equal(text.Length, stored.TextLength);
            Assert.Equal(HistoryCodec.Hash(text), stored.TextHash);

            var listed = store.Query(All()).Entries.Single();
            Assert.True(listed.Truncated);
            Assert.Equal(text.Length, listed.TextLength);
            Assert.Equal(text.Substring(0, 1024), store.LoadText(listed));
        }

        [Fact]
        public void Delete_overwrites_the_line_and_other_stores_see_it()
        {
            var store = NewStore();
            var other = NewStore();
            store.Append(Entry("SELECT 'keep me';", Now.AddMinutes(-2)));
            var secret = store.Append(Entry("SELECT 'password123';", Now.AddMinutes(-1)));
            Assert.Equal(2, other.Count);

            Assert.True(store.Delete(secret.Id));
            Assert.False(store.Delete(secret.Id));
            Assert.Equal(new[] { "SELECT 'keep me';" }, store.Query(All()).Entries.Select(e => e.Preview));
            Assert.Equal(new[] { "SELECT 'keep me';" }, other.Query(All()).Entries.Select(e => e.Preview));
            Assert.DoesNotContain("password123", File.ReadAllText(MonthPath("2026-12")));

            // A fresh reader (no cache) skips the blank line and the tombstone.
            Assert.Equal(1, NewStore().Count);
            Assert.Equal(0, NewStore().SkippedLines);
        }

        [Fact]
        public void Corrupt_and_partial_lines_are_skipped()
        {
            Directory.CreateDirectory(_folder);
            var store = NewStore();
            store.Append(Entry("SELECT 1;", Now.AddMinutes(-3)));
            File.AppendAllText(MonthPath("2026-12"), "this is not json\n{\"id\": \"x\", \"time\": \"not a time\"}\n{\"id\": \"half", new UTF8Encoding(false));

            var reader = NewStore();
            Assert.Equal(1, reader.Count);
            Assert.Equal(2, reader.SkippedLines);

            // The next append starts on a new line, so it stays readable; the half line is skipped.
            store.Append(Entry("SELECT 2;", Now.AddMinutes(-1)));
            Assert.Equal(new[] { "SELECT 2;", "SELECT 1;" }, reader.Query(All()).Entries.Select(e => e.Preview));
            Assert.Equal(2, NewStore().Count);
        }

        [Fact]
        public void Refresh_reads_only_what_was_appended_by_others()
        {
            var writer = NewStore();
            var reader = NewStore();
            writer.Append(Entry("SELECT 1;", Now.AddMinutes(-2)));
            Assert.Equal(1, reader.Count);
            writer.Append(Entry("SELECT 2;", Now.AddMinutes(-1)));
            Assert.Equal(2, reader.Count);
            Directory.Delete(_folder, true);
            Assert.Equal(0, reader.Count);
        }

        [Fact]
        public void Cleanup_deletes_old_months_and_blanks_expired_lines()
        {
            var store = NewStore();
            store.Append(Entry("-- old month", new DateTime(2025, 10, 5, 0, 0, 0, DateTimeKind.Utc)));
            store.Append(Entry("-- expired, edge month", new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
            store.Append(Entry("-- kept, edge month", new DateTime(2025, 12, 31, 0, 0, 0, DateTimeKind.Utc)));
            store.Append(Entry("-- recent", Now.AddDays(-1)));
            Assert.Equal(4, store.Count);

            // 365 days before 2026-12-11 is 2025-12-11.
            Assert.Equal(2, store.Cleanup(365));
            Assert.False(File.Exists(MonthPath("2025-10")));
            Assert.True(File.Exists(MonthPath("2025-12")));
            Assert.DoesNotContain("expired", File.ReadAllText(MonthPath("2025-12")));
            Assert.Equal(new[] { "-- recent", "-- kept, edge month" }, store.Query(All()).Entries.Select(e => e.Preview));
            Assert.Equal(2, NewStore().Count);
            Assert.Equal(0, store.Cleanup(365));
        }

        [Fact]
        public void Retention_hides_older_entries_in_queries()
        {
            var writer = NewStore();
            writer.Append(Entry("-- recent", Now.AddDays(-2)));
            writer.Append(Entry("-- old", Now.AddDays(-40)));
            var store = NewStore(retentionDays: 30);
            Assert.Equal(1, store.Query(All()).Total);
            Assert.Equal(1, store.Count);
        }

        [Fact]
        public void Import_skips_entries_already_stored()
        {
            var store = NewStore();
            var batch = Enumerable.Range(0, 10).Select(i => Entry("SELECT " + i + ";", Now.AddMinutes(-i))).ToList();
            Assert.Equal(10, store.Import(batch, out int dup1));
            Assert.Equal(0, dup1);
            Assert.Equal(0, store.Import(batch, out int dup2));
            Assert.Equal(10, dup2);

            // Same id: a duplicate even with other text; same second and text: a duplicate even with another id.
            var withId = Entry("SELECT 'a';", Now.AddDays(-1));
            withId.Id = "fixed";
            Assert.Equal(1, store.Import(new[] { withId }, out _));
            var sameId = Entry("SELECT 'b';", Now.AddDays(-2));
            sameId.Id = "fixed";
            var sameText = Entry("SELECT 'a';", Now.AddDays(-1).AddMilliseconds(300));
            Assert.Equal(0, store.Import(new[] { sameId, sameText }, out int dup3));
            Assert.Equal(2, dup3);
            Assert.Equal(11, store.Count);

            // Two runs of the same script in the same second inside one import are both kept.
            Assert.Equal(2, store.Import(new[] { Entry("SELECT 'twice';", Now.AddDays(-3)), Entry("SELECT 'twice';", Now.AddDays(-3)) }, out _));
            Assert.Equal(13, store.Count);
        }

        [Fact]
        public void Truncated_imports_keep_their_flag()
        {
            var store = NewStore();
            var e = Entry("SELECT only the preview", Now);
            e.Truncated = true;
            e.TextLength = 5000;
            store.Import(new[] { e }, out _);
            var listed = store.Query(All()).Entries.Single();
            Assert.True(listed.Truncated);
            Assert.Equal(5000, listed.TextLength);
        }

        [Fact]
        public void Concurrent_appends_from_several_stores_are_all_kept()
        {
            var stores = Enumerable.Range(0, 3).Select(_ => NewStore()).ToArray();
            Parallel.For(0, 300, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
            {
                stores[i % stores.Length].Append(Entry("SELECT " + i + ";", Now.AddSeconds(-i)));
                if (i % 50 == 0) stores[(i + 1) % stores.Length].Query(All("select"));
            });
            var page = NewStore().Query(All());
            Assert.Equal(300, page.Total);
            Assert.Equal(300, page.Entries.Select(e => e.Id).Distinct().Count());
            Assert.Equal(0, NewStore().SkippedLines);
        }

        [Fact]
        public void Clear_removes_everything()
        {
            var store = NewStore();
            store.Append(Entry("SELECT 1;", Now));
            store.Append(Entry("SELECT 2;", Now.AddDays(-40)));
            Assert.Equal(2, store.Clear());
            Assert.Equal(0, store.Count);
            Assert.Equal(0, NewStore().Count);
        }

        [Fact]
        public void Many_entries_stay_cheap_to_query()
        {
            var store = NewStore();
            var rnd = new Random(7);
            var tables = new[] { "Sales.Customer", "Sales.SalesOrderHeader", "Production.Product", "dbo.[Order]" };
            var batch = Enumerable.Range(0, 20000).Select(i =>
                Entry($"SELECT TOP (100) *\r\nFROM {tables[i % tables.Length]}\r\nWHERE Id = {i};\r\n-- {new string('.', rnd.Next(200, 1200))}",
                      Now.AddMinutes(-i * 10), server: "SRV" + (i % 3), database: i % 2 == 0 ? "Shop" : "Archive")).ToList();
            var sw = Stopwatch.StartNew();
            store.Import(batch, out _);
            _output.WriteLine($"import 20000: {sw.ElapsedMilliseconds} ms");

            sw.Restart();
            var reader = NewStore();
            var all = reader.Query(new HistoryQuery { Range = HistoryRange.All, Take = 100 });
            _output.WriteLine($"first query (index build): {sw.ElapsedMilliseconds} ms");
            Assert.Equal(20000, all.Total);
            Assert.Equal(100, all.Entries.Count);

            sw.Restart();
            var week = reader.Query(new HistoryQuery { Range = HistoryRange.LastWeek, Server = "SRV1" });
            _output.WriteLine($"filtered query: {sw.ElapsedMilliseconds} ms");
            Assert.Equal(Enumerable.Range(0, 20000).Count(i => i * 10 < 7 * 24 * 60 && i % 3 == 1), week.Total);

            sw.Restart();
            var search = reader.Query(All("where id = 1234;"));
            _output.WriteLine($"text search: {sw.ElapsedMilliseconds} ms");
            Assert.Equal(1, search.Total);
            Assert.Equal(1, reader.Query(All("FROM dbo.[order]\r\nwhere id = 19999;")).Total);
        }

        [Fact]
        public void Folder_resolution()
        {
            var settingsDir = Path.Combine(Path.GetTempPath(), "quill-settings");
            Assert.Equal(Path.Combine(settingsDir, "history"), HistoryStore.ResolveFolder("", settingsDir));
            Assert.Equal(Path.Combine(settingsDir, "hist2"), HistoryStore.ResolveFolder("hist2", settingsDir));
            var rooted = Path.Combine(Path.GetTempPath(), "elsewhere");
            Assert.Equal(rooted, HistoryStore.ResolveFolder(rooted, settingsDir));

            var store = HistoryStore.FromSettings(new HistorySettings(), settingsDir);
            Assert.Equal(Path.GetFullPath(Path.Combine(settingsDir, "history")), store.Folder);
            Assert.Equal(2048, store.MaxScriptSizeKb);
            Assert.Equal(365, store.RetentionDays);
        }

        [Theory]
        [InlineData("today", HistoryRange.Today)]
        [InlineData("lastWeek", HistoryRange.LastWeek)]
        [InlineData("last month", HistoryRange.LastMonth)]
        [InlineData("All", HistoryRange.All)]
        [InlineData("bogus", HistoryRange.LastWeek)]
        [InlineData(null, HistoryRange.LastWeek)]
        public void Range_names_from_settings(string name, HistoryRange expected)
        {
            Assert.Equal(expected, HistoryQuery.ParseRange(name));
        }

        [Fact]
        public void Preview_and_hash()
        {
            Assert.Equal("SELECT 1", HistoryCodec.MakePreview("\r\n   \r\n  SELECT 1  \r\nFROM x"));
            Assert.Equal("", HistoryCodec.MakePreview(" \r\n "));
            Assert.Equal(HistoryCodec.PreviewLength, HistoryCodec.MakePreview(new string('a', 1000)).Length);
            Assert.Equal(HistoryCodec.Hash("SELECT 1"), HistoryCodec.Hash("SELECT 1"));
            Assert.NotEqual(HistoryCodec.Hash("SELECT 1"), HistoryCodec.Hash("SELECT 2"));
        }
    }
}
