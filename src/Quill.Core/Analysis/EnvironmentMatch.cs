using System;

namespace Quill.Core.Analysis
{
    /// <summary>
    /// How well an environment rule's Server or Database matches a connection (see <see cref="EnvironmentResolver"/>):
    /// -1 no match, 0 any (* or empty), 1 a pattern with * or ? wildcards, 2 the exact name.
    /// Server names are compared after <see cref="NormalizeServer"/>, so ".", "(local)" and "localhost" match a rule
    /// naming this machine, and "tcp:" style prefixes are ignored. Then <see cref="SameServer"/>: a port counts only
    /// when both names give one, and a host matches its full domain name (prod-sql01 = prod-sql01.corp.local). A
    /// named instance must match.
    /// </summary>
    internal static class EnvironmentMatch
    {
        public const int NoMatch = -1;
        public const int Any = 0;
        public const int Pattern = 1;
        public const int Exact = 2;

        private static readonly string[] Protocols = { "tcp", "np", "lpc", "admin" };
        private static readonly string[] LocalHosts = { ".", "(local)", "localhost", "127.0.0.1", "::1" };

        public static int ServerRank(string rule, string server, string machineName)
        {
            if (IsWildcard(rule)) return Any;
            string r = NormalizeServer(rule, machineName), v = NormalizeServer(server, machineName);
            if (r.IndexOf('*') >= 0 || r.IndexOf('?') >= 0)
            {
                // The pattern against the name as given, then without its port, then with the short host name.
                var name = Split(v);
                return Glob(r, v) || Glob(r, Join(name.Host, name.Instance, null)) || Glob(r, Join(ShortHost(name.Host), name.Instance, null))
                    ? Pattern : NoMatch;
            }
            return string.Equals(r, v, StringComparison.OrdinalIgnoreCase) || SameServer(r, v) ? Exact : NoMatch;
        }

        /// <summary>
        /// The same server written two ways: hosts equal, or equal once a domain is dropped from one side (not for
        /// IP addresses); instances equal; ports equal when both have one.
        /// </summary>
        internal static bool SameServer(string a, string b)
        {
            var x = Split(a);
            var y = Split(b);
            if (!string.Equals(x.Instance, y.Instance, StringComparison.OrdinalIgnoreCase)) return false;
            if (x.Port.Length > 0 && y.Port.Length > 0 && x.Port != y.Port) return false;
            if (string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase)) return true;
            bool xDotted = x.Host.IndexOf('.') >= 0, yDotted = y.Host.IndexOf('.') >= 0;
            // Two full names must agree in full; a short name matches the first part of a full one.
            if (xDotted == yDotted || IsAddress(x.Host) || IsAddress(y.Host)) return false;
            return string.Equals(ShortHost(x.Host), ShortHost(y.Host), StringComparison.OrdinalIgnoreCase);
        }

        private static (string Host, string Instance, string Port) Split(string name)
        {
            string s = (name ?? "").Trim(), port = "", instance = "";
            int comma = s.IndexOf(',');
            if (comma >= 0)
            {
                port = s.Substring(comma + 1).Trim();
                s = s.Substring(0, comma).Trim();
            }
            int slash = s.IndexOf('\\');
            if (slash >= 0)
            {
                instance = s.Substring(slash + 1).Trim();
                s = s.Substring(0, slash).Trim();
            }
            return (s, instance, port);
        }

        private static string Join(string host, string instance, string port) =>
            host + (string.IsNullOrEmpty(instance) ? "" : "\\" + instance) + (string.IsNullOrEmpty(port) ? "" : "," + port);

        /// <summary>prod-sql01.corp.local -> prod-sql01; an IP address or a name without a dot is kept.</summary>
        private static string ShortHost(string host)
        {
            if (IsAddress(host)) return host;
            int dot = host.IndexOf('.');
            return dot > 0 ? host.Substring(0, dot) : host;
        }

        private static bool IsAddress(string host)
        {
            if (host.IndexOf(':') >= 0) return true; // IPv6
            foreach (char c in host)
                if (!char.IsDigit(c) && c != '.') return false;
            return host.Length > 0;
        }

        public static int DatabaseRank(string rule, string database) =>
            Rank(Unbracket(rule), Unbracket(database), IsWildcard(rule));

        public static bool IsWildcard(string s) => string.IsNullOrWhiteSpace(s) || s.Trim() == "*";

        /// <summary>
        /// "tcp:.\SQL2022,1433" -> "MACHINE\SQL2022,1433": drops a protocol prefix and replaces a local host alias
        /// (".", "(local)", "localhost", 127.0.0.1, ::1) with the machine name. Instance and port are kept.
        /// </summary>
        public static string NormalizeServer(string name, string machineName)
        {
            string s = (name ?? "").Trim();
            int colon = s.IndexOf(':');
            if (colon > 0)
            {
                string prefix = s.Substring(0, colon);
                foreach (var p in Protocols)
                {
                    if (string.Equals(prefix, p, StringComparison.OrdinalIgnoreCase))
                    {
                        s = s.Substring(colon + 1).Trim();
                        break;
                    }
                }
            }
            int cut = s.IndexOfAny(new[] { '\\', ',' });
            string host = cut < 0 ? s : s.Substring(0, cut);
            string rest = cut < 0 ? "" : s.Substring(cut);
            if (!string.IsNullOrEmpty(machineName))
            {
                foreach (var alias in LocalHosts)
                {
                    if (string.Equals(host.Trim(), alias, StringComparison.OrdinalIgnoreCase))
                    {
                        host = machineName;
                        break;
                    }
                }
            }
            return host.Trim() + rest.Trim();
        }

        private static int Rank(string rule, string value, bool wildcard)
        {
            if (wildcard) return Any;
            if (rule.IndexOf('*') >= 0 || rule.IndexOf('?') >= 0) return Glob(rule, value) ? Pattern : NoMatch;
            return string.Equals(rule, value, StringComparison.OrdinalIgnoreCase) ? Exact : NoMatch;
        }

        private static string Unbracket(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length >= 2 && s[0] == '[' && s[s.Length - 1] == ']') s = s.Substring(1, s.Length - 2).Replace("]]", "]");
            return s;
        }

        /// <summary>Case-insensitive match with * (any run of characters) and ? (one character).</summary>
        internal static bool Glob(string pattern, string text)
        {
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
                {
                    p++;
                    t++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else
                {
                    return false;
                }
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }
    }
}
