using System;
using Microsoft.VisualStudio.OLE.Interop;

namespace Quill.Ssms
{
    /// <summary>
    /// A feature's hook into a SQL editor's command chain (see <see cref="SqlCommandFilter.AddHandler"/>).
    /// Handlers run after completion has had its turn. Exceptions are caught and logged by the filter.
    /// </summary>
    internal interface IViewCommandHandler
    {
        /// <summary>
        /// Called before a command (other than TYPECHAR) runs. Return true when the handler took it; then
        /// <paramref name="hr"/> is the result. <paramref name="next"/> runs the rest of the chain, for handlers
        /// that want to act around the normal command.
        /// </summary>
        bool TryExec(Guid group, uint id, IntPtr pvaIn, Func<int> next, out int hr);

        /// <summary>Called after a typed character has been inserted.</summary>
        void AfterTypeChar(char ch);

        /// <summary>Return true after setting <c>cmd.cmdf</c> for a command this handler owns.</summary>
        bool QueryStatus(Guid group, ref OLECMD cmd);
    }
}
