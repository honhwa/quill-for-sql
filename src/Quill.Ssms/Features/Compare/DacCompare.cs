using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Quill.Ssms.Features.Compare
{
    /// <summary>What a difference does to the target.</summary>
    internal enum CompareAction
    {
        Add,
        Change,
        Delete,
    }

    /// <summary>One object that differs: DacFx's SchemaDifference, read once.</summary>
    internal sealed class DacDifference
    {
        internal object Raw;

        /// <summary>As DacFx names it: [dbo].[Orders].</summary>
        public string Name { get; set; } = "";

        /// <summary>DacFx's type name: Table, Procedure, ScalarFunction, TableType...</summary>
        public string Type { get; set; } = "";

        public CompareAction Action { get; set; }

        /// <summary>A property of the database rather than an object.</summary>
        public bool IsProperty { get; set; }

        public bool Excludable { get; set; } = true;

        /// <summary>DacFx's state, read again after every change (including one can include what it needs).</summary>
        public bool Included { get; set; }

        public override string ToString() => Action + " " + Type + " " + Name;
    }

    /// <summary>
    /// DacFx's schema compare (Microsoft.SqlServer.Dac.Compare: what Visual Studio's Schema Compare runs), from the
    /// copy SSMS ships in Common7\IDE\Extensions\Application. Called through reflection: SSMS 19's copy
    /// (16.0, signed by Microsoft's .NET key) and SSMS 21/22's (170.x, DacFx's own key) are different assemblies
    /// with the same API, and Quill builds without either. Nothing of DacFx is shipped with Quill.
    /// </summary>
    internal static class DacCompare
    {
        private const string ExtensionsName = "Microsoft.SqlServer.Dac.Extensions";
        private const string DacName = "Microsoft.SqlServer.Dac";

        /// <summary>Where DacFx is: SSMS's Extensions\Application (settable for tests outside SSMS).</summary>
        internal static string Folder { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? "", "Extensions", "Application");

        private static Assembly _extensions;
        private static Assembly _dac;

        /// <summary>DacFx's compare assembly, loaded; null with why when it is not there.</summary>
        public static bool Available(out string why)
        {
            why = null;
            try
            {
                Load();
                return true;
            }
            catch (Exception ex)
            {
                why = (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message;
                return false;
            }
        }

        private static void Load()
        {
            if (_extensions != null && _dac != null) return;
            _extensions = LoadOne(ExtensionsName);
            _dac = LoadOne(DacName);
        }

        /// <summary>The copy SSMS has loaded; else SSMS's file, by its full name so it lands where SSMS would load it.</summary>
        private static Assembly LoadOne(string name)
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
            if (loaded != null) return loaded;
            string path = Path.Combine(Folder, name + ".dll");
            if (!File.Exists(path)) throw new FileNotFoundException("This SSMS has no " + name + ".dll in " + Folder, path);
            try
            {
                return Assembly.Load(AssemblyName.GetAssemblyName(path));
            }
            catch (Exception)
            {
                return Assembly.LoadFrom(path);
            }
        }

        private static Type ExtType(string name) =>
            _extensions.GetType(name, true);

        /// <summary>
        /// Compares the source database with the target (connection strings with the database in them), with
        /// <see cref="Options"/>. Slow: DacFx reads both databases' whole schemas.
        /// </summary>
        public static DacCompareResult Compare(string sourceConnectionString, string targetConnectionString, CancellationToken cancel)
        {
            Load();
            var endpointType = ExtType("Microsoft.SqlServer.Dac.Compare.SchemaCompareDatabaseEndpoint");
            var source = Activator.CreateInstance(endpointType, sourceConnectionString);
            var target = Activator.CreateInstance(endpointType, targetConnectionString);
            var comparisonType = ExtType("Microsoft.SqlServer.Dac.Compare.SchemaComparison");
            var comparison = Activator.CreateInstance(comparisonType, source, target);

            var optionsProperty = comparisonType.GetProperty("Options");
            var options = optionsProperty.GetValue(comparison);
            Options(options);
            optionsProperty.SetValue(comparison, options);

            var compare = comparisonType.GetMethod("Compare", new[] { typeof(CancellationToken) });
            object result = compare != null ? Invoke(compare, comparison, cancel) : Invoke(comparisonType.GetMethod("Compare", Type.EmptyTypes), comparison);
            return new DacCompareResult(result);
        }

        /// <summary>
        /// Deploy options for bringing a development copy up to date from a shared server: as Visual Studio's
        /// defaults, except that logins, users, roles, permissions and keys stay as they are (they differ between
        /// servers on purpose), the database's own settings are left alone, and a target on another kind of SQL
        /// Server (an Azure database compared with a local one) is allowed.
        /// </summary>
        private static void Options(object options)
        {
            Set(options, "BlockOnPossibleDataLoss", true);
            Set(options, "IncludeTransactionalScripts", false);
            Set(options, "ScriptDatabaseOptions", false);
            Set(options, "AllowIncompatiblePlatform", true);
            Set(options, "IgnorePermissions", true);
            Set(options, "IgnoreRoleMembership", true);
            Set(options, "IgnoreUserSettingsObjects", true);
            Set(options, "IgnoreLoginSids", true);
            // Which deletes run is what is ticked (none at first): without this, ticked ones would not be scripted.
            Set(options, "DropObjectsNotInSource", true);

            var property = options.GetType().GetProperty("ExcludeObjectTypes");
            var enumType = property?.PropertyType.GetElementType();
            if (enumType == null || !enumType.IsEnum) return;
            var names = new[]
            {
                "Users", "Logins", "Permissions", "RoleMembership", "DatabaseRoles", "ApplicationRoles", "ServerRoleMembership",
                "ServerRoles", "Credentials", "DatabaseScopedCredentials", "LinkedServerLogins", "MasterKeys", "DatabaseEncryptionKeys",
                "Certificates", "AsymmetricKeys", "SymmetricKeys", "Audits", "ServerAuditSpecifications", "DatabaseAuditSpecifications",
            };
            var values = new List<object>();
            if (property.GetValue(options) is Array existing)
                foreach (var v in existing)
                    values.Add(v);
            foreach (var name in names)
            {
                if (!Enum.GetNames(enumType).Contains(name)) continue;
                var value = Enum.Parse(enumType, name);
                if (!values.Contains(value)) values.Add(value);
            }
            var array = Array.CreateInstance(enumType, values.Count);
            for (int i = 0; i < values.Count; i++) array.SetValue(values[i], i);
            property.SetValue(options, array);
        }

        private static void Set(object target, string name, object value)
        {
            var p = target.GetType().GetProperty(name);
            if (p != null && p.CanWrite) p.SetValue(target, value);
        }

        internal static object Invoke(MethodInfo method, object target, params object[] args)
        {
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        internal static object Get(object target, string name) =>
            target?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);
    }

    /// <summary>A comparison's differences, which to include, and the update script for those.</summary>
    internal sealed class DacCompareResult
    {
        private readonly object _result;
        private readonly Type _type;
        private readonly object _lock = new object();

        internal DacCompareResult(object result)
        {
            _result = result;
            _type = result.GetType();
            IsValid = DacCompare.Get(result, "IsValid") as bool? ?? false;
            IsEqual = DacCompare.Get(result, "IsEqual") as bool? ?? false;
            if (_type.GetMethod("GetErrors", Type.EmptyTypes)?.Invoke(result, null) is IEnumerable errors)
                foreach (var e in errors)
                    Errors.Add(Convert.ToString(e));
            if (DacCompare.Get(result, "Differences") is IEnumerable differences)
                foreach (var d in differences)
                    Differences.Add(Read(d));
        }

        public bool IsValid { get; }
        public bool IsEqual { get; }
        public List<string> Errors { get; } = new List<string>();

        /// <summary>The top-level differences: one per object (its columns, keys... are inside).</summary>
        public List<DacDifference> Differences { get; } = new List<DacDifference>();

        private static DacDifference Read(object d)
        {
            var o = DacCompare.Get(d, "SourceObject") ?? DacCompare.Get(d, "TargetObject");
            string action = Convert.ToString(DacCompare.Get(d, "UpdateAction"));
            var item = new DacDifference
            {
                Raw = d,
                Type = Convert.ToString(DacCompare.Get(DacCompare.Get(o, "ObjectType"), "Name") ?? ""),
                Action = action == "Add" ? CompareAction.Add : action == "Delete" ? CompareAction.Delete : CompareAction.Change,
                IsProperty = Convert.ToString(DacCompare.Get(d, "DifferenceType")) == "Property",
                Excludable = DacCompare.Get(d, "IsExcludable") as bool? ?? true,
                Included = DacCompare.Get(d, "Included") as bool? ?? false,
            };
            var parts = DacCompare.Get(DacCompare.Get(o, "Name"), "Parts") as IEnumerable;
            var names = parts?.Cast<object>().Select(p => Convert.ToString(p)).Where(p => !string.IsNullOrEmpty(p)).ToList();
            item.Name = names != null && names.Count > 0
                ? string.Join(".", names.Select(Quote))
                : Convert.ToString(DacCompare.Get(d, "Name") ?? "");
            return item;
        }

        private static string Quote(string part) => "[" + part.Replace("]", "]]") + "]";

        /// <summary>
        /// Includes or excludes it; false when DacFx would not (a table a picked procedure needs). Including also
        /// includes its own parts that are statements of their own (a new table's foreign keys and defaults):
        /// excluding the table excluded them, and including it again does not bring them back.
        /// Read <see cref="Refresh"/> after: including can include what it needs.
        /// </summary>
        public bool SetIncluded(DacDifference item, bool include)
        {
            lock (_lock)
            {
                bool done = Set(item.Raw, include);
                if (done && include) IncludeParts(item.Raw);
                return done;
            }
        }

        private bool Set(object raw, bool include)
        {
            var method = _type.GetMethod(include ? "Include" : "Exclude");
            return DacCompare.Invoke(method, _result, raw) as bool? ?? false;
        }

        private void IncludeParts(object raw)
        {
            if (!(DacCompare.Get(raw, "Children") is IEnumerable children)) return;
            foreach (var child in children)
            {
                if (Convert.ToString(DacCompare.Get(child, "DifferenceType")) != "Object") continue;
                if (DacCompare.Get(child, "IsExcludable") as bool? == true && DacCompare.Get(child, "Included") as bool? == false) Set(child, true);
                IncludeParts(child);
            }
        }

        /// <summary>Reads every difference's included state again.</summary>
        public void Refresh()
        {
            lock (_lock)
            {
                foreach (var d in Differences)
                    d.Included = DacCompare.Get(d.Raw, "Included") as bool? ?? false;
            }
        }

        /// <summary>What including <paramref name="item"/> brings in with it (DacFx's include dependencies).</summary>
        public List<DacDifference> IncludeDependencies(DacDifference item)
        {
            lock (_lock)
            {
                var method = _type.GetMethod("GetIncludeDependencies");
                var found = new List<DacDifference>();
                if (method == null || !(DacCompare.Invoke(method, _result, item.Raw) is IEnumerable dependencies)) return found;
                foreach (var raw in dependencies)
                {
                    var match = Differences.FirstOrDefault(d => ReferenceEquals(d.Raw, raw));
                    if (match != null && !ReferenceEquals(match, item)) found.Add(match);
                }
                return found;
            }
        }

        /// <summary>The object's CREATE script on the source and on the target (null where it is not).</summary>
        public void Scripts(DacDifference item, out string source, out string target)
        {
            lock (_lock)
            {
                source = Script(DacCompare.Get(item.Raw, "SourceObject"));
                target = Script(DacCompare.Get(item.Raw, "TargetObject"));
            }
        }

        /// <summary>Properties that change what code does without showing in its script.</summary>
        private static readonly HashSet<string> NotInScript = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "IsAnsiNullsOn", "IsQuotedIdentifierOn" };

        /// <summary>
        /// A change only in comments, white space, letter case, brackets or semicolons (Quill.Core's Cosmetic),
        /// with no setting that is not in the script (ANSI_NULLS, QUOTED_IDENTIFIER) changed.
        /// </summary>
        public bool IsCosmetic(DacDifference item)
        {
            if (item.Action != CompareAction.Change) return false;
            Scripts(item, out string source, out string target);
            if (source == null || target == null) return false;
            lock (_lock)
                if (Touches(item.Raw)) return false;
            return Quill.Core.Compare.Cosmetic.Same(source, target);
        }

        /// <summary>The settings not in the script that differ (QUOTED_IDENTIFIER, ANSI_NULLS).</summary>
        public List<string> SettingsChanged(DacDifference item)
        {
            var found = new List<string>();
            lock (_lock) Settings(item.Raw, found);
            return found;
        }

        private static void Settings(object difference, List<string> found)
        {
            if (!(DacCompare.Get(difference, "Children") is IEnumerable children)) return;
            foreach (var child in children)
            {
                string name = Convert.ToString(DacCompare.Get(child, "Name") ?? "");
                string setting = name.Equals("IsAnsiNullsOn", StringComparison.OrdinalIgnoreCase) ? "ANSI_NULLS"
                    : name.Equals("IsQuotedIdentifierOn", StringComparison.OrdinalIgnoreCase) ? "QUOTED_IDENTIFIER" : null;
                if (setting != null && !found.Contains(setting)) found.Add(setting);
                Settings(child, found);
            }
        }

        private static bool Touches(object difference)
        {
            if (!(DacCompare.Get(difference, "Children") is IEnumerable children)) return false;
            foreach (var child in children)
            {
                if (NotInScript.Contains(Convert.ToString(DacCompare.Get(child, "Name") ?? ""))) return true;
                if (Touches(child)) return true;
            }
            return false;
        }

        private static string Script(object tsqlObject)
        {
            if (tsqlObject == null) return null;
            try
            {
                return tsqlObject.GetType().GetMethod("GetScript", Type.EmptyTypes)?.Invoke(tsqlObject, null) as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>DacFx's update script for what is included (SQLCMD variables and all); throws with DacFx's reason.</summary>
        public string GenerateScript(string databaseName, CancellationToken cancel)
        {
            lock (_lock)
            {
                var method = _type.GetMethod("GenerateScript", new[] { typeof(string), typeof(CancellationToken) });
                var generated = method != null
                    ? DacCompare.Invoke(method, _result, databaseName, cancel)
                    : DacCompare.Invoke(_type.GetMethod("GenerateScript", new[] { typeof(string) }), _result, databaseName);
                bool success = DacCompare.Get(generated, "Success") as bool? ?? false;
                string script = DacCompare.Get(generated, "Script") as string;
                if (!success || string.IsNullOrEmpty(script))
                {
                    var ex = DacCompare.Get(generated, "Exception") as Exception;
                    string message = DacCompare.Get(generated, "Message") as string;
                    throw new InvalidOperationException(string.IsNullOrEmpty(message) ? ex?.Message ?? "DacFx could not make the script" : message, ex);
                }
                return script;
            }
        }
    }
}
