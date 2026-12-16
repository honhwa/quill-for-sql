using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Quill.Core.Json;
using Quill.Core.Settings;

namespace Quill.Core.Tabs
{
    /// <summary>
    /// What Quill keeps of one query window: its names, connection and times. The text is a file of its own
    /// (<c>id.sql</c>) next to the record (<c>id.json</c>).
    /// </summary>
    public sealed class TabRecord : IJsonConvertible
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        /// <summary>The SSMS run (see <see cref="TabStore.OpenSession"/>) that has the window open.</summary>
        public string Session { get; set; } = "";
        /// <summary>The name the tab showed last.</summary>
        public string Name { get; set; } = "";
        /// <summary>SSMS's own name for the window (SQLQuery4.sql, or the file name).</summary>
        public string SsmsName { get; set; } = "";
        /// <summary>The file's full path when the window is a saved file, else empty.</summary>
        public string File { get; set; } = "";
        /// <summary>
        /// A name the user gave or kept (double-click on the tab); "" keeps SSMS's own name; null while the name
        /// follows the text.
        /// </summary>
        public string CustomName { get; set; }
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public string User { get; set; } = "";
        public string Environment { get; set; } = "";
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime? LastEditUtc { get; set; }
        public DateTime? LastExecUtc { get; set; }
        /// <summary>When the window closed; null while open (or when SSMS ended without closing it).</summary>
        public DateTime? ClosedUtc { get; set; }
        /// <summary>Characters of text kept (0 when the text was too big to keep).</summary>
        public int Length { get; set; }
        /// <summary>Closed because SSMS ended with the window open (found at the next start), not by the user.</summary>
        public bool Ended { get; set; }
        /// <summary>What its SQL does, | between: "ALTER SP|DELETE|SELECT" (<see cref="TabSummary.Tags"/>).</summary>
        public string Tags { get; set; } = "";
        /// <summary>The <see cref="TabNamer.Version"/> its name and tags came from (0: before tags).</summary>
        public int Described { get; set; }

        public string[] TagList => string.IsNullOrWhiteSpace(Tags) ? new string[0] : Tags.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Tags as <see cref="Tags"/> keeps them.</summary>
        public static string JoinTags(IEnumerable<string> tags) => string.Join("|", tags);

        public bool IsOpen => ClosedUtc == null;

        /// <summary>The last time the user worked in it: typed in it or ran it (opened, when neither).</summary>
        public DateTime LastWorkedUtc
        {
            get
            {
                var t = CreatedUtc;
                if (LastEditUtc > t) t = LastEditUtc.Value;
                if (LastExecUtc > t) t = LastExecUtc.Value;
                return t;
            }
        }

        public TabRecord Clone() => (TabRecord)MemberwiseClone();

        public void ReadJson(JsonNode node)
        {
            if (!(node is JsonObject o)) return;
            Id = Str(o, "id") ?? Id;
            Session = Str(o, "session") ?? "";
            Name = Str(o, "name") ?? "";
            SsmsName = Str(o, "ssmsName") ?? "";
            File = Str(o, "file") ?? "";
            CustomName = Str(o, "customName");
            Server = Str(o, "server") ?? "";
            Database = Str(o, "database") ?? "";
            User = Str(o, "user") ?? "";
            Environment = Str(o, "environment") ?? "";
            CreatedUtc = Time(o, "created") ?? CreatedUtc;
            LastEditUtc = Time(o, "lastEdit");
            LastExecUtc = Time(o, "lastExec");
            ClosedUtc = Time(o, "closed");
            Length = o["length"] is JsonNumber n ? (int)n.Value : 0;
            Ended = o["ended"] is JsonBool b && b.Value;
            Tags = Str(o, "tags") ?? "";
            Described = o["described"] is JsonNumber d ? (int)d.Value : 0;
        }

        public JsonNode WriteJson()
        {
            var o = new JsonObject();
            o["id"] = new JsonString(Id);
            o["session"] = new JsonString(Session ?? "");
            o["name"] = new JsonString(Name ?? "");
            o["ssmsName"] = new JsonString(SsmsName ?? "");
            o["file"] = new JsonString(File ?? "");
            o["customName"] = CustomName == null ? (JsonNode)JsonNull.Instance : new JsonString(CustomName);
            o["server"] = new JsonString(Server ?? "");
            o["database"] = new JsonString(Database ?? "");
            o["user"] = new JsonString(User ?? "");
            o["environment"] = new JsonString(Environment ?? "");
            o["created"] = TimeNode(CreatedUtc);
            o["lastEdit"] = TimeNode(LastEditUtc);
            o["lastExec"] = TimeNode(LastExecUtc);
            o["closed"] = TimeNode(ClosedUtc);
            o["length"] = new JsonNumber(Length);
            o["ended"] = JsonBool.Of(Ended);
            o["tags"] = new JsonString(Tags ?? "");
            o["described"] = new JsonNumber(Described);
            return o;
        }

