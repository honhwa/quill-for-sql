using System;
using System.Collections.Generic;

namespace Quill.Core.Crud
{
    public enum CrudOperation { Select, Insert, Update, Delete }

    /// <summary>The outcome of Generate CRUD Procedures.</summary>
    public sealed class CrudResult
    {
        /// <summary>False when no script could be produced (not a table, every procedure switched off, ...).</summary>
        public bool Success { get; internal set; }

        /// <summary>The script (formatted when a formatter was given). Empty when <see cref="Success"/> is false.</summary>
        public string Script { get; internal set; } = "";

        /// <summary>One line for a status bar.</summary>
        public string Message { get; internal set; } = "";

        /// <summary>Generated procedures, schema-qualified, in script order.</summary>
        public List<string> Procedures { get; } = new List<string>();

        /// <summary>What was skipped or adjusted (also written as comments at the top of the script).</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>Syntax errors in the generated script (a custom template gone wrong); normally empty.</summary>
        public IReadOnlyList<SqlDiagnostic> Diagnostics { get; internal set; } = Array.Empty<SqlDiagnostic>();

        internal static CrudResult Failed(string message) => new CrudResult { Success = false, Message = message ?? "" };
    }
}
