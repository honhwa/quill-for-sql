using System.Collections.Generic;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class OpenQueryRulesTests
    {
        private static QuillSettings With(params OpenQueryRule[] rules)
        {
            var s = new QuillSettings();
            s.ObjectExplorer.OpenQueryRules = new List<OpenQueryRule>(rules);
            return s;
        }

        [Theory]
        [InlineData("localhost")]
        [InlineData(".")]
        [InlineData("(local)")]
        [InlineData("BUILDBOX")]
        [InlineData("tcp:localhost")]
        public void LocalAliasesMatchARuleNamingThisMachine(string server)
        {
            var s = With(new OpenQueryRule { Server = "BUILDBOX", Database = "Shop" });
            Assert.Equal(new[] { "Shop" }, OpenQueryRules.DatabasesFor(s, server, "BUILDBOX"));
        }

        [Fact]
        public void LocalhostRuleMatchesTheMachineName()
        {
            var s = With(new OpenQueryRule { Server = "localhost", Database = "Shop" });
            Assert.Equal(new[] { "Shop" }, OpenQueryRules.DatabasesFor(s, "BUILDBOX", "BUILDBOX"));
        }

        [Fact]
        public void NamedInstanceMustMatchToo()
        {
            var s = With(new OpenQueryRule { Server = "localhost", Database = "Shop" });
            Assert.Empty(OpenQueryRules.DatabasesFor(s, @"localhost\SQLEXPRESS", "BUILDBOX"));
        }

        [Fact]
        public void WildcardsAndRuleOrderAndNoRepeats()
        {
            var s = With(
                new OpenQueryRule { Server = "app-*.example.net", Database = "Orders" },
                new OpenQueryRule { Server = "*", Database = "Scratch" },
                new OpenQueryRule { Server = "app-01.example.net", Database = "orders" });
            Assert.Equal(new[] { "Orders", "Scratch" }, OpenQueryRules.DatabasesFor(s, "APP-01.example.net", "BUILDBOX"));
            Assert.Equal(new[] { "Scratch" }, OpenQueryRules.DatabasesFor(s, "reports", "BUILDBOX"));
        }

        [Fact]
        public void DisabledRulesBlankRulesAndTheSwitchAreRespected()
        {
            var s = With(
                new OpenQueryRule { Server = "db1", Database = "Shop", Enabled = false },
                new OpenQueryRule { Server = "db1", Database = " " },
                new OpenQueryRule { Server = "", Database = "Shop" });
            Assert.Empty(OpenQueryRules.DatabasesFor(s, "db1", "BUILDBOX"));

            var on = With(new OpenQueryRule { Server = "db1", Database = "Shop" });
            on.ObjectExplorer.OpenQueryOnConnect = false;
            Assert.Empty(OpenQueryRules.DatabasesFor(on, "db1", "BUILDBOX"));
        }
    }
}
