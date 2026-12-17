using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Quill.Core.Search
{
    /// <summary>A search Find in Database remembers: the text and how it matched.</summary>
    public sealed class RecentSearch
    {
        public string Text { get; set; } = "";
        public bool MatchCase { get; set; }
        public bool WholeWord { get; set; }
        public bool Wildcards { get; set; }
        public DateTime WhenUtc { get; set; }

        /// <summary>"Whole word, wildcards", or "" for the defaults.</summary>
        public string OptionsText
        {
            get
            {
                var parts = new List<string>();
                if (MatchCase) parts.Add("match case");
                if (WholeWord) parts.Add("whole word");
                if (Wildcards) parts.Add("wildcards");
                if (parts.Count == 0) return "";
                string s = string.Join(", ", parts);
                return char.ToUpperInvariant(s[0]) + s.Substring(1);
            }
        }

        internal bool SameAs(RecentSearch other) =>
            other != null && string.Equals(Text, other.Text, StringComparison.Ordinal) && MatchCase == other.MatchCase && WholeWord == other.WholeWord && Wildcards == other.Wildcards;
    }

    /// <summary>
    /// The searches Find in Database remembers, newest first, in a text file (one per line: when, options, text).
    /// Searching again moves a search to the top; a search typed on from the newest one (Tot, then Total) a
    /// moment later takes its place, so a search refined as you type is remembered once.
    /// </summary>
    public sealed class SearchHistory
    {
        public const int MaxEntries = 50;

        /// <summary>How soon a longer or shorter version of the newest search counts as the same one, refined.</summary>
        public static readonly TimeSpan RefineWindow = TimeSpan.FromSeconds(90);

        private readonly List<RecentSearch> _entries = new List<RecentSearch>();

        public IReadOnlyList<RecentSearch> Entries => _entries;

        /// <summary>Remembers <paramref name="search"/> (its text trimmed, on one line). False when nothing changed.</summary>
        public bool Add(RecentSearch search)
        {
            if (search == null) return false;
            string text = OneLine(search.Text);
            if (text.Length == 0) return false;
            var entry = new RecentSearch
            {
                Text = text,
                MatchCase = search.MatchCase,
                WholeWord = search.WholeWord,
                Wildcards = search.Wildcards,
                WhenUtc = search.WhenUtc == default(DateTime) ? DateTime.UtcNow : search.WhenUtc,
            };
            if (_entries.Count > 0 && _entries[0].SameAs(entry) && entry.WhenUtc - _entries[0].WhenUtc < TimeSpan.FromMinutes(1))
                return false;
            if (_entries.Count > 0 && Refines(_entries[0], entry)) _entries.RemoveAt(0);
            _entries.RemoveAll(e => e.SameAs(entry));
            _entries.Insert(0, entry);
            if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            return true;
        }

        public bool Remove(RecentSearch search) => _entries.RemoveAll(e => e.SameAs(search)) > 0;

        public void Clear() => _entries.Clear();

        /// <summary>The newer one is the older one typed on (or back), with the same options, soon after.</summary>
        private static bool Refines(RecentSearch older, RecentSearch newer)
        {
            if (older.MatchCase != newer.MatchCase || older.WholeWord != newer.WholeWord || older.Wildcards != newer.Wildcards) return false;
            if (newer.WhenUtc - older.WhenUtc > RefineWindow || newer.WhenUtc < older.WhenUtc) return false;
            return newer.Text.StartsWith(older.Text, StringComparison.OrdinalIgnoreCase) || older.Text.StartsWith(newer.Text, StringComparison.OrdinalIgnoreCase);
        }

        private static string OneLine(string text) =>
            string.Join(" ", (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0));

        // ------------------------------------------------------------------ the file

        /// <summary>One line: 2026-12-16T09:30:00Z, a tab, the options (c, w, x or -), a tab, the text.</summary>
        public string Serialize()
        {
            var sb = new StringBuilder();
            foreach (var e in _entries)
            {
                string flags = (e.MatchCase ? "c" : "") + (e.WholeWord ? "w" : "") + (e.Wildcards ? "x" : "");
                sb.Append(e.WhenUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
                    .Append('\t').Append(flags.Length == 0 ? "-" : flags)
                    .Append('\t').Append(e.Text).Append('\n');
            }
            return sb.ToString();
        }

        public static SearchHistory Parse(string content)
        {
            var history = new SearchHistory();
            foreach (var line in (content ?? "").Split('\n'))
            {
                var parts = line.TrimEnd('\r').Split(new[] { '\t' }, 3);
                if (parts.Length < 3 || parts[2].Trim().Length == 0) continue;
                if (!DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when)) continue;
                var entry = new RecentSearch
                {
                    Text = parts[2].Trim(),
                    MatchCase = parts[1].IndexOf('c') >= 0,
                    WholeWord = parts[1].IndexOf('w') >= 0,
                    Wildcards = parts[1].IndexOf('x') >= 0,
                    WhenUtc = DateTime.SpecifyKind(when, DateTimeKind.Utc),
                };
                if (history._entries.Any(e => e.SameAs(entry))) continue;
                history._entries.Add(entry);
                if (history._entries.Count >= MaxEntries) break;
            }
            return history;
        }

        public static SearchHistory Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new SearchHistory();
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, Serialize(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        /// <summary>"just now", "5 min ago", "3 h ago", "yesterday", "Tue", "Dec 3", "Dec 3, 2025".</summary>
        public static string Ago(DateTime whenUtc, DateTime nowUtc)
        {
            var span = nowUtc - whenUtc;
            if (span < TimeSpan.FromMinutes(1)) return "just now";
            if (span < TimeSpan.FromHours(1)) return (int)span.TotalMinutes + " min ago";
            var when = whenUtc.ToLocalTime();
            var now = nowUtc.ToLocalTime();
            if (when.Date == now.Date) return (int)span.TotalHours + " h ago";
            if (when.Date == now.Date.AddDays(-1)) return "yesterday";
            if (now.Date - when.Date < TimeSpan.FromDays(7)) return when.ToString("ddd", CultureInfo.CurrentCulture);
            if (when.Year == now.Year) return when.ToString("MMM d", CultureInfo.CurrentCulture);
            return when.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
        }
    }
}
