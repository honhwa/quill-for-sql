using System;
using System.IO;
using System.Linq;
using Quill.Core.Settings;
using Quill.Core.Updates;
using Xunit;

namespace Quill.Core.Tests
{
    public class UpdateTests
    {
        private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        private static string Release(string tag, bool prerelease = false, bool draft = false, string asset = "Quill-Setup.exe", string digest = "sha256:" + Sha) => $@"{{
            ""tag_name"": ""{tag}"", ""name"": ""Quill {tag}"", ""draft"": {(draft ? "true" : "false")}, ""prerelease"": {(prerelease ? "true" : "false")},
            ""html_url"": ""https://github.com/ianwitherow/quill-for-sql/releases/tag/{tag}"",
            ""published_at"": ""2026-12-20T18:30:00Z"",
            ""body"": ""## What's new\r\n- Updates from SSMS"",
            ""assets"": [
                {{ ""name"": ""notes.txt"", ""browser_download_url"": ""https://example.invalid/notes.txt"", ""size"": 10 }},
                {{ ""name"": ""{asset}"", ""browser_download_url"": ""https://github.com/ianwitherow/quill-for-sql/releases/download/{tag}/{asset}"", ""size"": 1234,
                   ""digest"": {(digest == null ? "null" : "\"" + digest + "\"")} }}
            ]
        }}";

        [Fact]
        public void Parse_ReadsReleasesAndTheirSetup()
        {
            var list = Releases.Parse("[" + Release("v0.3.0") + "," + Release("v0.2.0") + "]");
            Assert.Equal(2, list.Count);
            var r = list[0];
            Assert.Equal(new Version(0, 3, 0), r.Version);
            Assert.Equal("v0.3.0", r.Tag);
            Assert.Equal("Quill v0.3.0", r.Name);
            Assert.Equal("## What's new\n- Updates from SSMS", r.Notes);
            Assert.Equal(r.Notes, r.WhatsNew);
            r.Notes = "Download Quill-Setup.exe and run it.\n\n## Changes since v0.2.0\n\n- Fuzzy matching";
            Assert.Equal("## Changes since v0.2.0\n\n- Fuzzy matching", r.WhatsNew);
            r.Notes = "First release.";
            Assert.Equal("First release.", r.WhatsNew);
            Assert.Equal("https://github.com/ianwitherow/quill-for-sql/releases/download/v0.3.0/Quill-Setup.exe", r.SetupUrl);
            Assert.Equal(1234, r.SetupSize);
            Assert.Equal(Sha, r.SetupSha256);
            Assert.Equal(new DateTime(2026, 12, 20, 18, 30, 0, DateTimeKind.Utc), r.PublishedUtc);
            Assert.False(r.Prerelease);

            // One release (the /latest answer) reads too.
            Assert.Single(Releases.Parse(Release("v0.3.0")));
        }

        [Fact]
        public void Parse_LeavesOutDraftsAndReleasesWithoutSetup()
        {
            var list = Releases.Parse("[" + Release("v0.4.0", draft: true) + "," + Release("v0.3.1", asset: "Other.exe") + "," + Release("nightly") + "," + Release("v0.3.0", digest: null) + "]");
            Assert.Equal(new[] { "v0.3.0" }, list.Select(r => r.Tag).ToArray());
            Assert.Null(list[0].SetupSha256);
        }

        [Theory]
        [InlineData("v0.3.0", "0.3.0")]
        [InlineData("0.3.0", "0.3.0")]
        [InlineData("V1.2", "1.2.0")]
        [InlineData("v0.3.0-beta.1", "0.3.0")]
        [InlineData("v2", "2.0.0")]
        [InlineData("nightly", null)]
        [InlineData("", null)]
        public void ParseVersion(string tag, string expected)
        {
            Assert.Equal(expected, Releases.ParseVersion(tag)?.ToString());
        }

        [Fact]
        public void NewerThan_PicksTheNewestAndSkipsPrereleasesUnlessWanted()
        {
            var list = Releases.Parse("[" + Release("v0.4.0-beta.1", prerelease: true) + "," + Release("v0.3.0") + "," + Release("v0.2.0") + "]");
            Assert.Equal("v0.3.0", Releases.NewerThan(list, new Version(0, 2, 0, 0), includePrereleases: false).Tag);
            Assert.Equal("v0.4.0-beta.1", Releases.NewerThan(list, new Version(0, 2, 0, 0), includePrereleases: true).Tag);
            Assert.Null(Releases.NewerThan(list, new Version(0, 3, 0), includePrereleases: false));
            Assert.Null(Releases.NewerThan(list, new Version(0, 5, 0), includePrereleases: true));
        }

        [Fact]
        public void IsDue_FollowsTheSettings()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var daily = new UpdateSettings();
            Assert.True(Releases.IsDue(daily, now.AddMinutes(-5), now, atStartup: true));   // on startup, however recent
            Assert.False(Releases.IsDue(daily, now.AddHours(-23), now, atStartup: false));
            Assert.True(Releases.IsDue(daily, now.AddHours(-24), now, atStartup: false));
            Assert.True(Releases.IsDue(daily, null, now, atStartup: false));
            Assert.True(Releases.IsDue(daily, now.AddDays(2), now, atStartup: false));      // the clock went back

            var weekly = new UpdateSettings { CheckOnStartup = false, Frequency = UpdateFrequency.Weekly };
            Assert.False(Releases.IsDue(weekly, now.AddDays(-3), now, atStartup: true));
            Assert.True(Releases.IsDue(weekly, now.AddDays(-7), now, atStartup: false));

            var off = new UpdateSettings { CheckAutomatically = false };
            Assert.False(Releases.IsDue(off, null, now, atStartup: true));
        }

        [Fact]
        public void State_NotifiesOncePerDayAndNeverForASkippedVersion()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var release = Releases.Parse(Release("v0.3.0"))[0];
            var state = new UpdateState();
            Assert.True(state.ShouldNotify(release, now));
            state.NotifiedVersion = "0.3.0";
            state.NotifiedUtc = now.AddHours(-3);
            Assert.False(state.ShouldNotify(release, now));
            Assert.True(state.ShouldNotify(release, now.AddHours(18)));
            state.SkippedVersion = "0.3.0";
            Assert.False(state.ShouldNotify(release, now.AddDays(3)));
            Assert.False(state.ShouldNotify(null, now));
        }

        [Fact]
        public void State_RoundTrips()
        {
            string path = Path.Combine(Path.GetTempPath(), "quill-update-test-" + Guid.NewGuid().ToString("N"), "state.txt");
            try
            {
                var when = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
                var state = new UpdateState { LastCheckUtc = when, SkippedVersion = "0.3.0", NotifiedVersion = "0.4.0", NotifiedUtc = when.AddHours(1) };
                state.Ran[ReleaseClient.FolderKey(@"C:\SSMS 22\Common7\IDE\")] = "0.4.1";
                state.Write(path);
                var read = UpdateState.Read(path);
                Assert.Equal("0.4.1", read.Ran[ReleaseClient.FolderKey(@"c:\ssms 22\common7\ide")]);
                Assert.Equal(when, read.LastCheckUtc);
                Assert.Equal(DateTimeKind.Utc, read.LastCheckUtc.Value.Kind);
                Assert.Equal("0.3.0", read.SkippedVersion);
                Assert.Equal("0.4.0", read.NotifiedVersion);
                Assert.Equal(when.AddHours(1), read.NotifiedUtc);
                Assert.Null(UpdateState.Read(path + ".missing").LastCheckUtc);
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(path), true);
            }
        }
    }
}
