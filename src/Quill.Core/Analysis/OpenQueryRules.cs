using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Settings;

namespace Quill.Core.Analysis
{
    /// <summary>Which databases to open a query window on when Object Explorer connects to a server.</summary>
    public static class OpenQueryRules
    {
        /// <summary>
        /// The databases of the enabled rules whose server matches, in rule order and without repeats; empty
        /// when objectExplorer.openQueryOnConnect is off. Servers match as for environment rules: * and ?
        /// wildcards, a protocol prefix ignored, and "." / "(local)" / "localhost" equal to this machine.
        /// </summary>
        public static List<string> DatabasesFor(QuillSettings settings, string server) =>
            DatabasesFor(settings, server, MachineName());

        internal static List<string> DatabasesFor(QuillSettings settings, string server, string machineName)
        {
            var result = new List<string>();
            var oe = settings?.ObjectExplorer;
            if (oe == null || !oe.OpenQueryOnConnect || string.IsNullOrWhiteSpace(server)) return result;
            foreach (var rule in oe.OpenQueryRules ?? Enumerable.Empty<OpenQueryRule>())
            {
                if (rule == null || !rule.Enabled || string.IsNullOrWhiteSpace(rule.Server) || string.IsNullOrWhiteSpace(rule.Database)) continue;
                if (EnvironmentMatch.ServerRank(rule.Server, server, machineName) == EnvironmentMatch.NoMatch) continue;
                string database = rule.Database.Trim();
                if (!result.Contains(database, StringComparer.OrdinalIgnoreCase)) result.Add(database);
            }
            return result;
        }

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
