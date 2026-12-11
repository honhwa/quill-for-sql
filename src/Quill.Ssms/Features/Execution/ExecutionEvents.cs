using System;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>
    /// Query execution as seen by Quill: raised by the execution monitor (ExecutionFeature), consumed by
    /// notifications and execution history. Handlers are called on the UI thread and must not block.
    /// </summary>
    internal static class ExecutionEvents
    {
        /// <summary>A script is about to run (after any execution warning was accepted).</summary>
        public static event Action<ExecutionRecord> Started;

        /// <summary>A script finished, failed or was cancelled. Same record instance as <see cref="Started"/>.</summary>
        public static event Action<ExecutionRecord> Completed;

        internal static void RaiseStarted(ExecutionRecord record) => Raise(Started, record, "Started");

        internal static void RaiseCompleted(ExecutionRecord record) => Raise(Completed, record, "Completed");

        private static void Raise(Action<ExecutionRecord> handlers, ExecutionRecord record, string what)
        {
            if (handlers == null || record == null) return;
            foreach (Action<ExecutionRecord> h in handlers.GetInvocationList())
            {
                try
                {
                    h(record);
                }
                catch (Exception ex)
                {
                    Log.Error($"ExecutionEvents.{what} handler {h.Method.DeclaringType?.Name}.{h.Method.Name}", ex);
                }
            }
        }
    }

    public enum ExecutionOutcome { Running, Succeeded, Failed, Cancelled, Unknown }

    /// <summary>One execution of a query window's script (or its selection).</summary>
    internal sealed class ExecutionRecord
    {
        public Guid Id { get; } = Guid.NewGuid();
        /// <summary>The SQL that ran: the selection if there was one, else the whole document.</summary>
        public string Text { get; set; } = "";
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public string User { get; set; } = "";
        /// <summary>Document name or window caption, for display.</summary>
        public string Document { get; set; } = "";
        /// <summary>Environment name from Quill's rules (Production, Sandbox, ...), or empty.</summary>
        public string Environment { get; set; } = "";
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        /// <summary>Set when the execution ends; null while running or when the end was not seen.</summary>
        public TimeSpan? Duration { get; set; }
        public ExecutionOutcome Outcome { get; set; } = ExecutionOutcome.Running;
        /// <summary>First error message, when known.</summary>
        public string Error { get; set; }
    }
}
