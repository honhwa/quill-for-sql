using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Json;
using Quill.Core.Settings;
using Quill.Settings.Model;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>The WPF-free model of Quill Settings (src/Quill.Settings/Model, linked into this project).</summary>
    public class SettingsWindowTests
    {
        private static readonly OptionCatalog Formatter = OptionCatalog.Build(Docs());
        private static readonly OptionCatalog Settings = OptionCatalog.BuildSettings(Docs());

        private static IDocSource Docs()
        {
            var xml = Path.Combine(AppContext.BaseDirectory, "Quill.Core.xml");
            if (!File.Exists(xml)) return DocSource.Empty;
            using (var s = File.OpenRead(xml)) return DocSource.Load(s);
        }

        // ---------------------------------------------------------------- discovery

        [Fact]
        public void FormatterOptionsAreFoundByReflection()
        {
            Assert.True(Formatter.Options.Count > 300, Formatter.Options.Count + " options");
            Assert.Equal(OptionKind.Bool, Formatter.Find("select.from.joins.breakBeforeOn").Kind);
            Assert.Equal(OptionKind.Int, Formatter.Find("text.tabSize").Kind);
            Assert.Equal(OptionKind.Enum, Formatter.Find("textCase.keyword").Kind);
            Assert.Contains(Formatter.Options, o => o.Kind == OptionKind.Indent);
            Assert.Null(Formatter.Find("name"));
            Assert.Equal("text", Formatter.Sections[0].Path);
            Assert.All(Formatter.Options, o => Assert.Same(Formatter, o.Catalog));
        }

        [Fact]
        public void EverySettingsSectionHasAPage()
        {
            foreach (var p in typeof(QuillSettings).GetProperties())
                Assert.Contains(Settings.Options, o => o.Chain[0].Name == p.Name);
            Assert.Null(Settings.Find("formatting.activeProfile"));
            Assert.NotNull(Settings.FindSection("whenToFormat"));
            Assert.Equal(new[] { "formatting.formatOnPaste" }, Settings.FindSection("whenToFormat").Options.Take(1).Select(o => o.Path));
        }

        [Fact]
        public void TabNamesAreWithTheTabTitles()
        {
            var titles = Settings.FindSection("caption");
            Assert.Same(titles, Settings.Find("tabs.smartNames").Group);
            Assert.Same(titles, Settings.Find("tabs.connectionOnTab").Group);
            Assert.Single(Settings.Options, o => o.Path == "tabs.smartNames");
            Assert.Same(Settings.FindSection("tabs"), Settings.Find("tabs.keepText").Group);
            Assert.Equal("caption.changeMainWindowTitle", titles.Options[0].Path);
        }

        [Fact]
        public void ListsOfObjectsAreTables()
        {
            var env = Settings.Find("environments");
            Assert.Equal(OptionKind.Table, env.Kind);
            Assert.Equal(new[] { "name", "color", "badge", "warnOnDelete", "warnOnDrop", "warnOnTruncate", "warnOnUpdate" }, env.Columns.Select(c => c.Key));
            Assert.Equal(OptionKind.Color, env.Columns[1].Kind);
            Assert.Equal(OptionKind.Text, env.Columns[2].Kind);
            Assert.Equal(OptionKind.Bool, env.Columns[3].Kind);
            Assert.Same(Settings.FindSection("environments"), env.Group);

            var servers = Settings.Find("servers");
            Assert.Equal(OptionKind.Table, servers.Kind);
            Assert.Equal(new[] { "server", "database", "name", "environment", "environmentDatabases", "menu", "connectAtStartup", "openQuery", "selectDatabase" }, servers.Columns.Select(c => c.Key));
            // The open-query rules it replaced are read (and carried over) but not shown.
            Assert.Null(Settings.Find("objectExplorer.openQueryRules"));
            Assert.Equal(OptionKind.Table, Settings.Find("completion.aliases.rules").Kind);
            Assert.Equal(OptionKind.StringList, Settings.Find("completion.aliases.ignoredPrefixes").Kind);
            Assert.Equal(OptionKind.Code, Settings.Find("crud.select.template").Kind);
            Assert.NotNull(Templates.BuiltIn(Settings.Find("crud.select.template")));
        }

        [Fact]
        public void FixedValuesArePickedFromAList()
        {
            var version = Settings.Find("formatting.sqlVersion");
            Assert.Equal(OptionKind.Int, version.Kind);
            Assert.Contains(version.Choices, c => Equals(c.Value, 170));
            Assert.Contains(Settings.Find("csvExport.separator").Choices, c => Equals(c.Value, "\t"));
            // Reindent is not implemented: not offered.
            var range = Settings.Find("formatting.rangeMode");
            Assert.DoesNotContain(range.Choices, c => Equals(c.Value, RangeFormatMode.Reindent));
            Assert.Contains(range.Choices, c => Equals(c.Value, RangeFormatMode.WholeStatements));
        }

        [Fact]
        public void TextShownHasNoLongDashesAndNoEmptyLabels()
        {
            var texts = new List<string>();
            foreach (var o in Formatter.Options.Concat(Settings.Options))
            {
                Assert.False(string.IsNullOrWhiteSpace(o.Label), o.Path);
                texts.Add(o.Label);
                texts.Add(o.Description);
                texts.AddRange(o.Choices.SelectMany(c => new[] { c.Label, c.Description }));
                texts.AddRange(o.Columns.SelectMany(c => new[] { c.Label, c.Description }));
            }
            foreach (var g in Formatter.Sections.Concat(Settings.Sections))
            {
                texts.Add(g.Label);
                texts.Add(g.Description);
            }
            Assert.DoesNotContain(texts, t => t != null && (t.Contains('\u2014') || t.Contains('\u2013')));
        }

        // ---------------------------------------------------------------- saving keeps the file

        private const string ProfileFile =
            "// my profile\n" +
            "{\n" +
            "  \"name\": \"Mine\",\n" +
            "  \"custom\": { \"keep\": true },\n" +
            "  \"select\": {\n" +
            "    // a note\n" +
            "    \"from\": { \"joins\": { \"breakBeforeOn\": false } }\n" +
            "  }\n" +
            "}\n";

        [Fact]
        public void ProfileSaveChangesOnlyTheEditedValues()
        {
            var session = new ProfileSession("Mine", ProfileFile, Formatter);
            session.Set(Formatter.Find("select.from.joins.breakBeforeOn"), true);
            session.Set(Formatter.Find("text.tabSize"), 2);
            Assert.Equal(2, session.DirtyOptions().Count);

            string text = session.BuildSaveText();
            Assert.StartsWith("// my profile\n{\n  \"name\": \"Mine\",\n  \"custom\": { \"keep\": true },", text);
            Assert.Contains("// a note", text);
            Assert.Contains("\"breakBeforeOn\": true", text);
            var back = JsonBinder.Read<FormatProfile>(text);
            Assert.True(back.Select.From.Joins.BreakBeforeOn);
            Assert.Equal(2, back.Text.TabSize);
            Assert.True(((JsonBool)((JsonObject)((JsonObject)JsonNode.Parse(text))["custom"])["keep"]).Value);

            session.MarkSaved(text);
            Assert.False(session.AnyDirty());
        }

        [Fact]
        public void ProfileWithoutAFileIsWrittenWhole()
        {
            var session = new ProfileSession("Default", null, Formatter);
            session.Set(Formatter.Find("text.rightMargin"), 100);
            var back = JsonBinder.Read<FormatProfile>(session.BuildSaveText());
            Assert.Equal(100, back.Text.RightMargin);
            Assert.Equal("Default", back.Name);
        }

        [Fact]
        public void NewSettingsFileHoldsOnlyWhatChanged()
        {
            var session = new SettingsSession(null, Settings);
            session.Set(Settings.Find("completion.triggerDelayMs"), 250);
            var root = (JsonObject)JsonNode.Parse(session.BuildSaveText());
            Assert.Equal(1, root.Count);
            Assert.Equal(250, (int)((JsonNumber)((JsonObject)root["completion"])["triggerDelayMs"]).Value);
        }

        [Fact]
        public void TableRowsKeepKeysQuillDoesNotKnow()
        {
            const string file =
                "{\n" +
                "  // rules\n" +
                "  \"environmentRules\": [\n" +
                "    { \"server\": \"nursery-sql-01\", \"database\": \"*\", \"environment\": \"Production\", \"note\": \"keep me\" }\n" +
                "  ],\n" +
                "  \"later\": 1\n" +
                "}\n";
            var session = new SettingsSession(file, Settings);
            var def = Settings.Find("environmentRules");
            var rules = (List<EnvironmentRule>)session.Get(def);
            rules.Add(new EnvironmentRule { Server = "nursery-dev*", Environment = "Development" });
            rules.Reverse();
            session.Touch(def);
            Assert.True(session.IsDirty(def));

            string text = session.BuildSaveText();
            Assert.Contains("// rules", text);
            Assert.Contains("\"later\": 1", text);
            var array = (JsonArray)((JsonObject)JsonNode.Parse(text))["environmentRules"];
            Assert.Equal(2, array.Items.Count);
            Assert.Null(((JsonObject)array.Items[0])["note"]);
            Assert.Equal("keep me", ((JsonString)((JsonObject)array.Items[1])["note"]).Value);
            Assert.Equal("nursery-dev*", JsonBinder.Read<QuillSettings>(text).EnvironmentRules[0].Server);
        }

        [Fact]
        public void SaveMergesIntoTheFileAsItIsNow()
        {
            var session = new SettingsSession("{\n  \"history\": { \"retentionDays\": 30 }\n}\n", Settings);
            session.Set(Settings.Find("history.enabled"), false);
            // Someone else changed the file meanwhile.
            string disk = "{\n  \"history\": { \"retentionDays\": 90 },\n  \"caption\": { \"adjustTabWidth\": true }\n}\n";
            var back = JsonBinder.Read<QuillSettings>(session.BuildSaveText(disk));
            Assert.False(back.History.Enabled);
            Assert.Equal(90, back.History.RetentionDays);
            Assert.True(back.Caption.AdjustTabWidth);
        }

        [Fact]
        public void UseThisProfileWritesOnlyTheActiveProfile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "quill-settings-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "settings.json"), "{\n  // mine\n  \"history\": { \"retentionDays\": 30 }\n}\n");
                var files = new ProfileFiles(new SettingsStore(dir));
                string text = files.SetActive("Garden");
                Assert.Equal(text, File.ReadAllText(Path.Combine(dir, "settings.json")));
                Assert.Contains("// mine", text);
                var back = JsonBinder.Read<QuillSettings>(text);
                Assert.Equal("Garden", back.Formatting.ActiveProfile);
                Assert.Equal(30, back.History.RetentionDays);
                Assert.Equal("Garden", files.ActiveName());
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void SnippetSaveKeepsCommentsAndUnknownKeys()
        {
            const string file =
                "// my snippets\n" +
                "{\n" +
                "  \"version\": 2,\n" +
                "  \"snippets\": [\n" +
                "    { \"shortcut\": \"pl\", \"description\": \"Plants\", \"body\": \"select * from dbo.Plant\", \"author\": \"me\" },\n" +
                "    { \"description\": \"no shortcut, skipped by Quill\", \"body\": \"x\" },\n" +
                "    { \"shortcut\": \"sh\", \"description\": \"Shipments\", \"body\": \"select * from dbo.Shipment\" }\n" +
                "  ]\n" +
                "}\n";
            var session = new SnippetSession(file);
            Assert.Equal(2, session.Snippets.Count);
            session.Snippets[1].Body = "select *\nfrom dbo.Shipment\nwhere ShippedOn > $since$";
            session.Touch(session.Snippets[1]);
            Assert.True(session.IsDirty);

            string text = session.BuildSaveText();
            Assert.StartsWith("// my snippets\n{\n  \"version\": 2,", text);
            var parsed = SnippetFile.Parse(text);
            Assert.Equal(new[] { "pl", "sh" }, parsed.Select(s => s.Shortcut));
            Assert.Equal("select *\nfrom dbo.Shipment\nwhere ShippedOn > $since$", parsed[1].Body);
            var items = (JsonArray)((JsonObject)JsonNode.Parse(text))["snippets"];
            Assert.Equal("me", ((JsonString)((JsonObject)items.Items[0])["author"]).Value);
            Assert.IsType<JsonArray>(((JsonObject)items.Items[1])["body"]);
        }

        [Fact]
        public void BuiltInSnippetsAreWrittenWholeWhenThereIsNoFile()
        {
            var session = new SnippetSession(null);
            Assert.False(session.HasFile);
            session.Add(0, new Snippet("gh", "Greenhouses", "select * from dbo.Greenhouse"));
            var parsed = SnippetFile.Parse(session.BuildSaveText());
            Assert.Equal("gh", parsed[0].Shortcut);
            Assert.Equal(SnippetLibrary.CreateDefaults().Count + 1, parsed.Count);
        }

        // ---------------------------------------------------------------- preview

        [Fact]
        public void LineDiffMarksChangedAndAddedLines()
        {
            Assert.Equal(new[] { 1 }, LineDiff.ChangedLines("a\nb\nc", "a\nB\nc").OrderBy(i => i));
            // One line split in two: both new lines, not the unchanged line after them.
            Assert.Equal(new[] { 1, 2 }, LineDiff.ChangedLines("x\ny on z\nw", "x\ny\non z\nw").OrderBy(i => i));
            // A removed line marks the line after the gap.
            Assert.Equal(new[] { 1 }, LineDiff.ChangedLines("a\nb\nc", "a\nc").OrderBy(i => i));
            Assert.Empty(LineDiff.ChangedLines("same\ntext", "same\ntext"));
        }

        [Fact]
        public void EverySampleFormats()
        {
            foreach (var s in Samples.All)
            {
                var r = Preview.Format(TestProfiles.LowerCaseLeadingCommas(), new QuillSettings(), s.Sql);
                Assert.True(r.Success, s.Id + ": " + r.Message);
            }
        }

        [Fact]
        public void TheSelectedOptionsLinesAreFound()
        {
            var def = Formatter.Find("select.from.joins.breakBeforeOn");
            var sample = Preview.SampleFor(def, TestProfiles.LowerCaseLeadingCommas(), new QuillSettings());
            var formatted = Preview.Format(TestProfiles.LowerCaseLeadingCommas(), new QuillSettings(), sample.Sql).Text;
            Assert.NotEmpty(Preview.AffectedLines(def, TestProfiles.LowerCaseLeadingCommas(), new QuillSettings(), sample.Sql, formatted));
        }
    }
}
