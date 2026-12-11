using System;
using Microsoft.VisualStudio.OLE.Interop;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>
    /// Fallback for <see cref="ExecuteCommandHook"/>: catches Query.Execute in the SQL editor's command chain when the
    /// DTE events could not be wired. It only sees the command when the editor's chain is part of its route (focus
    /// in the editor), so the DTE hook is preferred; while that hook is active this handler does nothing.
    /// </summary>
    internal sealed class ExecuteCommandHandler : IViewCommandHandler
    {
        public bool TryExec(Guid group, uint id, IntPtr pvaIn, Func<int> next, out int hr)
        {
            hr = HResult.S_OK;
            if (ExecuteCommandHook.Active || !ExecuteCommandHook.IsExecuteCommand(group, id)) return false;

            if (!ExecutionMonitor.BeforeExecute("editor command")) return true; // cancelled: swallow the command
            hr = next();
            ExecutionMonitor.AfterExecute();
            return true;
        }

        public void AfterTypeChar(char ch)
        {
        }

        public bool QueryStatus(Guid group, ref OLECMD cmd) => false;
    }
}
