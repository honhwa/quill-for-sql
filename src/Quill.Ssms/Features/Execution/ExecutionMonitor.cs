using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core;
using Quill.Core.Analysis;
using Quill.Core.Settings;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>
    /// Follows each execution of a SQL query window:
    /// 1. Query.Execute is about to run (<see cref="BeforeExecute"/>, from the DTE hook or the command filter): the
    ///    SQL that will run (the selection, else the whole document) is checked with QuillEngine.CheckExecution for
    ///    the window's server/database; warnings are shown in <see cref="ExecutionWarningDialog"/> and Cancel stops
    ///    the command. Otherwise the execution is remembered as pending.
    /// 2. SSMS starts it (ScriptExecutionStarted): <see cref="ExecutionEvents.Started"/>. Starts with nothing pending
    ///    (Parse, Display Estimated Plan, or an execution Quill did not see) are ignored.
    /// 3. SSMS finishes it (ScriptExecutionCompleted): <see cref="ExecutionEvents.Completed"/> with duration, outcome
    ///    and the first error from the Messages pane, then the long-query and open-transaction notifications.
    /// Fallbacks when SSMS's events cannot be hooked: Started is raised right after the command, and the end is
    /// polled through IsExecuting (or, when that is unreadable too, Completed is raised at once with an unknown
    /// outcome so consumers still get the record).
    /// Everything runs on the UI thread and fails soft: an error is logged and the query runs as if Quill was not there.
    /// </summary>
    internal static class ExecutionMonitor
    {
        private const int Success = 1, Failure = 2, Cancel = 4, Timeout = 8, Halted = 16;

        /// <summary>How long after the command a pending execution may still start (SSMS starts it within the command).</summary>
        private static readonly TimeSpan PendingGrace = TimeSpan.FromSeconds(3);

        /// <summary>Upper bound for a pending execution whose command never reported back (another add-in cancelled it).</summary>
        private static readonly TimeSpan MaxPending = TimeSpan.FromMinutes(10);

        private static Tracker _commandTarget;
        private static ExecutionRecord _unwatched;

        /// <summary>Called before Query.Execute runs. Returns false to cancel it.</summary>
        public static bool BeforeExecute(string via)
        {
            _commandTarget = null;
            _unwatched = null;
            try
            {
                SqlQueryWindow window = null;
                try
                {
                    window = SqlQueryWindow.Active();
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("exec-active", "Execution monitor: reading the active query window failed: " + ex);
                }
                if (window != null)
                {
                    var tracker = Tracker.For(window);
                    _commandTarget = tracker;
                    return tracker.BeforeExecute(via);
                }
                return BeforeExecuteUnwatched(via);
            }
            catch (Exception ex)
            {
                Log.Error("Execution monitor: before execute", ex);
                return true;
            }
        }

        /// <summary>Called after Query.Execute returned (the query itself runs on in the background).</summary>
        public static void AfterExecute()
        {
            var tracker = _commandTarget;
            var unwatched = _unwatched;
            _commandTarget = null;
            _unwatched = null;
            try
            {
                tracker?.AfterExecute();
                if (unwatched != null)
                {
                    // Neither the start nor the end can be seen: report it as started and finished, outcome unknown.
                    unwatched.StartedUtc = DateTime.UtcNow;
                    ExecutionEvents.RaiseStarted(unwatched);
                    unwatched.Outcome = ExecutionOutcome.Unknown;
                    ExecutionEvents.RaiseCompleted(unwatched);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Execution monitor: after execute", ex);
            }
        }

        /// <summary>
        /// The active document is not a query window Quill can read (a future SSMS whose editor control changed shape),
        /// but the active editor is one of Quill's SQL views: execution warnings still work, with the connection read
        /// the way completion reads it (ServiceCache.ScriptFactory and the window caption).
        /// </summary>
        private static bool BeforeExecuteUnwatched(string via)
        {
            var filter = QuillPackage.GetFilter(QuillPackage.GetActiveTextView());
            if (filter == null) return true; // not a SQL editor (MDX, XMLA, ...): nothing to check
            QuillHost.LogOnce("exec-unwatched", "Execution monitor: the active window is not a known SSMS query window; warnings only, no start/end tracking");
            var c = CodeCompletion.SsmsConnection.Current();
            string server = c?.Server ?? "";
            string database = "";
            try
            {
                var window = CodeCompletion.SsmsConnection.Prop(CodeCompletion.SsmsConnection.Dte(), "ActiveWindow");
                database = CodeCompletion.SsmsConnection.DatabaseFromCaption(CodeCompletion.SsmsConnection.Prop(window, "Caption") as string, server) ?? "";
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("exec-caption", "Execution monitor: reading the window caption failed: " + ex.Message);
            }
            if (database.Length == 0) database = c?.InitialDatabase ?? "";
            string document = string.IsNullOrEmpty(filter.File) ? "" : System.IO.Path.GetFileName(filter.File);

            var sql = ScriptToRun(filter.WpfView, out int lineOffset);
            _unwatched = Check(via, sql, lineOffset, server, c?.User ?? "", database, document);
            return _unwatched != null;
        }

        /// <summary>
        /// Runs the execution warning check for the SQL about to run and asks the user when it finds something.
        /// Returns the record for the execution, or null when the user cancelled it.
        /// </summary>
        private static ExecutionRecord Check(string via, string sql, int lineOffset, string server, string user, string database, string document)
        {
            var engine = QuillHost.Engine;
            var environment = engine.ResolveEnvironment(server, database);
            var record = new ExecutionRecord
            {
                Text = sql,
                Server = server,
                Database = database,
                User = user,
                Document = document,
                Environment = environment.Name == EnvironmentDefinition.NotSpecified ? "" : environment.Name,
            };

            IReadOnlyList<ExecutionWarning> warnings;
            try
            {
                warnings = engine.CheckExecution(sql, server, database);
            }
            catch (Exception ex)
            {
                Log.Error("Execution monitor: CheckExecution", ex);
                return record;
            }
            if (warnings.Count == 0) return record;

            var request = new WarningRequest
            {
                EnvironmentName = environment.Name,
                EnvironmentColor = environment.Color,
                Server = server,
                Database = database,
                Document = DocumentNames.For(document),
            };
            foreach (var w in warnings)
            {
                request.Items.Add(new WarningItem
                {
                    Kind = w.Kind.ToString().ToUpperInvariant(),
                    Line = w.Line + lineOffset,
                    Statement = ExecutionText.Excerpt(sql, w.Offset, w.Length),
                    FullStatement = ExecutionText.Excerpt(sql, w.Offset, w.Length, 2000),
                });
            }
            bool run = ExecutionWarningDialog.Confirm(request);
            Log.Write($"Execution warning ({via}): {warnings.Count} statement(s), environment '{environment.Name}': {(run ? "executed" : "cancelled")}");
            if (run) return record;
            QuillHost.SetStatus("Quill: execution cancelled");
            return null;
        }

        /// <summary>
        /// What SSMS executes: the selection when there is one, else the whole document. <paramref name="lineOffset"/>
        /// turns 1-based lines in the result into document lines.
        /// </summary>
        private static string ScriptToRun(IWpfTextView view, out int lineOffset)
        {
            lineOffset = 0;
            var snapshot = view.TextSnapshot;
            if (view.Selection.IsEmpty) return snapshot.GetText();
            var span = view.Selection.StreamSelectionSpan.SnapshotSpan;
            if (span.Snapshot != snapshot) span = span.TranslateTo(snapshot, Microsoft.VisualStudio.Text.SpanTrackingMode.EdgeInclusive);
            lineOffset = snapshot.GetLineNumberFromPosition(span.Start.Position);
            return span.GetText();
        }

        private sealed class Pending
        {
            public ExecutionRecord Record;
            public int LineOffset;
            /// <summary>Set when the command returned; until then the start may come at any time (connect dialog).</summary>
            public DateTime ExpiresUtc = DateTime.UtcNow + MaxPending;
        }

        /// <summary>Execution state of one query window.</summary>
        private sealed class Tracker
        {
            private readonly SqlQueryWindow _window;
            private readonly Dispatcher _ui;
            private Pending _pending;
            private ExecutionRecord _running;
            private int _runningLineOffset;
            private Stopwatch _clock;
            private DispatcherTimer _poll;

            private Tracker(SqlQueryWindow window)
            {
                _window = window;
                _ui = Dispatcher.CurrentDispatcher; // created in BeforeExecute, on the UI thread
            }

            public static Tracker For(SqlQueryWindow window)
            {
                if (window.Tag is Tracker known) return known;
                var tracker = new Tracker(window);
                window.Tag = tracker;
                window.OnExecution(tracker.OnStarted, tracker.OnCompleted);
                return tracker;
            }

            // ------------------------------------------------------------ before / after the command

            public bool BeforeExecute(string via)
            {
                _pending = null;
                var view = _window.TextView() ?? ActiveTextView();
                if (view == null)
                {
                    QuillHost.LogOnce("exec-noview", "Execution monitor: no editor view for the query window; execution not checked");
                    return true;
                }
                var sql = ScriptToRun(view, out int lineOffset);
                _window.ReadConnection(out string server, out string user, out string database);
                var record = Check(via, sql, lineOffset, server, user, database, _window.DocumentName);
                if (record == null) return false;
                _pending = new Pending { Record = record, LineOffset = lineOffset };
                return true;
            }

            public void AfterExecute()
            {
                if (_pending == null) return;
                if (_window.StartHooked)
                {
                    // ScriptExecutionStarted normally fired inside the command already; leave a short grace period.
                    _pending.ExpiresUtc = DateTime.UtcNow + PendingGrace;
                    return;
                }
                // No start event from SSMS: the command returning with the window busy is the start.
                if (_window.IsExecuting == false)
                {
                    _pending = null;
                    return;
                }
                Start();
            }

            // ------------------------------------------------------------ SSMS's execution events

            private void OnStarted()
            {
                if (!_ui.CheckAccess())
                {
                    _ui.BeginInvoke((Action)OnStarted);
                    return;
                }
                if (_pending == null) return;
                if (DateTime.UtcNow > _pending.ExpiresUtc)
                {
                    _pending = null;
                    return;
                }
                Start();
            }

            private void OnCompleted(int result)
            {
                var record = _running;
                if (record == null) return; // Parse, estimated plan, or an execution Quill did not start
                var elapsed = _clock?.Elapsed;
                // Finish outside SSMS's event handler (it is still updating the window); Normal priority runs before
                // any queued input, so a new execution cannot start in between.
                _ui.BeginInvoke(DispatcherPriority.Normal, (Action)(() => Finish(record, Outcome(result), result, elapsed)));
            }

            private void Start()
            {
                var pending = _pending;
                _pending = null;
                if (_running != null) Finish(_running, ExecutionOutcome.Unknown, 0, null); // the previous end was missed

                _running = pending.Record;
                _runningLineOffset = pending.LineOffset;
                _running.StartedUtc = DateTime.UtcNow;
                _running.Outcome = ExecutionOutcome.Running;
                _clock = Stopwatch.StartNew();
                ExecutionEvents.RaiseStarted(_running);

                if (_window.CompletionHooked) return;
                if (_window.IsExecuting.HasValue)
                {
                    QuillHost.LogOnce("exec-poll", "Execution monitor: no completion event; polling IsExecuting");
                    _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                    _poll.Tick += (s, e) =>
                    {
                        if (_window.IsExecuting != false) return;
                        Finish(_running, ExecutionOutcome.Unknown, 0, _clock?.Elapsed);
                    };
                    _poll.Start();
                }
                else
                {
                    QuillHost.LogOnce("exec-noend", "Execution monitor: the end of an execution cannot be seen; Completed is raised at the start");
                    Finish(_running, ExecutionOutcome.Unknown, 0, null);
                }
            }

            private void Finish(ExecutionRecord record, ExecutionOutcome outcome, int result, TimeSpan? elapsed)
            {
                if (record == null || !ReferenceEquals(record, _running)) return; // already finished
                _running = null;
                _poll?.Stop();
                _poll = null;

                record.Duration = elapsed;
                record.Outcome = outcome;
                if (outcome == ExecutionOutcome.Failed)
                {
                    try
                    {
                        record.Error = ExecutionText.FirstError(_window.MessagesText());
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Execution monitor: first error", ex);
                    }
                    if (record.Error == null && (result & Timeout) != 0) record.Error = "Query timeout expired.";
                }
                ExecutionEvents.RaiseCompleted(record);

                try
                {
                    Notify(record, _runningLineOffset);
                }
                catch (Exception ex)
                {
                    Log.Error("Execution monitor: notification", ex);
                }
            }

            private ExecutionOutcome Outcome(int result)
            {
                if ((result & Cancel) != 0) return ExecutionOutcome.Cancelled;
                if ((result & (Failure | Timeout | Halted)) != 0) return ExecutionOutcome.Failed;
                if ((result & Success) != 0) return _window.HadErrors ? ExecutionOutcome.Failed : ExecutionOutcome.Succeeded;
                return ExecutionOutcome.Unknown;
            }

            // ------------------------------------------------------------ notifications

            private void Notify(ExecutionRecord record, int lineOffset)
            {
                var engine = QuillHost.Engine;
                var settings = engine.Settings.Notifications;

                bool slow = settings.LongQueryEnabled && record.Duration.HasValue &&
                    record.Duration.Value.TotalSeconds > Math.Max(0, settings.LongQuerySeconds) &&
                    (settings.LongQueryAlways || !UserIsWatching());

                var open = OpenTransactionInfo.None;
                if (settings.OpenTransactionReminder && record.Text.Length <= engine.Settings.ExecutionWarnings.MaxScriptSizeKb * 1024L)
                    open = engine.FindOpenTransactions(record.Text);

                if (!slow && open.Count == 0) return;

                var content = new ToastContent { DurationSeconds = settings.DurationSeconds };
                if (slow)
                {
                    string duration = ExecutionText.Duration(record.Duration.Value);
                    switch (record.Outcome)
                    {
                        case ExecutionOutcome.Succeeded:
                            content.Title = "Query completed in " + duration;
                            content.Accent = Color.FromRgb(0x2E, 0x7D, 0x32);
                            break;
                        case ExecutionOutcome.Failed:
                            content.Title = "Query completed with errors in " + duration;
                            content.Accent = Color.FromRgb(0xC6, 0x28, 0x28);
                            content.Error = record.Error;
                            break;
                        case ExecutionOutcome.Cancelled:
                            content.Title = "Query cancelled after " + duration;
                            content.Accent = Color.FromRgb(0x75, 0x75, 0x75);
                            break;
                        default:
                            content.Title = "Query finished in " + duration;
                            break;
                    }
                }
                else
                {
                    content.Title = "Transaction reminder";
                    content.Accent = Color.FromRgb(0xF2, 0xA9, 0x00);
                }

                content.Lines.Add(DocumentNames.For(record.Document, _window.Control));
                content.Lines.Add(Target(record));
                if (open.Count > 0)
                {
                    string count = open.Count == 1 ? "1 open transaction" : open.Count + " open transactions";
                    content.Reminder = $"{count}: BEGIN TRAN on line {open.Line + lineOffset} has no COMMIT or ROLLBACK. Check with SELECT @@TRANCOUNT, then COMMIT or ROLLBACK.";
                    Log.Write($"Execution monitor: transaction reminder ({open.Count} open)");
                }

                var window = _window;
                var main = NativeMethods.MainWindow();
                NotificationToast.Show(content, () =>
                {
                    NativeMethods.BringToFront(NativeMethods.MainWindow());
                    window.Show();
                }, main);
            }

            /// <summary>True when SSMS is the foreground app and this query window is the active document.</summary>
            private bool UserIsWatching() =>
                NativeMethods.ThisProcessIsForeground() && ReferenceEquals(SqlQueryWindow.ActiveDocView(), _window.Control);

            private static string Target(ExecutionRecord r)
            {
                if (string.IsNullOrEmpty(r.Server)) return "";
                string target = string.IsNullOrEmpty(r.Database) ? r.Server : r.Server + "." + r.Database;
                return string.IsNullOrEmpty(r.Environment) ? target : target + "  (" + r.Environment + ")";
            }

            // ------------------------------------------------------------ helpers

            private static IWpfTextView ActiveTextView()
            {
                try
                {
                    var adapter = QuillPackage.GetActiveTextView();
                    return adapter == null ? null : QuillHost.AdaptersFactory?.GetWpfTextView(adapter);
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("exec-activeview", "Execution monitor: active text view: " + ex.Message);
                    return null;
                }
            }
        }
    }
}
