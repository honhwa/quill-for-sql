using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Quill.Core.Completion;

namespace Quill.Core.Search
{
    /// <summary>A table (or table type) as <see cref="SsmsScript"/> scripts it.</summary>
    public sealed class ScriptTable
    {
        public string Schema { get; set; } = "dbo";
        public string Name { get; set; } = "";
        public bool IsTableType { get; set; }
        public bool AnsiNulls { get; set; } = true;
        public bool QuotedIdentifier { get; set; } = true;
        /// <summary>The filegroup (or partition scheme) of the heap or clustered index; null for none (a table type).</summary>
        public string DataSpace { get; set; }
        public string PartitionColumn { get; set; }
        /// <summary>The filegroup of its text and image data, when it has any.</summary>
        public string TextImage { get; set; }
        public List<ScriptTableColumn> Columns { get; } = new List<ScriptTableColumn>();
        public List<ScriptKey> Keys { get; } = new List<ScriptKey>();
        public List<ScriptForeignKey> ForeignKeys { get; } = new List<ScriptForeignKey>();
        public List<ScriptCheck> Checks { get; } = new List<ScriptCheck>();
        public List<ScriptProperty> Properties { get; } = new List<ScriptProperty>();
    }

    public sealed class ScriptTableColumn
    {
        public string Name { get; set; } = "";
        /// <summary>As SSMS writes it: [int], [nvarchar](max), [decimal](18, 2), [dbo].[Phone].</summary>
        public string Type { get; set; } = "";
        public bool Nullable { get; set; }
        public bool Identity { get; set; }
        public string Seed { get; set; } = "1";
        public string Increment { get; set; } = "1";
        public bool IdentityNotForReplication { get; set; }
        public string Computed { get; set; }
        public bool Persisted { get; set; }
        public bool RowGuid { get; set; }
        public bool Sparse { get; set; }
        public string DefaultName { get; set; }
        public string Default { get; set; }
        public bool DefaultSystemNamed { get; set; }
    }

    /// <summary>A primary key or unique constraint, and its index's options.</summary>
    public sealed class ScriptKey
    {
        public string Name { get; set; } = "";
        public bool Primary { get; set; }
        public bool SystemNamed { get; set; }
        public bool Clustered { get; set; }
        public List<KeyValuePair<string, bool>> Columns { get; } = new List<KeyValuePair<string, bool>>();
        public bool PadIndex { get; set; }
        public bool NoRecompute { get; set; }
        public bool IgnoreDupKey { get; set; }
        public bool AllowRowLocks { get; set; } = true;
        public bool AllowPageLocks { get; set; } = true;
        public int FillFactor { get; set; }
        /// <summary>Null on servers before SQL Server 2019, which do not have the option.</summary>
        public bool? OptimizeForSequentialKey { get; set; }
        public string DataSpace { get; set; } = "PRIMARY";
        public string PartitionColumn { get; set; }
    }

    public sealed class ScriptForeignKey
    {
        public string Name { get; set; } = "";
        public bool SystemNamed { get; set; }
        public List<string> Columns { get; } = new List<string>();
        public string ReferencedSchema { get; set; } = "dbo";
        public string ReferencedTable { get; set; } = "";
        public List<string> ReferencedColumns { get; } = new List<string>();
        /// <summary>NO_ACTION, CASCADE, SET_NULL or SET_DEFAULT (sys.foreign_keys).</summary>
        public string OnDelete { get; set; } = "NO_ACTION";
        public string OnUpdate { get; set; } = "NO_ACTION";
        public bool NotForReplication { get; set; }
        public bool Disabled { get; set; }
        public bool NotTrusted { get; set; }
    }

    public sealed class ScriptCheck
    {
        public string Name { get; set; } = "";
        public bool SystemNamed { get; set; }
        public string Definition { get; set; } = "";
        public bool NotForReplication { get; set; }
        public bool Disabled { get; set; }
        public bool NotTrusted { get; set; }
    }

