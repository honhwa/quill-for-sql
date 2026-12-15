using System;
using System.Collections.Generic;
using System.Linq;

namespace Quill.Core.Completion
{
    public enum DbObjectKind
    {
        Table,
        View,
        Procedure,
        ScalarFunction,
        /// <summary>Inline or multi-statement table-valued function.</summary>
        TableFunction,
        Synonym,
        TableType,
        Trigger,
    }

    public sealed class DbColumn
    {
        public string Name { get; set; } = "";
        /// <summary>Display type, e.g. "nvarchar(50)", "decimal(18, 2)".</summary>
        public string DataType { get; set; } = "";
        public bool Nullable { get; set; }
        public bool IsIdentity { get; set; }
        public bool IsComputed { get; set; }
        public bool IsPrimaryKey { get; set; }
        /// <summary>Part of an index other than the primary key (as a key or included column).</summary>
        public bool IsIndexed { get; set; }
        /// <summary>Has a default constraint (tables only; table types and views leave it false).</summary>
        public bool HasDefault { get; set; }
        /// <summary>
        /// What a foreign key from this column points at, as "Table.Column" ("Schema.Table.Column" in another
        /// schema); null when none does. Filled from the model's foreign keys by <see cref="DatabaseModel.Seal"/>.
        /// </summary>
        public string References { get; set; }
        public override string ToString() => Name + " " + DataType;
    }

    public sealed class DbParameter
    {
        public string Name { get; set; } = "";
        public string DataType { get; set; } = "";
        public bool IsOutput { get; set; }
        public bool HasDefault { get; set; }
        public override string ToString() => Name + " " + DataType + (IsOutput ? " output" : "");
    }

    public sealed class DbObject
    {
        public string Schema { get; set; } = "dbo";
        public string Name { get; set; } = "";
        public DbObjectKind Kind { get; set; }
        public List<DbColumn> Columns { get; set; } = new List<DbColumn>();
        public List<DbParameter> Parameters { get; set; } = new List<DbParameter>();
        /// <summary>Return type of a scalar function.</summary>
        public string ReturnType { get; set; }
        /// <summary>Synonyms: the object they point to, as stored ("[db].[schema].[name]").</summary>
        public string BaseObjectName { get; set; }
        /// <summary>Tables: rows in the heap or clustered index (sys.partitions), when the loader read it.</summary>
        public long? RowCount { get; set; }

        public bool IsRowset => Kind == DbObjectKind.Table || Kind == DbObjectKind.View || Kind == DbObjectKind.TableFunction || Kind == DbObjectKind.Synonym;
        public string FullName => Schema + "." + Name;
        public override string ToString() => $"{Kind} {FullName}";
    }

    public enum DbPrincipalKind
    {
        /// <summary>A database user: SQL, Windows, Microsoft Entra, or mapped to a certificate or key.</summary>
        User,
        /// <summary>A Windows or Microsoft Entra group.</summary>
        Group,
        /// <summary>A database role, including public and the fixed db_* roles.</summary>
        Role,
        ApplicationRole,
    }

    /// <summary>A database principal that permissions and memberships name (sys.database_principals).</summary>
    public sealed class DbPrincipal
    {
        public string Name { get; set; } = "";
        public DbPrincipalKind Kind { get; set; }
        /// <summary>A built-in role: public and the fixed db_* roles.</summary>
        public bool IsBuiltIn { get; set; }
        public override string ToString() => Kind + " " + Name;
    }

    public sealed class DbForeignKey
    {
        public string Name { get; set; } = "";
        public string ParentSchema { get; set; } = "";
        public string ParentTable { get; set; } = "";
        public string ReferencedSchema { get; set; } = "";
        public string ReferencedTable { get; set; } = "";
        /// <summary>Column pairs in key order: (parent column, referenced column).</summary>
        public List<KeyValuePair<string, string>> Columns { get; set; } = new List<KeyValuePair<string, string>>();
    }

    /// <summary>Everything completion needs to know about one database. Built once, then read-only.</summary>
    public sealed class DatabaseModel
    {
        private Dictionary<string, DbObject> _byFullName;
        private Dictionary<string, List<DbObject>> _byName;
        private Dictionary<string, List<DbForeignKey>> _fksByTable;

