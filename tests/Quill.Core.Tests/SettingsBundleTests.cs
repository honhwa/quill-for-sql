using System;
using System.IO;
using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Json;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class SettingsBundleTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "quill-bundle-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (Exception) { }
        }

        private SettingsStore Store(string name)
        {
            var dir = Path.Combine(_root, name);
            Directory.CreateDirectory(dir);
            return new SettingsStore(dir);
        }

        private static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        /// <summary>A folder with settings, two servers, a profile and one snippet.</summary>
        private SettingsStore Source()
        {
            var store = Store("source");
            Write(store.SettingsPath, @"{
  // a comment
  ""formatting"": { ""activeProfile"": ""Compact"" },
  ""completion"": { ""fuzzyFiltering"": false },
  ""servers"": [ { ""server"": ""sql-north"", ""name"": ""North"" }, { ""server"": ""sql-south"" } ],
  ""environmentRules"": [ { ""server"": ""sql-north"", ""environment"": ""Production"" } ]
}");
            Write(store.ProfilePath("Compact"), @"{ ""name"": ""Compact"", ""text"": { ""indentSize"": 2 } }");
            store.SaveSnippets(new[] { new Snippet { Shortcut = "sf", Description = "select from", Body = "select * from $table$" } });
            return store;
        }

        private static SettingsBundle RoundTrip(SettingsBundle b) => SettingsBundle.Parse(b.ToJson());

        [Fact]
        public void Survey_ListsWhatCanBeExported()
        {
            var c = SettingsBundle.Survey(Source());
            Assert.True(c.HasSettings);
            Assert.Equal(2, c.ServerCount);
            Assert.Equal(new[] { "Compact" }, c.Profiles);
            Assert.True(c.HasSnippets);
            Assert.Equal(1, c.SnippetCount);
            Assert.Empty(c.Unreadable);
        }

        [Fact]
        public void Export_KeepsServersApart()
        {
            var b = RoundTrip(SettingsBundle.Export(Source(), settings: true, servers: false, profiles: new[] { "Compact" }, snippets: true, quillVersion: "1.2.3"));
            Assert.Null(b.Settings["servers"]);
            Assert.Null(b.Settings["environmentRules"]);
            Assert.Null(b.Servers);
            Assert.Equal("Compact", b.ActiveProfile);
            Assert.Equal(new[] { "Compact" }, b.ProfileNames);
            Assert.Equal("select * from $table$", b.Snippets.Single().Body);
            Assert.Equal("1.2.3", b.QuillVersion);
            Assert.NotNull(b.Exported);
        }

        [Fact]
        public void Parse_RefusesOtherFiles()
        {
            Assert.Throws<FormatException>(() => SettingsBundle.Parse("{ \"formatting\": {} }"));
            Assert.Throws<FormatException>(() => SettingsBundle.Parse("not json"));
            Assert.Throws<FormatException>(() => SettingsBundle.Parse("{ \"quillSettingsExport\": 99 }"));
        }

        [Fact]
        public void Import_SettingsKeepMyServers()
        {
            var b = RoundTrip(SettingsBundle.Export(Source(), true, true, new[] { "Compact" }, true, "1.2.3"));
            var target = Store("target");
            Write(target.SettingsPath, @"{ ""servers"": [ { ""server"": ""sql-east"" } ], ""completion"": { ""fuzzyFiltering"": true } }");

            var r = b.ImportInto(target, new SettingsBundle.Choice { Settings = true, Profiles = { "Compact" } });

            var s = target.LoadSettings();
            Assert.False(s.Completion.FuzzyFiltering);
            Assert.Equal("sql-east", s.Servers.Single().Server);
            Assert.Equal("Compact", s.Formatting.ActiveProfile);
            Assert.Equal(2, target.LoadProfile("Compact").Text.IndentSize);
            Assert.Equal(new[] { "Compact" }, r.ProfilesAdded);
            Assert.True(r.SettingsWritten);
            Assert.False(r.ServersWritten);
        }

        [Fact]
        public void Import_ServersOnlyLeavesTheRest()
        {
            var b = RoundTrip(SettingsBundle.Export(Source(), true, true, new string[0], false, "1.2.3"));
            var target = Store("target");
            Write(target.SettingsPath, @"{ ""servers"": [ { ""server"": ""sql-east"" } ], ""completion"": { ""fuzzyFiltering"": true } }");

            b.ImportInto(target, new SettingsBundle.Choice { Servers = true });

            var s = target.LoadSettings();
            Assert.True(s.Completion.FuzzyFiltering);
            Assert.Equal(new[] { "sql-north", "sql-south" }, s.Servers.Select(x => x.Server));
            Assert.Equal("Production", s.EnvironmentRules.Single().Environment);
        }

        [Fact]
        public void Import_MissingActiveProfileKeepsMine()
        {
            var b = RoundTrip(SettingsBundle.Export(Source(), true, false, new string[0], false, "1.2.3"));
            var target = Store("target");
            Write(target.SettingsPath, @"{ ""formatting"": { ""activeProfile"": ""Wide"" } }");
            Write(target.ProfilePath("Wide"), @"{ ""name"": ""Wide"" }");

            var r = b.ImportInto(target, new SettingsBundle.Choice { Settings = true });

            Assert.Equal("Compact", r.ActiveProfileKept);
            Assert.Equal("Wide", target.LoadSettings().Formatting.ActiveProfile);
        }

        [Fact]
        public void Import_SnippetsMergeByShortcut()
        {
            var b = RoundTrip(SettingsBundle.Export(Source(), false, false, new string[0], true, "1.2.3"));
            var target = Store("target");
            target.SaveSnippets(new[]
            {
                new Snippet { Shortcut = "SF", Body = "old body" },
                new Snippet { Shortcut = "ins", Body = "insert into $table$" },
            });
            Assert.Equal((0, 1), b.SnippetChanges(target));

            var r = b.ImportInto(target, new SettingsBundle.Choice { Snippets = true });

            var snippets = target.LoadSnippets();
            Assert.Equal(new[] { "sf", "ins" }, snippets.Select(s => s.Shortcut));
            Assert.Equal("select * from $table$", snippets[0].Body);
            Assert.Equal(1, r.SnippetsReplaced);
            Assert.Equal(0, r.SnippetsAdded);
        }

        [Fact]
        public void Backup_CopiesTheFilesAsTheyAre()
        {
            var store = Source();
            string folder = SettingsBundle.Backup(store, new DateTime(2026, 1, 5, 10, 30, 0));
            Assert.EndsWith("Before import 2026-01-05 103000", folder);
            Assert.Equal(File.ReadAllText(store.SettingsPath), File.ReadAllText(Path.Combine(folder, "settings.json")));
            Assert.True(File.Exists(Path.Combine(folder, "profiles", "Compact.json")));
            Assert.True(File.Exists(Path.Combine(folder, "snippets.json")));
        }
    }
}
