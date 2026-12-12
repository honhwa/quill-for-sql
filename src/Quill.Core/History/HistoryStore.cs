using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Quill.Core.Settings;

namespace Quill.Core.History
{
    /// <summary>
    /// Execution history on disk: one JSON-lines file per UTC month (<c>2026-12.jsonl</c>) in the history folder
    /// (see <see cref="HistoryCodec"/> for the line format).
    ///
    /// Files are append-only. A delete overwrites the entry's line with spaces (so the SQL is really gone and no
    /// offset moves) and appends a tombstone so other processes drop the entry from their caches. Retention deletes
    /// whole months that are past it and blanks the expired lines of the month on the edge.
    ///
    /// The store keeps an in-memory index of every entry without its SQL (metadata and a one-line preview) and
    /// refreshes it incrementally: only bytes appended since the last read are parsed. Text search reads the
    /// candidate lines from disk and checks the raw JSON first, so only real hits are parsed.
    ///
    /// Thread-safe. Several processes may share a folder (each SSMS instance, the CLI import): writers serialize
    /// on a lock file, readers need no lock. Unreadable or partial lines are skipped.
    /// </summary>
    public sealed class HistoryStore
    {
        public const string DefaultFolderName = "history";
        public const string FileExtension = ".jsonl";

        private static readonly Regex MonthFilePattern = new Regex(@"^(\d{4})-(\d{2})\.jsonl$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

        private readonly object _gate = new object();      // the in-memory index
        private readonly object _writeGate = new object(); // writers in this process (before the cross-process lock)
        private readonly Dictionary<string, FileIndex> _files = new Dictionary<string, FileIndex>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HistoryEntry> _byId = new Dictionary<string, HistoryEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _strings = new Dictionary<string, string>(StringComparer.Ordinal);

        public HistoryStore(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("History folder is required", nameof(folder));
            Folder = Path.GetFullPath(folder);
        }

        public string Folder { get; }

        /// <summary>Scripts longer than this many KB (1024 characters) are stored cut, flagged as truncated. 0 = no limit.</summary>
        public int MaxScriptSizeKb { get; set; } = 2048;

        /// <summary>Queries hide entries older than this many days (cleanup removes them from disk). 0 = no limit.</summary>
        public int RetentionDays { get; set; }

        /// <summary>Lines that could not be read so far (corrupt or from a newer, incompatible format).</summary>
        public int SkippedLines { get; private set; }

        /// <summary>The current time; replaceable for tests.</summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// The history folder for a settings value: empty means &lt;settings dir&gt;/history; environment variables are
        /// expanded and a relative path is taken from the settings directory.
        /// </summary>
        public static string ResolveFolder(string configured, string settingsDirectory)
        {
            var root = string.IsNullOrWhiteSpace(settingsDirectory) ? SettingsStore.DefaultDirectory : settingsDirectory;
            if (string.IsNullOrWhiteSpace(configured)) return Path.Combine(root, DefaultFolderName);
            var expanded = System.Environment.ExpandEnvironmentVariables(configured.Trim());
            return Path.IsPathRooted(expanded) ? expanded : Path.Combine(root, expanded);
        }

        /// <summary>A store for the history settings (folder, size limit and retention).</summary>
        public static HistoryStore FromSettings(HistorySettings settings, string settingsDirectory)
        {
            settings = settings ?? new HistorySettings();
            return new HistoryStore(ResolveFolder(settings.Folder, settingsDirectory))
            {
                MaxScriptSizeKb = settings.MaxScriptSizeKb,
                RetentionDays = settings.RetentionDays,
            };
        }

        // ------------------------------------------------------------------ writing

        /// <summary>
        /// Records an execution. Fills in the id, hash and length, cuts the text at <see cref="MaxScriptSizeKb"/>,
        /// and returns the entry as stored (the argument is not modified).
        /// </summary>
        public HistoryEntry Append(HistoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            var e = Prepare(entry);
            lock (_writeGate)
            using (HistoryFileLock.Acquire(Folder, LockTimeout))
                AppendLines(MonthFile(e.TimestampUtc), new[] { HistoryCodec.ToLine(e) });
            return e;
        }

        /// <summary>
        /// Adds many entries at once (an import), skipping any whose id is already stored or that repeat a stored
        /// entry's start time (to the second) and SQL hash, so importing the same source twice adds nothing and an
        /// execution Quill recorded itself is not added again.
        /// Returns how many were added.
        /// </summary>
        public int Import(IEnumerable<HistoryEntry> entries, out int duplicates)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            duplicates = 0;
            int added = 0;
            lock (_writeGate)
            using (HistoryFileLock.Acquire(Folder, LockTimeout))
            {
                HashSet<string> ids, keys;
                lock (_gate)
                {
                    RefreshLocked();
                    ids = new HashSet<string>(_byId.Keys, StringComparer.Ordinal);
                    keys = new HashSet<string>(_byId.Values.Select(DuplicateKey), StringComparer.Ordinal);
                }
                var byFile = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var source in entries)
                {
                    if (source == null) continue;
                    var e = Prepare(source);
                    // Repeats inside the batch are kept: they are separate executions in the source.
                    if (ids.Contains(e.Id) || keys.Contains(DuplicateKey(e)))
                    {
                        duplicates++;
                        continue;
                    }
                    ids.Add(e.Id);
                    var file = MonthFile(e.TimestampUtc);
                    if (!byFile.TryGetValue(file, out var lines)) byFile[file] = lines = new List<string>();
                    lines.Add(HistoryCodec.ToLine(e));
                    added++;
                }
                foreach (var kv in byFile) AppendLines(kv.Key, kv.Value);
            }
            return added;
        }