    /// <summary>An extended property (a description) of the object, or of one of its columns.</summary>
    public sealed class ScriptProperty
    {
        public string Name { get; set; } = "";
        public string Value { get; set; }
        /// <summary>Null for the object's own.</summary>
        public string Column { get; set; }
    }

    /// <summary>
    /// CREATE scripts laid out the way SSMS's Script ... as CREATE To writes them with its default options: USE and
    /// GO, the Object header, SET ANSI_NULLS and QUOTED_IDENTIFIER, bracketed names and types; for a table its
    /// columns, keys inline with their index options and filegroups, then its defaults, foreign keys and checks as
    /// ALTER TABLE statements and its descriptions; for a view, procedure, function or trigger its SQL as stored.
    /// No indexes or triggers of a table, no collations (SSMS leaves them out by default too).
    /// </summary>
    public static class SsmsScript
    {
        private const string Go = "GO";

        // ------------------------------------------------------------------ building

        public static string Table(ScriptTable t, string database, DateTime now)
        {
            var sb = new StringBuilder();
            string name = Q(t.Schema) + "." + Q(t.Name);
            Header(sb, database, t.IsTableType ? "UserDefinedTableType" : "Table", name, now);
            if (t.IsTableType)
            {
                sb.Append("CREATE TYPE ").Append(name).Append(" AS TABLE(\n");
                var items = t.Columns.Select(c => Column(c, true)).ToList();
                items.AddRange(t.Keys.Select(k => Key(k, true)));
                items.AddRange(t.Checks.Select(c => "\tCHECK  (" + c.Definition + ")"));
                sb.Append(string.Join(",\n", items)).Append("\n)\n");
                Batch(sb);
                return sb.ToString();
            }

            sb.Append("SET ANSI_NULLS ").Append(OnOff(t.AnsiNulls)).Append('\n');
            Batch(sb);
            sb.Append("SET QUOTED_IDENTIFIER ").Append(OnOff(t.QuotedIdentifier)).Append('\n');
            Batch(sb);

            sb.Append("CREATE TABLE ").Append(name).Append("(\n");
            var lines = t.Columns.Select(c => Column(c, false)).ToList();
            lines.AddRange(t.Keys.OrderBy(k => k.Primary ? 0 : 1).Select(k => Key(k, false)));
            sb.Append(string.Join(",\n", lines)).Append('\n');
            sb.Append(')');
            if (!string.IsNullOrEmpty(t.DataSpace)) sb.Append(" ON ").Append(Space(t.DataSpace, t.PartitionColumn));
            if (!string.IsNullOrEmpty(t.TextImage)) sb.Append(" TEXTIMAGE_ON ").Append(Q(t.TextImage));
            sb.Append('\n');
            Batch(sb);

            foreach (var c in t.Columns.Where(c => c.Default != null))
            {
                sb.Append("ALTER TABLE ").Append(name).Append(" ADD  ");
                if (!c.DefaultSystemNamed && !string.IsNullOrEmpty(c.DefaultName)) sb.Append("CONSTRAINT ").Append(Q(c.DefaultName)).Append("  ");
                sb.Append("DEFAULT ").Append(c.Default).Append(" FOR ").Append(Q(c.Name)).Append('\n');
                Batch(sb);
            }

            foreach (var fk in t.ForeignKeys)
            {
                sb.Append("ALTER TABLE ").Append(name).Append("  WITH ").Append(fk.NotTrusted || fk.Disabled ? "NOCHECK" : "CHECK").Append(" ADD  ");
                if (!fk.SystemNamed) sb.Append("CONSTRAINT ").Append(Q(fk.Name)).Append(' ');
                sb.Append("FOREIGN KEY(").Append(string.Join(", ", fk.Columns.Select(Q))).Append(")\n");
                sb.Append("REFERENCES ").Append(Q(fk.ReferencedSchema)).Append('.').Append(Q(fk.ReferencedTable))
                    .Append(" (").Append(string.Join(", ", fk.ReferencedColumns.Select(Q))).Append(')');
                if (Action(fk.OnDelete) != null) sb.Append("\nON DELETE ").Append(Action(fk.OnDelete));
                if (Action(fk.OnUpdate) != null) sb.Append("\nON UPDATE ").Append(Action(fk.OnUpdate));
                if (fk.NotForReplication) sb.Append("\nNOT FOR REPLICATION ");
                sb.Append('\n');
                Batch(sb);
                if (!fk.SystemNamed)
                {
                    sb.Append("ALTER TABLE ").Append(name).Append(fk.Disabled ? " NOCHECK" : " CHECK").Append(" CONSTRAINT ").Append(Q(fk.Name)).Append('\n');
                    Batch(sb);
                }
            }

            foreach (var ck in t.Checks)
            {
                sb.Append("ALTER TABLE ").Append(name).Append("  WITH ").Append(ck.NotTrusted || ck.Disabled ? "NOCHECK" : "CHECK").Append(" ADD  ");
                if (!ck.SystemNamed) sb.Append("CONSTRAINT ").Append(Q(ck.Name)).Append(' ');
                sb.Append("CHECK ").Append(ck.NotForReplication ? "NOT FOR REPLICATION " : " ").Append('(').Append(ck.Definition).Append(")\n");
                Batch(sb);
                if (!ck.SystemNamed)
                {
                    sb.Append("ALTER TABLE ").Append(name).Append(ck.Disabled ? " NOCHECK" : " CHECK").Append(" CONSTRAINT ").Append(Q(ck.Name)).Append('\n');
                    Batch(sb);
                }
            }

            Properties(sb, t.Properties, t.Schema, "TABLE", t.Name);
            return sb.ToString();
        }

