using System;
using Quill.Core;
using Quill.Core.Completion;
using Microsoft.VisualStudio.Text.Editor;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// The metadata of the active query window: its connection (read from SSMS), the database it is using (a USE
    /// before the caret, else the window's current database read live from SSMS's editor, else the window caption,
    /// else the connect dialog's database, else master) and the cached
    /// model for it. Shared by completion and the commands that need the window's database (Generate CRUD).
    /// </summary>
    internal static class QueryWindowMetadata
    {
        /// <summary>
        /// Metadata for the active window, or null without a usable connection. <paramref name="lastConnection"/>
        /// keeps the window's connection when SSMS cannot report it for a moment; <paramref name="lastCaption"/>
        /// only limits caption logging. <paramref name="database"/> is the database the metadata is for.
        /// <paramref name="view"/> is the query window's editor, when known (for the live database).
        /// </summary>
        public static ICompletionMetadata Resolve(QuillEngine engine, string text, int caret, ref SsmsConnection lastConnection, ref string lastCaption, out string database, ITextView view = null)
        {
            database = null;
            var c = SsmsConnection.Current() ?? lastConnection;
            if (c == null) return null;
            lastConnection = c;
            if (!c.Supported)
            {
                QuillHost.LogOnce("auth" + c.AuthenticationType, $"Completion: {c} - this authentication type is not supported yet; only keywords and script names are listed");
                return null;
            }
            string db = engine.DatabaseInUse(text, caret) ?? CurrentDatabase(c, ref lastCaption, view) ?? c.InitialDatabase;
            if (string.IsNullOrEmpty(db)) db = "master";
            database = db;
            return MetadataService.For(c, db);
        }

        /// <summary>
        /// The database selected for the window: read live from SSMS's editor when the window is known (the caption
        /// may be Quill's own tab template), else from the caption, which follows the toolbar database box.
        /// </summary>
        public static string CurrentDatabase(SsmsConnection c, ref string lastCaption, ITextView view = null)
        {
            var live = view != null ? Quill.Ssms.Features.Chrome.ChromeFeature.DatabaseOf(view) : null;
            if (live != null) return live;
            try
            {
                var dte = SsmsConnection.Dte();
                var window = SsmsConnection.Prop(dte, "ActiveWindow");
                var caption = SsmsConnection.Prop(window, "Caption") as string;
                if (caption != null && caption != lastCaption)
                {
                    lastCaption = caption;
                    QuillHost.LogOnce("caption:" + caption, "Completion: window caption '" + caption + "'");
                }
                return SsmsConnection.DatabaseFromCaption(caption, c.Server);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("caption-err", "Completion: reading the window caption failed: " + ex.Message);
                return null;
            }
        }
    }
}
