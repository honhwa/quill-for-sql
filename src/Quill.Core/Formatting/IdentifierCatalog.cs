using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Quill.Core.Completion;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// Names as the database spells them, for the text case option "Identifier case: as in database"
    /// (<see cref="Settings.CaseStyle.AsDeclared"/>). Built from a host's already loaded metadata and only
    /// read by the formatter, so one instance can serve any number of format calls on any thread.
    /// A name the catalog does not know, or knows with more than one spelling, keeps the case it was typed in.
    /// </summary>
    public sealed class IdentifierCatalog
    {
        private static readonly ConditionalWeakTable<DatabaseModel, IdentifierCatalog> Cache = new ConditionalWeakTable<DatabaseModel, IdentifierCatalog>();
        private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

        private readonly DatabaseModel _model;
        private readonly Dictionary<string, string> _schemas = new Dictionary<string, string>(Ci);
        private readonly Dictionary<DbObject, Dictionary<string, string>> _columns = new Dictionary<DbObject, Dictionary<string, string>>();

        public IdentifierCatalog(DatabaseModel model)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            foreach (var s in model.Schemas) _schemas[s] = s;
            foreach (var o in model.Objects)
            {
                if (!_schemas.ContainsKey(o.Schema)) _schemas[o.Schema] = o.Schema;
                if (o.Columns.Count == 0) continue;
                var cols = new Dictionary<string, string>(Ci);
                foreach (var c in o.Columns)
                    if (!string.IsNullOrEmpty(c.Name) && !cols.ContainsKey(c.Name)) cols[c.Name] = c.Name;
                _columns[o] = cols;
            }
        }

        /// <summary>The catalog of a model, built once per model instance and cached for as long as the model lives.</summary>
        public static IdentifierCatalog For(DatabaseModel model) =>
            model == null ? null : Cache.GetValue(model, m => new IdentifierCatalog(m));

        /// <summary>The database the names come from (three-part names in other databases are left alone).</summary>
        public string DatabaseName => _model.Name;

        internal bool IsThisDatabase(string name) => string.IsNullOrEmpty(_model.Name) || Ci.Equals(name, _model.Name);

        /// <summary>The spelling of a schema, or null.</summary>
        internal string Schema(string name) => name != null && _schemas.TryGetValue(name, out var s) ? s : null;

        /// <summary>A table, view, procedure, function, synonym or table type by one- or two-part name, or null.</summary>
        internal DbObject Object(string schema, string name) => string.IsNullOrEmpty(name) ? null : _model.Find(schema, name);

        /// <summary>
        /// The spelling of a column among the given tables: null when none of them has it (<paramref name="found"/>
        /// false), or when they spell it differently (then the caller leaves the name as written).
        /// </summary>
        internal string Column(IEnumerable<DbObject> tables, string column, out bool found)
        {
            found = false;
            if (string.IsNullOrEmpty(column) || tables == null) return null;
            string result = null;
            bool conflict = false;
            foreach (var t in tables)
            {
                if (t == null || !_columns.TryGetValue(t, out var cols) || !cols.TryGetValue(column, out var spelling)) continue;
                found = true;
                if (result == null) result = spelling;
                else if (!string.Equals(result, spelling, StringComparison.Ordinal)) conflict = true;
            }
            return conflict ? null : result;
        }

        internal string Column(IEnumerable<DbObject> tables, string column) => Column(tables, column, out _);
    }
}
