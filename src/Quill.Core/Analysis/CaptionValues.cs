using System;
using System.Net;

namespace Quill.Core.Analysis
{
    /// <summary>
    /// The values a caption template (<see cref="CaptionTemplate"/>) can use, as SQL Complete names them:
    /// $File$, $Server$, $Database$, $User$, $Project$, $IsModified$, plus Quill's $Environment$ and $Path$.
    /// Null and empty both mean "no value" (an optional [group] around it can drop out).
    /// </summary>
    public sealed class CaptionValues
    {
        /// <summary>File name of the document, such as SQLQuery1.sql (no folder).</summary>
        public string File { get; set; }
        /// <summary>Full path of a saved file; empty for a window not saved to one.</summary>
        public string Path { get; set; }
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
        public static readonly string[] VariableNames = { "File", "Path", "Server", "Database", "User", "Project", "IsModified", "Environment" };

        /// <summary>The value of a variable (case-insensitive name), "" when it has none, or null when the name is unknown.</summary>
        public string Get(string name)
        {
            if (name == null) return null;
            if (Is(name, "File")) return File ?? "";
            if (Is(name, "Path")) return Path ?? "";
            if (Is(name, "Server")) return Server ?? "";
            if (Is(name, "Database")) return Database ?? "";
            if (Is(name, "User")) return User ?? "";
            if (Is(name, "Project")) return Project ?? "";
            if (Is(name, "IsModified")) return IsModified ? "*" : "";
            if (Is(name, "Environment")) return Environment ?? "";
            return null;
        }

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        public CaptionValues Copy() => (CaptionValues)MemberwiseClone();

        /// <summary>
        /// A server name without what makes it long: a protocol (tcp:), a port (,1433) and the domain
        /// (myserver for myserver.database.windows.net). An IP address, an instance (HOST\SQLEXPRESS) and
        /// (localdb) stay as they are.
        /// </summary>
        public static string ShortServer(string server)
        {
            if (string.IsNullOrWhiteSpace(server)) return "";
            string s = server.Trim();
            int colon = s.IndexOf(':');
            if (colon > 0)
            {
                string protocol = s.Substring(0, colon);
                if (Is(protocol, "tcp") || Is(protocol, "np") || Is(protocol, "lpc") || Is(protocol, "admin")) s = s.Substring(colon + 1);
            }
            int comma = s.IndexOf(',');
            if (comma > 0) s = s.Substring(0, comma);
            int slash = s.IndexOf('\\');
            string host = slash >= 0 ? s.Substring(0, slash) : s;
            string instance = slash >= 0 ? s.Substring(slash) : "";
            int dot = host.IndexOf('.');
            if (dot > 0 && !IPAddress.TryParse(host, out _)) host = host.Substring(0, dot);
            return host + instance;
        }
    }
}
