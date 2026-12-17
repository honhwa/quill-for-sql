using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.Core.Search
{
    /// <summary>A column of a table or table type, as the catalog has it.</summary>
    public sealed class ScriptColumn
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public bool Nullable { get; set; } = true;
        public bool Identity { get; set; }
        public string Seed { get; set; } = "1";
        public string Increment { get; set; } = "1";
        public string Computed { get; set; }
        public bool Persisted { get; set; }
        public string DefaultName { get; set; }
        public string Default { get; set; }
    }

    /// <summary>A primary key, unique key, foreign key or check constraint of a table.</summary>
    public sealed class ScriptConstraint
    {
        public string Name { get; set; } = "";
        /// <summary>PK, UQ, F or C.</summary>
        public string Type { get; set; } = "";
        /// <summary>CLUSTERED or NONCLUSTERED for keys.</summary>
        public string Index { get; set; }
        public List<string> Columns { get; } = new List<string>();
        public string ReferencedSchema { get; set; }
        public string ReferencedTable { get; set; }
        public List<string> ReferencedColumns { get; } = new List<string>();
        /// <summary>A check constraint's expression.</summary>
        public string Definition { get; set; }
    }

    /// <summary>
    /// The SQL to show (and open) for a <see cref="SearchHit"/>: a module's stored definition, or a script made from
    /// the catalog for what has none (CREATE TABLE with its columns and keys, ALTER TABLE ... ADD CONSTRAINT,
    /// CREATE SYNONYM / SEQUENCE / TYPE, a job's steps). Scripts are for reading: lower case, names bracketed only
    /// where needed (or as <see cref="IdentifierBracketing"/> says).
    /// </summary>
    public static class ObjectPreview
    {
        /// <summary>Everything the scripts need for object @id, in result sets: see <see cref="LoadAsync"/>.</summary>
        public const string DetailsSql =
            "declare @t int = coalesce((select o.parent_object_id from sys.objects o where o.object_id = @id and o.parent_object_id <> 0), @id);\n" +
            // 1: the definition (modules, and check/default constraints)
            "select m.definition from sys.sql_modules m where m.object_id = @id\n" +
            "union all select c.definition from sys.check_constraints c where c.object_id = @id\n" +
            "union all select d.definition from sys.default_constraints d where d.object_id = @id;\n" +
            // 2: columns of the table (or of the constraint's table)
            "select c.name, type_name(c.user_type_id), c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity," +
            " cast(ic.seed_value as nvarchar(40)), cast(ic.increment_value as nvarchar(40)), cc.definition, cc.is_persisted, dc.name, dc.definition, dc.object_id" +
            " from sys.columns c" +
            " left join sys.identity_columns ic on ic.object_id = c.object_id and ic.column_id = c.column_id" +
            " left join sys.computed_columns cc on cc.object_id = c.object_id and cc.column_id = c.column_id" +
            " left join sys.default_constraints dc on dc.parent_object_id = c.object_id and dc.parent_column_id = c.column_id" +
            " where c.object_id = @t order by c.column_id;\n" +
            // 3: keys
            "select k.name, k.type, i.type_desc, col_name(ic.object_id, ic.column_id), ic.is_descending_key, k.object_id" +
            " from sys.key_constraints k join sys.indexes i on i.object_id = k.parent_object_id and i.index_id = k.unique_index_id" +
            " join sys.index_columns ic on ic.object_id = i.object_id and ic.index_id = i.index_id and ic.key_ordinal > 0" +
            " where k.parent_object_id = @t order by case k.type when 'PK' then 0 else 1 end, k.name, ic.key_ordinal;\n" +
            // 4: foreign keys
            "select f.name, col_name(fc.parent_object_id, fc.parent_column_id), object_schema_name(fc.referenced_object_id), object_name(fc.referenced_object_id)," +
            " col_name(fc.referenced_object_id, fc.referenced_column_id), f.object_id" +
            " from sys.foreign_keys f join sys.foreign_key_columns fc on fc.constraint_object_id = f.object_id" +
            " where f.parent_object_id = @t order by f.name, fc.constraint_column_id;\n" +
            // 5: checks
            "select c.name, c.definition, c.object_id from sys.check_constraints c where c.parent_object_id = @t order by c.name;\n" +
            // 6: the table's own name (for a constraint)
            "select object_schema_name(@t), object_name(@t);\n" +
            // 7: a synonym's target
            "select s.base_object_name from sys.synonyms s where s.object_id = @id;";

        public const string SequenceSql =
            "select type_name(s.user_type_id), cast(s.start_value as nvarchar(60)), cast(s.increment as nvarchar(60)) from sys.sequences s where s.object_id = @id";

        public const string AliasTypeSql =
            "select type_name(t.system_type_id), t.max_length, t.precision, t.scale, t.is_nullable from sys.types t where t.user_type_id = @id";

        /// <summary>Reads what the script for <paramref name="hit"/> needs and makes it. Jobs need nothing more.</summary>
        public static async Task<string> LoadAsync(DbConnection connection, SearchHit hit, IdentifierBracketing bracketing, CancellationToken cancel, int timeoutSeconds = 30)
        {
            if (hit.Kind == ObjectKind.Job) return hit.Definition ?? "";
            string type = (hit.Type ?? "").Trim().ToUpperInvariant();
            if (type == "TY")
            {
                using (var cmd = Command(connection, AliasTypeSql, -hit.ObjectId, timeoutSeconds))
                using (var r = await cmd.ExecuteReaderAsync(cancel).ConfigureAwait(false))
                {
                    if (!await r.ReadAsync(cancel).ConfigureAwait(false)) return Missing(hit);
                    string baseType = MetadataLoader.FormatType(r.GetString(0), Convert.ToInt32(r.GetValue(1)), Convert.ToInt32(r.GetValue(2)), Convert.ToInt32(r.GetValue(3)));
                    return AliasTypeScript(hit, baseType, Convert.ToBoolean(r.GetValue(4)), bracketing);
                }
            }
            if (type == "SO")
            {
                using (var cmd = Command(connection, SequenceSql, hit.ObjectId, timeoutSeconds))
                using (var r = await cmd.ExecuteReaderAsync(cancel).ConfigureAwait(false))
                {
                    if (!await r.ReadAsync(cancel).ConfigureAwait(false)) return Missing(hit);
                    return SequenceScript(hit, r.GetString(0), r.GetString(1), r.GetString(2), bracketing);
                }
            }

            string definition = null, tableSchema = null, tableName = null, synonym = null;
            var columns = new List<ScriptColumn>();
            var constraints = new List<ScriptConstraint>();
            var ids = new Dictionary<ScriptConstraint, int>();
            using (var cmd = Command(connection, DetailsSql, hit.ObjectId, timeoutSeconds))
            using (var r = await cmd.ExecuteReaderAsync(cancel).ConfigureAwait(false))
            {
                if (await r.ReadAsync(cancel).ConfigureAwait(false)) definition = Str(r, 0);
                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    var c = new ScriptColumn
                    {
                        Name = Str(r, 0),
                        Type = MetadataLoader.FormatType(Str(r, 1), Int(r, 2), Int(r, 3), Int(r, 4)),
                        Nullable = Bool(r, 5),
                        Identity = Bool(r, 6),
                        Seed = Str(r, 7) ?? "1",
                        Increment = Str(r, 8) ?? "1",
                        Computed = Str(r, 9),
                        Persisted = Bool(r, 10),
                        DefaultName = Str(r, 11),
                        Default = Str(r, 12),
                    };
                    columns.Add(c);
                    if (c.DefaultName != null && Int(r, 13) == hit.ObjectId)
                        constraints.Add(new ScriptConstraint { Name = c.DefaultName, Type = "D", Definition = c.Default, Columns = { c.Name } });
                }
                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    var key = Find(constraints, Str(r, 0), Str(r, 1)?.Trim(), () => new ScriptConstraint { Index = Str(r, 2) });
                    key.Columns.Add(Str(r, 3) + (Bool(r, 4) ? " desc" : ""));
                    ids[key] = Int(r, 5);
                }
                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    var fk = Find(constraints, Str(r, 0), "F", () => new ScriptConstraint { ReferencedSchema = Str(r, 2), ReferencedTable = Str(r, 3) });
                    fk.Columns.Add(Str(r, 1));
                    fk.ReferencedColumns.Add(Str(r, 4));
                    ids[fk] = Int(r, 5);
                }
                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    var check = new ScriptConstraint { Name = Str(r, 0), Type = "C", Definition = Str(r, 1) };
                    constraints.Add(check);
                    ids[check] = Int(r, 2);
                }
                await r.NextResultAsync(cancel).ConfigureAwait(false);
                if (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    tableSchema = Str(r, 0);
                    tableName = Str(r, 1);
                }
                await r.NextResultAsync(cancel).ConfigureAwait(false);
                if (await r.ReadAsync(cancel).ConfigureAwait(false)) synonym = Str(r, 0);
            }

            switch (hit.Kind)
            {
                case ObjectKind.Table:
                    return TableScript(false, hit.Schema, hit.Name, columns, constraints.Where(c => c.Type != "D").ToList(), bracketing);
                case ObjectKind.Type when type == "TT":
                    return TableScript(true, hit.Schema, hit.Name, columns, constraints.Where(c => c.Type != "D").ToList(), bracketing);
                case ObjectKind.Constraint:
                    var own = constraints.FirstOrDefault(c => c.Type == "D" || (ids.TryGetValue(c, out int id) && id == hit.ObjectId))
                        ?? constraints.FirstOrDefault(c => string.Equals(c.Name, hit.Name, StringComparison.OrdinalIgnoreCase));
                    if (own == null && definition != null && (type == "C" || type == "D"))
                        own = new ScriptConstraint { Name = hit.Name, Type = type, Definition = definition };
                    return own == null ? Missing(hit) : ConstraintScript(tableSchema ?? hit.ParentSchema, tableName ?? hit.ParentName, own, bracketing);
                case ObjectKind.Synonym:
                    return synonym == null ? Missing(hit) : "create synonym " + Name(hit.Schema, hit.Name, bracketing) + " for " + synonym + ";";
                default:
                    return definition ?? Missing(hit);
            }
        }

        private static ScriptConstraint Find(List<ScriptConstraint> list, string name, string type, Func<ScriptConstraint> make)
        {
            var found = list.FirstOrDefault(c => c.Type == type && c.Name == name);
            if (found != null) return found;
            found = make();
            found.Name = name ?? "";
            found.Type = type ?? "";
            list.Add(found);
            return found;
        }

        private static string Missing(SearchHit hit) =>
            hit.Definition ?? "-- " + hit.TypeName + " " + hit.DisplayName + ": its definition is not available (encrypted, or no permission to see it).";

        // ---------------------------------------------------------------- scripts

        public static string TableScript(bool tableType, string schema, string name, IList<ScriptColumn> columns, IList<ScriptConstraint> constraints,
            IdentifierBracketing bracketing = IdentifierBracketing.IfRequired)
        {
            var lines = new List<string>();
            foreach (var c in columns)
            {
                var sb = new StringBuilder("    ").Append(Identifiers.Format(c.Name, bracketing));
                if (c.Computed != null)
                {
                    sb.Append(" as ").Append(c.Computed);
                    if (c.Persisted) sb.Append(" persisted");
                }
                else
                {
                    sb.Append(' ').Append(c.Type);
                    if (c.Identity) sb.Append(" identity(").Append(c.Seed).Append(", ").Append(c.Increment).Append(')');
                    sb.Append(c.Nullable ? " null" : " not null");
                    if (c.Default != null)
                    {
                        if (!tableType && c.DefaultName != null) sb.Append(" constraint ").Append(Identifiers.Format(c.DefaultName, bracketing));
                        sb.Append(" default ").Append(c.Default);
                    }
                }
                lines.Add(sb.ToString());
            }
            foreach (var k in constraints) lines.Add("    " + Inline(k, tableType, bracketing));
            var head = (tableType ? "create type " : "create table ") + Name(schema, name, bracketing) + (tableType ? " as table" : "");
            return head + "\n(\n" + string.Join(",\n", lines) + "\n);";
        }

        /// <summary>"constraint PK_Orders primary key clustered (Id)", as it goes inside CREATE TABLE.</summary>
        private static string Inline(ScriptConstraint k, bool tableType, IdentifierBracketing bracketing)
        {
            string named = tableType ? "" : "constraint " + Identifiers.Format(k.Name, bracketing) + " ";
            switch (k.Type)
            {
                case "PK":
                case "UQ":
                    return named + (k.Type == "PK" ? "primary key" : "unique") + (string.IsNullOrEmpty(k.Index) ? "" : " " + k.Index.ToLowerInvariant()) +
                        " (" + Columns(k.Columns, bracketing) + ")";
                case "F":
                    return named + "foreign key (" + Columns(k.Columns, bracketing) + ") references " + Name(k.ReferencedSchema, k.ReferencedTable, bracketing) +
                        " (" + Columns(k.ReferencedColumns, bracketing) + ")";
                case "C":
                    return named + "check " + k.Definition;
                case "D":
                    return named + "default " + k.Definition + " for " + Columns(k.Columns, bracketing);
                default:
                    return named.TrimEnd();
            }
        }

        public static string ConstraintScript(string schema, string table, ScriptConstraint k, IdentifierBracketing bracketing = IdentifierBracketing.IfRequired) =>
            "alter table " + Name(schema, table, bracketing) + " add " + Inline(k, false, bracketing) + ";";

        public static string SequenceScript(SearchHit hit, string type, string start, string increment, IdentifierBracketing bracketing = IdentifierBracketing.IfRequired) =>
            "create sequence " + Name(hit.Schema, hit.Name, bracketing) + " as " + type + " start with " + start + " increment by " + increment + ";";

        public static string AliasTypeScript(SearchHit hit, string baseType, bool nullable, IdentifierBracketing bracketing = IdentifierBracketing.IfRequired) =>
            "create type " + Name(hit.Schema, hit.Name, bracketing) + " from " + baseType + (nullable ? " null" : " not null") + ";";

        private static string Name(string schema, string name, IdentifierBracketing bracketing) =>
            (string.IsNullOrEmpty(schema) ? "" : Identifiers.Format(schema, bracketing) + ".") + Identifiers.Format(name, bracketing);

        /// <summary>Column names; a trailing " desc" stays outside the brackets.</summary>
        private static string Columns(IEnumerable<string> names, IdentifierBracketing bracketing) =>
            string.Join(", ", names.Select(n => n != null && n.EndsWith(" desc", StringComparison.Ordinal)
                ? Identifiers.Format(n.Substring(0, n.Length - 5), bracketing) + " desc"
                : Identifiers.Format(n ?? "", bracketing)));

        // ---------------------------------------------------------------- reading

        private static DbCommand Command(DbConnection connection, string sql, int id, int timeoutSeconds)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = timeoutSeconds;
            var p = cmd.CreateParameter();
            p.ParameterName = "@id";
            p.DbType = DbType.Int32;
            p.Value = id;
            cmd.Parameters.Add(p);
            return cmd;
        }

        private static string Str(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i));

        private static int Int(DbDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i));

        private static bool Bool(DbDataReader r, int i) => !r.IsDBNull(i) && Convert.ToBoolean(r.GetValue(i));
    }
}
