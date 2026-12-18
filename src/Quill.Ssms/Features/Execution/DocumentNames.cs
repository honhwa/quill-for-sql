using System;
using System.Linq;
using Quill.Ssms.Features.Chrome;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>What to call a query window in a message: the name on its tab, not the temp file behind an unsaved one.</summary>
    internal static class DocumentNames
    {
        /// <summary>
        /// The name of the query window with this SSMS editor control (null: the active one), else the file name; ""
        /// for an unsaved window without a name.
        /// </summary>
        public static string For(string file, object control = null)
        {
            try
            {
                var view = control == null ? QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView : null;
                var window = ChromeFeature.QueryWindows().FirstOrDefault(w => control != null ? ReferenceEquals(w.DocView, control) : view != null && ReferenceEquals(w.View, view));
                string name = window?.Tab?.DisplayName;
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("document-name", "Reading a query window's tab name failed: " + ex.Message);
            }
            // SSMS keeps an unsaved query in a file like ~vs1a2b.sql.
            return file == null || file.StartsWith("~vs", StringComparison.OrdinalIgnoreCase) ? "" : file;
        }
    }
}
