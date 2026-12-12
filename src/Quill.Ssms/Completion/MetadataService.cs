using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// Database metadata for completion, per server login and database. Loads in the background with its own
    /// pooled connections (never the query window's), refreshes every few minutes when the schema changed,
    /// and never blocks the UI thread except for an explicit ALTER definition fetch.
    /// </summary>
    internal static class MetadataService
    {
        private sealed class DbEntry
        {
            public volatile DatabaseModel Model;
            public int Loading;
            public DateTime NextCheckUtc;
            public DateTime FailedUtc;
            public string Probe;
        }

        private sealed class ServerEntry
        {
            public volatile List<string> Databases;
            public int Loading;
            public DateTime NextCheckUtc;
            public DateTime FailedUtc;
        }

        private static readonly ConcurrentDictionary<string, DbEntry> Dbs = new ConcurrentDictionary<string, DbEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, ServerEntry> Servers = new ConcurrentDictionary<string, ServerEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(60);

        /// <summary>Raised (on a worker thread) when a database finished loading.</summary>
        public static event EventHandler Loaded;

        private static CompletionSettings Settings => QuillHost.Engine.Settings.Completion;

        /// <summary>A metadata view for one query window: its connection and current database.</summary>
        public static ICompletionMetadata For(SsmsConnection connection, string database) =>
            connection == null || !connection.Supported ? null : new WindowMetadata(connection, database);

        /// <summary>Forgets everything (Quill > Refresh Suggestions); reloads on next use.</summary>
        public static void Clear()
        {
            Dbs.Clear();
            Servers.Clear();
        }

        private static bool Excluded(string database) =>
            database != null && Settings.ExcludedDatabases.Contains(database, StringComparer.OrdinalIgnoreCase);

        public static DatabaseModel GetModel(SsmsConnection c, string database)
        {
            if (string.IsNullOrEmpty(database) || Excluded(database)) return null;
            var entry = Dbs.GetOrAdd(c.Key + "|" + database, _ => new DbEntry());
            var now = DateTime.UtcNow;
            if (entry.Model == null)
            {
                if (now - entry.FailedUtc > RetryAfterFailure) Start(entry, () => Load(c, database, entry));
            }
            else if (now >= entry.NextCheckUtc)
            {
                Start(entry, () => Refresh(c, database, entry));
            }
            return entry.Model;
        }

        /// <summary>
        /// The model only if it is already loaded: never starts a load or a refresh and never blocks. Used by
        /// formatting ("Identifier case: as in database"), which must not wait for or cause database traffic.
        /// </summary>
        public static DatabaseModel PeekModel(SsmsConnection c, string database)
        {
            if (c == null || string.IsNullOrEmpty(database)) return null;
            return Dbs.TryGetValue(c.Key + "|" + database, out var entry) ? entry.Model : null;
        }

        public static List<string> GetDatabaseNames(SsmsConnection c)
        {
            var entry = Servers.GetOrAdd(c.Key, _ => new ServerEntry());
            var now = DateTime.UtcNow;
            bool due = entry.Databases == null ? now - entry.FailedUtc > RetryAfterFailure : now >= entry.NextCheckUtc;
            if (due && Interlocked.CompareExchange(ref entry.Loading, 1, 0) == 0)
            {
                Task.Run(() =>
                {
                    try
                    {
                        using (var conn = Open(c, "master"))
                            entry.Databases = MetadataLoader.LoadDatabaseNames(conn);
                        entry.NextCheckUtc = DateTime.UtcNow.AddMinutes(Math.Max(1, Settings.MetadataRefreshMinutes));
                    }
                    catch (Exception ex)
                    {
                        entry.FailedUtc = DateTime.UtcNow;
                        Log.Write($"Completion: database list for {c} failed: {ex.Message}");
                    }
                    finally
                    {
                        Interlocked.Exchange(ref entry.Loading, 0);
                    }
                });
            }
            return entry.Databases ?? new List<string>();
        }

        /// <summary>Synchronous: the user pressed Tab on "alter procedure name". Short timeout.</summary>
        public static string GetDefinition(SsmsConnection c, string database, string schema, string name)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var conn = Open(c, database))
                {
                    var text = MetadataLoader.LoadDefinition(conn, schema, name, commandTimeoutSeconds: 10);
                    Log.Write($"Completion: definition of {database}.{schema}.{name}: {(text == null ? "not found" : text.Length + " chars")} in {sw.ElapsedMilliseconds} ms");
                    return text;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Completion: definition of {database}.{schema}.{name} failed: {ex.Message}");
                QuillHost.SetStatus("Quill: could not read the definition - " + ex.Message);
                return null;
            }
        }

        private static void Start(DbEntry entry, Action work)
        {
            if (Interlocked.CompareExchange(ref entry.Loading, 1, 0) != 0) return;
            Task.Run(() =>
            {
                try
                {
                    work();
                }
                finally
                {
                    Interlocked.Exchange(ref entry.Loading, 0);
                }
            });
        }

        private static SqlConnection Open(SsmsConnection c, string database)
        {
            var conn = new SqlConnection(c.ConnectionString(database));
            try
            {
                conn.Open();
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        private static void Load(SsmsConnection c, string database, DbEntry entry)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var conn = Open(c, database))
                {
                    var probe = Settings.DetectSchemaChanges ? MetadataLoader.ProbeChanges(conn) : null;
                    var model = MetadataLoader.Load(conn, database);
                    entry.Probe = probe;
                    entry.Model = model;
                    entry.NextCheckUtc = DateTime.UtcNow.AddMinutes(Math.Max(1, Settings.MetadataRefreshMinutes));
                    Log.Write($"Completion: loaded {c.Server}/{database}: {model.Objects.Count} objects, {model.Objects.Sum(o => o.Columns.Count)} columns, {model.ForeignKeys.Count} foreign keys in {sw.ElapsedMilliseconds} ms");
                }
                Loaded?.Invoke(null, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                entry.FailedUtc = DateTime.UtcNow;
                Log.Write($"Completion: loading {c}/{database} failed after {sw.ElapsedMilliseconds} ms: {ex.Message}");
                QuillHost.SetStatus($"Quill: could not load objects of {database} - {ex.Message}");
            }
        }

        private static void Refresh(SsmsConnection c, string database, DbEntry entry)
        {
            try
            {
                if (Settings.DetectSchemaChanges && entry.Probe != null)
                {
                    using (var conn = Open(c, database))
                    {
                        var probe = MetadataLoader.ProbeChanges(conn);
                        if (probe == entry.Probe)
                        {
                            entry.NextCheckUtc = DateTime.UtcNow.AddMinutes(Math.Max(1, Settings.MetadataRefreshMinutes));
                            return;
                        }
                    }
                }
                Load(c, database, entry);
            }
            catch (Exception ex)
            {
                entry.NextCheckUtc = DateTime.UtcNow.AddMinutes(1);
                Log.Write($"Completion: refresh check of {c}/{database} failed: {ex.Message}");
            }
        }

        /// <summary>ICompletionMetadata for one window: its connection and the database it is using.</summary>
        private sealed class WindowMetadata : ICompletionMetadata
        {
            private readonly SsmsConnection _c;
            private readonly string _database;
            private DatabaseModel _current;
            private bool _currentRead;

            public WindowMetadata(SsmsConnection c, string database)
            {
                _c = c;
                _database = database;
            }

            public DatabaseModel Current
            {
                get
                {
                    if (!_currentRead)
                    {
                        _current = GetModel(_c, _database);
                        _currentRead = true;
                    }
                    return _current;
                }
            }

            public IReadOnlyList<string> DatabaseNames => GetDatabaseNames(_c);

            public DatabaseModel GetDatabase(string name) =>
                string.Equals(name, _database, StringComparison.OrdinalIgnoreCase) ? Current : GetModel(_c, name);

            public string GetDefinition(string database, string schema, string name) =>
                MetadataService.GetDefinition(_c, string.IsNullOrEmpty(database) ? _database : database, schema, name);
        }
    }
}