        /// <summary>A view, procedure, function or trigger: its SQL as stored, between SSMS's SET options and GO.</summary>
        public static string Module(string database, string objectType, string schema, string name, string definition, bool ansiNulls, bool quotedIdentifier,
            DateTime now, IEnumerable<ScriptProperty> properties = null, string level1Type = null, string trailer = null)
        {
            var sb = new StringBuilder();
            Header(sb, database, objectType, string.IsNullOrEmpty(schema) ? Q(name) : Q(schema) + "." + Q(name), now);
            sb.Append("SET ANSI_NULLS ").Append(OnOff(ansiNulls)).Append('\n');
            Batch(sb);
            sb.Append("SET QUOTED_IDENTIFIER ").Append(OnOff(quotedIdentifier)).Append('\n');
            Batch(sb);
            sb.Append((definition ?? "").Replace("\r\n", "\n")).Append('\n');
            Batch(sb);
            if (!string.IsNullOrEmpty(trailer))
            {
                sb.Append(trailer).Append('\n');
                Batch(sb);
            }
            if (properties != null && level1Type != null) Properties(sb, properties.ToList(), schema, level1Type, name);
            return sb.ToString();
        }

        public static string Synonym(string database, string schema, string name, string baseObject, DateTime now)
        {
            var sb = new StringBuilder();
            string full = Q(schema) + "." + Q(name);
            Header(sb, database, "Synonym", full, now);
            sb.Append("CREATE SYNONYM ").Append(full).Append(" FOR ").Append(baseObject).Append('\n');
            Batch(sb);
            return sb.ToString();
        }

        private static void Header(StringBuilder sb, string database, string objectType, string name, DateTime now)
        {
            if (!string.IsNullOrEmpty(database))
            {
                sb.Append("USE ").Append(Q(database)).Append('\n');
                Batch(sb);
            }
            sb.Append("/****** Object:  ").Append(objectType).Append(' ').Append(name)
                .Append("    Script Date: ").Append(now.ToString(CultureInfo.CurrentCulture)).Append(" ******/\n");
        }

        /// <summary>GO and a blank line after the statement just written.</summary>
        private static void Batch(StringBuilder sb) => sb.Append(Go).Append("\n\n");

