using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Reads a database's schema through any ADO.NET connection (System.Data.SqlClient in SSMS,
    /// Microsoft.Data.SqlClient in the CLI). One round trip; SQL Server 2008 and later.
    /// The connection must already be open with the target database current.
    /// </summary>
    public static class MetadataLoader
    {
        // Result sets, in order: default schema, schemas, objects, columns, parameters, index columns,
        // foreign keys, synonyms, table types, table row counts, principals.
        private const string LoadSql = @"
set nocount on;
select schema_name();
select s.name from sys.schemas s where s.schema_id < 16384 and s.name not in ('sys', 'INFORMATION_SCHEMA', 'guest');
select o.object_id, s.name, o.name, o.type
from sys.objects o
join sys.schemas s on s.schema_id = o.schema_id
where o.is_ms_shipped = 0 and o.type in ('U', 'V', 'P', 'PC', 'FN', 'FS', 'IF', 'TF', 'FT', 'SN', 'TR', 'TA');
select c.object_id, c.name, type_name(c.user_type_id), c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed, c.default_object_id
from sys.columns c
join sys.objects o on o.object_id = c.object_id
where o.is_ms_shipped = 0 and o.type in ('U', 'V', 'IF', 'TF', 'FT')
order by c.object_id, c.column_id;
select p.object_id, p.name, type_name(p.user_type_id), p.max_length, p.precision, p.scale, p.is_output, p.parameter_id, p.has_default_value
from sys.parameters p
join sys.objects o on o.object_id = p.object_id
where o.is_ms_shipped = 0 and o.type in ('P', 'PC', 'FN', 'FS', 'IF', 'TF', 'FT')
order by p.object_id, p.parameter_id;
select distinct ic.object_id, c.name, i.is_primary_key
from sys.indexes i
join sys.index_columns ic on ic.object_id = i.object_id and ic.index_id = i.index_id
join sys.columns c on c.object_id = ic.object_id and c.column_id = ic.column_id
join sys.objects o on o.object_id = i.object_id
where i.type > 0 and i.is_hypothetical = 0 and o.is_ms_shipped = 0 and o.type in ('U', 'V');
select fk.object_id, fk.name, ps.name, po.name, rs.name, ro.name, pc.name, rc.name
from sys.foreign_keys fk
join sys.foreign_key_columns fkc on fkc.constraint_object_id = fk.object_id
join sys.objects po on po.object_id = fk.parent_object_id
join sys.schemas ps on ps.schema_id = po.schema_id
join sys.objects ro on ro.object_id = fk.referenced_object_id
join sys.schemas rs on rs.schema_id = ro.schema_id
join sys.columns pc on pc.object_id = fkc.parent_object_id and pc.column_id = fkc.parent_column_id
join sys.columns rc on rc.object_id = fkc.referenced_object_id and rc.column_id = fkc.referenced_column_id
order by fk.object_id, fkc.constraint_column_id;
select object_id, base_object_name from sys.synonyms;
select tt.type_table_object_id, s.name, tt.name, c.name, type_name(c.user_type_id), c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed
from sys.table_types tt
join sys.schemas s on s.schema_id = tt.schema_id
join sys.columns c on c.object_id = tt.type_table_object_id
where tt.is_user_defined = 1
order by tt.type_table_object_id, c.column_id;
select p.object_id, sum(p.rows)
from sys.partitions p
join sys.objects o on o.object_id = p.object_id
where p.index_id in (0, 1) and o.type = 'U' and o.is_ms_shipped = 0
group by p.object_id;
select p.name, p.type, p.is_fixed_role, p.principal_id
from sys.database_principals p
where p.type in ('S', 'U', 'G', 'E', 'X', 'C', 'K', 'R', 'A')
    and p.name not in ('sys', 'INFORMATION_SCHEMA', 'guest') and p.name not like '##%'
order by p.name;";

        /// <summary>Cheap "did anything change" probe for the refresh timer.</summary>
        public const string ChangeProbeSql =
            "select count(*), max(modify_date) from sys.objects where is_ms_shipped = 0";

        public const string DatabaseNamesSql =
            "select name from sys.databases where state = 0 and has_dbaccess(name) = 1 order by name";

        private const string DefinitionSql =
            "select m.definition from sys.sql_modules m where m.object_id = object_id(@name)";

        public static DatabaseModel Load(DbConnection connection, string databaseName, int commandTimeoutSeconds = 60)
        {
            var model = new DatabaseModel { Name = databaseName ?? connection.Database };
            var byId = new Dictionary<int, DbObject>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = LoadSql;
                cmd.CommandTimeout = commandTimeoutSeconds;
                using (var r = cmd.ExecuteReader())
                {
                    if (r.Read() && !r.IsDBNull(0)) model.DefaultSchema = r.GetString(0);

                    r.NextResult();
                    while (r.Read()) model.Schemas.Add(r.GetString(0));

                    r.NextResult();
                    while (r.Read())
                    {
                        var kind = KindOf(r.GetString(3).Trim());
                        if (kind == null) continue;
                        var o = new DbObject { Schema = r.GetString(1), Name = r.GetString(2), Kind = kind.Value };
                        byId[r.GetInt32(0)] = o;
                        model.Objects.Add(o);
                    }

                    r.NextResult();
                    while (r.Read())
                    {
                        if (!byId.TryGetValue(r.GetInt32(0), out var o)) continue;
                        var column = ReadColumn(r, 1);
                        column.HasDefault = ToInt(r.GetValue(9)) != 0;
                        o.Columns.Add(column);
                    }

                    r.NextResult();
                    while (r.Read())
                    {
                        if (!byId.TryGetValue(r.GetInt32(0), out var o)) continue;
                        string name = r.IsDBNull(1) ? "" : r.GetString(1);
                        string type = FormatType(r.IsDBNull(2) ? "" : r.GetString(2), ToInt(r.GetValue(3)), ToInt(r.GetValue(4)), ToInt(r.GetValue(5)));
                        if (ToInt(r.GetValue(7)) == 0 || name.Length == 0)
                        {
                            // parameter_id 0 is a scalar function's return value.
                            o.ReturnType = type;
                            continue;
                        }
                        o.Parameters.Add(new DbParameter { Name = name, DataType = type, IsOutput = r.GetBoolean(6), HasDefault = !r.IsDBNull(8) && r.GetBoolean(8) });
                    }

                    r.NextResult();
                    while (r.Read())
                    {
                        if (!byId.TryGetValue(r.GetInt32(0), out var o)) continue;
                        var c = o.Columns.FirstOrDefault(x => string.Equals(x.Name, r.GetString(1), StringComparison.OrdinalIgnoreCase));
                        if (c == null) continue;
                        if (r.GetBoolean(2)) c.IsPrimaryKey = true;
                        else c.IsIndexed = true;
                    }

                    r.NextResult();
                    DbForeignKey fk = null;
                    int fkId = 0;
                    while (r.Read())
                    {
                        int id = r.GetInt32(0);
                        if (fk == null || id != fkId)
                        {
                            fk = new DbForeignKey
                            {
                                Name = r.GetString(1),
                                ParentSchema = r.GetString(2),
                                ParentTable = r.GetString(3),
                                ReferencedSchema = r.GetString(4),
                                ReferencedTable = r.GetString(5),
                            };
                            fkId = id;
                            model.ForeignKeys.Add(fk);
                        }
                        fk.Columns.Add(new KeyValuePair<string, string>(r.GetString(6), r.GetString(7)));
                    }

                    r.NextResult();
                    while (r.Read())
                    {
                        if (byId.TryGetValue(r.GetInt32(0), out var o) && !r.IsDBNull(1)) o.BaseObjectName = r.GetString(1);
                    }

                    r.NextResult();
                    DbObject tt = null;
                    int ttId = 0;
                    while (r.Read())
                    {
                        int id = r.GetInt32(0);
                        if (tt == null || id != ttId)
                        {
                            tt = new DbObject { Schema = r.GetString(1), Name = r.GetString(2), Kind = DbObjectKind.TableType };
                            ttId = id;
                            model.Objects.Add(tt);
                        }
                        tt.Columns.Add(ReadColumn(r, 3));
                    }

                    r.NextResult();
                    while (r.Read())
                    {
                        if (byId.TryGetValue(r.GetInt32(0), out var o) && !r.IsDBNull(1)) o.RowCount = Convert.ToInt64(r.GetValue(1));
                    }

                    r.NextResult();
                    while (r.Read())
                    {
                        var kind = PrincipalKindOf(r.GetString(1).Trim());
                        if (kind == null) continue;
                        // public is principal 0; the fixed db_* roles have is_fixed_role set.
                        bool builtIn = kind == DbPrincipalKind.Role && (r.GetBoolean(2) || ToInt(r.GetValue(3)) == 0);
                        model.Principals.Add(new DbPrincipal { Name = r.GetString(0), Kind = kind.Value, IsBuiltIn = builtIn });
                    }
                }
            }
            model.LoadedUtc = DateTime.UtcNow;
            return model.Seal();
        }

        /// <summary>Change probe result: object count and the latest modify_date, as one comparable string.</summary>
        public static string ProbeChanges(DbConnection connection)
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = ChangeProbeSql;
                cmd.CommandTimeout = 15;
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read()) return "";
                    return r.GetValue(0) + "|" + (r.IsDBNull(1) ? "" : ((DateTime)r.GetValue(1)).ToString("o"));
                }
            }
        }

        public static List<string> LoadDatabaseNames(DbConnection connection)
        {
            var names = new List<string>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = DatabaseNamesSql;
                cmd.CommandTimeout = 15;
                using (var r = cmd.ExecuteReader())
                    while (r.Read()) names.Add(r.GetString(0));
            }
            return names;
        }

        /// <summary>The stored definition (CREATE ...) of a module, or null when it is missing or encrypted.</summary>
        public static string LoadDefinition(DbConnection connection, string schema, string name, int commandTimeoutSeconds = 15)
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = DefinitionSql;
                cmd.CommandTimeout = commandTimeoutSeconds;
                var p = cmd.CreateParameter();
                p.ParameterName = "@name";
                p.DbType = DbType.String;
                p.Value = Identifiers.Quote(string.IsNullOrEmpty(schema) ? "dbo" : schema) + "." + Identifiers.Quote(name);
                cmd.Parameters.Add(p);
                var value = cmd.ExecuteScalar();
                return value == null || value is DBNull ? null : (string)value;
            }
        }

        private static DbColumn ReadColumn(DbDataReader r, int at) => new DbColumn
        {
            Name = r.GetString(at),
            DataType = FormatType(r.IsDBNull(at + 1) ? "" : r.GetString(at + 1), ToInt(r.GetValue(at + 2)), ToInt(r.GetValue(at + 3)), ToInt(r.GetValue(at + 4))),
            Nullable = r.GetBoolean(at + 5),
            IsIdentity = r.GetBoolean(at + 6),
            IsComputed = r.GetBoolean(at + 7),
        };

        private static DbObjectKind? KindOf(string type)
        {
            switch (type)
            {
                case "U": return DbObjectKind.Table;
                case "V": return DbObjectKind.View;
                case "P":
                case "PC": return DbObjectKind.Procedure;
                case "FN":
                case "FS": return DbObjectKind.ScalarFunction;
                case "IF":
                case "TF":
                case "FT": return DbObjectKind.TableFunction;
                case "SN": return DbObjectKind.Synonym;
                case "TR":
                case "TA": return DbObjectKind.Trigger;
                default: return null;
            }
        }

        private static DbPrincipalKind? PrincipalKindOf(string type)
        {
            switch (type)
            {
                case "S":
                case "U":
                case "E":
                case "C":
                case "K": return DbPrincipalKind.User;
                case "G":
                case "X": return DbPrincipalKind.Group;
                case "R": return DbPrincipalKind.Role;
                case "A": return DbPrincipalKind.ApplicationRole;
                default: return null;
            }
        }

        private static int ToInt(object v) => v == null || v is DBNull ? 0 : Convert.ToInt32(v);

        /// <summary>"varchar" + max_length 50 -> "varchar(50)"; nvarchar halves; -1 is max.</summary>
        public static string FormatType(string type, int maxLength, int precision, int scale)
        {
            switch ((type ?? "").ToLowerInvariant())
            {
                case "varchar":
                case "char":
                case "varbinary":
                case "binary":
                    return $"{type}({(maxLength < 0 ? "max" : maxLength.ToString())})";
                case "nvarchar":
                case "nchar":
                    return $"{type}({(maxLength < 0 ? "max" : (maxLength / 2).ToString())})";
                case "decimal":
                case "numeric":
                    return $"{type}({precision}, {scale})";
                case "datetime2":
                case "datetimeoffset":
                case "time":
                    return scale == 7 ? type : $"{type}({scale})";
                default:
                    return type ?? "";
            }
        }
    }
}
