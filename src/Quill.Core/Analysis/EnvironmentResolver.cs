using System;
using System.Linq;
using Quill.Core.Settings;

namespace Quill.Core.Analysis
{
    public static class EnvironmentResolver
    {
        /// <summary>
        /// Finds the environment for a connection. A rule naming both server and database beats one
        /// with a * database, which beats a * server; an exact name beats a pattern with * or ? wildcards
        /// (see <see cref="EnvironmentMatch"/>), and among equals the first rule wins. ".", "(local)" and
        /// "localhost" match a rule naming this machine. Unmatched connections get "(Not specified)".
        /// </summary>
        public static EnvironmentDefinition Resolve(QuillSettings settings, string server, string database) =>
            Resolve(settings, server, database, MachineName());

        internal static EnvironmentDefinition Resolve(QuillSettings settings, string server, string database, string machineName)
        {
            server = server ?? "";
            database = database ?? "";
            EnvironmentRule best = null;
            int bestScore = -1;
            foreach (var rule in settings.EnvironmentRules ?? Enumerable.Empty<EnvironmentRule>())
            {
                if (rule == null) continue;
                int serverRank = EnvironmentMatch.ServerRank(rule.Server, server, machineName);
                if (serverRank < 0) continue;
                int databaseRank = EnvironmentMatch.DatabaseRank(rule.Database, database);
                if (databaseRank < 0) continue;
                int score = serverRank * 3 + databaseRank;
                if (score > bestScore) { best = rule; bestScore = score; }
            }

            var name = best?.Environment ?? EnvironmentDefinition.NotSpecified;
            return settings.Environments.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? settings.Environments.FirstOrDefault(e => e.Name == EnvironmentDefinition.NotSpecified)
                ?? new EnvironmentDefinition { Name = EnvironmentDefinition.NotSpecified, WarnOnDelete = true, WarnOnDrop = true, WarnOnTruncate = true, WarnOnUpdate = true };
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