        private static string Column(ScriptTableColumn c, bool tableType)
        {
            var sb = new StringBuilder("\t").Append(Q(c.Name));
            if (c.Computed != null)
            {
                sb.Append("  AS ").Append(c.Computed);
                if (c.Persisted) sb.Append(" PERSISTED").Append(c.Nullable ? "" : " NOT NULL");
                return sb.ToString();
            }
            sb.Append(' ').Append(c.Type);
            if (c.Identity) sb.Append(" IDENTITY(").Append(c.Seed).Append(',').Append(c.Increment).Append(')').Append(c.IdentityNotForReplication ? " NOT FOR REPLICATION" : "");
            if (c.RowGuid) sb.Append(" ROWGUIDCOL ");
            if (c.Sparse) sb.Append(" SPARSE ");
            sb.Append(c.Nullable ? " NULL" : " NOT NULL");
            if (tableType && c.Default != null) sb.Append(" DEFAULT ").Append(c.Default);
            return sb.ToString();
        }

        private static string Key(ScriptKey k, bool tableType)
        {
            var sb = new StringBuilder(tableType ? "\t" : " ");
            if (!k.SystemNamed && !tableType) sb.Append("CONSTRAINT ").Append(Q(k.Name)).Append(' ');
            sb.Append(k.Primary ? "PRIMARY KEY " : "UNIQUE ").Append(k.Clustered ? "CLUSTERED" : "NONCLUSTERED").Append(" \n(\n");
            sb.Append(string.Join(",\n", k.Columns.Select(c => "\t" + Q(c.Key) + (c.Value ? " DESC" : " ASC")))).Append("\n)");
            if (tableType)
            {
                sb.Append("WITH (IGNORE_DUP_KEY = ").Append(OnOff(k.IgnoreDupKey)).Append(')');
                return sb.ToString();
            }
            var options = new List<string>
            {
                "PAD_INDEX = " + OnOff(k.PadIndex),
                "STATISTICS_NORECOMPUTE = " + OnOff(k.NoRecompute),
                "IGNORE_DUP_KEY = " + OnOff(k.IgnoreDupKey),
                "ALLOW_ROW_LOCKS = " + OnOff(k.AllowRowLocks),
                "ALLOW_PAGE_LOCKS = " + OnOff(k.AllowPageLocks),
            };
            if (k.FillFactor > 0) options.Add("FILLFACTOR = " + k.FillFactor.ToString(CultureInfo.InvariantCulture));
            if (k.OptimizeForSequentialKey != null) options.Add("OPTIMIZE_FOR_SEQUENTIAL_KEY = " + OnOff(k.OptimizeForSequentialKey.Value));
            sb.Append("WITH (").Append(string.Join(", ", options)).Append(')');
            if (!string.IsNullOrEmpty(k.DataSpace)) sb.Append(" ON ").Append(Space(k.DataSpace, k.PartitionColumn));
            return sb.ToString();
        }

        private static void Properties(StringBuilder sb, IList<ScriptProperty> properties, string schema, string level1Type, string name)
        {
            // The columns' first, then the object's own, as SSMS orders them.
            foreach (var p in properties.Where(p => p.Column != null).Concat(properties.Where(p => p.Column == null)))
            {
                sb.Append("EXEC sys.sp_addextendedproperty @name=N").Append(S(p.Name)).Append(", @value=").Append(p.Value == null ? "NULL" : "N" + S(p.Value))
                    .Append(" , @level0type=N'SCHEMA',@level0name=N").Append(S(schema))
                    .Append(", @level1type=N'").Append(level1Type).Append("',@level1name=N").Append(S(name));
                if (p.Column != null) sb.Append(", @level2type=N'COLUMN',@level2name=N").Append(S(p.Column));
                sb.Append('\n');
                Batch(sb);
            }
        }

        private static string Space(string dataSpace, string partitionColumn) =>
            Q(dataSpace) + (string.IsNullOrEmpty(partitionColumn) ? "" : "(" + Q(partitionColumn) + ")");

