using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Settings;

namespace Quill.Core.Analysis
{
    public static class EnvironmentResolver
    {
        /// <summary>
        /// The server a name registered in SSMS connects to, or null (set by the SSMS host): a My Servers row may
        /// name a server by its registration.
        /// </summary>
        public static Func<string, string> RegisteredServerName { get; set; }

        /// <summary>
        /// Finds the environment for a connection. A rule naming both server and database beats one
        /// with a * database, which beats a * server; an exact name beats a pattern with * or ? wildcards
        /// (see <see cref="EnvironmentMatch"/>), and among equals the first rule wins. ".", "(local)" and
        /// "localhost" match a rule naming this machine. Unmatched connections get "(Not specified)".
        /// A My Servers row with an environment counts as a rule for its server and its Environment for databases,
        /// after the rules of older settings files (<see cref="QuillSettings.EnvironmentRules"/>, which the
        /// settings window moves into My Servers: <see cref="MoveRules(QuillSettings, Func{string, string})"/>),
        /// so among equals a rule wins, then the higher row.
        /// </summary>
        public static EnvironmentDefinition Resolve(QuillSettings settings, string server, string database) =>
            Resolve(settings, server, database, MachineName());

        internal static EnvironmentDefinition Resolve(QuillSettings settings, string server, string database, string machineName)
        {
            server = server ?? "";
            database = database ?? "";
            string best = null;
            int bestScore = -1;
            foreach (var rule in settings.EnvironmentRules ?? Enumerable.Empty<EnvironmentRule>())
            {
                if (rule == null) continue;
                int serverRank = EnvironmentMatch.ServerRank(rule.Server, server, machineName);
                if (serverRank < 0) continue;
                int databaseRank = EnvironmentMatch.DatabaseRank(rule.Database, database);
                if (databaseRank < 0) continue;
                int score = serverRank * 3 + databaseRank;
                if (score > bestScore) { best = rule.Environment; bestScore = score; }
            }
            foreach (var row in settings.Servers ?? Enumerable.Empty<ServerEntry>())
            {
                if (row == null || string.IsNullOrWhiteSpace(row.Environment) || string.IsNullOrWhiteSpace(row.Server)) continue;
                int databaseRank = DatabasesRank(row.EnvironmentDatabases, database);
                if (databaseRank < 0) continue;
                int serverRank = RowRank(row, server, machineName);
                if (serverRank < 0) continue;
                int score = serverRank * 3 + databaseRank;
                if (score > bestScore) { best = row.Environment.Trim(); bestScore = score; }
            }

            var name = best ?? EnvironmentDefinition.NotSpecified;
            return settings.Environments.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? settings.Environments.FirstOrDefault(e => e.Name == EnvironmentDefinition.NotSpecified)
                ?? new EnvironmentDefinition { Name = EnvironmentDefinition.NotSpecified, WarnOnDelete = true, WarnOnDrop = true, WarnOnTruncate = true, WarnOnUpdate = true };
        }

        /// <summary>
        /// How well a My Servers row's Environment for (<see cref="ServerEntry.EnvironmentDatabases"/>: names and
        /// patterns separated by commas; blank: all) matches the database: its best match.
        /// </summary>
        internal static int DatabasesRank(string list, string database)
        {
            if (EnvironmentMatch.IsWildcard(list)) return EnvironmentMatch.Any;
            int best = EnvironmentMatch.NoMatch;
            foreach (var part in list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                best = Math.Max(best, EnvironmentMatch.DatabaseRank(part.Trim(), database));
            }
            return best;
        }

        /// <summary>How well a My Servers row's server matches (<see cref="EnvironmentMatch.ServerRank"/>), also by its registration.</summary>
        private static int RowRank(ServerEntry row, string server, string machineName)
        {
            string name = row.Server.Trim();
            int rank = EnvironmentMatch.ServerRank(name, server, machineName);
            if (rank >= 0 || row.IsPattern || RegisteredServerName == null) return rank;
            string registered;
            try
            {
                registered = RegisteredServerName(name);
            }
            catch (Exception)
            {
                registered = null;
            }
            return string.IsNullOrWhiteSpace(registered) ? EnvironmentMatch.NoMatch : EnvironmentMatch.ServerRank(registered.Trim(), server, machineName);
        }

        /// <summary>
        /// Moves every environment rule into My Servers, so My Servers is the one place a server gets its
        /// environment. A rule for one whole server fills in the rows naming that server where it safely can
        /// (<see cref="MoveServerRules"/>); every other rule becomes a row of its own, not in the menu and doing
        /// nothing on connect: its server (* for any), its database as Environment for, and its environment
        /// ((Not specified) for none). Those rows go before the first row that already has an environment, as the
        /// rules were looked at before the rows, so every connection keeps its environment. Returns how many rules
        /// moved. <paramref name="registeredServerName"/>: a registered name's server, so a row naming the
        /// registration takes the rule for its server.
        /// </summary>
        public static int MoveRules(QuillSettings settings, Func<string, string> registeredServerName = null) =>
            MoveRules(settings, registeredServerName, MachineName());

