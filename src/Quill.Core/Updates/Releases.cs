using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Quill.Core.Json;
using Quill.Core.Settings;

namespace Quill.Core.Updates
{
    /// <summary>A published Quill release, with its Setup asset.</summary>
    public sealed class ReleaseInfo
    {
        public string Tag { get; set; } = "";
        public Version Version { get; set; }
        public string Name { get; set; } = "";
        /// <summary>The release notes (Markdown, shown as text).</summary>
        public string Notes { get; set; } = "";

        /// <summary>
        /// What the update window shows: the notes from their first "## " heading on (tools/release.sh puts the
        /// download instructions first, then "## Changes since vX"), or all of them when there is no heading.
        /// </summary>
        public string WhatsNew
        {
            get
            {
                string notes = Notes ?? "";
                int at = notes.StartsWith("## ", StringComparison.Ordinal) ? 0 : notes.IndexOf("\n## ", StringComparison.Ordinal);
                return at < 0 ? notes : notes.Substring(at).TrimStart('\n');
            }
        }
        public string PageUrl { get; set; } = "";
        public DateTime? PublishedUtc { get; set; }
        public bool Prerelease { get; set; }
        public string SetupUrl { get; set; }
        public long SetupSize { get; set; }
        /// <summary>The SHA-256 GitHub lists for the Setup asset (lower-case hex), or null when it lists none.</summary>
        public string SetupSha256 { get; set; }

        public override string ToString() => $"{Tag} ({Version})";
    }

    /// <summary>
    /// Quill's GitHub releases: what to ask GitHub for, reading its answer, and whether one is newer than what is
    /// installed. Each release carries one asset, Quill-Setup.exe (tools/release.sh).
    /// </summary>
    public static class Releases
    {
        public const string Repository = "ianwitherow/quill-for-sql";
        public const string SetupAssetName = "Quill-Setup.exe";

        /// <summary>The newest releases, prereleases and drafts included (drafts are only listed to signed-in owners).</summary>
        public static string ApiUrl => "https://api.github.com/repos/" + Repository + "/releases?per_page=20";

        public static string PageUrl => "https://github.com/" + Repository + "/releases";

        /// <summary>Reads GitHub's answer: a list of releases, or one release. Drafts and releases without a readable version or Setup asset are left out.</summary>
        public static List<ReleaseInfo> Parse(string json)
        {
            var root = JsonNode.Parse(json);
            var items = root is JsonArray array ? array.OfType<JsonObject>() : root is JsonObject one ? new[] { one } : Enumerable.Empty<JsonObject>();
            var result = new List<ReleaseInfo>();
            foreach (var o in items)
            {
                if (Bool(o["draft"])) continue;
                string tag = Text(o["tag_name"]) ?? "";
                var version = ParseVersion(tag);
                if (version == null) continue;
                var asset = (o["assets"] as JsonArray)?.OfType<JsonObject>()
                    .FirstOrDefault(a => string.Equals(Text(a["name"]), SetupAssetName, StringComparison.OrdinalIgnoreCase));
                string url = asset == null ? null : Text(asset["browser_download_url"]);
                if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                string digest = asset == null ? null : Text(asset["digest"]);
                result.Add(new ReleaseInfo
                {
                    Tag = tag,
                    Version = version,
                    Name = Text(o["name"]) ?? tag,
                    Notes = (Text(o["body"]) ?? "").Replace("\r\n", "\n").Trim(),
                    PageUrl = Text(o["html_url"]) ?? PageUrl,
                    PublishedUtc = Date(o["published_at"]),
                    Prerelease = Bool(o["prerelease"]),
                    SetupUrl = url,
                    SetupSize = asset["size"] is JsonNumber n ? (long)n.Value : 0,
                    SetupSha256 = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7).Trim().ToLowerInvariant() : null,
                });
            }
            return result;
        }

        /// <summary>The newest release newer than <paramref name="installed"/> (prereleases only when wanted), or null.</summary>
        public static ReleaseInfo NewerThan(IEnumerable<ReleaseInfo> releases, Version installed, bool includePrereleases)
        {
            var current = Normalize(installed);
            return releases
                .Where(r => includePrereleases || !r.Prerelease)
                .Where(r => current == null || Normalize(r.Version).CompareTo(current) > 0)
                .OrderByDescending(r => Normalize(r.Version))
                .ThenBy(r => r.Prerelease) // a final release before a prerelease of the same number
                .FirstOrDefault();
        }