        private static string Action(string action)
        {
            switch ((action ?? "").ToUpperInvariant())
            {
                case "CASCADE": return "CASCADE";
                case "SET_NULL": return "SET NULL";
                case "SET_DEFAULT": return "SET DEFAULT";
                default: return null;
            }
        }

        private static string OnOff(bool on) => on ? "ON" : "OFF";

        private static string Q(string name) => Identifiers.Quote(name);

        private static string S(string value) => "'" + (value ?? "").Replace("'", "''") + "'";

        /// <summary>
        /// A column's type as SSMS writes it: [int], [nvarchar](50), [varbinary](max), [decimal](18, 2), [datetime2](7),
        /// [float] (53 bits) or [float](24), [xml](CONTENT [dbo].[Schemas]), and an alias type as [schema].[name].
        /// </summary>
        public static string ColumnType(string name, string schema, bool userDefined, int maxLength, int precision, int scale, bool xmlDocument = false, string xmlSchema = null, string xmlCollection = null)
        {
            if (userDefined) return Q(schema) + "." + Q(name);
            string t = Q(name);
            switch ((name ?? "").ToLowerInvariant())
            {
                case "nvarchar":
                case "nchar":
                    return t + "(" + (maxLength == -1 ? "max" : (maxLength / 2).ToString(CultureInfo.InvariantCulture)) + ")";
                case "varchar":
                case "char":
                case "varbinary":
                case "binary":
                    return t + "(" + (maxLength == -1 ? "max" : maxLength.ToString(CultureInfo.InvariantCulture)) + ")";
                case "decimal":
                case "numeric":
                    return t + "(" + precision.ToString(CultureInfo.InvariantCulture) + ", " + scale.ToString(CultureInfo.InvariantCulture) + ")";
                case "datetime2":
                case "time":
                case "datetimeoffset":
                    return t + "(" + scale.ToString(CultureInfo.InvariantCulture) + ")";
                case "float":
                    return precision == 53 || precision == 0 ? t : t + "(" + precision.ToString(CultureInfo.InvariantCulture) + ")";
                case "xml":
                    return string.IsNullOrEmpty(xmlCollection) ? t : t + "(" + (xmlDocument ? "DOCUMENT " : "CONTENT ") + Q(xmlSchema) + "." + Q(xmlCollection) + ")";
                default:
                    return t;
            }
        }

        // ------------------------------------------------------------------ reading

