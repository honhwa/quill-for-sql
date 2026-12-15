using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>A value offered in a Server or Database cell, and where it came from ("connected", ...).</summary>
    internal sealed class Suggestion
    {
        public Suggestion(string value, string source)
        {
            Value = value;
            Source = source;
        }

        public string Value { get; }
        public string Source { get; }
        public override string ToString() => Value;
    }

    /// <summary>
    /// Servers and databases to offer in the rule tables: the servers registered in SSMS and what the host is
    /// connected to now (both in a file it passes with --connections), the servers in SSMS's Connect dialog
    /// history, and the ones the rules already name.
    /// </summary>
    internal static class KnownServers
    {
        public const string Registered = "registered in SSMS";
        public const string Connected = "connected";
        public const string History = "SSMS history";
        public const string Rules = "in your rules";

        private static List<(string Server, string Database)> _connected = new List<(string, string)>();
        private static List<(string Name, string Server)> _registered = new List<(string, string)>();

        /// <summary>A line of the --connections file naming a registered server: "#registered TAB name TAB server".</summary>
        public const string RegisteredLine = "#registered";
        private static List<(string Server, string Database)> _history;

        /// <summary>Where SSMS keeps its per-version settings folders; tests point it elsewhere.</summary>
        internal static string HistoryRoot { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "SQL Server Management Studio");

        /// <summary>Forgets the connections and the history read so far (tests).</summary>
        internal static void Reset()
        {
            _connected = new List<(string, string)>();
            _registered = new List<(string, string)>();
            _history = null;
        }

        /// <summary>
        /// Reads the host's list of open connections (lines "server TAB database") and registered servers (lines
        /// "#registered TAB name TAB server"), replacing the last ones.
        /// The file is removed after reading when it is in the temp folder, as the host's SQL sample is.
        /// </summary>
        public static void ReadConnections(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try
            {
                var found = new List<(string, string)>();
                var registered = new List<(string, string)>();
                foreach (var line in File.ReadAllLines(path))
                {
                    var parts = line.Split('\t');
                    if (parts[0] == RegisteredLine)
                    {
                        if (parts.Length > 2 && parts[1].Trim().Length > 0) registered.Add((parts[1].Trim(), parts[2].Trim()));
                        continue;
                    }
                    string server = parts[0].Trim();
                    if (server.Length == 0) continue;
                    found.Add((server, parts.Length > 1 ? parts[1].Trim() : ""));
                }
                _connected = found;
                _registered = registered;
                string temp = Path.GetFullPath(Path.GetTempPath());
                if (Path.GetFullPath(path).StartsWith(temp, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            }
            catch (Exception)
            {
                // No connections to offer; the history and the rules still are.
            }
        }

        /// <summary>The server a name registered in SSMS connects to (from the host's list), or null.</summary>
        public static string RegisteredServerOf(string name)
        {
            name = (name ?? "").Trim();
            foreach (var r in _registered)
                if (string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) return r.Server;
            return null;
        }

        /// <summary>
        /// Servers to offer: registered ones first (by their registered name in a Servers row, which connects with
        /// it; by server name in a rule, which matches connections), then connected ones; <paramref name="editing"/>
        /// (the row being typed in) is left out of the rules.
        /// </summary>
        public static IReadOnlyList<Suggestion> Servers(QuillSettings settings, object editing)
        {
            var list = new List<Suggestion>();
            Add(list, _registered.Select(r => editing is ServerEntry ? r.Name : r.Server), Registered);
            Add(list, _connected.Select(c => c.Server), Connected);
            Add(list, LoadHistory().Select(h => h.Server), History);
            Add(list, RulePairs(settings, editing).Select(r => r.Server), Rules);
            return list;
        }

        /// <summary>Databases to offer for <paramref name="server"/>; every known one when it is empty or has wildcards.</summary>
        public static IReadOnlyList<Suggestion> Databases(QuillSettings settings, object editing, string server)
        {
            bool any = string.IsNullOrWhiteSpace(server) || server.IndexOf('*') >= 0 || server.IndexOf('?') >= 0;
            // A registered server's name stands for the server it connects to.
            if (!any) server = _registered.FirstOrDefault(r => string.Equals(r.Name, server.Trim(), StringComparison.OrdinalIgnoreCase)).Server ?? server;
            string key = any ? null : ServerKey(server);
            bool Fits(string s) => any || ServerKey(s) == key;
            var list = new List<Suggestion>();
            Add(list, _connected.Where(c => Fits(c.Server)).Select(c => c.Database), Connected);
            Add(list, LoadHistory().Where(h => Fits(h.Server)).Select(h => h.Database), History);
            Add(list, RulePairs(settings, editing).Where(r => Fits(r.Server)).Select(r => r.Database), Rules);
            return list;
        }

        private static void Add(List<Suggestion> list, IEnumerable<string> values, string source)
        {
            foreach (var raw in values)
            {
                string v = (raw ?? "").Trim();
                if (v.Length == 0 || v.IndexOf('*') >= 0 || v.IndexOf('?') >= 0 || v == "<default>") continue;
                if (list.Any(x => string.Equals(x.Value, v, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new Suggestion(v, source));
            }
        }

        private static IEnumerable<(string Server, string Database)> RulePairs(QuillSettings settings, object editing)
        {
            if (settings == null) yield break;
            foreach (var r in settings.EnvironmentRules ?? new List<EnvironmentRule>())
                if (r != null && !ReferenceEquals(r, editing)) yield return (r.Server, r.Database);
            foreach (var r in settings.Servers ?? new List<ServerEntry>())
                if (r != null && !ReferenceEquals(r, editing)) yield return (r.Server, r.Database);
        }

        /// <summary>One key for the names of this machine (".", "(local)", "localhost", its name), also before an instance name.</summary>
        internal static string ServerKey(string server)
        {
            string s = (server ?? "").Trim().ToLowerInvariant();
            if (s.StartsWith("tcp:", StringComparison.Ordinal)) s = s.Substring(4);
            int slash = s.IndexOf('\\');
            string host = slash >= 0 ? s.Substring(0, slash) : s, rest = slash >= 0 ? s.Substring(slash) : "";
            if (host == "." || host == "(local)" || host == "localhost" || host == "127.0.0.1" || host == Environment.MachineName.ToLowerInvariant())
                host = "localhost";
            return host + rest;
        }

        private static List<(string Server, string Database)> LoadHistory()
        {
            if (_history != null) return _history;
            _history = new List<(string, string)>();
            try
            {
                string root = HistoryRoot;
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return _history;
                // Newest SSMS first: "22.0" before "19.0" before "19.0_IsoShell".
                var folders = Directory.GetDirectories(root)
                    .Select(d => (dir: d, version: VersionOf(Path.GetFileName(d))))
                    .OrderByDescending(x => x.version)
                    .ThenBy(x => Path.GetFileName(x.dir).Length);
                foreach (var f in folders)
                    _history.AddRange(ReadHistory(Path.Combine(f.dir, "UserSettings.xml")));
            }
            catch (Exception)
            {
                // No history to offer.
            }
            return _history;
        }

        private static double VersionOf(string folder)
        {
            int end = 0;
            while (end < folder.Length && (char.IsDigit(folder[end]) || folder[end] == '.')) end++;
            return double.TryParse(folder.Substring(0, end), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        }

        /// <summary>
        /// The servers (and databases chosen with them) in one SSMS UserSettings.xml: only the Instance and
        /// Database elements of the Connect dialog's history are read. Missing, locked or malformed files give none.
        /// </summary>
        internal static List<(string Server, string Database)> ReadHistory(string path)
        {
            var found = new List<(string, string)>();
            if (!File.Exists(path)) return found;
            try
            {
                XDocument doc;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    doc = XDocument.Load(reader);
                foreach (var item in doc.Descendants("ServerConnectionItem"))
                {
                    string server = (string)item.Element("Instance") ?? "";
                    if (server.Trim().Length == 0) continue;
                    found.Add((server, ""));
                    var connections = item.Element("Connections");
                    if (connections == null) continue;
                    foreach (var settings in connections.Descendants("ServerConnectionSettings"))
                    {
                        string db = (string)settings.Element("Database") ?? "";
                        if (db.Trim().Length > 0) found.Add(((string)settings.Element("Instance") ?? server, db));
                    }
                }
            }
            catch (Exception)
            {
                // Unreadable: offer nothing from it.
            }
            return found;
        }
    }
}
