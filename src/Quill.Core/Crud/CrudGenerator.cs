using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.Core.Crud
{
    /// <summary>
    /// Generate CRUD Procedures: select, insert, update and delete procedures for one table, from the CRUD
    /// settings' names and templates.
    ///
    /// Column rules:
    /// - identity, computed and rowversion (timestamp) columns are never inserted or updated;
    /// - the row key is the primary key; without one, the identity column; without that, there is no key:
    ///   select returns every row, insert cannot return the new row, update and delete are skipped (noted);
    /// - insert parameters of nullable columns without a default constraint default to null (leaving them out
    ///   is then the same as leaving the column out of an INSERT); select parameters default to null when
    ///   "return all data if input parameters are null" is on.
    /// </summary>
    public sealed class CrudGenerator
    {
        private readonly CrudSettings _settings;
        private readonly IdentifierBracketing _bracketing;

        public CrudGenerator(CrudSettings settings, IdentifierBracketing bracketing = IdentifierBracketing.IfRequired)
        {
            _settings = settings ?? new CrudSettings();
            _bracketing = bracketing;
        }

        /// <summary>
        /// The script, formatted through <paramref name="format"/> (the active profile's Format Document) when given.
        /// <paramref name="database"/>, when given, adds a USE at the top so the script runs in the right database.
        /// </summary>
        public CrudResult Generate(DbObject table, string database = null, Func<string, FormatResult> format = null)
        {
            var result = GenerateRaw(table, database);
            if (!result.Success || format == null) return result;

            var formatted = format(result.Script);
            if (formatted != null)
            {
                if (formatted.Success) result.Script = formatted.ApplyTo(result.Script);
                if (formatted.Diagnostics.Count > 0)
                {
                    result.Diagnostics = formatted.Diagnostics;
                    result.Message += " - the script has syntax errors (check the CRUD templates): " + FormatResult.Describe(formatted.Diagnostics);
                }
            }
            return result;
        }

        private CrudResult GenerateRaw(DbObject table, string database)
        {
            if (table == null) return CrudResult.Failed("No table.");
            string title = table.Schema + "." + table.Name;
            if (table.Kind != DbObjectKind.Table) return CrudResult.Failed($"{title} is a {KindName(table.Kind)}, not a table.");
            if (table.Columns.Count == 0) return CrudResult.Failed($"No columns are known for {title}.");

            var pages = new (CrudOperation op, CrudProcedureSettings page)[]
            {
                (CrudOperation.Select, _settings.Select),
                (CrudOperation.Insert, _settings.Insert),
                (CrudOperation.Update, _settings.Update),
                (CrudOperation.Delete, _settings.Delete),
            };
            if (!pages.Any(p => p.page != null && p.page.Enabled))
                return CrudResult.Failed("Every CRUD procedure is switched off (crud.select/insert/update/delete.enabled in settings.json).");

            var model = new TableModel(table, _settings.ColumnOrder);
            var result = new CrudResult { Success = true };
            if (model.Key.Count > 0 && !model.HasPrimaryKey)
                result.Notes.Add($"{title} has no primary key; the identity column {model.Key[0].Name} is used as the row key.");

            var body = new StringBuilder();
            foreach (var (op, page) in pages)
            {
                if (page == null || !page.Enabled) continue;
                var name = ProcedureName(op, page, table);
                string display = name.schema + "." + name.name;
                var vars = Variables(op, model, name.schema, name.name, out string skip, out string note);
                if (skip != null)
                {
                    result.Notes.Add($"{display} was not generated: {skip}");
                    continue;
                }
                if (note != null) result.Notes.Add($"{display} {note}");
                if (body.Length > 0) body.Append('\n');
                body.Append(CrudTemplate.Render(CrudTemplates.For(op, page), vars, _bracketing).TrimEnd('\n', ' ', '\t')).Append('\n');
                result.Procedures.Add(display);
            }

            var script = new StringBuilder();
            foreach (var n in result.Notes) script.Append("-- ").Append(n).Append('\n');
            if (result.Notes.Count > 0) script.Append('\n');
            if (!string.IsNullOrEmpty(database)) script.Append("use ").Append(Identifiers.Format(database, _bracketing)).Append(";\ngo\n\n");
            script.Append(body);
            result.Script = script.ToString().Replace("\n", "\r\n");

            result.Message = result.Procedures.Count == 0
                ? $"No procedures generated for {title}: {string.Join("; ", result.Notes)}"
                : $"Generated {result.Procedures.Count} procedure{(result.Procedures.Count == 1 ? "" : "s")} for {title}" +
                  (result.Notes.Count > 0 ? $" ({result.Notes.Count} note{(result.Notes.Count == 1 ? "" : "s")} at the top)" : "");
            if (result.Procedures.Count == 0) result.Success = false;
            return result;
        }

        // ------------------------------------------------------------------ names

        /// <summary>
        /// The procedure's schema and name from the page's name template. A dot in the template (outside brackets)
        /// separates a schema; otherwise the procedure goes into the table's schema.
        /// </summary>
        internal static (string schema, string name) ProcedureName(CrudOperation op, CrudProcedureSettings page, DbObject table)
        {
            string template = string.IsNullOrWhiteSpace(page?.Name) ? "usp_$table$_" + op : page.Name.Trim();
            var vars = new Dictionary<string, object> { ["schema"] = table.Schema, ["table"] = table.Name };
            var parts = SplitName(template).Select(p => Identifiers.Unquote(CrudTemplate.Render(p, vars, IdentifierBracketing.IfRequired).Trim())).ToList();
            string name = parts[parts.Count - 1];
            string schema = parts.Count > 1 ? parts[parts.Count - 2] : "";
            if (name.Length == 0) name = "usp_" + table.Name + "_" + op;
            if (schema.Length == 0) schema = table.Schema;
            return (schema, name);
        }

        private static List<string> SplitName(string template)
        {
            var parts = new List<string>();
            var cur = new StringBuilder();
            bool bracket = false;
            foreach (char c in template)
            {
                if (c == '[') bracket = true;
                else if (c == ']') bracket = false;
                if (c == '.' && !bracket)
                {
                    parts.Add(cur.ToString());
                    cur.Clear();
                    continue;
                }
                cur.Append(c);
            }
            parts.Add(cur.ToString());
            return parts;
        }

        // ------------------------------------------------------------------ template values

        private Dictionary<string, object> Variables(CrudOperation op, TableModel m, string procSchema, string procName, out string skip, out string note)
        {
            skip = null;
            note = null;
            string title = m.Table.Schema + "." + m.Table.Name;
            var vars = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["schema"] = m.Table.Schema,
                ["table"] = m.Table.Name,
                ["procedureSchema"] = procSchema,
                ["procedure"] = procName,
                ["columns"] = string.Join(", ", m.Columns.Select(Id)),
                ["parameters"] = "",
                ["where"] = "",
                ["insertColumns"] = "",
                ["values"] = "",
                ["assignments"] = "",
                ["select"] = false,
            };

            switch (op)
            {
                case CrudOperation.Select:
                {
                    bool allIfNull = _settings.Select?.ReturnAllIfParametersNull ?? true;
                    vars["select"] = allIfNull;
                    vars["parameters"] = Parameters(m, m.Key, c => allIfNull);
                    vars["where"] = string.Join(" and ", m.Key.Select(c =>
                        allIfNull ? $"({Id(c)} = {m.Param(c)} or {m.Param(c)} is null)" : $"{Id(c)} = {m.Param(c)}"));
                    if (m.Key.Count == 0) note = $"has no parameters and returns every row: {title} has no primary key.";
                    break;
                }
                case CrudOperation.Insert:
                {
                    var insert = m.Columns.Where(TableModel.Writable).ToList();
                    vars["parameters"] = Parameters(m, insert, c => c.Nullable && !c.HasDefault);
                    vars["insertColumns"] = string.Join(", ", insert.Select(Id));
                    vars["values"] = string.Join(", ", insert.Select(m.Param));
                    vars["select"] = _settings.Insert?.ReturnInsertedRow ?? true;
                    string where = InsertedRowCondition(m);
                    vars["where"] = where;
                    if (where.Length == 0 && (bool)vars["select"])
                        note = m.Key.Count == 0
                            ? $"does not return the new row: {title} has no primary key."
                            : $"does not return the new row: a key column of {title} is computed or a rowversion.";
                    break;
                }
                case CrudOperation.Update:
                {
                    if (m.Key.Count == 0)
                    {
                        skip = $"{title} has no primary key.";
                        break;
                    }
                    var set = m.Columns.Where(c => !m.IsKey(c) && TableModel.Writable(c)).ToList();
                    if (set.Count == 0)
                    {
                        skip = $"{title} has no columns to update outside its key.";
                        break;
                    }
                    vars["parameters"] = Parameters(m, m.Columns.Where(c => m.IsKey(c) || set.Contains(c)), c => false);
                    vars["assignments"] = string.Join(", ", set.Select(c => $"{Id(c)} = {m.Param(c)}"));
                    vars["where"] = KeyCondition(m);
                    vars["select"] = _settings.Update?.ReturnUpdatedRow ?? true;
                    break;
                }
                case CrudOperation.Delete:
                {
                    if (m.Key.Count == 0)
                    {
                        skip = $"{title} has no primary key.";
                        break;
                    }
                    vars["parameters"] = Parameters(m, m.Key, c => false);
                    vars["where"] = KeyCondition(m);
                    break;
                }
            }
            return vars;
        }

        private string Id(DbColumn c) => Identifiers.Format(c.Name, _bracketing);

        private string KeyCondition(TableModel m) => string.Join(" and ", m.Key.Select(c => $"{Id(c)} = {m.Param(c)}"));

        /// <summary>Finds the row an insert just added: identity = scope_identity(), other key columns = their parameter.</summary>
        private string InsertedRowCondition(TableModel m)
        {
            if (m.Key.Count == 0) return "";
            var parts = new List<string>();
            foreach (var c in m.Key)
            {
                if (c.IsIdentity) parts.Add($"{Id(c)} = scope_identity()");
                else if (TableModel.Writable(c)) parts.Add($"{Id(c)} = {m.Param(c)}");
                else return "";
            }
            return string.Join(" and ", parts);
        }

        /// <summary>One declaration per line: "@Name nvarchar(50) = null,".</summary>
        private static string Parameters(TableModel m, IEnumerable<DbColumn> columns, Func<DbColumn, bool> optional) =>
            string.Join(",\n", columns.Select(c => $"{m.Param(c)} {DataType(c)}{(optional(c) ? " = null" : "")}"));

        private static string DataType(DbColumn c) => string.IsNullOrWhiteSpace(c.DataType) ? "sql_variant" : c.DataType;

        private static string KindName(DbObjectKind kind)
        {
            switch (kind)
            {
                case DbObjectKind.ScalarFunction: return "function";
                case DbObjectKind.TableFunction: return "table-valued function";
                case DbObjectKind.TableType: return "table type";
                default: return kind.ToString().ToLowerInvariant();
            }
        }

        // ------------------------------------------------------------------ table shape

        /// <summary>The table's columns in the configured order, its key, and a parameter name per column.</summary>
        private sealed class TableModel
        {
            private readonly Dictionary<DbColumn, string> _params = new Dictionary<DbColumn, string>();

            public TableModel(DbObject table, CrudColumnOrder order)
            {
                Table = table;
                Columns = order == CrudColumnOrder.Alphabetical
                    ? table.Columns.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList()
                    : table.Columns.ToList();
                Key = Columns.Where(c => c.IsPrimaryKey).ToList();
                HasPrimaryKey = Key.Count > 0;
                if (!HasPrimaryKey)
                {
                    var identity = Columns.FirstOrDefault(c => c.IsIdentity);
                    if (identity != null) Key.Add(identity);
                }
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in table.Columns) _params[c] = ParameterName(c.Name, taken);
            }

            public DbObject Table { get; }
            public List<DbColumn> Columns { get; }
            public List<DbColumn> Key { get; }
            public bool HasPrimaryKey { get; }

            public bool IsKey(DbColumn c) => Key.Contains(c);

            public string Param(DbColumn c) => _params[c];

            /// <summary>Identity, computed and rowversion columns are never written.</summary>
            public static bool Writable(DbColumn c) => !c.IsIdentity && !c.IsComputed && !IsRowVersion(c);

            public static bool IsRowVersion(DbColumn c) =>
                string.Equals(c.DataType, "timestamp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.DataType, "rowversion", StringComparison.OrdinalIgnoreCase);

            /// <summary>"@" + the column name with characters a variable cannot hold replaced by _, unique per procedure.</summary>
            internal static string ParameterName(string column, HashSet<string> taken)
            {
                var sb = new StringBuilder();
                foreach (char ch in column ?? "")
                    sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
                string name = sb.ToString();
                if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_')) name = "_" + name;
                if (name.Length > 120) name = name.Substring(0, 120);
                string candidate = name;
                for (int n = 2; !taken.Add(candidate); n++) candidate = name + n;
                return "@" + candidate;
            }
        }
    }
}
