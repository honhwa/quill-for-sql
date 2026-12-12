using System;
using Quill.Core;
using Quill.Core.Formatting;
using Quill.Core.Settings;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms
{
    /// <summary>
    /// Database spellings for "Identifier case: as in database": the names of the active query window's
    /// database, taken from the metadata completion has already loaded. Never connects, loads or waits; when
    /// the metadata is not there yet (or the window has no supported connection) names keep their case.
    /// </summary>
    internal static class FormatNames
    {
        /// <param name="start">Start of the text being formatted (decides the database when the script has USE).</param>
        /// <param name="end">End of the text being formatted.</param>
        public static IdentifierCatalog For(QuillEngine engine, string text, int start, int end)
        {
            if (engine?.Profile?.TextCase == null || engine.Profile.TextCase.Identifier != CaseStyle.AsDeclared) return null;
            try
            {
                var c = SsmsConnection.Current();
                if (c == null || !c.Supported) return null;
                string window = WindowDatabase(c) ?? c.InitialDatabase;
                string db = engine.DatabaseInUse(text, start) ?? window;
                // A USE inside the range switches databases part-way: one catalog cannot spell both parts.
                string dbAtEnd = engine.DatabaseInUse(text, end) ?? window;
                if (!string.Equals(db, dbAtEnd, StringComparison.OrdinalIgnoreCase)) return null;
                if (string.IsNullOrEmpty(db)) db = "master";
                var model = MetadataService.PeekModel(c, db);
                if (model == null)
                {
                    QuillHost.LogOnce("format-names:" + db, "Format: identifier case 'as in database' - names of " + db + " are not loaded yet; names keep their case");
                    return null;
                }
                return IdentifierCatalog.For(model);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("format-names-err", "Format: reading database names for identifier case failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>The database selected for the active window (its caption follows the toolbar database box).</summary>
        private static string WindowDatabase(SsmsConnection c)
        {
            try
            {
                var window = SsmsConnection.Prop(SsmsConnection.Dte(), "ActiveWindow");
                return SsmsConnection.DatabaseFromCaption(SsmsConnection.Prop(window, "Caption") as string, c.Server);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
