using System;

namespace Quill.Ssms.Features.Compare
{
    /// <summary>Quill > Compare Schemas: opens the compare window, or brings it back with its picks.</summary>
    internal static class CompareCommands
    {
        public static void Open()
        {
            try
            {
                QuillHost.EnsureInitialized();
                CompareWindow.ShowOrActivate();
            }
            catch (Exception ex)
            {
                Log.Error("Compare Schemas window", ex);
                QuillHost.SetStatus("Quill: could not open Compare Schemas - " + ex.Message);
            }
        }
    }
}
