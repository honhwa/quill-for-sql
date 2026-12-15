using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Settings;

namespace Quill.Core.Analysis
{
    /// <summary>The rows of <see cref="QuillSettings.Servers"/>: which match a connection, which the menu lists.</summary>
    public static class ServerList
    {
        /// <summary>
        /// The rows whose server matches a connection to <paramref name="server"/>, in order. Servers match as for
        /// environment rules: * and ? wildcards, a protocol prefix ignored, "." / "(local)" / "localhost" equal to
        /// this machine. A row naming a server registered in SSMS also matches that registration's server name
        /// (<paramref name="registeredServerName"/>: a registered server's name to the server it connects to, or null).
        /// </summary>
        public static List<ServerEntry> Matching(QuillSettings settings, string server, Func<string, string> registeredServerName = null) =>
            Matching(settings, server, registeredServerName, MachineName());

        internal static List<ServerEntry> Matching(QuillSettings settings, string server, Func<string, string> registeredServerName, string machineName)
        {
            var result = new List<ServerEntry>();
            if (string.IsNullOrWhiteSpace(server)) return result;
            foreach (var row in Rows(settings))
            {
                if (Matches(row.Server, server, machineName)) result.Add(row);
                else if (registeredServerName != null && !row.IsPattern && Matches(registeredServerName(row.Server.Trim()), server, machineName)) result.Add(row);
            }
            return result;
        }

        /// <summary>Whether a row's server matches a connection to <paramref name="server"/> (as in <see cref="Matching(QuillSettings, string, Func{string, string})"/>).</summary>
        public static bool Matches(ServerEntry row, string server, Func<string, string> registeredServerName = null) =>
            row != null && !string.IsNullOrWhiteSpace(row.Server) && !string.IsNullOrWhiteSpace(server)
            && (Matches(row.Server, server, MachineName())
                || (registeredServerName != null && !row.IsPattern && Matches(registeredServerName(row.Server.Trim()), server, MachineName())));

        /// <summary>The rows the My Servers menu lists: Menu on, a server name rather than a pattern, no repeats.</summary>
        public static List<ServerEntry> MenuRows(QuillSettings settings)
        {
            var result = new List<ServerEntry>();
            foreach (var row in Rows(settings))
                if (row.Menu && !row.IsPattern && !result.Any(r => Same(r, row))) result.Add(row);
            return result;
        }

        /// <summary>The rows to connect when SSMS starts: Connect at startup on, a server name rather than a pattern.</summary>
        public static List<ServerEntry> StartupRows(QuillSettings settings)
        {
            var result = new List<ServerEntry>();
            foreach (var row in Rows(settings))
                if (row.ConnectAtStartup && !row.IsPattern && !result.Any(r => string.Equals(r.Server.Trim(), row.Server.Trim(), StringComparison.OrdinalIgnoreCase))) result.Add(row);
            return result;
        }

        private static IEnumerable<ServerEntry> Rows(QuillSettings settings) =>
            (settings?.Servers ?? Enumerable.Empty<ServerEntry>()).Where(r => r != null && !string.IsNullOrWhiteSpace(r.Server));

        private static bool Same(ServerEntry a, ServerEntry b) =>
            string.Equals(a.Server.Trim(), b.Server.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals((a.Database ?? "").Trim(), (b.Database ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        private static bool Matches(string row, string server, string machineName) =>
            !string.IsNullOrWhiteSpace(row) && EnvironmentMatch.ServerRank(row.Trim(), server, machineName) != EnvironmentMatch.NoMatch;

        private static string MachineName()
        {
            try
            {
                return Environment.MachineName;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