        public string Name { get; set; } = "";
        public string DefaultSchema { get; set; } = "dbo";
        public List<string> Schemas { get; set; } = new List<string>();
        public List<DbObject> Objects { get; set; } = new List<DbObject>();
        public List<DbForeignKey> ForeignKeys { get; set; } = new List<DbForeignKey>();
        /// <summary>Users and roles for GRANT ... TO, ALTER ROLE ... ADD MEMBER and the like (not sys, INFORMATION_SCHEMA or guest).</summary>
        public List<DbPrincipal> Principals { get; set; } = new List<DbPrincipal>();
        public DateTime LoadedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Call after filling the lists (the loader and tests do).</summary>
        public DatabaseModel Seal()
        {
            _byFullName = new Dictionary<string, DbObject>(StringComparer.OrdinalIgnoreCase);
            _byName = new Dictionary<string, List<DbObject>>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Objects)
            {
                _byFullName[o.Schema + "." + o.Name] = o;
                if (!_byName.TryGetValue(o.Name, out var list)) _byName[o.Name] = list = new List<DbObject>();
                list.Add(o);
            }
            _fksByTable = new Dictionary<string, List<DbForeignKey>>(StringComparer.OrdinalIgnoreCase);
            foreach (var fk in ForeignKeys)
            {
                Add(fk.ParentSchema + "." + fk.ParentTable, fk);
                if (!string.Equals(fk.ParentSchema + "." + fk.ParentTable, fk.ReferencedSchema + "." + fk.ReferencedTable, StringComparison.OrdinalIgnoreCase))
                    Add(fk.ReferencedSchema + "." + fk.ReferencedTable, fk);
            }
            foreach (var fk in ForeignKeys)
            {
                if (!_byFullName.TryGetValue(fk.ParentSchema + "." + fk.ParentTable, out var parent)) continue;
                string target = (string.Equals(fk.ParentSchema, fk.ReferencedSchema, StringComparison.OrdinalIgnoreCase) ? "" : fk.ReferencedSchema + ".") + fk.ReferencedTable;
                foreach (var pair in fk.Columns)
                {
                    var col = parent.Columns.FirstOrDefault(c => string.Equals(c.Name, pair.Key, StringComparison.OrdinalIgnoreCase));
                    if (col != null && col.References == null) col.References = target + "." + pair.Value;
                }
            }
            foreach (var s in Objects.Select(o => o.Schema).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!Schemas.Contains(s, StringComparer.OrdinalIgnoreCase)) Schemas.Add(s);
            return this;

            void Add(string key, DbForeignKey fk)
            {
                if (!_fksByTable.TryGetValue(key, out var l)) _fksByTable[key] = l = new List<DbForeignKey>();
                l.Add(fk);
            }
        }

        private void EnsureSealed()
        {
            if (_byFullName == null) Seal();
        }

        /// <summary>
        /// Resolves a one- or two-part name. Without a schema: the default schema, then dbo, then the only
        /// object with that name in any schema.
        /// </summary>
        public DbObject Find(string schema, string name)
        {
            EnsureSealed();
            if (string.IsNullOrEmpty(name)) return null;
            if (!string.IsNullOrEmpty(schema))
                return _byFullName.TryGetValue(schema + "." + name, out var o) ? o : null;
            if (_byFullName.TryGetValue(DefaultSchema + "." + name, out var d)) return d;
            if (_byFullName.TryGetValue("dbo." + name, out d)) return d;
            return _byName.TryGetValue(name, out var list) && list.Count == 1 ? list[0] : null;
        }

        public IReadOnlyList<DbForeignKey> ForeignKeysOf(DbObject table)
        {
            EnsureSealed();
            if (table == null) return Array.Empty<DbForeignKey>();
            return _fksByTable.TryGetValue(table.Schema + "." + table.Name, out var l) ? (IReadOnlyList<DbForeignKey>)l : Array.Empty<DbForeignKey>();
        }

        public bool HasSchema(string schema) => Schemas.Contains(schema, StringComparer.OrdinalIgnoreCase);

        /// <summary>Is more than one schema using this object name? (then completion must qualify it)</summary>
        public bool IsAmbiguous(string name)
        {
            EnsureSealed();
            return _byName.TryGetValue(name, out var list) && list.Count > 1;
        }
    }

    /// <summary>
    /// What a host gives completion: the model for the query window's database (null while it loads), other
    /// databases on the same server on demand, and object definitions for ALTER expansion.
    /// Implementations must not block for long; return null and load in the background instead.
    /// </summary>
    public interface ICompletionMetadata
    {
        /// <summary>The query window's current database, or null if not loaded (yet).</summary>
        DatabaseModel Current { get; }

        /// <summary>Another database on the same server, or null (and start loading it).</summary>
        DatabaseModel GetDatabase(string name);

        /// <summary>Database names on the server (empty until known).</summary>
        IReadOnlyList<string> DatabaseNames { get; }

        /// <summary>sys.sql_modules definition of a procedure, function, view or trigger, or null.</summary>
        string GetDefinition(string database, string schema, string name);
    }

    /// <summary>Fixed metadata, for tests and tools.</summary>
    public sealed class StaticMetadata : ICompletionMetadata
    {
        private readonly Dictionary<string, DatabaseModel> _databases = new Dictionary<string, DatabaseModel>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public StaticMetadata(DatabaseModel current, params DatabaseModel[] others)
        {
            Current = current?.Seal();
            if (current != null) _databases[current.Name] = current;
            foreach (var d in others) _databases[d.Name] = d.Seal();
        }

        public DatabaseModel Current { get; }
        public IReadOnlyList<string> DatabaseNames => _databases.Keys.ToList();
        public DatabaseModel GetDatabase(string name) => name != null && _databases.TryGetValue(name, out var d) ? d : null;

        public StaticMetadata WithDefinition(string schema, string name, string definition)
        {
            _definitions[schema + "." + name] = definition;
            return this;
        }

        public string GetDefinition(string database, string schema, string name) =>
            _definitions.TryGetValue((schema ?? "dbo") + "." + name, out var d) ? d : null;
    }
}
