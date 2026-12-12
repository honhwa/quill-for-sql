using System;

namespace Quill.Core.Analysis
{
    /// <summary>
    /// The values a caption template (<see cref="CaptionTemplate"/>) can use, as SQL Complete names them:
    /// $File$, $Server$, $Database$, $User$, $Project$, $IsModified$, plus Quill's $Environment$.
    /// Null and empty both mean "no value" (an optional [group] around it can drop out).
    /// </summary>
    public sealed class CaptionValues
    {
        /// <summary>File name of the document, such as SQLQuery1.sql (no folder).</summary>
        public string File { get; set; }
        /// <summary>Connected server; empty when the window is not connected.</summary>
        public string Server { get; set; }
        /// <summary>Current database (follows USE and the database box).</summary>
        public string Database { get; set; }
        /// <summary>Login name.</summary>
        public string User { get; set; }
        /// <summary>Solution or project name (main window title only).</summary>
        public string Project { get; set; }
        /// <summary>Unsaved changes: $IsModified$ becomes "*" (main window title only).</summary>
        public bool IsModified { get; set; }
        /// <summary>Environment of the connection (Production, Sandbox, ...); empty for "(Not specified)".</summary>
        public string Environment { get; set; }

        /// <summary>The variable names a template can use, without the $ delimiters.</summary>
        public static readonly string[] VariableNames = { "File", "Server", "Database", "User", "Project", "IsModified", "Environment" };

        /// <summary>The value of a variable (case-insensitive name), "" when it has none, or null when the name is unknown.</summary>
        public string Get(string name)
        {
            if (name == null) return null;
            if (Is(name, "File")) return File ?? "";
            if (Is(name, "Server")) return Server ?? "";
            if (Is(name, "Database")) return Database ?? "";
            if (Is(name, "User")) return User ?? "";
            if (Is(name, "Project")) return Project ?? "";
            if (Is(name, "IsModified")) return IsModified ? "*" : "";
            if (Is(name, "Environment")) return Environment ?? "";
            return null;
        }

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
