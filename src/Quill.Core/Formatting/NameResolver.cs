using System;
using System.Collections.Generic;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Completion;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// "Identifier case: as in database": finds the schema, object and column names in a batch that resolve
    /// to the catalog and records their database spelling per token. Columns are resolved with SQL's own
    /// scoping (innermost query first, then the outer ones); a scope with a source the catalog cannot see
    /// (a temp table, CTE, derived table, table variable or function) stops the search, so a name that might
    /// belong to it is never changed. Ambiguous or unknown names keep the case they were typed in.
    /// </summary>
    internal sealed class NameResolver : TSqlFragmentVisitor
    {
        private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

        private readonly IList<TSqlParserToken> _tokens;
        private readonly IdentifierCatalog _c;
        private readonly Dictionary<int, string> _spellings;
        private readonly Func<int, bool> _skip;

        private readonly List<SchemaObjectName> _objectNames = new List<SchemaObjectName>();
        private readonly List<(IList<Identifier> ids, Scope scope)> _columns = new List<(IList<Identifier>, Scope)>();
        private readonly List<(IList<Identifier> ids, Scope scope)> _qualifiers = new List<(IList<Identifier>, Scope)>();
        private readonly List<FunctionCall> _calls = new List<FunctionCall>();
        private readonly List<(SchemaObjectName table, IEnumerable<Identifier> columns)> _definitions = new List<(SchemaObjectName, IEnumerable<Identifier>)>();
        private readonly HashSet<string> _cteNames = new HashSet<string>(Ci);
        private readonly HashSet<string> _columnAliases = new HashSet<string>(Ci);
        private Scope _scope = new Scope(null);

        private NameResolver(IList<TSqlParserToken> tokens, IdentifierCatalog catalog, Dictionary<int, string> spellings, Func<int, bool> skip)
        {
            _tokens = tokens;
            _c = catalog;
            _spellings = spellings;
            _skip = skip;
        }

        /// <param name="skip">Tokens that already have another role (data types, built-in functions).</param>
        public static void Resolve(TSqlFragment root, IList<TSqlParserToken> tokens, IdentifierCatalog catalog, Dictionary<int, string> spellings, Func<int, bool> skip)
        {
            var r = new NameResolver(tokens, catalog, spellings, skip);
            root.Accept(r);
            r.ResolveAll();
        }

        /// <summary>The tables and aliases one query (or UPDATE / DELETE / INSERT / MERGE) can see.</summary>
        private sealed class Scope
        {
            public Scope(Scope parent) { Parent = parent; }
            public Scope Parent { get; }
            public List<SchemaObjectName> Tables { get; } = new List<SchemaObjectName>();
            /// <summary>Alias to the table it stands for; null for a derived table, function or variable.</summary>
            public Dictionary<string, SchemaObjectName> Aliases { get; } = new Dictionary<string, SchemaObjectName>(Ci);
            public bool HasOtherSources { get; set; }
        }

        // ------------------------------------------------------------------ collection

        private void InScope(Action visit)
        {
            _scope = new Scope(_scope);
            try { visit(); }
            finally { _scope = _scope.Parent; }
        }

        public override void ExplicitVisit(QuerySpecification node) => InScope(() => base.ExplicitVisit(node));
        public override void ExplicitVisit(UpdateSpecification node) => InScope(() => base.ExplicitVisit(node));
        public override void ExplicitVisit(DeleteSpecification node) => InScope(() => base.ExplicitVisit(node));
        public override void ExplicitVisit(InsertSpecification node) => InScope(() => base.ExplicitVisit(node));
        public override void ExplicitVisit(MergeSpecification node) => InScope(() => base.ExplicitVisit(node));

        public override void Visit(SchemaObjectName node)
        {
            if (!(node is ChildObjectName)) _objectNames.Add(node);
        }

        public override void Visit(TableReference node)
        {
            if (node is JoinTableReference || node is JoinParenthesisTableReference) return;
            if (node is NamedTableReference n && n.SchemaObject?.BaseIdentifier != null)
            {
                _scope.Tables.Add(n.SchemaObject);
                if (n.Alias != null) _scope.Aliases[n.Alias.Value] = n.SchemaObject;
                return;
            }
            _scope.HasOtherSources = true;
            if (node is TableReferenceWithAlias a && a.Alias != null) _scope.Aliases[a.Alias.Value] = null;
        }

        public override void Visit(MergeSpecification node)
        {
            // MERGE dbo.T AS tgt: the alias is on the specification, not on the target.
            if (node.TableAlias != null && node.Target is NamedTableReference n && n.SchemaObject != null)
                _scope.Aliases[node.TableAlias.Value] = n.SchemaObject;
        }

        public override void Visit(CommonTableExpression node)
        {
            if (node.ExpressionName != null) _cteNames.Add(node.ExpressionName.Value);
        }

        public override void Visit(SelectScalarExpression node)
        {
            if (node.ColumnName?.Value != null) _columnAliases.Add(node.ColumnName.Value);
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            var ids = node.MultiPartIdentifier?.Identifiers;
            if (node.ColumnType == ColumnType.Regular && ids != null && ids.Count > 0) _columns.Add((ids, _scope));
        }

        public override void Visit(SelectStarExpression node)
        {
            var ids = node.Qualifier?.Identifiers;
            if (ids != null && ids.Count > 0) _qualifiers.Add((ids, _scope));
        }

        public override void Visit(FunctionCall node)
        {
            if (node.FunctionName != null && node.CallTarget is MultiPartIdentifierCallTarget) _calls.Add(node);
        }

        public override void Visit(CreateTableStatement node)
        {
            if (node.Definition != null) _definitions.Add((node.SchemaObjectName, ColumnNames(node.Definition)));
        }

        public override void Visit(AlterTableAddTableElementStatement node)
        {
            if (node.Definition != null) _definitions.Add((node.SchemaObjectName, ColumnNames(node.Definition)));
        }

        public override void Visit(AlterTableAlterColumnStatement node)
        {
            if (node.ColumnIdentifier != null) _definitions.Add((node.SchemaObjectName, new[] { node.ColumnIdentifier }));
        }

        private static IEnumerable<Identifier> ColumnNames(TableDefinition d)
        {
            foreach (var col in d.ColumnDefinitions)
                if (col.ColumnIdentifier != null) yield return col.ColumnIdentifier;
        }

        // ------------------------------------------------------------------ resolution

        private void ResolveAll()
        {
            foreach (var so in _objectNames)
            {
                var o = ObjectOf(so);
                if (o != null)
                {
                    Spell(so.BaseIdentifier, o.Name);
                    Spell(so.SchemaIdentifier, o.Schema);
                }
                else if (so.SchemaIdentifier != null && so.ServerIdentifier == null && IsThisDatabase(so.DatabaseIdentifier))
                {
                    Spell(so.SchemaIdentifier, _c.Schema(so.SchemaIdentifier.Value));
                }
            }

            foreach (var (table, columns) in _definitions)
            {
                var o = ObjectOf(table);
                if (o == null) continue;
                var only = new[] { o };
                foreach (var col in columns) Spell(col, _c.Column(only, col.Value));
            }

            foreach (var (ids, scope) in _columns) ResolveColumn(ids, scope);
            foreach (var (ids, scope) in _qualifiers) TablesOf(ids, ids.Count, scope);

            foreach (var call in _calls)
            {
                // dbo.fn(...): a user function. XML methods such as x.value() are case-sensitive and never resolve here.
                var target = ((MultiPartIdentifierCallTarget)call.CallTarget).MultiPartIdentifier?.Identifiers;
                if (target == null || target.Count == 0 || target.Count > 2) continue;
                if (target.Count == 2 && !IsThisDatabase(target[0])) continue;
                var schema = target[target.Count - 1];
                var o = _c.Object(schema.Value, call.FunctionName.Value);
                if (o == null || (o.Kind != DbObjectKind.ScalarFunction && o.Kind != DbObjectKind.TableFunction)) continue;
                Spell(call.FunctionName, o.Name);
                Spell(schema, o.Schema);
            }
        }

        private bool IsThisDatabase(Identifier db) => db == null || _c.IsThisDatabase(db.Value);

        private DbObject ObjectOf(SchemaObjectName so)
        {
            if (so?.BaseIdentifier == null || so.ServerIdentifier != null || !IsThisDatabase(so.DatabaseIdentifier)) return null;
            var name = so.BaseIdentifier.Value;
            if (string.IsNullOrEmpty(name) || name[0] == '#' || name[0] == '@') return null;
            if (so.SchemaIdentifier == null && _cteNames.Contains(name)) return null;
            return _c.Object(so.SchemaIdentifier?.Value, name);
        }

        private void ResolveColumn(IList<Identifier> ids, Scope scope)
        {
            int n = ids.Count;
            var column = ids[n - 1];
            if (string.IsNullOrEmpty(column?.Value) || column.Value[0] == '@' || column.Value[0] == '#') return;
            if (n == 1)
            {
                // ORDER BY total, where total is a select-list alias, is not a column.
                if (_columnAliases.Contains(column.Value)) return;
                for (var s = scope; s != null; s = s.Parent)
                {
                    var tables = Resolved(s, out bool unknown);
                    var spelling = _c.Column(tables, column.Value, out bool found);
                    if (found)
                    {
                        if (!unknown) Spell(column, spelling);
                        return;
                    }
                    if (unknown) return;
                }
                return;
            }
            var owner = TablesOf(ids, n - 1, scope);
            if (owner != null) Spell(column, _c.Column(owner, column.Value, out _));
        }

        /// <summary>The catalog tables a scope sees; unknown when it also sees sources the catalog cannot.</summary>
        private List<DbObject> Resolved(Scope s, out bool unknown)
        {
            unknown = s.HasOtherSources;
            var list = new List<DbObject>();
            foreach (var so in s.Tables)
            {
                // UPDATE o SET ... FROM dbo.Orders o: the target "o" is the alias, not a table.
                if (so.SchemaIdentifier == null && so.DatabaseIdentifier == null && s.Aliases.ContainsKey(so.BaseIdentifier.Value)
                    && !ReferenceEquals(s.Aliases[so.BaseIdentifier.Value], so)) continue;
                var o = ObjectOf(so);
                if (o == null) unknown = true;
                else if (!list.Contains(o)) list.Add(o);
            }
            return list;
        }

        /// <summary>
        /// The table the first <paramref name="count"/> parts of a name stand for (o in o.Id, dbo.Orders in
        /// dbo.Orders.Id), spelling the table and schema parts when they name it directly. Null when unknown.
        /// </summary>
        private DbObject[] TablesOf(IList<Identifier> ids, int count, Scope scope)
        {
            if (count < 1 || count > 3) return null;
            var name = ids[count - 1];
            var schema = count >= 2 ? ids[count - 2] : null;
            if (count == 3 && !IsThisDatabase(ids[0])) return null;
            if (string.IsNullOrEmpty(name?.Value) || name.Value[0] == '#' || name.Value[0] == '@') return null;
            if (schema == null)
            {
                if (Ci.Equals(name.Value, "inserted") || Ci.Equals(name.Value, "deleted")) return null;
                for (var s = scope; s != null; s = s.Parent)
                {
                    if (!s.Aliases.TryGetValue(name.Value, out var aliased)) continue;
                    var o = aliased == null ? null : ObjectOf(aliased);
                    return o == null ? null : new[] { o };
                }
                if (_cteNames.Contains(name.Value)) return null;
            }
            var table = _c.Object(schema?.Value, name.Value);
            if (table == null) return null;
            Spell(name, table.Name);
            Spell(schema, table.Schema);
            return new[] { table };
        }

        /// <summary>Records the catalog spelling of one identifier token: only ever a change of case.</summary>
        private void Spell(Identifier id, string spelling)
        {
            if (id == null || spelling == null || id.FirstTokenIndex < 0 || id.FirstTokenIndex >= _tokens.Count) return;
            if (id.FirstTokenIndex != id.LastTokenIndex || _skip(id.FirstTokenIndex)) return;
            if (!Ci.Equals(id.Value, spelling)) return;
            var token = _tokens[id.FirstTokenIndex];
            if (token.TokenType == TSqlTokenType.QuotedIdentifier)
            {
                // [Order Details]: the bracketed text must be the plain name (no ]] escapes).
                if (token.Text.Length < 2 || token.Text.Substring(1, token.Text.Length - 2) != id.Value) return;
            }
            else if (token.TokenType != TSqlTokenType.Identifier || token.Text != id.Value)
            {
                return;
            }
            _spellings[id.FirstTokenIndex] = spelling;
        }
    }
}