        public const string TableSql = @"
select objectproperty(o.object_id, 'IsAnsiNullsOn'), objectproperty(o.object_id, 'IsQuotedIdentOn'), ds.name, ds.type, lds.name,
    (select top (1) c.name from sys.index_columns x join sys.columns c on c.object_id = x.object_id and c.column_id = x.column_id
     where x.object_id = o.object_id and x.index_id = i.index_id and x.partition_ordinal = 1)
from sys.objects o
left join sys.indexes i on i.object_id = o.object_id and i.index_id in (0, 1)
left join sys.data_spaces ds on ds.data_space_id = i.data_space_id
left join sys.tables tb on tb.object_id = o.object_id
left join sys.data_spaces lds on lds.data_space_id = tb.lob_data_space_id and tb.lob_data_space_id <> 0
where o.object_id = @id;

select c.name, t.name, schema_name(t.schema_id), t.is_user_defined, c.max_length, c.precision, c.scale, c.is_nullable,
    c.is_identity, cast(ic.seed_value as nvarchar(40)), cast(ic.increment_value as nvarchar(40)), ic.is_not_for_replication,
    cc.definition, cc.is_persisted, c.is_rowguidcol, c.is_sparse, dc.name, dc.definition, dc.is_system_named,
    c.is_xml_document, schema_name(xsc.schema_id), xsc.name
from sys.columns c
join sys.types t on t.user_type_id = c.user_type_id
left join sys.identity_columns ic on ic.object_id = c.object_id and ic.column_id = c.column_id
left join sys.computed_columns cc on cc.object_id = c.object_id and cc.column_id = c.column_id
left join sys.default_constraints dc on dc.parent_object_id = c.object_id and dc.parent_column_id = c.column_id
left join sys.xml_schema_collections xsc on xsc.xml_collection_id = c.xml_collection_id and c.xml_collection_id <> 0
where c.object_id = @id
order by c.column_id;

select kc.name, kc.type, kc.is_system_named, i.type, i.is_padded, st.no_recompute, i.ignore_dup_key, i.allow_row_locks, i.allow_page_locks,
    i.fill_factor, ds.name,
    (select top (1) c.name from sys.index_columns x join sys.columns c on c.object_id = x.object_id and c.column_id = x.column_id
     where x.object_id = i.object_id and x.index_id = i.index_id and x.partition_ordinal = 1),
    i.*
from sys.key_constraints kc
join sys.indexes i on i.object_id = kc.parent_object_id and i.index_id = kc.unique_index_id
left join sys.stats st on st.object_id = i.object_id and st.stats_id = i.index_id
left join sys.data_spaces ds on ds.data_space_id = i.data_space_id
where kc.parent_object_id = @id;

select kc.name, c.name, ic.is_descending_key
from sys.key_constraints kc
join sys.index_columns ic on ic.object_id = kc.parent_object_id and ic.index_id = kc.unique_index_id and ic.key_ordinal > 0
join sys.columns c on c.object_id = ic.object_id and c.column_id = ic.column_id
where kc.parent_object_id = @id
order by kc.name, ic.key_ordinal;

select fk.name, fk.is_system_named, schema_name(r.schema_id), r.name, fk.delete_referential_action_desc, fk.update_referential_action_desc,
    fk.is_not_for_replication, fk.is_disabled, fk.is_not_trusted
from sys.foreign_keys fk
join sys.objects r on r.object_id = fk.referenced_object_id
where fk.parent_object_id = @id
order by fk.name;

select fk.name, pc.name, rc.name
from sys.foreign_keys fk
join sys.foreign_key_columns fkc on fkc.constraint_object_id = fk.object_id
join sys.columns pc on pc.object_id = fkc.parent_object_id and pc.column_id = fkc.parent_column_id
join sys.columns rc on rc.object_id = fkc.referenced_object_id and rc.column_id = fkc.referenced_column_id
where fk.parent_object_id = @id
order by fk.name, fkc.constraint_column_id;

select name, is_system_named, definition, is_not_for_replication, is_disabled, is_not_trusted
from sys.check_constraints
where parent_object_id = @id
order by name;

select ep.name, convert(nvarchar(4000), ep.value), c.name
from sys.extended_properties ep
left join sys.columns c on c.object_id = ep.major_id and c.column_id = ep.minor_id
where ep.class = 1 and ep.major_id = @id and (ep.minor_id = 0 or c.name is not null)
order by ep.minor_id, ep.name;";

        public const string ModuleSql = @"
select m.definition, m.uses_ansi_nulls, m.uses_quoted_identifier, t.is_disabled, t.parent_class
from sys.sql_modules m
left join sys.triggers t on t.object_id = m.object_id
where m.object_id = @id;

select ep.name, convert(nvarchar(4000), ep.value)
from sys.extended_properties ep
where ep.class = 1 and ep.major_id = @id and ep.minor_id = 0
order by ep.name;";

        public const string SynonymSql = "select base_object_name from sys.synonyms where object_id = @id";

