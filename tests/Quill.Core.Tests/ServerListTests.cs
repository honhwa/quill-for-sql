using System.Collections.Generic;
using System.Linq;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class ServerListTests
    {
        private static QuillSettings With(params ServerEntry[] rows) => new QuillSettings { Servers = new List<ServerEntry>(rows) };

        private static List<string> Databases(QuillSettings s, string server, System.Func<string, string> registered = null) =>
            ServerList.Matching(s, server, registered, "BUILDBOX").Select(r => r.Database).ToList();

        [Theory]
        [InlineData("localhost")]
        [InlineData(".")]
        [InlineData("(local)")]
        [InlineData("BUILDBOX")]
        [InlineData("tcp:localhost")]
        public void LocalAliasesMatchARowNamingThisMachine(string server)
        {
            Assert.Equal(new[] { "Shop" }, Databases(With(new ServerEntry { Server = "BUILDBOX", Database = "Shop" }), server));
            Assert.Equal(new[] { "Shop" }, Databases(With(new ServerEntry { Server = "localhost", Database = "Shop" }), server));
        }

        [Fact]
        public void NamedInstanceMustMatchToo()
        {
            Assert.Empty(Databases(With(new ServerEntry { Server = "localhost", Database = "Shop" }), @"localhost\SQLEXPRESS"));
        }

        [Fact]
        public void WildcardsAndOrderAndBlankServers()
        {
            var s = With(
                new ServerEntry { Server = "app-*.example.net", Database = "Orders" },
                new ServerEntry { Server = "*", Database = "Scratch" },
                new ServerEntry { Server = " ", Database = "Nothing" },
                new ServerEntry { Server = "app-01.example.net", Database = "Audit" });
            Assert.Equal(new[] { "Orders", "Scratch", "Audit" }, Databases(s, "APP-01.example.net"));
            Assert.Equal(new[] { "Scratch" }, Databases(s, "reports"));
        }

        [Fact]
        public void ARegisteredNameMatchesTheServerItConnectsTo()
        {
            var s = With(new ServerEntry { Server = "Garden (prod)", Database = "Plants" });
            string Registered(string name) => name == "Garden (prod)" ? "garden-sql.example.net" : null;
            Assert.Equal(new[] { "Plants" }, Databases(s, "garden-sql.example.net", Registered));
            Assert.Empty(Databases(s, "garden-sql.example.net"));
        }

        [Fact]
        public void TheMenuListsNamesNotPatterns()
        {
            var s = With(
                new ServerEntry { Server = "localhost", Database = "Shop" },
                new ServerEntry { Server = "app-*", Database = "Orders" },
                new ServerEntry { Server = "reports", Menu = false },
                new ServerEntry { Server = "LOCALHOST", Database = "shop" },
                new ServerEntry { Server = "localhost", Database = "Audit", ConnectAtStartup = true });
            Assert.Equal(new[] { "Shop", "Audit" }, ServerList.MenuRows(s).Select(r => r.Database));
            Assert.Equal(new[] { "Audit" }, ServerList.StartupRows(s).Select(r => r.Database));
        }

        [Fact]
        public void OpenQueryRulesCarryOverUntilServersIsSaved()
        {
            const string old = @"{ ""objectExplorer"": { ""openQuerySelectsDatabase"": false, ""openQueryRules"": [
                { ""server"": ""localhost"", ""database"": ""Shop"" },
                { ""enabled"": false, ""server"": ""app-*"", ""database"": ""Orders"" } ] } }";
            var s = QuillSettings.FromJson(old);
            Assert.Equal(2, s.Servers.Count);
            Assert.Equal(("localhost", "Shop", true, true, false), (s.Servers[0].Server, s.Servers[0].Database, s.Servers[0].Menu, s.Servers[0].OpenQuery, s.Servers[0].SelectDatabase));
            Assert.Equal(("app-*", false, false), (s.Servers[1].Server, s.Servers[1].Menu, s.Servers[1].OpenQuery));

            // Saved (even empty), the servers list is what counts.
            Assert.Empty(QuillSettings.FromJson(old.TrimEnd('}') + @", ""servers"": [] }").Servers);
        }
    }
}
