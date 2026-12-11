using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>
    /// Execution monitor: execution warnings before a query runs, <see cref="ExecutionEvents"/> around it, and the
    /// long-query / open-transaction notifications after it (see <see cref="ExecutionMonitor"/>).
    /// </summary>
    internal static class ExecutionFeature
    {
        /// <summary>Once, when the first SQL editor opens: watch Query.Execute through DTE.</summary>
        public static void Start()
        {
            ExecuteCommandHook.TryHook();
        }

        /// <summary>Every SQL editor: the command filter fallback, and another try at the DTE hook if it failed so far.</summary>
        public static void AttachView(IWpfTextView view, IVsTextView adapter, string file, SqlCommandFilter filter)
        {
            filter.AddHandler(new ExecuteCommandHandler());
            if (!ExecuteCommandHook.Active) ExecuteCommandHook.TryHook();
        }
    }
}
