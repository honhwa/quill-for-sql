using System;

namespace Quill.Core.History
{
    public enum HistoryOutcome { Unknown, Succeeded, Failed, Cancelled }

    /// <summary>
    /// One executed script in the execution history. Entries returned by <see cref="HistoryStore.Query"/> carry
    /// everything except <see cref="Text"/> (use <see cref="HistoryStore.LoadText"/> or <see cref="HistoryStore.Get"/>),
    /// so a list of thousands of entries stays small.
    /// </summary>
    public sealed class HistoryEntry
    {
        /// <summary>Unique id; generated on append when empty.</summary>
        public string Id { get; set; } = "";
        /// <summary>When the execution started (UTC).</summary>
        public DateTime TimestampUtc { get; set; }
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public string User { get; set; } = "";
        /// <summary>Document name or window caption.</summary>
        public string Document { get; set; } = "";
        /// <summary>Environment name from Quill's rules (Production, Sandbox, ...), or empty.</summary>
        public string Environment { get; set; } = "";
        /// <summary>Null when the end of the execution was not seen.</summary>
        public TimeSpan? Duration { get; set; }
        public HistoryOutcome Outcome { get; set; }
        /// <summary>First error message, when known.</summary>
        public string Error { get; set; }
        /// <summary>The SQL. Null in query results; cut at the store's size limit when <see cref="Truncated"/>.</summary>
        public string Text { get; set; }
        /// <summary>True when only the start of the script was stored (it was over the size limit).</summary>
        public bool Truncated { get; set; }
        /// <summary>Length in characters of the script that ran (before any truncation).</summary>
        public int TextLength { get; set; }
        /// <summary>Hash of the full script (16 hex digits, FNV-1a 64), to spot repeats and duplicates.</summary>
        public string TextHash { get; set; } = "";
        /// <summary>The first non-blank line of the SQL, trimmed, at most <see cref="HistoryCodec.PreviewLength"/> characters.</summary>
        public string Preview { get; set; } = "";

        // Where the entry lives on disk (set by the store when it reads the file).
        internal string FileName;
        internal long Offset;
        internal int ByteLength;

        /// <summary>"server.database", or just the server when there is no database.</summary>
        public string Location => string.IsNullOrEmpty(Database) ? Server ?? "" : (Server ?? "") + "." + Database;

        public HistoryEntry Clone() => (HistoryEntry)MemberwiseClone();
    }
}
