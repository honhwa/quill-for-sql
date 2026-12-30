using System.Collections.Generic;
using System.Linq;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class CaptionTests
    {
        private static readonly CaptionSettings Defaults = new CaptionSettings();

        private static CaptionValues Connected() => new CaptionValues
        {
            File = "SQLQuery1.sql",
            Server = "PROD-SQL-01",
            Database = "Shop",
            User = "app_user",
            Environment = "Production",
        };

        private static string Render(string template, CaptionValues values) => CaptionTemplate.Render(template, values);

        // ---------------------------------------------------------------- default templates

        [Fact]
        public void TabTemplate_Connected()
        {
            Assert.Equal("SQLQuery1.sql - PROD-SQL-01.Shop (app_user)", Render(Defaults.TabTemplate, Connected()));
        }

        [Fact]
        public void TabTemplate_Disconnected_DropsServerGroup()
        {
            Assert.Equal("SQLQuery1.sql", Render(Defaults.TabTemplate, new CaptionValues { File = "SQLQuery1.sql" }));
        }

        [Fact]
        public void MainTemplate_NoProject_DropsProjectGroup()
        {
            Assert.Equal("SQLQuery1.sql - PROD-SQL-01.Shop (app_user)", Render(Defaults.MainWindowTemplate, Connected()));
        }

        [Fact]
        public void MainTemplate_WithProject()
        {
            var v = Connected();
            v.Project = "Reports";
            Assert.Equal("Reports - SQLQuery1.sql - PROD-SQL-01.Shop (app_user)", Render(Defaults.MainWindowTemplate, v));
        }

        [Fact]
        public void Group_IsKeptWhenAnyVariableHasAValue()
        {
            // The guide: a group drops out only when every variable inside it is empty.
            var v = Connected();
            v.Database = "";
            Assert.Equal("SQLQuery1.sql - PROD-SQL-01. (app_user)", Render(Defaults.TabTemplate, v));
        }

        [Fact]
        public void NestedGroups_DropIndependently()
        {
            var v = Connected();
            v.Database = null;
            Assert.Equal("SQLQuery1.sql - PROD-SQL-01 (app_user)", Render("$File$[ - $Server$[.$Database$][ ($User$)]]", v));
            Assert.Equal("SQLQuery1.sql", Render("$File$[ - $Server$[.$Database$][ ($User$)]]", new CaptionValues { File = "SQLQuery1.sql" }));
        }

        [Fact]
        public void IsModified_IsAStarOrNothing()
        {
            var v = Connected();
            Assert.Equal("SQLQuery1.sql", Render("$File$$IsModified$", v));
            v.IsModified = true;
            Assert.Equal("SQLQuery1.sql*", Render("$File$$IsModified$", v));
        }

        [Fact]
        public void Environment_Variable()
        {
            Assert.Equal("[Production] Shop @ PROD-SQL-01", Render(@"[\[$Environment$\] ]$Database$[ @ $Server$]", Connected()));
            var v = Connected();
            v.Environment = "";
            Assert.Equal("Shop @ PROD-SQL-01", Render(@"[\[$Environment$\] ]$Database$[ @ $Server$]", v));
        }

        [Fact]
        public void VariableNames_AreCaseInsensitive()
        {
            Assert.Equal("Shop on PROD-SQL-01", Render("$database$ on $SERVER$", Connected()));
        }

        // ---------------------------------------------------------------- literal text

        [Fact]
        public void UnknownVariable_IsLiteral()
        {
            Assert.Equal("$Nope$ SQLQuery1.sql", Render("$Nope$ $File$", Connected()));
        }

        [Fact]
        public void LoneDollar_IsLiteral()
        {
            Assert.Equal("cost $5 SQLQuery1.sql", Render("cost $5 $File$", Connected()));
            Assert.Equal("$ SQLQuery1.sql", Render("$$ $File$", Connected()));
        }

        [Fact]
        public void GroupWithoutVariables_IsKept()
        {
            Assert.Equal("SQLQuery1.sql (query)", Render("$File$[ (query)]", Connected()));
        }

        [Fact]
        public void UnbalancedBrackets_AreLiteral()
        {
            Assert.Equal("SQLQuery1.sql ] x", Render("$File$ ] x", Connected()));
            Assert.Equal("SQLQuery1.sql [ PROD-SQL-01", Render("$File$ [ $Server$", Connected()));
        }

        [Fact]
        public void Escapes()
        {
            Assert.Equal(@"[SQLQuery1.sql] $File$ \", Render(@"\[$File$\] \$File$ \\", Connected()));
        }

        [Fact]
        public void EmptyTemplate_RendersEmpty()
        {
            Assert.Equal("", Render("", Connected()));
            Assert.Equal("", Render(null, Connected()));
            Assert.Equal("", Render("[$Server$]", new CaptionValues()));
        }

        [Fact]
        public void CustomLookup()
        {
            var values = new Dictionary<string, string> { ["A"] = "1", ["B"] = "" };
            string Lookup(string name) => values.TryGetValue(name, out var v) ? v : null;
            Assert.Equal("1", CaptionTemplate.Render("$A$[-$B$]", Lookup));
            Assert.Equal("1-1", CaptionTemplate.Render("$A$[-$B$$A$]", Lookup));
        }

        // ---------------------------------------------------------------- engine switches

        [Fact]
        public void Engine_RespectsSwitches()
        {
            var settings = new QuillSettings();
            var engine = new QuillEngine(settings, TestProfiles.LowerCaseLeadingCommas());
            Assert.Equal("SQLQuery1.sql - PROD-SQL-01.Shop (app_user)", engine.TabCaption(Connected()));
            Assert.Equal("SQLQuery1.sql - PROD-SQL-01.Shop (app_user)", engine.MainWindowCaption(Connected()));

            settings.Caption.ChangeTabCaption = false;
            settings.Caption.ChangeMainWindowTitle = false;
            Assert.Null(engine.TabCaption(Connected()));
            Assert.Null(engine.MainWindowCaption(Connected()));

            settings.Caption.ChangeTabCaption = true;
            settings.Caption.TabTemplate = "[$Server$]";
            Assert.Null(engine.TabCaption(new CaptionValues { File = "a.sql" }));
        }

        // ---------------------------------------------------------------- editor bar

        [Fact]
        public void Engine_EditorBarText()
        {
            var settings = new QuillSettings();
            var engine = new QuillEngine(settings, TestProfiles.LowerCaseLeadingCommas());
            Assert.Equal("Production - PROD-SQL-01.Shop", engine.EditorBarText(Connected(), out _));
            var noDatabase = Connected();
            noDatabase.Database = "";
            Assert.Equal("Production - PROD-SQL-01", engine.EditorBarText(noDatabase, out _));
            Assert.Null(engine.EditorBarText(new CaptionValues { File = "a.sql" }, out _));
            settings.TabColors.EditorBarText = "";
            Assert.Null(engine.EditorBarText(Connected(), out _));
        }

        // ---------------------------------------------------------------- tab badge

        [Theory]
        [InlineData("shop-reporting.database.windows.net", "shop-reporting")]
        [InlineData("tcp:shop-reporting.database.windows.net,1433", "shop-reporting")]
        [InlineData("PROD-SQL-01", "PROD-SQL-01")]
        [InlineData("PROD-SQL-01\\SQLEXPRESS", "PROD-SQL-01\\SQLEXPRESS")]
        [InlineData("db01.corp.example.com\\REPORTS", "db01\\REPORTS")]
        [InlineData("192.168.1.20", "192.168.1.20")]
        [InlineData("192.168.1.20,1433", "192.168.1.20")]
        [InlineData("(localdb)\\MSSQLLocalDB", "(localdb)\\MSSQLLocalDB")]
        [InlineData(".", ".")]
        [InlineData("", "")]
        public void ShortServer(string server, string expected)
        {
            Assert.Equal(expected, CaptionValues.ShortServer(server));
        }

        [Fact]
        public void Engine_TabBadge()
        {
            var settings = new QuillSettings();
            var engine = new QuillEngine(settings, TestProfiles.LowerCaseLeadingCommas());
            Assert.Null(engine.TabBadge(Connected()));

            // The environment's badge, with the caption placeholders filled in; none for a window not connected.
            var production = settings.Environments.First(e => e.Name == "Production");
            production.Badge = "$Environment$";
            Assert.Equal("Production", engine.TabBadge(Connected()));
            Assert.Null(engine.TabBadge(new CaptionValues { File = "a.sql", Environment = "Production" }));

            production.Badge = "$Server$";
            var azure = Connected();
            azure.Server = "tcp:shop-reporting.database.windows.net,1433";
            Assert.Equal("shop-reporting", engine.TabBadge(azure));
            Assert.Equal("tcp:shop-reporting.database.windows.net,1433", azure.Server);

            production.Badge = "$Server$.$Database$";
            var longName = Connected();
            longName.Database = new string('x', 40);
            var badge = engine.TabBadge(longName);
            Assert.Equal(QuillEngine.MaxTabBadgeLength, badge.Length);
            Assert.EndsWith("\u2026", badge);

            production.Badge = " PROD ";
            Assert.Equal("PROD", engine.TabBadge(Connected()));

            // A server without an environment shows (Not specified)'s badge.
            var none = Connected();
            none.Environment = "";
            Assert.Null(engine.TabBadge(none));
            settings.Environments.First(e => e.Name == EnvironmentDefinition.NotSpecified).Badge = "$Server$";
            Assert.Equal("PROD-SQL-01", engine.TabBadge(none));

            // An older file's tab badge shows where the environment has none, until Quill Settings moves it.
            var sandbox = Connected();
            sandbox.Environment = "Sandbox";
            Assert.Null(engine.TabBadge(sandbox));
            settings.Caption.TabBadge = "$Database$";
            Assert.Equal("Shop", engine.TabBadge(sandbox));
            Assert.Equal("PROD", engine.TabBadge(Connected()));
        }

        [Fact]
        public void MoveTabBadge_EveryTabKeepsItsBadge()
        {
            var settings = new QuillSettings();
            settings.Caption.TabBadge = " $Server$ ";
            settings.Environments.First(e => e.Name == "Production").Badge = "PROD";
            settings.Environments.RemoveAll(e => e.Name == EnvironmentDefinition.NotSpecified);
            var engine = new QuillEngine(settings, TestProfiles.LowerCaseLeadingCommas());
            var sandbox = Connected();
            sandbox.Environment = "Sandbox";
            var none = Connected();
            none.Environment = "";
            var windows = new[] { Connected(), sandbox, none, new CaptionValues { File = "a.sql" } };
            var before = windows.Select(engine.TabBadge).ToList();
            Assert.Equal(new[] { "PROD", "PROD-SQL-01", "PROD-SQL-01", null }, before);

            Assert.True(EnvironmentResolver.MoveTabBadge(settings));
            Assert.Equal("", settings.Caption.TabBadge);
            Assert.Equal("PROD", settings.Environments.First(e => e.Name == "Production").Badge);
            Assert.Equal("$Server$", settings.Environments.First(e => e.Name == "Sandbox").Badge);
            Assert.Equal("$Server$", settings.Environments.Single(e => e.Name == EnvironmentDefinition.NotSpecified).Badge);
            Assert.Equal(before, windows.Select(engine.TabBadge).ToList());

            Assert.False(EnvironmentResolver.MoveTabBadge(settings));
        }

        [Fact]
        public void Engine_EditorBarText_PipeRightAligns()
        {
            var settings = new QuillSettings();
            var engine = new QuillEngine(settings, TestProfiles.LowerCaseLeadingCommas());
            var saved = Connected();
            saved.Path = @"C:\Scripts\Orders.sql";

            Assert.Equal("Production - PROD-SQL-01.Shop", engine.EditorBarText(saved, out var right));
            Assert.Null(right);

            settings.TabColors.EditorBarText = "$Environment$ | $File$[ ($Path$)]";
            Assert.Equal("Production", engine.EditorBarText(saved, out right));
            Assert.Equal(@"SQLQuery1.sql (C:\Scripts\Orders.sql)", right);
            Assert.Equal("Production", engine.EditorBarText(Connected(), out right));
            Assert.Equal("SQLQuery1.sql", right);

            // Split before the values are filled in; \| is a | in the text; only the right side, or nothing.
            var piped = Connected();
            piped.Database = "a|b";
            settings.TabColors.EditorBarText = "$Database$ \\| x | y | z";
            Assert.Equal("a|b | x", engine.EditorBarText(piped, out right));
            Assert.Equal("y | z", right);
            settings.TabColors.EditorBarText = "| $File$";
            Assert.Null(engine.EditorBarText(saved, out right));
            Assert.Equal("SQLQuery1.sql", right);
            settings.TabColors.EditorBarText = "";
            Assert.Null(engine.EditorBarText(saved, out right));
            Assert.Null(right);
        }

        [Theory]
        [InlineData("{}", false)]
        [InlineData("{ \"tabColors\": { \"editorBar\": true } }", true)]
        [InlineData("{ \"tabColors\": { \"editorBar\": false } }", false)]
        [InlineData("{ \"tabColors\": { \"editorBar\": \"Always\" } }", true)]
        [InlineData("{ \"tabColors\": { \"editorBar\": \"WhenTabNotColored\" } }", false)]
        [InlineData("{ \"tabColors\": { \"editorBar\": \"Never\" } }", false)]
        public void EditorBar_OnOrOff_OlderChoicesRead(string json, bool on)
        {
            Assert.Equal(on, QuillSettings.FromJson(json).TabColors.EditorBar);
        }
    }
}
