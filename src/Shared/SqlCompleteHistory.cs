using System;
using System.Collections.Generic;
using System.IO;
using LiteDB;
using Quill.Core.History;

namespace Quill.Import
{
    /// <summary>
    /// Reads dbForge SQL Complete's execution history (ExecutedQueries.db, a LiteDB 5 file) into Quill history
    /// entries. The file is never opened in place: it and its LiteDB log are copied to a temporary folder (with
    /// sharing that tolerates SSMS holding them open), read there, and the copy is deleted.
    ///
    /// Layout (SQL Complete 6.x / LiteDB 5.0.11):
    /// - ExecutedQueries: _id, ExecutedOn (date), Duration (TimeSpan ticks), ExecutionStatusId (Devart's
    ///   ExecutionStatus: 0 Success, 1 Warning, 2 Error, 3 Disconnected, 4 Running, 5 Connected, 6 Cancelled,
    ///   7 Connecting), File, Server, Database, User, PreviewText (the first 200 characters), QueryLength,
    ///   Provider, ConnectionString (not imported);
    /// - FullExecutedQueriesText: QueryInfoId (the ExecutedQueries _id), FullQueryText, stored only when the
    ///   script is longer than the preview. Rows whose query was removed by retention are left behind there.
    ///
    /// Compiled into both the CLI (quill import-history) and the SSMS extension (Execution History > Import from
    /// SQL Complete); each references the LiteDB package itself.
    /// </summary>
    internal static class SqlCompleteHistory
    {
        private const int PreviewLength = 200;

        public static string DefaultPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Devart", "dbForge SQL Complete", "ExecutedQueries", "ExecutedQueries.db");

        public sealed class Stats
        {
            public int Queries;
            /// <summary>Entries with only the 200-character preview (the full text row is missing).</summary>
            public int PreviewOnly;
            public int Unreadable;
        }

        /// <summary>Reads every executed query. <paramref name="environmentOf"/> maps (server, database) to an environment name.</summary>
        public static List<HistoryEntry> Read(string path, Func<string, string, string> environmentOf, out Stats stats)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("SQL Complete history not found: " + path, path);
            stats = new Stats();
            var temp = Path.Combine(Path.GetTempPath(), "quill-import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var copy = Path.Combine(temp, "ExecutedQueries.db");
                CopyShared(path, copy);
                // LiteDB 5 keeps recent writes in "<name>-log<ext>" until a checkpoint.
                var log = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + "-log" + Path.GetExtension(path));
                if (File.Exists(log)) CopyShared(log, Path.Combine(temp, "ExecutedQueries-log.db"));

                var result = new List<HistoryEntry>();
                using (var db = new LiteDatabase(new ConnectionString { Filename = copy, Connection = ConnectionType.Direct }))
                {
                    var queries = db.GetCollection("ExecutedQueries");
                    var wanted = new HashSet<ObjectId>();
                    foreach (var d in queries.FindAll())
                        if (d["_id"].IsObjectId) wanted.Add(d["_id"].AsObjectId);

                    var texts = new Dictionary<ObjectId, string>();
                    if (db.CollectionExists("FullExecutedQueriesText"))
                    {
                        foreach (var d in db.GetCollection("FullExecutedQueriesText").FindAll())
                        {
                            var owner = d["QueryInfoId"];
                            if (owner.IsObjectId && wanted.Contains(owner.AsObjectId) && d["FullQueryText"].IsString)
                                texts[owner.AsObjectId] = d["FullQueryText"].AsString;
                        }
                    }

                    foreach (var d in queries.FindAll())
                    {
                        stats.Queries++;
                        var e = ToEntry(d, texts, environmentOf, stats);
                        if (e == null) stats.Unreadable++;
                        else result.Add(e);
                    }
                }
                return result;
            }
            finally
            {
                try
                {
                    Directory.Delete(temp, true);
                }
                catch (IOException)
                {
                }
            }
        }

        private static HistoryEntry ToEntry(BsonDocument d, Dictionary<ObjectId, string> texts, Func<string, string, string> environmentOf, Stats stats)
        {
            if (!d["_id"].IsObjectId || !d["ExecutedOn"].IsDateTime) return null;
            var id = d["_id"].AsObjectId;
            string preview = Str(d, "PreviewText");
            bool full = texts.TryGetValue(id, out string text);
            if (!full) text = preview;
            if (string.IsNullOrWhiteSpace(text)) return null;

            var executed = d["ExecutedOn"].AsDateTime;
            var e = new HistoryEntry
            {
                Id = "sqlc-" + id,
                TimestampUtc = executed.Kind == DateTimeKind.Utc ? executed : executed.ToUniversalTime(),
                Server = Str(d, "Server"),
                Database = Str(d, "Database"),
                User = Str(d, "User"),
                Document = Str(d, "File"),
                Duration = d["Duration"].IsNumber ? TimeSpan.FromTicks(d["Duration"].AsInt64) : (TimeSpan?)null,
                Outcome = d["ExecutionStatusId"].IsNumber ? MapStatus(d["ExecutionStatusId"].AsInt32) : HistoryOutcome.Unknown,
                Text = text,
            };
            e.Environment = environmentOf?.Invoke(e.Server, e.Database) ?? "";
            if (!full && preview.Length >= PreviewLength)
            {
                // Only the preview survived: say so, with the length SQL Complete recorded.
                stats.PreviewOnly++;
                e.Truncated = true;
                e.TextLength = (int)Math.Min(int.MaxValue, Math.Max(preview.Length, d["QueryLength"].IsNumber ? d["QueryLength"].AsInt64 : 0));
            }
            return e;
        }

        private static HistoryOutcome MapStatus(int devartStatus)
        {
            switch (devartStatus)
            {
                case 0: // Success
                case 1: // Warning
                    return HistoryOutcome.Succeeded;
                case 2: // Error
                case 3: // Disconnected
                    return HistoryOutcome.Failed;
                case 6: // Cancelled
                    return HistoryOutcome.Cancelled;
                default:
                    return HistoryOutcome.Unknown;
            }
        }

        private static string Str(BsonDocument d, string key) => d[key].IsString ? d[key].AsString ?? "" : "";

        private static void CopyShared(string from, string to)
        {
            using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                source.CopyTo(target);
        }
    }
}