        /// <summary>"v0.3.0", "0.3.0", "v0.3.0-beta.1" (the part after - is left out; GitHub says whether it is a prerelease). Null when unreadable.</summary>
        public static Version ParseVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string s = tag.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            int dash = s.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) s = s.Substring(0, dash);
            if (!Version.TryParse(s.IndexOf('.') >= 0 ? s : s + ".0", out var v)) return null;
            return Normalize(v);
        }

        /// <summary>Major.minor.build, so 0.2.0 and 0.2.0.0 compare equal.</summary>
        public static Version Normalize(Version v) => v == null ? null : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        /// <summary>
        /// Whether an automatic check is due: at SSMS's start when <see cref="UpdateSettings.CheckOnStartup"/> is on,
        /// otherwise once the last check is older than the chosen frequency. Never while automatic checks are off.
        /// </summary>
        public static bool IsDue(UpdateSettings settings, DateTime? lastCheckUtc, DateTime nowUtc, bool atStartup)
        {
            settings = settings ?? new UpdateSettings();
            if (!settings.CheckAutomatically) return false;
            if (atStartup && settings.CheckOnStartup) return true;
            if (lastCheckUtc == null) return true;
            var every = settings.Frequency == UpdateFrequency.Weekly ? TimeSpan.FromDays(7) : TimeSpan.FromDays(1);
            // A clock moved back counts as due, so checks never stop.
            return nowUtc - lastCheckUtc.Value >= every || lastCheckUtc.Value > nowUtc + TimeSpan.FromMinutes(5);
        }

        private static string Text(JsonNode n) => (n as JsonString)?.Value;
        private static bool Bool(JsonNode n) => n is JsonBool b && b.Value;

        private static DateTime? Date(JsonNode n)
        {
            string s = Text(n);
            return s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : (DateTime?)null;
        }
    }

    /// <summary>
    /// What the update check remembers between runs, in %LocalAppData%\Quill\updates\state.txt: when it last
    /// checked, the version you chose to skip, and the last version it told you about (and when), so a version is
    /// announced at most once a day.
    /// </summary>
    public sealed class UpdateState
    {
        public DateTime? LastCheckUtc { get; set; }
        public string SkippedVersion { get; set; }
        public string NotifiedVersion { get; set; }
        public DateTime? NotifiedUtc { get; set; }

        /// <summary>The Quill version each SSMS last started with, by <see cref="ReleaseClient.FolderKey"/>.</summary>
        public Dictionary<string, string> Ran { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "updates", "state.txt");

        /// <summary>Tell about <paramref name="release"/> now? Not when skipped, nor when the same version was told about in the last 20 hours.</summary>
        public bool ShouldNotify(ReleaseInfo release, DateTime nowUtc)
        {
            if (release == null) return false;
            string v = release.Version.ToString();
            if (string.Equals(SkippedVersion, v, StringComparison.Ordinal)) return false;
            return !(string.Equals(NotifiedVersion, v, StringComparison.Ordinal) && NotifiedUtc != null && nowUtc - NotifiedUtc.Value < TimeSpan.FromHours(20));
        }

        public static UpdateState Read(string path = null)
        {
            var state = new UpdateState();
            try
            {
                path = path ?? DefaultPath;
                if (!File.Exists(path)) return state;
                foreach (var line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    switch (key)
                    {
                        case "lastCheck": state.LastCheckUtc = ParseTime(value); break;
                        case "skipped": state.SkippedVersion = value.Length > 0 ? value : null; break;
                        case "notified": state.NotifiedVersion = value.Length > 0 ? value : null; break;
                        case "notifiedAt": state.NotifiedUtc = ParseTime(value); break;
                        default:
                            if (key.StartsWith("ran.", StringComparison.Ordinal) && value.Length > 0) state.Ran[key.Substring(4)] = value;
                            break;
                    }
                }
            }
            catch (Exception)
            {
                // Unreadable: start over.
            }
            return state;
        }

        public void Write(string path = null)
        {
            path = path ?? DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var lines = new List<string>();
            if (LastCheckUtc != null) lines.Add("lastCheck=" + LastCheckUtc.Value.ToString("o", CultureInfo.InvariantCulture));
            if (SkippedVersion != null) lines.Add("skipped=" + SkippedVersion);
            if (NotifiedVersion != null) lines.Add("notified=" + NotifiedVersion);
            if (NotifiedUtc != null) lines.Add("notifiedAt=" + NotifiedUtc.Value.ToString("o", CultureInfo.InvariantCulture));
            foreach (var ran in Ran) lines.Add("ran." + ran.Key + "=" + ran.Value);
            File.WriteAllLines(path, lines);
        }

        private static DateTime? ParseTime(string s) =>
            DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : (DateTime?)null;
    }
}
