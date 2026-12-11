using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;
using Quill.Ssms.Interop;

namespace Quill.Ssms
{
    /// <summary>
    /// Decides whether a text view is a T-SQL editor. Deliberately permissive: SSMS's content type names differ
    /// between versions ("SQL", "SQL Server Tools", "T-SQL90", ...), so a .sql document or an unnamed document
    /// view with a non-obvious content type also counts. Every distinct decision is logged once so the lists can
    /// be tuned from %APPDATA%\Quill\logs\ssms.log.
    /// </summary>
    internal static class SqlViewDetector
    {
        private static readonly string[] SqlContentTypes = { "SQL", "SQL Server Tools", "T-SQL90", "T-SQL", "TSQL", "Transact-SQL" };

        // Only consulted for views without a file: things that are clearly not a query window.
        private static readonly string[] NonSqlContentTypes =
        {
            "xml", "XAML", "plaintext", "Output", "HTML", "htmlx", "CSS", "JavaScript", "TypeScript", "JSON",
            "CSharp", "Basic", "C/C++", "F#", "PowerShell", "inert", "Interactive Command", "MDX", "DMX", "DAX", "XMLA",
        };

        public static bool IsSql(ITextView view, string filePath, out string reason)
        {
            var contentType = view.TextBuffer.ContentType;
            foreach (var name in SqlContentTypes)
            {
                if (contentType.IsOfType(name))
                {
                    reason = "content type is " + name;
                    return true;
                }
            }

            if (!string.IsNullOrEmpty(filePath))
            {
                if (filePath.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                {
                    reason = ".sql document";
                    return true;
                }
                reason = "document is not .sql";
                return false;
            }

            foreach (var name in NonSqlContentTypes)
            {
                if (contentType.IsOfType(name))
                {
                    reason = "no document and content type is " + name;
                    return false;
                }
            }
            if (!view.Roles.Contains(PredefinedTextViewRoles.Document))
            {
                reason = "no document and not a document view";
                return false;
            }
            reason = "no document, content type not known to be non-SQL";
            return true;
        }

        /// <summary>"SQL Server Tools &lt;- code &lt;- text": the content type and its base types.</summary>
        public static string Describe(IContentType contentType)
        {
            var parts = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Walk(IContentType t)
            {
                if (t == null || !seen.Add(t.TypeName)) return;
                parts.Add(t.TypeName);
                foreach (var b in t.BaseTypes) Walk(b);
            }
            Walk(contentType);
            return string.Join(" <- ", parts);
        }

        public static string DescribeRoles(ITextView view) => string.Join(",", view.Roles.OrderBy(r => r, StringComparer.OrdinalIgnoreCase));

        /// <summary>The document path or moniker behind a view ("SQLQuery1.sql" for unsaved query windows), or null.</summary>
        public static string GetFilePath(ITextBuffer buffer, IVsTextView adapter)
        {
            try
            {
                ITextDocument document = null;
                if (QuillHost.DocumentFactory != null) QuillHost.DocumentFactory.TryGetTextDocument(buffer, out document);
                if (document == null) buffer.Properties.TryGetProperty(typeof(ITextDocument), out document);
                if (!string.IsNullOrEmpty(document?.FilePath)) return document.FilePath;
            }
            catch (Exception ex)
            {
                Log.Write("ITextDocument lookup failed: " + ex.Message);
            }

            try
            {
                if (adapter != null && adapter.GetBuffer(out IVsTextLines lines) >= 0 && lines is IVsUserData userData)
                {
                    var key = Guids.VsBufferMoniker;
                    if (userData.GetData(ref key, out object moniker) >= 0 && moniker is string s && s.Length > 0) return s;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Buffer moniker lookup failed: " + ex.Message);
            }
            return null;
        }
    }
}
