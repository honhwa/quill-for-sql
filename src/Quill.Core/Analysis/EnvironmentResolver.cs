using System;
using System.Linq;
using Quill.Core.Settings;

namespace Quill.Core.Analysis
{
    public static class EnvironmentResolver
    {
        /// <summary>
        /// Finds the environment for a connection. A rule naming both server and database beats one
        /// with a * database, which beats a * server. Unmatched connections get "(Not specified)".
        /// </summary>
        public static EnvironmentDefinition Resolve(QuillSettings settings, string server, string database)
        {
            server = server ?? "";
            database = database ?? "";
            EnvironmentRule best = null;
            int bestScore = -1;
            foreach (var rule in settings.EnvironmentRules)
            {
                int score = 0;
                if (IsWildcard(rule.Server)) score += 0;
                else if (string.Equals(rule.Server.Trim(), server.Trim(), StringComparison.OrdinalIgnoreCase)) score += 2;
                else continue;
                if (IsWildcard(rule.Database)) score += 0;
                else if (string.Equals(rule.Database.Trim(), database.Trim(), StringComparison.OrdinalIgnoreCase)) score += 1;
                else continue;
                if (score > bestScore) { best = rule; bestScore = score; }
            }

            var name = best?.Environment ?? EnvironmentDefinition.NotSpecified;
            return settings.Environments.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? settings.Environments.FirstOrDefault(e => e.Name == EnvironmentDefinition.NotSpecified)
                ?? new EnvironmentDefinition { Name = EnvironmentDefinition.NotSpecified, WarnOnDelete = true, WarnOnDrop = true, WarnOnTruncate = true, WarnOnUpdate = true };
        }

        private static bool IsWildcard(string s) => string.IsNullOrWhiteSpace(s) || s.Trim() == "*";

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