        /// <summary>Removes an entry: its line is overwritten on disk. False when it does not exist.</summary>
        public bool Delete(string id)
        {
            if (string.IsNullOrEmpty(id) || !Directory.Exists(Folder)) return false;
            lock (_writeGate)
            using (HistoryFileLock.Acquire(Folder, LockTimeout))
            {
                HistoryEntry e;
                lock (_gate)
                {
                    RefreshLocked();
                    _byId.TryGetValue(id, out e);
                }
                if (e == null) return false;
                try
                {
                    using (var fs = new FileStream(Path.Combine(Folder, e.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var current = ReadEntryAt(fs, e.FileName, e.Offset, e.ByteLength, withText: false);
                        if (current != null && current.Id == e.Id) Blank(fs, e.Offset, e.ByteLength);
                    }
                    AppendLines(e.FileName, new[] { HistoryCodec.TombstoneLine(e.Id) });
                }
                catch (FileNotFoundException)
                {
                    // The month was removed meanwhile; the entry is gone either way.
                }
                lock (_gate) RemoveLocked(id);
                return true;
            }
        }

        /// <summary>
        /// Removes entries older than <paramref name="retentionDays"/> days: deletes whole months past the limit and
        /// blanks the expired lines of the month on the edge. Returns how many entries were removed.
        /// </summary>
        public int Cleanup(int retentionDays)
        {
            if (retentionDays <= 0 || !Directory.Exists(Folder)) return 0;
            var cutoff = Clock().AddDays(-retentionDays);
            int removed = 0;
            lock (_writeGate)
            using (HistoryFileLock.Acquire(Folder, LockTimeout))
            {
                foreach (var path in MonthFiles())
                {
                    MonthBounds(Path.GetFileName(path), out var start, out var end);
                    try
                    {
                        if (end <= cutoff)
                        {
                            removed += CountEntries(path);
                            File.Delete(path);
                        }
                        else if (start < cutoff)
                        {
                            removed += BlankOlderThan(path, cutoff);
                        }
                    }
                    catch (IOException)
                    {
                        // Try again next time.
                    }
                }
            }
            lock (_gate)
            {
                RefreshLocked();
                foreach (var e in _byId.Values.Where(x => x.TimestampUtc < cutoff).ToList()) RemoveLocked(e.Id);
            }
            return removed;
        }

        /// <summary>Deletes all stored history. Returns how many entries there were.</summary>
        public int Clear()
        {
            if (!Directory.Exists(Folder)) return 0;
            lock (_writeGate)
            using (HistoryFileLock.Acquire(Folder, LockTimeout))
            {
                int count;
                lock (_gate)
                {
                    RefreshLocked();
                    count = _byId.Count;
                }
                foreach (var path in MonthFiles()) File.Delete(path);
                lock (_gate)
                {
                    _files.Clear();
                    _byId.Clear();
                }
                return count;
            }
        }

        private HistoryEntry Prepare(HistoryEntry source)
        {
            var e = source.Clone();
            if (string.IsNullOrEmpty(e.Id)) e.Id = Guid.NewGuid().ToString("N");
            if (e.TimestampUtc.Kind == DateTimeKind.Local) e.TimestampUtc = e.TimestampUtc.ToUniversalTime();
            else if (e.TimestampUtc.Kind == DateTimeKind.Unspecified) e.TimestampUtc = DateTime.SpecifyKind(e.TimestampUtc, DateTimeKind.Utc);
            e.Server = e.Server ?? "";
            e.Database = e.Database ?? "";
            e.User = e.User ?? "";
            e.Document = e.Document ?? "";
            e.Environment = e.Environment ?? "";
            string text = e.Text ?? "";
            if (string.IsNullOrEmpty(e.TextHash)) e.TextHash = HistoryCodec.Hash(text);
            // A caller that already has only part of the script (an import) says so with Truncated + TextLength.
            if (!e.Truncated || e.TextLength < text.Length) e.TextLength = text.Length;
            long max = MaxScriptSizeKb > 0 ? MaxScriptSizeKb * 1024L : long.MaxValue;
            if (text.Length > max)
            {
                int cut = (int)max;
                if (char.IsHighSurrogate(text[cut - 1])) cut--;
                text = text.Substring(0, cut);
                e.Truncated = true;
            }
            e.Text = text;
            e.Preview = HistoryCodec.MakePreview(text);
            e.FileName = null;
            return e;
        }

        private static string DuplicateKey(HistoryEntry e) =>
            (e.TimestampUtc.Ticks / TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture) + "|" + e.TextHash;

        /// <summary>Appends lines to a month file. Call with the folder lock held.</summary>
        private void AppendLines(string fileName, IEnumerable<string> lines)
        {
            Directory.CreateDirectory(Folder);
            using (var fs = new FileStream(Path.Combine(Folder, fileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                long length = fs.Length;
                if (length > 0)
                {
                    // A writer that died mid-line left no newline: start on a fresh line so this entry stays readable.
                    fs.Seek(length - 1, SeekOrigin.Begin);
                    if (fs.ReadByte() != '\n')
                    {
                        fs.Seek(0, SeekOrigin.End);
                        fs.WriteByte((byte)'\n');
                    }
                }
                fs.Seek(0, SeekOrigin.End);
                foreach (var line in lines)
                {
                    var bytes = HistoryCodec.Utf8.GetBytes(line + "\n");
                    fs.Write(bytes, 0, bytes.Length);
                }
                fs.Flush();
            }
        }

        private static void Blank(FileStream fs, long offset, int length)
        {
            var spaces = new byte[Math.Min(length, 64 * 1024)];
            for (int i = 0; i < spaces.Length; i++) spaces[i] = (byte)' ';
            fs.Seek(offset, SeekOrigin.Begin);
            for (int left = length; left > 0; left -= spaces.Length) fs.Write(spaces, 0, Math.Min(left, spaces.Length));
            fs.Flush();
        }

        private int BlankOlderThan(string path, DateTime cutoff)
        {
            var expired = new List<KeyValuePair<long, int>>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                ScanLines(fs, 0, (offset, buffer, start, count) =>
                {
                    if (IsBlank(buffer, start, count)) return;
                    var e = HistoryCodec.Parse(HistoryCodec.Utf8.GetString(buffer, start, count), false, out _);
                    if (e != null && e.TimestampUtc < cutoff) expired.Add(new KeyValuePair<long, int>(offset, count));
                });
                foreach (var kv in expired) Blank(fs, kv.Key, kv.Value);
            }
            return expired.Count;
        }

        private static int CountEntries(string path)
        {
            int count = 0;
            using (var fs = OpenRead(path))
            {
                ScanLines(fs, 0, (offset, buffer, start, length) =>
                {
                    if (IsBlank(buffer, start, length)) return;
                    // Tombstones are short; entries carry at least a dozen fields.
                    if (length < 256 && HistoryCodec.Parse(HistoryCodec.Utf8.GetString(buffer, start, length), false, out _) == null) return;
                    count++;
                });
            }
            return count;
        }

        // ------------------------------------------------------------------ reading

        /// <summary>Entries matching the query, newest first, without their SQL text.</summary>
        public HistoryPage Query(HistoryQuery query, CancellationToken cancellation = default(CancellationToken))
        {
            query = query ?? new HistoryQuery();
            var now = Clock();
            query.Resolve(now, out var from, out var to);
            if (RetentionDays > 0)
            {
                var cutoff = now.AddDays(-RetentionDays);
                if (from == null || from < cutoff) from = cutoff;
            }
            string server = string.IsNullOrEmpty(query.Server) ? null : query.Server;
            string database = string.IsNullOrEmpty(query.Database) ? null : query.Database;

            var candidates = new List<HistoryEntry>();
            lock (_gate)
            {
                RefreshLocked();
                foreach (var fi in _files.Values)
                {
                    if (!fi.Overlaps(from, to)) continue;
                    foreach (var e in fi.Entries)
                    {
                        if (from != null && e.TimestampUtc < from.Value) continue;
                        if (to != null && e.TimestampUtc >= to.Value) continue;
                        if (server != null && !string.Equals(e.Server, server, StringComparison.OrdinalIgnoreCase)) continue;
                        if (database != null && !string.Equals(e.Database, database, StringComparison.OrdinalIgnoreCase)) continue;
                        candidates.Add(e);
                    }
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(query.Text)) candidates = FilterByText(candidates, query.Text, cancellation);
            candidates.Sort(NewestFirst);

            IEnumerable<HistoryEntry> page = candidates.Skip(Math.Max(0, query.Skip));
            if (query.Take > 0) page = page.Take(query.Take);
            return new HistoryPage(page.Select(e => e.Clone()).ToList(), candidates.Count);
        }

        /// <summary>The full SQL of an entry from a query result; null when it was deleted meanwhile.</summary>
        public string LoadText(HistoryEntry entry)
        {
            if (entry == null) return null;
            if (entry.FileName == null) return entry.Text;
            try
            {
                using (var fs = OpenRead(Path.Combine(Folder, entry.FileName)))
                {
                    var e = ReadEntryAt(fs, entry.FileName, entry.Offset, entry.ByteLength, withText: true);
                    return e != null && e.Id == entry.Id ? e.Text : null;
                }
            }
            catch (IOException)
            {
                return null;
            }
        }

        /// <summary>One entry with its SQL, or null.</summary>
        public HistoryEntry Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            HistoryEntry e;
            lock (_gate)
            {
                RefreshLocked();
                if (!_byId.TryGetValue(id, out e)) return null;
                e = e.Clone();
            }
            e.Text = LoadText(e);
            return e.Text == null ? null : e;
        }

        /// <summary>Number of stored entries (within the retention period when one is set).</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    RefreshLocked();
                    if (RetentionDays <= 0) return _byId.Count;
                    var cutoff = Clock().AddDays(-RetentionDays);
                    return _byId.Values.Count(e => e.TimestampUtc >= cutoff);
                }
            }
        }