        private static string Str(JsonObject o, string key) => o[key] is JsonString s ? s.Value : null;

        private static DateTime? Time(JsonObject o, string key) =>
            o[key] is JsonString s && DateTime.TryParse(s.Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t : (DateTime?)null;

        private static JsonNode TimeNode(DateTime? t) =>
            t == null ? (JsonNode)JsonNull.Instance : new JsonString(DateTime.SpecifyKind(t.Value, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture));
    }

    /// <summary>One SSMS run: holds its lock file open, so other runs can tell it is still going.</summary>
    public sealed class TabSession : IDisposable
    {
        private FileStream _lock;

        internal TabSession(string id, FileStream lockFile)
        {
            Id = id;
            _lock = lockFile;
        }

        public string Id { get; }

        public void Dispose()
        {
            var path = _lock?.Name;
            _lock?.Dispose();
            _lock = null;
            try
            {
                if (path != null) System.IO.File.Delete(path);
            }
            catch (Exception)
            {
                // Cleanup removes it later.
            }
        }
    }

    /// <summary>
    /// The query windows Quill keeps, one record and one text file each, in &lt;settings dir&gt;/tabs. Every SSMS run
    /// writes only its own windows' files, so runs never contend; a run's lock file (sessions/id.lock, held open
    /// while it runs) tells the others whether its open windows are still open or were left when SSMS ended.
    /// </summary>
    public sealed class TabStore
    {
        public const string DefaultFolderName = "tabs";
        private const string SessionsFolder = "sessions";
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        public TabStore(string folder)
        {
            Folder = Path.GetFullPath(folder);
        }

        public string Folder { get; }

        /// <summary>The folder for the Tabs.Folder setting: empty = &lt;settings dir&gt;/tabs; relative = under the settings dir.</summary>
        public static string ResolveFolder(string configured, string settingsDirectory)
        {
            var root = string.IsNullOrWhiteSpace(settingsDirectory) ? SettingsStore.DefaultDirectory : settingsDirectory;
            if (string.IsNullOrWhiteSpace(configured)) return Path.Combine(root, DefaultFolderName);
            var expanded = System.Environment.ExpandEnvironmentVariables(configured.Trim());
            return Path.IsPathRooted(expanded) ? expanded : Path.Combine(root, expanded);
        }

        // ---------------------------------------------------------------- records and text

        /// <summary>Writes the record, and the text when it is not null (empty text deletes the text file).</summary>
        public void Save(TabRecord record, string text = null)
        {
            Directory.CreateDirectory(Folder);
            if (text != null)
            {
                record.Length = text.Length;
                if (text.Length == 0) TryDelete(TextPath(record.Id));
                else WriteAtomic(TextPath(record.Id), text);
            }
            WriteAtomic(RecordPath(record.Id), record.WriteJson().ToJson(true) + "\n");
        }

        /// <summary>Every record that can be read (a damaged file is skipped).</summary>
        public List<TabRecord> Load()
        {
            var list = new List<TabRecord>();
            if (!Directory.Exists(Folder)) return list;
            foreach (var path in Directory.GetFiles(Folder, "*.json"))
            {
                try
                {
                    var r = new TabRecord();
                    r.ReadJson(JsonNode.Parse(System.IO.File.ReadAllText(path, Utf8)));
                    if (string.Equals(r.Id, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)) list.Add(r);
                }
                catch (Exception)
                {
                    // Half written by a crash, or edited by hand: left alone.
                }
            }
            return list;
        }

