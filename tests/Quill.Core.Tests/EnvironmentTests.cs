using System.Collections.Generic;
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
    }
}