        internal static int MoveRules(QuillSettings settings, Func<string, string> registeredServerName, string machineName)
        {
            if (settings?.EnvironmentRules == null || settings.EnvironmentRules.Count == 0) return 0;
            if (settings.Servers == null) settings.Servers = new List<ServerEntry>();
            int at = settings.Servers.FindIndex(r => r != null && !string.IsNullOrWhiteSpace(r.Environment) && !string.IsNullOrWhiteSpace(r.Server));
            int moved = MoveServerRules(settings, registeredServerName, machineName);
            var rows = settings.EnvironmentRules.Where(r => r != null).Select(rule => new ServerEntry
            {
                Server = EnvironmentMatch.IsWildcard(rule.Server) ? "*" : rule.Server.Trim(),
                EnvironmentDatabases = EnvironmentMatch.IsWildcard(rule.Database) ? "" : rule.Database.Trim(),
                Environment = string.IsNullOrWhiteSpace(rule.Environment) ? EnvironmentDefinition.NotSpecified : rule.Environment.Trim(),
                Menu = false,
                OpenQuery = false,
                SelectDatabase = false,
            }).ToList();
            if (at < 0) settings.Servers.AddRange(rows);
            else settings.Servers.InsertRange(at, rows);
            settings.EnvironmentRules.Clear();
            return moved + rows.Count;
        }

        /// <summary>
        /// Moves the tab badge of an older file (Caption.TabBadge, shown on the tabs of every environment without a
        /// badge of its own) into each of those environments, (Not specified) included (added when missing), so a
        /// badge only ever comes from its environment. Every tab keeps the badge it had. Returns whether there was
        /// one to move.
        /// </summary>
        public static bool MoveTabBadge(QuillSettings settings)
        {
            string template = settings?.Caption?.TabBadge;
            if (string.IsNullOrWhiteSpace(template)) return false;
            if (settings.Environments == null) settings.Environments = new List<EnvironmentDefinition>();
            if (!settings.Environments.Any(e => e != null && e.Name == EnvironmentDefinition.NotSpecified))
                settings.Environments.Add(new EnvironmentDefinition { Name = EnvironmentDefinition.NotSpecified });
            foreach (var e in settings.Environments.Where(e => e != null && string.IsNullOrWhiteSpace(e.Badge))) e.Badge = template.Trim();
            settings.Caption.TabBadge = "";
            return true;
        }

        /// <summary>
        /// Moves the environment rules that name one server (no wildcard) with any database into My Servers: the
        /// rows naming that server (for all its databases) get its environment, or a row is added for it. Only while
        /// no row has an environment yet, and only rules no other such rule overlaps, so no other rule or row could
        /// tie with it and every connection keeps its environment. (Not specified) rules stay. Returns how many moved.
        /// </summary>
        internal static int MoveServerRules(QuillSettings settings, Func<string, string> registeredServerName, string machineName)
        {
            if (settings?.EnvironmentRules == null) return 0;
            if (settings.Servers == null) settings.Servers = new List<ServerEntry>();
            if (settings.Servers.Any(r => r != null && !string.IsNullOrWhiteSpace(r.Environment))) return 0;
            bool WholeServer(EnvironmentRule r) =>
                r != null && !EnvironmentMatch.IsWildcard(r.Server) && r.Server.IndexOfAny(new[] { '*', '?' }) < 0
                && EnvironmentMatch.IsWildcard(r.Database);
            bool Overlap(string a, string b) =>
                EnvironmentMatch.ServerRank(a.Trim(), b.Trim(), machineName) >= 0 || EnvironmentMatch.ServerRank(b.Trim(), a.Trim(), machineName) >= 0;
            bool Same(string a, string b) =>
                !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
                && EnvironmentMatch.ServerRank(a.Trim(), b.Trim(), machineName) == EnvironmentMatch.Exact
                && EnvironmentMatch.ServerRank(b.Trim(), a.Trim(), machineName) == EnvironmentMatch.Exact;

            var whole = settings.EnvironmentRules.Where(WholeServer).ToList();
            var moving = whole.Where(r => !string.IsNullOrWhiteSpace(r.Environment) && r.Environment != EnvironmentDefinition.NotSpecified
                && !whole.Any(o => !ReferenceEquals(o, r) && Overlap(o.Server, r.Server))).ToList();
            foreach (var rule in moving)
            {
                var rows = settings.Servers.Where(row => row != null && !row.IsPattern && EnvironmentMatch.IsWildcard(row.EnvironmentDatabases)
                    && (Same(row.Server, rule.Server) || Same(Registered(registeredServerName, row.Server), rule.Server))).ToList();
                if (rows.Count == 0)
                {
                    var added = new ServerEntry { Server = rule.Server.Trim(), Menu = false, OpenQuery = false, SelectDatabase = false };
                    settings.Servers.Add(added);
                    rows.Add(added);
                }
                foreach (var row in rows) row.Environment = rule.Environment.Trim();
                settings.EnvironmentRules.Remove(rule);
            }
            return moving.Count;
        }

        private static string Registered(Func<string, string> registeredServerName, string name)
        {
            if (registeredServerName == null || string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                return registeredServerName(name.Trim());
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string MachineName()
        {
            try
            {
                return System.Environment.MachineName;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static bool Warns(this EnvironmentDefinition env, DestructiveKind kind)
        {
            switch (kind)
            {
                case DestructiveKind.Delete: return env.WarnOnDelete;
                case DestructiveKind.Drop: return env.WarnOnDrop;
                case DestructiveKind.Truncate: return env.WarnOnTruncate;
                case DestructiveKind.Update: return env.WarnOnUpdate;
                default: return false;
            }
        }
    }
}
