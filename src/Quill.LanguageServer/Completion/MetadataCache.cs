using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.LanguageServer.Completion
{
    internal enum MetadataState
    {
        /// <summary>No database to load (no connection, or an unsupported one).</summary>
        None,
        /// <summary>The database is in completion.excludedDatabases.</summary>
        Excluded,
        Loading,
        Loaded,
        /// <summary>The last load failed; it is retried a minute later.</summary>
        Failed,
    }

    /// <summary>Raised when a database load finished, successfully or not (<see cref="Database"/> null: the database list).</summary>
    internal sealed class MetadataLoadedEventArgs
    {
        public MetadataLoadedEventArgs(DocumentConnection connection, string database, bool success, bool firstLoad, string message)
        {
            Connection = connection;
            Database = database;
            Success = success;
            FirstLoad = firstLoad;
            Message = message;
        }

        public DocumentConnection Connection { get; }
        /// <summary>The database loaded, or null for the server's database list.</summary>
        public string Database { get; }
        public bool Success { get; }
        /// <summary>The database had no model before (as opposed to a refresh after a schema change).</summary>
        public bool FirstLoad { get; }
        /// <summary>Summary on success, the error on failure. Never contains a password.</summary>
        public string Message { get; }
    }

    /// <summary>
    /// Database metadata for completion, per server login and database: the language server's version of
    /// the SSMS host's MetadataService. Loads in the background on Quill's own pooled connections, refreshes
    /// every completion.metadataRefreshMinutes when the schema changed (a cheap probe decides), retries a
    /// failed load after a minute, and never blocks a completion request. Thread-safe.
    /// </summary>
    internal sealed class MetadataCache
    {
        private sealed class DbEntry
        {
            public volatile DatabaseModel Model;
            public int Loading;
            public DateTime NextCheckUtc;
            public DateTime FailedUtc = DateTime.MinValue;
            public string Probe;
            public volatile string Error;
        }

        private sealed class ServerEntry
        {
            public volatile List<string> Databases;
            public int Loading;
            public DateTime NextCheckUtc;
            public DateTime FailedUtc = DateTime.MinValue;
            public volatile string Error;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(60);

        private readonly ConcurrentDictionary<string, DbEntry> _dbs = new ConcurrentDictionary<string, DbEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ServerEntry> _servers = new ConcurrentDictionary<string, ServerEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly IMetadataSource _source;
        private readonly Func<CompletionSettings> _settings;
        private readonly Logger _log;
        private readonly Action<Action> _run;
        private readonly Func<DateTime> _utcNow;

        /// <param name="run">Runs background work (default: the thread pool). Tests pass their own to control timing.</param>
        /// <param name="utcNow">Clock (default: DateTime.UtcNow).</param>
        public MetadataCache(IMetadataSource source, Func<CompletionSettings> settings, Logger log, Action<Action> run = null, Func<DateTime> utcNow = null)
        {
            _source = source;
            _settings = settings;
            _log = log;
            _run = run ?? (work => Task.Run(work));
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Raised on a worker thread when a database finished loading (or failed to).</summary>
        public event Action<MetadataLoadedEventArgs> Loaded;

        private CompletionSettings Settings => _settings() ?? new CompletionSettings();

        private TimeSpan RefreshInterval => TimeSpan.FromMinutes(Math.Max(1, Settings.MetadataRefreshMinutes));

        public bool IsExcluded(string database) =>
            database != null && Settings.ExcludedDatabases != null && Settings.ExcludedDatabases.Contains(database, StringComparer.OrdinalIgnoreCase);

        /// <summary>Forgets everything (Quill: Refresh Suggestions); databases reload on next use.</summary>
        public void Clear()
        {
            _dbs.Clear();
            _servers.Clear();
        }

        /// <summary>
        /// The database's model, or null while it loads (the load is started here), after a failure, or when the
        /// database is excluded. A loaded model past its refresh time is returned and checked in the background.
        /// </summary>
        public DatabaseModel GetModel(DocumentConnection c, string database, out MetadataState state)
        {
            state = MetadataState.None;
            if (c == null || !c.Supported || string.IsNullOrEmpty(database)) return null;
            if (IsExcluded(database))
            {
                state = MetadataState.Excluded;
                return null;
            }
            var entry = _dbs.GetOrAdd(Key(c, database), _ => new DbEntry());
            var now = _utcNow();
            if (entry.Model == null)
            {
                if (now - entry.FailedUtc > RetryAfterFailure) Start(entry, () => Load(c, database, entry));
            }
            else if (now >= entry.NextCheckUtc)
            {
                Start(entry, () => Refresh(c, database, entry));
            }

            var model = entry.Model;
            if (model != null) state = MetadataState.Loaded;
            else if (Volatile.Read(ref entry.Loading) == 1 || entry.Error == null) state = MetadataState.Loading;
            else state = MetadataState.Failed;
            return model;
        }

        /// <summary>The last load error of a database, or null.</summary>
        public string ErrorOf(DocumentConnection c, string database) =>
            c != null && database != null && _dbs.TryGetValue(Key(c, database), out var e) ? e.Error : null;

        /// <summary>Database names on the server (empty until known; the load is started here).</summary>
        public IReadOnlyList<string> GetDatabaseNames(DocumentConnection c, out bool loading)
        {
            var entry = StartDatabaseNames(c);
            var names = entry?.Databases;
            loading = entry != null && names == null && (Volatile.Read(ref entry.Loading) == 1 || entry.Error == null);
            return names ?? (IReadOnlyList<string>)Array.Empty<string>();
        }

        /// <summary>Database names, waiting up to <paramref name="wait"/> for the first load. Null with an error when it failed.</summary>
        public List<string> WaitForDatabaseNames(DocumentConnection c, TimeSpan wait, out string error)
        {
            error = null;
            var entry = StartDatabaseNames(c);
            if (entry == null)
            {
                error = c?.UnsupportedReason ?? "no connection";
                return null;
            }
            if (entry.Databases == null) entry.Done.Wait(wait);
            if (entry.Databases != null) return entry.Databases;
            error = entry.Error ?? "timed out reading the database list";
            return null;
        }

        /// <summary>Fetches a module's definition now (ALTER expansion), waiting at most <paramref name="wait"/>.</summary>
        public string LoadDefinition(DocumentConnection c, string database, string schema, string name, TimeSpan wait, out string error)
        {
            error = null;
            if (c == null || !c.Supported)
            {
                error = c?.UnsupportedReason ?? "no connection";
                return null;
            }
            // A database that just failed to load is not tried again for every keystroke.
            if (_dbs.TryGetValue(Key(c, database), out var entry) && entry.Model == null && entry.Error != null && _utcNow() - entry.FailedUtc <= RetryAfterFailure)
            {
                error = entry.Error;
                return null;
            }

            var sw = Stopwatch.StartNew();
            var task = Task.Run(() => _source.LoadDefinition(c, database, schema, name, Math.Max(1, (int)wait.TotalSeconds)));
            try
            {
                if (!task.Wait(wait))
                {
                    error = "timed out reading the definition";
                    _log.Warn($"Completion: definition of {database}.{schema}.{name} on {c}: timed out after {sw.ElapsedMilliseconds} ms");
                    return null;
                }
                var text = task.Result;
                _log.Info($"Completion: definition of {database}.{schema}.{name}: {(text == null ? "not found" : text.Length + " chars")} in {sw.ElapsedMilliseconds} ms");
                if (text == null) error = $"no definition found for {schema}.{name} (missing or encrypted)";
                return text;
            }
            catch (AggregateException ex)
            {
                error = ex.InnerException?.Message ?? ex.Message;
                _log.Warn($"Completion: definition of {database}.{schema}.{name} on {c} failed: {error}");
                return null;
            }
        }

        // ------------------------------------------------------------------ loading

        private static string Key(DocumentConnection c, string database) => c.Key + "|" + database;

        private ServerEntry StartDatabaseNames(DocumentConnection c)
        {
            if (c == null || !c.Supported) return null;
            var entry = _servers.GetOrAdd(c.Key, _ => new ServerEntry());
            var now = _utcNow();
            bool due = entry.Databases == null ? now - entry.FailedUtc > RetryAfterFailure : now >= entry.NextCheckUtc;
            if (due && Interlocked.CompareExchange(ref entry.Loading, 1, 0) == 0)
            {
                if (entry.Databases == null) entry.Done.Reset();
                _run(() =>
                {
                    MetadataLoadedEventArgs result;
                    bool first = entry.Databases == null;
                    try
                    {
                        entry.Databases = _source.LoadDatabaseNames(c);
                        entry.Error = null;
                        entry.NextCheckUtc = _utcNow() + RefreshInterval;
                        result = new MetadataLoadedEventArgs(c, null, true, first, entry.Databases.Count + " databases");
                    }
                    catch (Exception ex)
                    {
                        entry.FailedUtc = _utcNow();
                        entry.Error = ex.Message;
                        _log.Warn($"Completion: database list of {c} failed: {ex.Message}");
                        result = new MetadataLoadedEventArgs(c, null, false, first, ex.Message);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref entry.Loading, 0);
                        entry.Done.Set();
                    }
                    Raise(result);
                });
            }
            return entry;
        }

        private void Start(DbEntry entry, Action work)
        {
            if (Interlocked.CompareExchange(ref entry.Loading, 1, 0) != 0) return;
            _run(() =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    _log.Error("Completion: metadata work failed", ex);
                }
                finally
                {
                    Interlocked.Exchange(ref entry.Loading, 0);
                }
            });
        }

        private void Load(DocumentConnection c, string database, DbEntry entry)
        {
            var sw = Stopwatch.StartNew();
            bool first = entry.Model == null;
            MetadataLoadedEventArgs result;
            try
            {
                var loaded = _source.Load(c, database, Settings.DetectSchemaChanges);
                var model = loaded.Model;
                entry.Probe = loaded.Probe;
                entry.Model = model;
                entry.Error = null;
                entry.NextCheckUtc = _utcNow() + RefreshInterval;
                string summary = $"{model.Objects.Count} objects, {model.Objects.Sum(o => o.Columns.Count)} columns, {model.ForeignKeys.Count} foreign keys";
                _log.Info($"Completion: loaded {c.Server}/{database}: {summary} in {sw.ElapsedMilliseconds} ms");
                result = new MetadataLoadedEventArgs(c, database, true, first, summary);
            }
            catch (Exception ex)
            {
                entry.Error = ex.Message;
                if (entry.Model == null) entry.FailedUtc = _utcNow();
                else entry.NextCheckUtc = _utcNow() + TimeSpan.FromMinutes(1); // keep the old model; try again later
                _log.Warn($"Completion: loading {c}/{database} failed after {sw.ElapsedMilliseconds} ms: {ex.Message}");
                result = new MetadataLoadedEventArgs(c, database, false, first, ex.Message);
            }
            Raise(result);
        }

        private void Refresh(DocumentConnection c, string database, DbEntry entry)
        {
            try
            {
                if (Settings.DetectSchemaChanges && entry.Probe != null)
                {
                    var probe = _source.Probe(c, database);
                    if (probe == entry.Probe)
                    {
                        entry.NextCheckUtc = _utcNow() + RefreshInterval;
                        return;
                    }
                    _log.Info($"Completion: {c.Server}/{database} changed, reloading");
                }
            }
            catch (Exception ex)
            {
                entry.NextCheckUtc = _utcNow() + TimeSpan.FromMinutes(1);
                _log.Warn($"Completion: refresh check of {c}/{database} failed: {ex.Message}");
                return;
            }
            Load(c, database, entry);
        }

        private void Raise(MetadataLoadedEventArgs e)
        {
            try
            {
                Loaded?.Invoke(e);
            }
            catch (Exception ex)
            {
                _log.Error("Completion: metadata listener failed", ex);
            }
        }
    }
}