        /// <summary>
        /// Reads what the script of <paramref name="hit"/> needs (a table, table type, view, procedure, function, trigger
        /// or synonym; its ObjectId and Type) and makes it. Null for other kinds.
        /// </summary>
        public static async Task<string> LoadAsync(DbConnection connection, string database, SearchHit hit, DateTime now, CancellationToken cancel, int timeoutSeconds = 30)
        {
            string type = (hit.Type ?? "").Trim().ToUpperInvariant();
            switch (type)
            {
                case "U":
                case "TT":
                    return Table(await ReadTableAsync(connection, hit, type == "TT", cancel, timeoutSeconds).ConfigureAwait(false), database, now);
                case "SN":
                    using (var cmd = Command(connection, SynonymSql, hit.ObjectId, timeoutSeconds))
                    {
                        var target = await cmd.ExecuteScalarAsync(cancel).ConfigureAwait(false);
                        return target == null || target is DBNull ? null : Synonym(database, hit.Schema, hit.Name, Convert.ToString(target, CultureInfo.InvariantCulture), now);
                    }
                case "V":
                case "P":
                case "FN":
                case "IF":
                case "TF":
                case "TR":
                    return await ReadModuleAsync(connection, database, hit, type, now, cancel, timeoutSeconds).ConfigureAwait(false);
                default:
                    return null;
            }
        }

        private static async Task<string> ReadModuleAsync(DbConnection connection, string database, SearchHit hit, string type, DateTime now, CancellationToken cancel, int timeoutSeconds)
        {
            string definition = null;
            bool ansiNulls = true, quoted = true, disabled = false, ddl = false;
            var properties = new List<ScriptProperty>();
            using (var cmd = Command(connection, ModuleSql, hit.ObjectId, timeoutSeconds))
            using (var r = await cmd.ExecuteReaderAsync(cancel).ConfigureAwait(false))
            {
                if (!await r.ReadAsync(cancel).ConfigureAwait(false)) return null;
                definition = Str(r, 0);
                ansiNulls = Bool(r, 1);
                quoted = Bool(r, 2);
                disabled = Bool(r, 3);
                ddl = !r.IsDBNull(4) && Convert.ToInt32(r.GetValue(4), CultureInfo.InvariantCulture) == 0;
                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                    properties.Add(new ScriptProperty { Name = Str(r, 0), Value = Str(r, 1) });
            }
            if (definition == null) return null;

            string objectType, level1 = null, trailer = null;
            switch (type)
            {
                case "V": objectType = "View"; level1 = "VIEW"; break;
                case "P": objectType = "StoredProcedure"; level1 = "PROCEDURE"; break;
                case "TR":
                    objectType = ddl ? "DdlTrigger" : "Trigger";
                    string state = disabled ? "DISABLE" : "ENABLE";
                    trailer = ddl
                        ? state + " TRIGGER " + Q(hit.Name) + " ON DATABASE"
                        : "ALTER TABLE " + Q(hit.ParentSchema) + "." + Q(hit.ParentName) + " " + state + " TRIGGER " + Q(hit.Name);
                    break;
                default: objectType = "UserDefinedFunction"; level1 = "FUNCTION"; break;
            }
            return Module(database, objectType, ddl ? null : hit.Schema, hit.Name, definition, ansiNulls, quoted, now, properties, level1, trailer);
        }

