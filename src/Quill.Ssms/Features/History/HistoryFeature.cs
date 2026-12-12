using System;
using System.Collections.Generic;
using System.Threading;
using Quill.Core.History;
using Quill.Core.Settings;
using Quill.Ssms.Features.Execution;

namespace Quill.Ssms.Features.History
{
    /// <summary>
    /// Records every completed execution (<see cref="ExecutionEvents.Completed"/>) in the execution history while
    /// history.enabled is on. The handler only copies the record; the file write and the retention cleanup run on
    /// one background worker, in order, so the UI thread never touches the disk. Failures are logged once per kind
    /// and never reach SSMS.
    /// </summary>
    internal static class HistoryFeature
    {
        private static readonly object Gate = new object();
        private static readonly Queue<Action> Pending = new Queue<Action>();
        private static bool _draining;
        private static bool _started;
        private static HistoryStore _store;

        /// <summary>Raised on a worker thread after the history changed (an entry was added).</summary>
        public static event Action Changed;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            ExecutionEvents.Completed += OnCompleted;
            Post("cleanup", () =>
            {
                var s = Settings;
                Log.Write($"Execution history: {(s.Enabled ? "on" : "off")}, folder {Store.Folder}, keep {s.RetentionDays} days");
                if (s.RetentionDays <= 0) return;
                int removed = Store.Cleanup(s.RetentionDays);
                if (removed > 0) Log.Write($"Execution history: removed {removed} entries older than {s.RetentionDays} days");
            });
        }

        private static HistorySettings Settings => QuillHost.Engine.Settings.History ?? new HistorySettings();

        /// <summary>
        /// The store for the current settings. Rebuilt when the folder setting changes; the size limit and retention
        /// follow the settings on every use.
        /// </summary>
        public static HistoryStore Store
        {
            get
            {
                var settings = Settings;
                var folder = HistoryStore.ResolveFolder(settings.Folder, QuillHost.Store.Directory);
                lock (Gate)
                {
                    if (_store == null || !string.Equals(_store.Folder, System.IO.Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
                        _store = new HistoryStore(folder);
                    _store.MaxScriptSizeKb = settings.MaxScriptSizeKb;
                    _store.RetentionDays = settings.RetentionDays;
                    return _store;
                }
            }
        }

        public static bool Enabled => Settings.Enabled;

        private static void OnCompleted(ExecutionRecord record)
        {
            if (!Settings.Enabled || record == null || string.IsNullOrWhiteSpace(record.Text)) return;
            // Copy now: the record belongs to the execution monitor and may be reused.
            var entry = new HistoryEntry
            {
                Id = record.Id.ToString("N"),
                TimestampUtc = record.StartedUtc.Kind == DateTimeKind.Local ? record.StartedUtc.ToUniversalTime() : record.StartedUtc,
                Server = record.Server ?? "",
                Database = record.Database ?? "",
                User = record.User ?? "",
                Document = record.Document ?? "",
                Environment = record.Environment ?? "",
                Duration = record.Duration,
                Outcome = Map(record.Outcome),
                Error = record.Error,
                Text = record.Text,
            };
            Post("append", () =>
            {
                Store.Append(entry);
                RaiseChanged();
            });
        }

        internal static HistoryOutcome Map(ExecutionOutcome outcome)
        {
            switch (outcome)
            {
                case ExecutionOutcome.Succeeded: return HistoryOutcome.Succeeded;
                case ExecutionOutcome.Failed: return HistoryOutcome.Failed;
                case ExecutionOutcome.Cancelled: return HistoryOutcome.Cancelled;
                default: return HistoryOutcome.Unknown;
            }
        }

        internal static void RaiseChanged()
        {
            var handlers = Changed;
            if (handlers == null) return;
            foreach (Action h in handlers.GetInvocationList())
            {
                try
                {
                    h();
                }
                catch (Exception ex)
                {
                    Log.Error("HistoryFeature.Changed handler", ex);
                }
            }
        }

        /// <summary>Runs work on the history worker, after anything queued before it.</summary>
        internal static void Post(string what, Action work)
        {
            lock (Pending)
            {
                Pending.Enqueue(() =>
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex)
                    {
                        QuillHost.LogOnce("history-" + what + ":" + ex.GetType().Name, $"Execution history {what} failed (logged once per kind): {ex}");
                    }
                });
                if (_draining) return;
                _draining = true;
            }
            ThreadPool.QueueUserWorkItem(_ => Drain());
        }

        private static void Drain()
        {
            while (true)
            {
                Action next;
                lock (Pending)
                {
                    if (Pending.Count == 0)
                    {
                        _draining = false;
                        return;
                    }
                    next = Pending.Dequeue();
                }
                next();
            }
        }
    }
}