        public TabRecord LoadOne(string id)
        {
            try
            {
                var path = RecordPath(id);
                if (!System.IO.File.Exists(path)) return null;
                var r = new TabRecord();
                r.ReadJson(JsonNode.Parse(System.IO.File.ReadAllText(path, Utf8)));
                return r;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The kept text, or null when there is none.</summary>
        public string ReadText(string id)
        {
            try
            {
                var path = TextPath(id);
                return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path, Utf8) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public void Delete(string id)
        {
            TryDelete(TextPath(id));
            TryDelete(RecordPath(id));
        }

        /// <summary>
        /// Removes closed windows older than <paramref name="keepDays"/> (by when they closed; 0 keeps them),
        /// windows left open by an SSMS that ended, older than that by when they were last worked in, text files
        /// without a record, and the lock files of runs that ended. Returns how many windows went.
        /// </summary>
        public int Cleanup(int keepDays, DateTime nowUtc, string currentSession = null)
        {
            if (!Directory.Exists(Folder)) return 0;
            int removed = 0;
            var records = Load();
            var alive = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool Alive(string s)
            {
                if (string.IsNullOrEmpty(s)) return false;
                if (string.Equals(s, currentSession, StringComparison.OrdinalIgnoreCase)) return true;
                if (!alive.TryGetValue(s, out var a)) alive[s] = a = IsAlive(s);
                return a;
            }
            if (keepDays > 0)
            {
                var cutoff = nowUtc.AddDays(-keepDays);
                foreach (var r in records)
                {
                    bool old = r.ClosedUtc != null ? r.ClosedUtc < cutoff : !Alive(r.Session) && r.LastWorkedUtc < cutoff;
                    if (!old) continue;
                    Delete(r.Id);
                    removed++;
                }
            }
            var ids = new HashSet<string>(Directory.GetFiles(Folder, "*.json").Select(Path.GetFileNameWithoutExtension), StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.GetFiles(Folder, "*.sql"))
                if (!ids.Contains(Path.GetFileNameWithoutExtension(path))) TryDelete(path);
            foreach (var path in Directory.GetFiles(Folder, "*.tmp"))
                if (System.IO.File.GetLastWriteTimeUtc(path) < nowUtc.AddHours(-1)) TryDelete(path);
            var sessions = Path.Combine(Folder, SessionsFolder);
            if (Directory.Exists(sessions))
                foreach (var path in Directory.GetFiles(sessions, "*.lock"))
                {
                    var id = Path.GetFileNameWithoutExtension(path);
                    if (!Alive(id)) TryDelete(path);
                }
            return removed;
        }

        // ---------------------------------------------------------------- sessions

        /// <summary>Starts a run: its lock file stays open (and other runs see it alive) until disposed or the process ends.</summary>
        public TabSession OpenSession()
        {
            var id = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var folder = Path.Combine(Folder, SessionsFolder);
            Directory.CreateDirectory(folder);
            var stream = new FileStream(Path.Combine(folder, id + ".lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            return new TabSession(id, stream);
        }

        /// <summary>Whether the run is still going: its lock file exists and is held open.</summary>
        public bool IsAlive(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) return false;
            var path = Path.Combine(Folder, SessionsFolder, sessionId + ".lock");
            if (!System.IO.File.Exists(path)) return false;
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }

        // ---------------------------------------------------------------- files

        private string RecordPath(string id) => Path.Combine(Folder, Safe(id) + ".json");
        private string TextPath(string id) => Path.Combine(Folder, Safe(id) + ".sql");

        private static string Safe(string id)
        {
            if (string.IsNullOrEmpty(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
                throw new ArgumentException("Not a tab id: " + id);
            return id;
        }

        private static void WriteAtomic(string path, string text)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
            System.IO.File.WriteAllText(temp, text, Utf8);
            if (System.IO.File.Exists(path)) System.IO.File.Replace(temp, path, null);
            else System.IO.File.Move(temp, path);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
            catch (Exception)
            {
                // In use or gone: the next cleanup tries again.
            }
        }
    }

    /// <summary>Filtering the tab list: every word of the filter must be in the name, connection, file or text.</summary>
    public static class TabSearch
    {
        public static string[] Terms(string filter) =>
            (filter ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        public static bool Matches(string[] terms, TabRecord r, string text)
        {
            if (terms == null || terms.Length == 0) return true;
            foreach (var term in terms)
            {
                if (Has(r.Name, term) || Has(r.CustomName, term) || Has(r.SsmsName, term) || Has(r.Server, term) || Has(r.Database, term) ||
                    Has(r.Environment, term) || Has(r.File, term) || Has(text, term)) continue;
                return false;
            }
            return true;
        }

        /// <summary>The first place in the text where a term is (for the preview), or -1.</summary>
        public static int FirstMatch(string text, string[] terms)
        {
            if (string.IsNullOrEmpty(text) || terms == null) return -1;
            int best = -1;
            foreach (var term in terms)
            {
                int at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && (best < 0 || at < best)) best = at;
            }
            return best;
        }

        /// <summary>"just now", "5 min ago", "2 h ago", "yesterday 4:12 PM", "Mon 9:03 AM", "Dec 3", "Dec 3, 2025".</summary>
        public static string Ago(DateTime utc, DateTime nowUtc)
        {
            var span = nowUtc - utc;
            if (span < TimeSpan.FromMinutes(1)) return "just now";
            if (span < TimeSpan.FromHours(1)) return (int)span.TotalMinutes + " min ago";
            var local = utc.ToLocalTime();
            var today = nowUtc.ToLocalTime().Date;
            if (span < TimeSpan.FromHours(12) && local.Date == today) return (int)span.TotalHours + " h ago";
            string time = local.ToString("h:mm tt", CultureInfo.InvariantCulture);
            if (local.Date == today) return "today " + time;
            if (local.Date == today.AddDays(-1)) return "yesterday " + time;
            if (local.Date > today.AddDays(-7)) return local.ToString("ddd", CultureInfo.InvariantCulture) + " " + time;
            if (local.Year == today.Year) return local.ToString("MMM d", CultureInfo.InvariantCulture);
            return local.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        }

        private static bool Has(string field, string term) => !string.IsNullOrEmpty(field) && field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
