using System;
using System.IO;
using System.Linq;
using Quill.Core.Settings;
using Quill.Settings.Model;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>The settings window's Server and Database suggestions (invented servers only).</summary>
    public class KnownServersTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "quill-known-servers-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousRoot = KnownServers.HistoryRoot;

        public KnownServersTests()
        {
            Directory.CreateDirectory(_dir);
            KnownServers.Reset();
            KnownServers.HistoryRoot = Path.Combine(_dir, "ssms");
        }

        public void Dispose()
        {
            KnownServers.HistoryRoot = _previousRoot;
            KnownServers.Reset();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private static string History(params (string Server, string Database)[] items) =>
            "<SqlStudio><SSMS><ConnectionOptions><ServerTypes><Element><Value><ServerTypeItem><Servers>"
            + string.Concat(items.Select(i =>
                "<Element><Item><ServerConnectionItem><Instance>" + i.Server + "</Instance><AuthenticationMethod>0</AuthenticationMethod>"
                + "<Connections><Element><Item><ServerConnectionSettings><Instance>" + i.Server + "</Instance><UserName>someone</UserName>"
                + "<Password>secret</Password><Database>" + i.Database + "</Database></ServerConnectionSettings></Item></Element></Connections>"
                + "</ServerConnectionItem></Item></Element>"))
            + "</Servers></ServerTypeItem></Value></Element></ServerTypes></ConnectionOptions></SSMS></SqlStudio>";

        private void WriteHistory(string version, string xml)
        {
            string folder = Path.Combine(_dir, "ssms", version);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "UserSettings.xml"), xml);
        }

        private string WriteConnections(string text)
        {
            string path = Path.Combine(_dir, "connections.txt");
            File.WriteAllText(path, text);
            return path;
        }

        [Fact]
        public void HistoryGivesOnlyServersAndDatabases()
        {
            WriteHistory("22.0", History(("greenhouse-sql", "Seedlings"), ("potting-shed", "")));
            var found = KnownServers.ReadHistory(Path.Combine(_dir, "ssms", "22.0", "UserSettings.xml"));
            Assert.Equal(new[] { ("greenhouse-sql", ""), ("greenhouse-sql", "Seedlings"), ("potting-shed", "") }, found);
            Assert.DoesNotContain(found, f => f.Server.Contains("someone") || f.Database.Contains("secret"));
        }

        [Fact]
        public void BrokenOrMissingHistoryGivesNothing()
        {
            WriteHistory("21.0", "<SqlStudio><not closed");
            Assert.Empty(KnownServers.ReadHistory(Path.Combine(_dir, "ssms", "21.0", "UserSettings.xml")));
            Assert.Empty(KnownServers.ReadHistory(Path.Combine(_dir, "nope.xml")));
        }

        [Fact]
        public void ServersComeConnectedFirstThenHistoryThenRules()
        {
            WriteHistory("19.0", History(("older-box", "")));
            WriteHistory("22.0", History(("greenhouse-sql", ""), ("nursery-prod", "")));
            KnownServers.ReadConnections(WriteConnections("nursery-prod\tPlants\nlocalhost\t\n"));

            var settings = new QuillSettings();
            var typing = new EnvironmentRule { Server = "nurs" };
            settings.EnvironmentRules.Add(new EnvironmentRule { Server = "qa-box" });
            settings.EnvironmentRules.Add(new EnvironmentRule { Server = "prod-*" });
            settings.EnvironmentRules.Add(typing);
            settings.ObjectExplorer.OpenQueryRules.Add(new OpenQueryRule { Server = "greenhouse-sql", Database = "Seedlings" });

            var servers = KnownServers.Servers(settings, typing);
            Assert.Equal(new[] { "nursery-prod", "localhost", "greenhouse-sql", "older-box", "qa-box" }, servers.Select(s => s.Value));
            Assert.Equal(new[] { KnownServers.Connected, KnownServers.Connected, KnownServers.History, KnownServers.History, KnownServers.Rules }, servers.Select(s => s.Source));
        }

        [Fact]
        public void DatabasesFollowTheRowsServer()
        {
            WriteHistory("22.0", History(("greenhouse-sql", "Seedlings")));
            KnownServers.ReadConnections(WriteConnections("nursery-prod\tPlants\n.\tLocalGarden\n"));
            var settings = new QuillSettings();
            settings.EnvironmentRules.Add(new EnvironmentRule { Server = "nursery-prod", Database = "Orders" });

            Assert.Equal(new[] { "Plants", "Orders" }, KnownServers.Databases(settings, null, "NURSERY-PROD").Select(s => s.Value));
            Assert.Equal(new[] { "LocalGarden" }, KnownServers.Databases(settings, null, "(local)").Select(s => s.Value));
            Assert.Equal(new[] { "Plants", "LocalGarden", "Seedlings", "Orders" }, KnownServers.Databases(settings, null, "nursery-*").Select(s => s.Value));
            Assert.Equal(4, KnownServers.Databases(settings, null, "").Count);
        }

        [Fact]
        public void ConnectionsFileInTempIsRemovedOnceRead()
        {
            string path = WriteConnections("nursery-prod\t\n");
            KnownServers.ReadConnections(path);
            // _dir is under the temp folder, so the host's file is removed once read.
            Assert.False(File.Exists(path));
            Assert.Equal("nursery-prod", KnownServers.Servers(new QuillSettings(), null)[0].Value);
        }

        [Theory]
        [InlineData(".", "localhost")]
        [InlineData("(local)", "localhost")]
        [InlineData("LocalHost", "localhost")]
        [InlineData(@".\SQLEXPRESS", @"localhost\sqlexpress")]
        [InlineData("tcp:localhost", "localhost")]
        [InlineData("nursery-prod", "nursery-prod")]
        public void ThisMachineHasOneName(string server, string key)
        {
            Assert.Equal(key, KnownServers.ServerKey(server));
        }
    }
}