        private static async Task<ScriptTable> ReadTableAsync(DbConnection connection, SearchHit hit, bool tableType, CancellationToken cancel, int timeoutSeconds)
        {
            var t = new ScriptTable { Schema = hit.Schema, Name = hit.Name, IsTableType = tableType };
            var keys = new Dictionary<string, ScriptKey>(StringComparer.Ordinal);
            var fks = new Dictionary<string, ScriptForeignKey>(StringComparer.Ordinal);
            using (var cmd = Command(connection, TableSql, hit.ObjectId, timeoutSeconds))
            using (var r = await cmd.ExecuteReaderAsync(cancel).ConfigureAwait(false))
            {
                if (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    t.AnsiNulls = r.IsDBNull(0) || Convert.ToInt32(r.GetValue(0), CultureInfo.InvariantCulture) == 1;
                    t.QuotedIdentifier = r.IsDBNull(1) || Convert.ToInt32(r.GetValue(1), CultureInfo.InvariantCulture) == 1;
                    if (!tableType)
                    {
                        t.DataSpace = Str(r, 2);
                        t.PartitionColumn = (Str(r, 3) ?? "").Trim() == "PS" ? Str(r, 5) : null;
                        t.TextImage = Str(r, 4);
                    }
                }

                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    t.Columns.Add(new ScriptTableColumn
                    {
                        Name = Str(r, 0),
                        Type = ColumnType(Str(r, 1), Str(r, 2), Bool(r, 3), Int(r, 4), Int(r, 5), Int(r, 6), Bool(r, 19), Str(r, 20), Str(r, 21)),
                        Nullable = Bool(r, 7),
                        Identity = Bool(r, 8),
                        Seed = Str(r, 9) ?? "1",
                        Increment = Str(r, 10) ?? "1",
                        IdentityNotForReplication = Bool(r, 11),
                        Computed = Str(r, 12),
                        Persisted = Bool(r, 13),
                        RowGuid = Bool(r, 14),
                        Sparse = Bool(r, 15),
                        DefaultName = Str(r, 16),
                        Default = Str(r, 17),
                        DefaultSystemNamed = Bool(r, 18),
                    });
                }

                await r.NextResultAsync(cancel).ConfigureAwait(false);
                int sequential = -1;
                for (int i = 12; i < r.FieldCount; i++)
                    if (string.Equals(r.GetName(i), "optimize_for_sequential_key", StringComparison.OrdinalIgnoreCase)) sequential = i;
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    var k = new ScriptKey
                    {
                        Name = Str(r, 0),
                        Primary = (Str(r, 1) ?? "").Trim() == "PK",
                        SystemNamed = Bool(r, 2),
                        Clustered = Int(r, 3) == 1,
                        PadIndex = Bool(r, 4),
                        NoRecompute = Bool(r, 5),
                        IgnoreDupKey = Bool(r, 6),
                        AllowRowLocks = Bool(r, 7),
                        AllowPageLocks = Bool(r, 8),
                        FillFactor = Int(r, 9),
                        DataSpace = Str(r, 10),
                        PartitionColumn = Str(r, 11),
                        OptimizeForSequentialKey = sequential >= 0 && !r.IsDBNull(sequential) ? Bool(r, sequential) : (bool?)null,
                    };
                    keys[k.Name] = k;
                    t.Keys.Add(k);
                }

                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                    if (keys.TryGetValue(Str(r, 0) ?? "", out var k)) k.Columns.Add(new KeyValuePair<string, bool>(Str(r, 1), Bool(r, 2)));

                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    var fk = new ScriptForeignKey
                    {
                        Name = Str(r, 0),
                        SystemNamed = Bool(r, 1),
                        ReferencedSchema = Str(r, 2),
                        ReferencedTable = Str(r, 3),
                        OnDelete = Str(r, 4),
                        OnUpdate = Str(r, 5),
                        NotForReplication = Bool(r, 6),
                        Disabled = Bool(r, 7),
                        NotTrusted = Bool(r, 8),
                    };
                    fks[fk.Name] = fk;
                    t.ForeignKeys.Add(fk);
                }

                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    if (!fks.TryGetValue(Str(r, 0) ?? "", out var fk)) continue;
                    fk.Columns.Add(Str(r, 1));
                    fk.ReferencedColumns.Add(Str(r, 2));
                }

                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                {
                    t.Checks.Add(new ScriptCheck
                    {
                        Name = Str(r, 0),
                        SystemNamed = Bool(r, 1),
                        Definition = Str(r, 2) ?? "",
                        NotForReplication = Bool(r, 3),
                        Disabled = Bool(r, 4),
                        NotTrusted = Bool(r, 5),
                    });
                }

                await r.NextResultAsync(cancel).ConfigureAwait(false);
                while (await r.ReadAsync(cancel).ConfigureAwait(false))
                    if (!tableType) t.Properties.Add(new ScriptProperty { Name = Str(r, 0), Value = Str(r, 1), Column = Str(r, 2) });
            }
            return t;
        }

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

        private static string Str(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);

        private static int Int(DbDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);

        private static bool Bool(DbDataReader r, int i) => !r.IsDBNull(i) && Convert.ToBoolean(r.GetValue(i), CultureInfo.InvariantCulture);
    }
}
