using System.Collections.Generic;
using System.Linq;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class EnvironmentTests
    {
        private const string Machine = "DEVBOX";

        private static QuillSettings Settings(params (string server, string database, string environment)[] rules)
        {
            var s = new QuillSettings();
            foreach (var r in rules) s.EnvironmentRules.Add(new EnvironmentRule { Server = r.server, Database = r.database, Environment = r.environment });
            return s;
        }

        private static string Resolve(QuillSettings s, string server, string database) =>
            EnvironmentResolver.Resolve(s, server, database, Machine).Name;

        [Fact]
        public void ServerWithAnyDatabase()
        {
            var s = Settings(("PROD-SQL-01", "*", "Production"), ("DEVBOX", "*", "Sandbox"), ("stage-app-01", "*", "Development"));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Production", Resolve(s, "prod-sql-01", "master"));
            Assert.Equal("Development", Resolve(s, "STAGE-APP-01", ""));
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "OTHER", "Shop"));
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "", ""));
        }

        [Theory]
        [InlineData("prod-sql01", "prod-sql01,1433", true)]
        [InlineData("prod-sql01,1433", "prod-sql01", true)]
        [InlineData("prod-sql01,1433", "prod-sql01,2433", false)]
        [InlineData("prod-sql01", "prod-sql01.corp.local", true)]
        [InlineData("prod-sql01.corp.local", "PROD-SQL01", true)]
        [InlineData("prod-sql01.corp.local", "tcp:prod-sql01.corp.local,1433", true)]
        [InlineData("prod-sql01.corp.local", "prod-sql01.other.local", false)]
        [InlineData("prod-sql01", "prod-sql01\\MAIN", false)]
        [InlineData("prod-sql01\\MAIN", "prod-sql01.corp.local\\main,1433", true)]
        [InlineData("10.0.0.5", "10.0.0.5,1433", true)]
        [InlineData("10.0.0.5", "10", false)]
        [InlineData("10", "10.0.0.5", false)]
        [InlineData("prod-*", "tcp:prod-sql01.corp.local,1433", true)]
        [InlineData("prod-sql0?", "prod-sql01.corp.local,1433", true)]
        [InlineData("*.corp.local", "prod-sql01,1433", false)]
        public void Server_SameServerWrittenAnotherWay(string rule, string server, bool production)
        {
            var s = Settings((rule, "*", "Production"));
            Assert.Equal(production ? "Production" : EnvironmentDefinition.NotSpecified, Resolve(s, server, "Shop"));
        }

        [Fact]
        public void NotSpecified_HasNoColor_AndWarns()
        {
            var env = EnvironmentResolver.Resolve(new QuillSettings(), "ANY", "Db", Machine);
            Assert.Equal(EnvironmentDefinition.NotSpecified, env.Name);
            Assert.Equal("", env.Color);
            Assert.True(env.WarnOnDelete);
        }

        [Fact]
        public void SpecificDatabase_BeatsAnyDatabase_RegardlessOfOrder()
        {
            var s = Settings(("SQLDEV01", "*", "Development"), ("SQLDEV01", "App_UAT", "Test"));
            Assert.Equal("Test", Resolve(s, "SQLDEV01", "App_UAT"));
            Assert.Equal("Development", Resolve(s, "SQLDEV01", "App"));
        }

        [Fact]
        public void SpecificServer_BeatsSpecificDatabaseOnAnyServer()
        {
            var s = Settings(("*", "Shop", "Test"), ("PROD-SQL-01", "*", "Production"));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Test", Resolve(s, "OTHER", "Shop"));
        }

        [Fact]
        public void AnyServerAndDatabase_IsTheFallback()
        {
            var s = Settings(("*", "*", "Development"), ("PROD-SQL-01", "*", "Production"));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "x"));
            Assert.Equal("Development", Resolve(s, "anything", "x"));
            Assert.Equal("Development", Resolve(Settings(("", "", "Development")), "anything", "x"));
        }

        [Fact]
        public void Patterns_RankBetweenExactAndAny()
        {
            var s = Settings(("*", "*", "Development"), ("PROD-*", "*", "Production"), ("PROD-SQL-0?", "Shop", "Test"), ("PROD-SQL-01", "*", "Sandbox"));
            Assert.Equal("Production", Resolve(s, "prod-web-01", "x"));
            Assert.Equal("Test", Resolve(s, "PROD-SQL-02", "Shop"));
            Assert.Equal("Sandbox", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Development", Resolve(s, "TEST-SQL-01", "Shop"));
        }

        [Fact]
        public void DatabasePatterns()
        {
            var s = Settings(("SQLDEV01", "*_UAT", "Test"), ("SQLDEV01", "*", "Development"));
            Assert.Equal("Test", Resolve(s, "SQLDEV01", "App_UAT"));
            Assert.Equal("Development", Resolve(s, "SQLDEV01", "App"));
            Assert.Equal("Test", Resolve(Settings(("SQLDEV01", "[App_UAT]", "Test")), "SQLDEV01", "app_uat"));
        }

        [Fact]
        public void LocalAliases_MatchTheMachineName()
        {
            var s = Settings(("DEVBOX", "*", "Sandbox"), ("DEVBOX\\SQL2022", "*", "Test"));
            Assert.Equal("Sandbox", Resolve(s, ".", "Shop"));
            Assert.Equal("Sandbox", Resolve(s, "(local)", "Shop"));
            Assert.Equal("Sandbox", Resolve(s, "localhost", "Shop"));
            Assert.Equal("Sandbox", Resolve(s, "tcp:127.0.0.1", "Shop"));
            Assert.Equal("Test", Resolve(s, ".\\SQL2022", "Shop"));
            Assert.Equal("Test", Resolve(s, "localhost\\sql2022", "Shop"));
            // A rule written with the alias matches the machine name too.
            Assert.Equal("Sandbox", Resolve(Settings((".", "*", "Sandbox")), "devbox", "Shop"));
        }

        [Fact]
        public void LocalAlias_DoesNotMatchOtherServers()
        {
            var s = Settings(("DEVBOX", "*", "Sandbox"));
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "OTHERBOX", "Shop"));
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "(localdb)\\MSSQLLocalDB", "Shop"));
        }

        [Theory]
        [InlineData("tcp:.\\SQL2022,1433", "DEVBOX\\SQL2022,1433")]
        [InlineData("  (local) ", "DEVBOX")]
        [InlineData("np:server", "server")]
        [InlineData("server.corp.local", "server.corp.local")]
        [InlineData("", "")]
        public void NormalizeServer(string input, string expected)
        {
            Assert.Equal(expected, EnvironmentMatch.NormalizeServer(input, Machine));
        }

        [Theory]
        [InlineData("PROD-*", "prod-sql-01", true)]
        [InlineData("*-01", "PROD-SQL-01", true)]
        [InlineData("PROD-SQL-0?", "PROD-SQL-01", true)]
        [InlineData("PROD-SQL-0?", "PROD-SQL-1", false)]
        [InlineData("*SQL*", "PROD-SQL-01", true)]
        [InlineData("*SQL*", "PROD-WEB-01", false)]
        [InlineData("a*b*c", "aXXbYYc", true)]
        [InlineData("a*b*c", "aXXbYY", false)]
        public void Glob(string pattern, string text, bool expected)
        {
            Assert.Equal(expected, EnvironmentMatch.Glob(pattern, text));
        }

        [Fact]
        public void Engine_ResolveEnvironment_UsesSettings()
        {
            var settings = Settings(("PROD-SQL-01", "*", "Production"));
            var engine = new QuillEngine(settings, TestProfiles.LowerCaseLeadingCommas());
            var env = engine.ResolveEnvironment("PROD-SQL-01", "Shop");
            Assert.Equal("Production", env.Name);
            Assert.Equal("Tomato", env.Color);
        }

        [Fact]
        public void MissingRuleList_IsNotSpecified()
        {
            var s = new QuillSettings { EnvironmentRules = null };
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "x", "y"));
            s.EnvironmentRules = new List<EnvironmentRule> { null };
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "x", "y"));
        }
    
        // ------------------------------------------------------------------ My Servers rows

        private static ServerEntry Row(string server, string environment, string database = "", string environmentFor = "") =>
            new ServerEntry { Server = server, Database = database, Environment = environment, EnvironmentDatabases = environmentFor };

        [Fact]
        public void MyServersRowCanGiveItsEnvironmentToSomeDatabases()
        {
            var s = Settings();
            s.Servers.Add(Row("PROD-SQL-01", "Production", database: "Shop", environmentFor: "Shop, Billing*"));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "billing_2026"));
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "PROD-SQL-01", "master"));
        }

        [Fact]
        public void MyServersRowsLayer_SomeDatabasesBeatAll()
        {
            var s = Settings();
            s.Servers.Add(Row("PROD-SQL-01", "Production"));
            s.Servers.Add(Row("PROD-SQL-01", "Test", environmentFor: "Stage*"));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Test", Resolve(s, "PROD-SQL-01", "Stage_Shop"));
        }

        [Fact]
        public void MyServersRowGivesItsWholeServerAnEnvironment()
        {
            var s = Settings();
            s.Servers.Add(Row("PROD-SQL-01", "Production", database: "Shop"));
            s.Servers.Add(Row("DEVBOX", ""));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Production", Resolve(s, "prod-sql-01", "master"));
            Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "localhost", "Shop"));
        }

        [Fact]
        public void ARuleForOneDatabaseBeatsTheRowAndTheRowBeatsWildcards()
        {
            var s = Settings(("PROD-SQL-01", "Scratch", "Sandbox"), ("*", "*", "Development"), ("prod-*", "*", "Test"));
            s.Servers.Add(Row("PROD-SQL-01", "Production"));
            Assert.Equal("Sandbox", Resolve(s, "PROD-SQL-01", "Scratch"));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Test", Resolve(s, "PROD-SQL-02", "Shop"));
            Assert.Equal("Development", Resolve(s, "OTHER", "Shop"));
        }

        [Fact]
        public void ARuleWinsOverARowAmongEquals()
        {
            var s = Settings(("PROD-SQL-01", "*", "Test"));
            s.Servers.Add(Row("PROD-SQL-01", "Production"));
            Assert.Equal("Test", Resolve(s, "PROD-SQL-01", "Shop"));
        }

        [Fact]
        public void RowNamingARegisteredServerMatchesItsServer()
        {
            var s = Settings();
            s.Servers.Add(Row("Greenhouse (prod)", "Production"));
            var old = EnvironmentResolver.RegisteredServerName;
            try
            {
                EnvironmentResolver.RegisteredServerName = name => name == "Greenhouse (prod)" ? "gh-sql-01" : null;
                Assert.Equal("Production", Resolve(s, "GH-SQL-01", "Orders"));
                Assert.Equal(EnvironmentDefinition.NotSpecified, Resolve(s, "gh-sql-02", "Orders"));
            }
            finally
            {
                EnvironmentResolver.RegisteredServerName = old;
            }
        }

        [Fact]
        public void WholeServerRulesMoveIntoMyServers()
        {
            var s = Settings(("PROD-SQL-01", "*", "Production"), ("stage-app-01", "", "Test"), ("PROD-SQL-01", "Scratch", "Sandbox"),
                ("dev-*", "*", "Development"), ("quiet-01", "*", EnvironmentDefinition.NotSpecified));
            s.Servers.Add(Row("prod-sql-01", "", database: "Shop"));
            s.Servers.Add(Row("Greenhouse (prod)", ""));
            var before = new[] { ("PROD-SQL-01", "Shop"), ("PROD-SQL-01", "Scratch"), ("stage-app-01", "x"), ("dev-02", "x"), ("quiet-01", "x") };
            var expected = new List<string>();
            foreach (var (server, db) in before) expected.Add(Resolve(s, server, db));

            Assert.Equal(2, EnvironmentResolver.MoveServerRules(s, null, Machine));

            Assert.Equal("Production", s.Servers[0].Environment);
            Assert.Equal("", s.Servers[1].Environment);
            var added = s.Servers[2];
            Assert.Equal("stage-app-01", added.Server);
            Assert.Equal("Test", added.Environment);
            Assert.False(added.Menu || added.OpenQuery || added.SelectDatabase || added.ConnectAtStartup);
            Assert.Equal(3, s.EnvironmentRules.Count); // the database rule, the wildcard and (Not specified) stay
            for (int i = 0; i < before.Length; i++) Assert.Equal(expected[i], Resolve(s, before[i].Item1, before[i].Item2));
            // Once a row has an environment, nothing moves again.
            s.EnvironmentRules.Add(new EnvironmentRule { Server = "new-01", Database = "*", Environment = "Test" });
            Assert.Equal(0, EnvironmentResolver.MoveServerRules(s, null, Machine));
        }

        [Fact]
        public void EveryRuleMovesIntoMyServers()
        {
            var s = Settings(("PROD-SQL-01", "*", "Production"), ("PROD-SQL-01", "Scratch", "Sandbox"), ("*-prod", "", "Production"),
                ("", "", "Test"), ("nursery-prod", "Archive", EnvironmentDefinition.NotSpecified), ("odd-01", "*", ""));
            s.Servers.Add(Row("dev-box", ""));
            s.Servers.Add(Row("nursery-*", "Development")); // ties with the *-prod rule, which won and still has to
            var cases = new[]
            {
                ("PROD-SQL-01", "Shop"), ("PROD-SQL-01", "Scratch"), ("nursery-prod", "Orders"), ("nursery-prod", "Archive"),
                ("nursery-dev", "x"), ("other", "x"), ("odd-01", "x"), ("dev-box", "x"),
            };
            var expected = cases.Select(c => Resolve(s, c.Item1, c.Item2)).ToList();
            Assert.Equal("Production", expected[2]);

            Assert.Equal(6, EnvironmentResolver.MoveRules(s, null, Machine));

            Assert.Empty(s.EnvironmentRules);
            for (int i = 0; i < cases.Length; i++) Assert.Equal(expected[i], Resolve(s, cases[i].Item1, cases[i].Item2));
            Assert.Equal(8, s.Servers.Count);
            Assert.Equal("dev-box", s.Servers[0].Server);
            Assert.Equal("nursery-*", s.Servers[7].Server);
            var moved = s.Servers.Skip(1).Take(6).ToList();
            Assert.All(moved, r => Assert.False(r.Menu || r.OpenQuery || r.SelectDatabase || r.ConnectAtStartup));
            var any = moved.Single(r => r.Server == "*");
            Assert.Equal(("Test", ""), (any.Environment, any.EnvironmentDatabases));
            Assert.Equal(EnvironmentDefinition.NotSpecified, moved.Single(r => r.EnvironmentDatabases == "Archive").Environment);
            Assert.Equal(EnvironmentDefinition.NotSpecified, moved.Single(r => r.Server == "odd-01").Environment);
            Assert.Equal(0, EnvironmentResolver.MoveRules(s, null, Machine));
        }

        [Fact]
        public void MovedRulesFillTheServersOwnRowFirst()
        {
            var s = Settings(("PROD-SQL-01", "*", "Production"), ("PROD-SQL-01", "Scratch", "Sandbox"));
            s.Servers.Add(Row("prod-sql-01", "", database: "Shop"));
            Assert.Equal(2, EnvironmentResolver.MoveRules(s, null, Machine));
            Assert.Equal(2, s.Servers.Count);
            Assert.Equal("Production", s.Servers[0].Environment);
            Assert.Equal(("PROD-SQL-01", "Scratch", "Sandbox"), (s.Servers[1].Server, s.Servers[1].EnvironmentDatabases, s.Servers[1].Environment));
            Assert.Equal("Production", Resolve(s, "PROD-SQL-01", "Shop"));
            Assert.Equal("Sandbox", Resolve(s, "PROD-SQL-01", "Scratch"));
        }

        [Fact]
        public void OverlappingWholeServerRulesStay()
        {
            var s = Settings(("prod-sql01", "*", "Production"), ("prod-sql01.corp.local", "*", "Test"), ("other-01", "*", "Test"));
            Assert.Equal(1, EnvironmentResolver.MoveServerRules(s, null, Machine));
            Assert.Equal(2, s.EnvironmentRules.Count);
            Assert.Equal("other-01", Assert.Single(s.Servers).Server);
        }

        [Fact]
        public void MovedRuleFillsTheRowNamingItsRegistration()
        {
            var s = Settings(("gh-sql-01", "*", "Production"));
            s.Servers.Add(Row("Greenhouse (prod)", ""));
            Assert.Equal(1, EnvironmentResolver.MoveServerRules(s, name => name == "Greenhouse (prod)" ? "gh-sql-01" : null, Machine));
            Assert.Equal("Production", Assert.Single(s.Servers).Environment);
            Assert.Empty(s.EnvironmentRules);
        }
    }
}