        /// <summary>Distinct server names in the history, sorted.</summary>
        public IReadOnlyList<string> Servers()
        {
            lock (_gate)
            {
                RefreshLocked();
                return _byId.Values.Select(e => e.Server).Where(s => s.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>Distinct database names, for one server or (null) all of them, sorted.</summary>
        public IReadOnlyList<string> Databases(string server)
        {
            lock (_gate)
            {
                RefreshLocked();
                return _byId.Values
                    .Where(e => string.IsNullOrEmpty(server) || string.Equals(e.Server, server, StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Database).Where(s => s.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        private static int NewestFirst(HistoryEntry a, HistoryEntry b)
        {
            int c = b.TimestampUtc.CompareTo(a.TimestampUtc);
            if (c != 0) return c;
            c = string.Compare(b.FileName, a.FileName, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : b.Offset.CompareTo(a.Offset);
        }

        /// <summary>
        /// Keeps the entries whose SQL contains <paramref name="needle"/> (ignoring case). Reads each candidate's line
        /// once, in file order; only lines whose raw JSON contains the escaped needle are parsed.
        /// </summary>
        private List<HistoryEntry> FilterByText(List<HistoryEntry> candidates, string needle, CancellationToken cancellation)
        {
            var escaped = HistoryCodec.EscapeForSearch(needle);
            var hits = new HashSet<HistoryEntry>();
            byte[] buffer = new byte[64 * 1024];
            foreach (var group in candidates.GroupBy(e => e.FileName, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using (var fs = OpenRead(Path.Combine(Folder, group.Key)))
                    {
                        foreach (var e in group.OrderBy(x => x.Offset))
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (buffer.Length < e.ByteLength) buffer = new byte[Math.Max(e.ByteLength, buffer.Length * 2)];
                            fs.Seek(e.Offset, SeekOrigin.Begin);
                            if (ReadFully(fs, buffer, e.ByteLength) < e.ByteLength) continue;
                            var line = HistoryCodec.Utf8.GetString(buffer, 0, e.ByteLength);
                            if (line.IndexOf(escaped, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            var full = HistoryCodec.Parse(line, true, out _);
                            if (full != null && full.Text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) hits.Add(e);
                        }
                    }
                }
                catch (IOException)
                {
                    // The month was deleted or is unreadable right now: nothing in it matches.
                }
            }
            return candidates.Where(hits.Contains).ToList();
        }

        private HistoryEntry ReadEntryAt(FileStream fs, string fileName, long offset, int length, bool withText)
        {
            var buffer = new byte[length];
            fs.Seek(offset, SeekOrigin.Begin);
            if (ReadFully(fs, buffer, length) < length || IsBlank(buffer, 0, length)) return null;
            var e = HistoryCodec.Parse(HistoryCodec.Utf8.GetString(buffer, 0, length), withText, out _);
            if (e != null && string.IsNullOrEmpty(e.Id)) e.Id = SyntheticId(fileName, offset);
            return e;
        }

        // ------------------------------------------------------------------ the index

        /// <summary>Brings the index up to date with the folder. Call with <see cref="_gate"/> held.</summary>
        private void RefreshLocked()
        {
            if (!Directory.Exists(Folder))
            {
                _files.Clear();
                _byId.Clear();
                return;
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in MonthFiles())
            {
                var name = Path.GetFileName(path);
                seen.Add(name);
                long length;
                try
                {
                    length = new FileInfo(path).Length;
                }
                catch (IOException)
                {
                    continue;
                }
                _files.TryGetValue(name, out var fi);
                if (fi != null && length < fi.ParsedUpTo)
                {
                    // Shorter than what was read: the file was replaced. Start over.
                    DropLocked(fi);
                    fi = null;
                }
                if (fi == null)
                {
                    fi = new FileIndex(name);
                    _files[name] = fi;
                }
                if (length > fi.ParsedUpTo) ReadTailLocked(fi, path);
            }
            foreach (var gone in _files.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                DropLocked(_files[gone]);
            }
        }

        private void ReadTailLocked(FileIndex fi, string path)
        {
            try
            {
                using (var fs = OpenRead(path))
                {
                    fs.Seek(fi.ParsedUpTo, SeekOrigin.Begin);
                    fi.ParsedUpTo = ScanLines(fs, fi.ParsedUpTo, (offset, buffer, start, count) => IndexLine(fi, offset, buffer, start, count));
                }
            }
            catch (IOException)
            {
                // Locked or vanished: the next refresh tries again from the same offset.
            }
        }

        private void IndexLine(FileIndex fi, long offset, byte[] buffer, int start, int count)
        {
            if (IsBlank(buffer, start, count)) return;
            var e = HistoryCodec.Parse(HistoryCodec.Utf8.GetString(buffer, start, count), false, out string deleted);
            if (deleted != null)
            {
                RemoveLocked(deleted);
                return;
            }
            if (e == null)
            {
                SkippedLines++;
                return;
            }
            if (string.IsNullOrEmpty(e.Id)) e.Id = SyntheticId(fi.Name, offset);
            if (_byId.ContainsKey(e.Id)) return;
            e.Server = Intern(e.Server);
            e.Database = Intern(e.Database);
            e.User = Intern(e.User);
            e.Document = Intern(e.Document);
            e.Environment = Intern(e.Environment);
            e.FileName = fi.Name;
            e.Offset = offset;
            e.ByteLength = count;
            fi.Entries.Add(e);
            _byId[e.Id] = e;
        }

        private void RemoveLocked(string id)
        {
            if (id == null || !_byId.TryGetValue(id, out var e)) return;
            _byId.Remove(id);
            if (e.FileName != null && _files.TryGetValue(e.FileName, out var fi)) fi.Entries.Remove(e);
        }

        private void DropLocked(FileIndex fi)
        {
            foreach (var e in fi.Entries) _byId.Remove(e.Id);
            _files.Remove(fi.Name);
        }

        private string Intern(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (_strings.TryGetValue(s, out var existing)) return existing;
            _strings[s] = s;
            return s;
        }

        private static string SyntheticId(string fileName, long offset) => fileName + ":" + offset.ToString(CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ files

        private IEnumerable<string> MonthFiles()
        {
            if (!Directory.Exists(Folder)) return Enumerable.Empty<string>();
            return Directory.GetFiles(Folder, "*" + FileExtension)
                .Where(p => MonthFilePattern.IsMatch(Path.GetFileName(p)))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string MonthFile(DateTime utc) => utc.ToString("yyyy-MM", CultureInfo.InvariantCulture) + FileExtension;

        private static void MonthBounds(string fileName, out DateTime start, out DateTime end)
        {
            var m = MonthFilePattern.Match(fileName);
            int year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (year < 1 || month < 1 || month > 12)
            {
                start = DateTime.MinValue;
                end = DateTime.MaxValue;
                return;
            }
            start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
            end = start.AddMonths(1);
        }

        private static FileStream OpenRead(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);

        private static int ReadFully(Stream s, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buffer, read, count - read);
                if (n <= 0) break;
                read += n;
            }
            return read;
        }

        private static bool IsBlank(byte[] buffer, int start, int count)
        {
            for (int i = start; i < start + count; i++)
            {
                byte b = buffer[i];
                if (b != ' ' && b != '\r' && b != '\t') return false;
            }
            return true;
        }

        private delegate void LineHandler(long offset, byte[] buffer, int start, int count);

        /// <summary>
        /// Reads '\n'-terminated lines from the stream's position (which is <paramref name="offset"/> in the file).
        /// A last line without its newline is left for later (another process may still be writing it). Returns the
        /// offset just after the last complete line.
        /// </summary>
        private static long ScanLines(Stream s, long offset, LineHandler onLine)
        {
            var buffer = new byte[64 * 1024];
            byte[] carry = new byte[0];
            int carryLength = 0;
            long lineStart = offset, position = offset;
            int n;
            while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
            {
                int i = 0;
                while (i < n)
                {
                    int nl = Array.IndexOf(buffer, (byte)'\n', i, n - i);
                    int end = nl < 0 ? n : nl;
                    if (nl < 0 || carryLength > 0)
                    {
                        int needed = carryLength + (end - i);
                        if (carry.Length < needed) Array.Resize(ref carry, Math.Max(needed, carry.Length * 2));
                        Buffer.BlockCopy(buffer, i, carry, carryLength, end - i);
                        carryLength = needed;
                        if (nl < 0) break;
                        onLine(lineStart, carry, 0, carryLength);
                        carryLength = 0;
                    }
                    else
                    {
                        onLine(lineStart, buffer, i, end - i);
                    }
                    lineStart = position + nl + 1;
                    i = nl + 1;
                }
                position += n;
            }
            return lineStart;
        }

        private sealed class FileIndex
        {
            public FileIndex(string name)
            {
                Name = name;
                MonthBounds(name, out Start, out End);
            }

            public readonly string Name;
            public readonly DateTime Start, End;
            public readonly List<HistoryEntry> Entries = new List<HistoryEntry>();
            /// <summary>Offset just after the last complete line read.</summary>
            public long ParsedUpTo;

            public bool Overlaps(DateTime? from, DateTime? to) =>
                (to == null || Start < to.Value) && (from == null || End > from.Value);
        }
    }
}
