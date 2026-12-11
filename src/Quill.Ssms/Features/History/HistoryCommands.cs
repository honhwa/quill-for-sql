using System;

namespace Quill.Ssms.Features.History
{
    /// <summary>Quill > Execution History.</summary>
    internal static class HistoryCommands
    {
        public static void ShowHistory()
        {
            try
            {
                QuillHost.EnsureInitialized();
                HistoryWindow.ShowOrActivate();
            }
            catch (Exception ex)
            {
                Log.Error("Execution history window", ex);
                QuillHost.SetStatus("Quill: could not open the execution history - " + ex.Message);
            }
        }
    }
}
