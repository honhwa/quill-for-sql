using System;

namespace Quill.Core.Analysis
{
    /// <summary>
    /// How well an environment rule's Server or Database matches a connection (see <see cref="EnvironmentResolver"/>):
    /// -1 no match, 0 any (* or empty), 1 a pattern with * or ? wildcards, 2 the exact name.
    /// Server names are compared after <see cref="NormalizeServer"/>, so ".", "(local)" and "localhost" match a rule
    /// naming this machine, and "tcp:" style prefixes are ignored.
    /// </summary>
    internal static class EnvironmentMatch
    {
        public const int NoMatch = -1;
        public const int Any = 0;
        public const int Pattern = 1;
        public const int Exact = 2;

        private static readonly string[] Protocols = { "tcp", "np", "lpc", "admin" };
        private static readonly string[] LocalHosts = { ".", "(local)", "localhost", "127.0.0.1", "::1" };

        public static int ServerRank(string rule, string server, string machineName) =>
            Rank(NormalizeServer(rule, machineName), NormalizeServer(server, machineName), IsWildcard(rule));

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
