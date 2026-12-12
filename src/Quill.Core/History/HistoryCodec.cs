using System;
using System.Globalization;
using System.Text;
using Quill.Core.Json;

namespace Quill.Core.History
{
    /// <summary>
    /// The on-disk shape of the execution history: one JSON object per line (UTF-8, '\n'-terminated).
    /// An entry line has the fields below with the SQL last; a delete is recorded as a tombstone line
    /// <c>{"deleted": "&lt;id&gt;"}</c> in the same file. Unknown fields are ignored, so the format can grow.
    /// </summary>
    internal static class HistoryCodec
    {
        public const int PreviewLength = 200;
        private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

        public static string ToLine(HistoryEntry e)
        {
            var o = new JsonObject
            {
                ["id"] = new JsonString(e.Id ?? ""),
                ["time"] = new JsonString(FormatTime(e.TimestampUtc)),
                ["server"] = new JsonString(e.Server ?? ""),
                ["database"] = new JsonString(e.Database ?? ""),
                ["user"] = new JsonString(e.User ?? ""),
                ["document"] = new JsonString(e.Document ?? ""),
            };
            if (!string.IsNullOrEmpty(e.Environment)) o["environment"] = new JsonString(e.Environment);
            if (e.Duration.HasValue) o["durationMs"] = new JsonNumber(Math.Round(e.Duration.Value.TotalMilliseconds));
            o["outcome"] = new JsonString(JsonBinder.EnumName(e.Outcome));
            if (!string.IsNullOrEmpty(e.Error)) o["error"] = new JsonString(e.Error);
            o["length"] = new JsonNumber(e.TextLength);
            if (e.Truncated) o["truncated"] = JsonBool.True;
            o["hash"] = new JsonString(e.TextHash ?? "");
            o["text"] = new JsonString(e.Text ?? "");
            return o.ToJson(false);
        }

        public static string TombstoneLine(string id) => new JsonObject { ["deleted"] = new JsonString(id ?? "") }.ToJson(false);

        /// <summary>
        /// Parses one line. Returns an entry, or null for blank and unreadable lines; <paramref name="deletedId"/>
        /// is set instead for a tombstone. <paramref name="withText"/> false keeps only the preview of the SQL.
        /// </summary>
        public static HistoryEntry Parse(string line, bool withText, out string deletedId)
        {
            deletedId = null;
            if (string.IsNullOrWhiteSpace(line)) return null;
            JsonObject o;
            try
            {
                o = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
            if (o == null) return null;
            if (o["deleted"] is JsonString del)
            {
                deletedId = del.Value;
                return null;
            }
            if (!TryParseTime(Str(o, "time"), out DateTime time)) return null;
            string text = Str(o, "text");
            var e = new HistoryEntry
            {
                Id = Str(o, "id"),
                TimestampUtc = time,
                Server = Str(o, "server"),
                Database = Str(o, "database"),
                User = Str(o, "user"),
                Document = Str(o, "document"),
                Environment = Str(o, "environment"),
                Duration = o["durationMs"] is JsonNumber ms ? TimeSpan.FromMilliseconds(ms.Value) : (TimeSpan?)null,
                Outcome = ParseOutcome(Str(o, "outcome")),
                Error = o["error"] is JsonString err ? err.Value : null,
                Truncated = o["truncated"] is JsonBool t && t.Value,
                TextLength = o["length"] is JsonNumber len ? (int)len.Value : text.Length,
                TextHash = Str(o, "hash"),
                Preview = MakePreview(text),
                Text = withText ? text : null,
            };
            if (e.TextHash.Length == 0) e.TextHash = Hash(text);
            return e;
        }

        private static string Str(JsonObject o, string key) => o[key] is JsonString s ? s.Value ?? "" : "";

        private static HistoryOutcome ParseOutcome(string s)
        {
            foreach (HistoryOutcome v in Enum.GetValues(typeof(HistoryOutcome)))
                if (string.Equals(v.ToString(), s, StringComparison.OrdinalIgnoreCase)) return v;
            return HistoryOutcome.Unknown;
        }

        public static string FormatTime(DateTime utc) =>
            (utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc).ToString(TimeFormat, CultureInfo.InvariantCulture);

        public static bool TryParseTime(string s, out DateTime utc) =>
            DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);

        /// <summary>The first non-blank line, trimmed and cut at <see cref="PreviewLength"/> characters.</summary>
        public static string MakePreview(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int i = 0;
            while (i < text.Length)
            {
                int end = text.IndexOf('\n', i);
                if (end < 0) end = text.Length;
                var line = text.Substring(i, Math.Min(end - i, PreviewLength * 4)).Trim();
                if (line.Length > 0) return line.Length > PreviewLength ? line.Substring(0, PreviewLength) : line;
                i = end + 1;
            }
            return "";
        }

        /// <summary>FNV-1a 64 over the UTF-16 code units, as 16 lowercase hex digits. Not cryptographic.</summary>
        public static string Hash(string text)
        {
            const ulong offset = 14695981039346656037UL, prime = 1099511628211UL;
            ulong h = offset;
            foreach (char c in text ?? "")
            {
                h ^= (byte)c;
                h *= prime;
                h ^= (byte)(c >> 8);
                h *= prime;
            }
            return h.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The needle as it appears inside a JSON string written by <see cref="ToLine"/>. Escaping is per character
        /// and never involves letters that have case, so "line contains escaped needle (ignoring case)" is a cheap
        /// necessary condition for "text contains needle (ignoring case)".
        /// </summary>
        public static string EscapeForSearch(string needle)
        {
            var json = new JsonString(needle ?? "").ToJson(false);
            return json.Substring(1, json.Length - 2);
        }

        public static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    }
}
