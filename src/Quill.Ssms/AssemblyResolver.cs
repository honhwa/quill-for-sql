using System;
using System.IO;
using System.Reflection;
using System.Threading;

namespace Quill.Ssms
{
    /// <summary>
    /// Makes sure Quill.Core and our ScriptDom load from the extension folder. SSMS ships its own (older)
    /// Microsoft.SqlServer.TransactSql.ScriptDom in its probing path (SSMS 19: 16.0 in Extensions\Application);
    /// when the runtime finds that copy first, the bind fails on the version mismatch and only an AssemblyResolve
    /// handler (or the pkgdef BindingPaths entry, which the shell honours the same way) can supply ours.
    /// Must not reference Quill.Core types: it runs before Quill.Core is loaded.
    /// </summary>
    internal static class AssemblyResolver
    {
        private static readonly string[] Private = { "Quill.Core", "Microsoft.SqlServer.TransactSql.ScriptDom" };
        private static int _registered;

        /// <summary>The folder Quill.Ssms.dll was loaded from.</summary>
        public static string Folder { get; } = SafeFolder();

        public static void Register()
        {
            if (Interlocked.Exchange(ref _registered, 1) != 0) return;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        /// <summary>Where the private dependencies actually loaded from (for the log).</summary>
        public static string Describe()
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var n = a.GetName();
                if (Array.IndexOf(Private, n.Name) < 0) continue;
                string location;
                try { location = a.Location; } catch { location = "?"; }
                parts.Add($"{n.Name} {n.Version} from {location}");
            }
            return parts.Count == 0 ? "(none loaded yet)" : string.Join("; ", parts);
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                var wanted = new AssemblyName(args.Name);
                if (Array.IndexOf(Private, wanted.Name) < 0 || Folder == null) return null;

                foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var name = loaded.GetName();
                    if (string.Equals(name.Name, wanted.Name, StringComparison.OrdinalIgnoreCase) &&
                        (wanted.Version == null || name.Version == wanted.Version))
                        return loaded;
                }

                var path = Path.Combine(Folder, wanted.Name + ".dll");
                if (!File.Exists(path)) return null;
                var candidate = AssemblyName.GetAssemblyName(path);
                if (wanted.Version != null && candidate.Version != wanted.Version) return null;
                return Assembly.LoadFrom(path);
            }
            catch
            {
                // Never throw from a resolve handler; the original bind error is reported instead.
                return null;
            }
        }

        private static string SafeFolder()
        {
            try
            {
                return Path.GetDirectoryName(typeof(AssemblyResolver).Assembly.Location);
            }
            catch
            {
                return null;
            }
        }
    }
}
