using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Formatting;
using Quill.Core.Settings;

namespace Quill.Core.Completion
{
    public enum CompletionKind
    {
        Keyword,
        Database,
        Schema,
        Table,
        View,
        Procedure,
        ScalarFunction,
        TableFunction,
        BuiltinFunction,
        Synonym,
        TableType,
        Trigger,
        Column,
        Variable,
        Parameter,
        Alias,
        Cte,
        TempTable,
        Join,
        Snippet,
        /// <summary>A database user or role (GRANT ... TO, ALTER ROLE ... ADD MEMBER).</summary>
        Principal,
    }

    public sealed class CompletionItem
    {
        /// <summary>Text shown in the list.</summary>
        public string Label { get; set; } = "";
        /// <summary>Text that replaces the typed word on commit. May span lines (join suggestions).</summary>
        public string InsertText { get; set; } = "";
        /// <summary>Text the typed word is matched against (defaults to the label).</summary>
        public string FilterText { get; set; }
        /// <summary>Tooltip: type, owner table, definition.</summary>
        public string Description { get; set; } = "";
        public CompletionKind Kind { get; set; }
        /// <summary>Relevance group: lower groups list first.</summary>
        public int Group { get; set; }
        /// <summary>Caret position inside InsertText after commit (null = at the end), e.g. inside "()".</summary>
        public int? CaretOffset { get; set; }
        /// <summary>Committing this item should be followed by the ALTER definition expansion.</summary>
        public bool ExpandsDefinition { get; set; }
        /// <summary>Order within its group when nothing is typed yet (parameters keep their declared order).</summary>
        public int Order { get; set; }
        /// <summary>
        /// For <see cref="CompletionKind.Snippet"/> items: the snippet. InsertText is its expansion with the placeholders
        /// filled in; hosts that can select placeholders expand it themselves (QuillEngine.ExpandSnippet).
        /// </summary>
        public Snippet Snippet { get; set; }
        /// <summary>The database object a table, view, procedure or function item stands for (for rich tooltips).</summary>
        public DbObject Object { get; set; }

        public string Match => FilterText ?? Label;
        public override string ToString() => $"{Kind} {Label}";
    }

    public sealed class CompletionList
    {
        public static readonly CompletionList Empty = new CompletionList { Items = Array.Empty<CompletionItem>() };

        /// <summary>Document span the committed item replaces (the word at the caret, possibly empty).</summary>
        public int ReplaceStart { get; set; }
        public int ReplaceLength { get; set; }
        /// <summary>The part of the word before the caret.</summary>
        public string Prefix { get; set; } = "";
        public IReadOnlyList<CompletionItem> Items { get; set; } = Array.Empty<CompletionItem>();
        /// <summary>The database's metadata is not loaded yet; the list only has keywords and local names.</summary>
        public bool MetadataPending { get; set; }
        /// <summary>Debug: the clause the caret was found in, with qualifier details.</summary>
        public string Context { get; set; } = "";
        /// <summary>The clause alone: TableName, JoinCondition, Expression, ExecTarget, AlterTarget, Database, ...</summary>
        public string Clause { get; set; } = "";
        public bool IsEmpty => Items.Count == 0;
    }

    /// <summary>What Tab expands at the caret (see CompletionEngine.ExpansionAt).</summary>
    public enum ExpansionKind
    {
        None,
        /// <summary>"*" or "alias.*" in a select list: the column list.</summary>
        Columns,
        /// <summary>"alter view name": the object's definition.</summary>
        Definition,
        /// <summary>"exec proc": the procedure's parameters, with their defaults.</summary>
        Parameters,
    }

    /// <summary>A replacement in the document, with where the caret goes afterwards.</summary>
    public sealed class ExpansionEdit
    {
        public int Start { get; set; }
        public int Length { get; set; }
        public string NewText { get; set; } = "";
        /// <summary>Caret offset in the document after the edit.</summary>
        public int Caret { get; set; }
        /// <summary>What was expanded.</summary>
        public ExpansionKind Kind { get; set; }
        public override string ToString() => $"[{Start}+{Length}] {NewText}";
    }

    /// <summary>Builds completion lists and Tab expansions from text, caret and metadata. Stateless.</summary>
    public sealed class CompletionEngine
    {
        private readonly CompletionSettings _s;
        private readonly FormatProfile _profile;
        private readonly int _version;
        private readonly SqlFormatter _formatter;
        private readonly IReadOnlyList<Snippet> _snippets;
        private readonly bool _recaseSnippets;

        /// <param name="formatting">
        /// When given, a Tab expansion of "*" is laid out by formatting the statement it is in, so the column
        /// list follows the profile exactly. Without it (or when the statement does not parse yet) the columns
        /// are stacked one per line using the profile's list settings.
        /// </param>
        /// <param name="snippets">Snippets offered where they fit (none when null).</param>
        public CompletionEngine(CompletionSettings settings, FormatProfile profile, int sqlVersion, FormattingSettings formatting = null, IReadOnlyList<Snippet> snippets = null)
        {
            _snippets = snippets;
            _s = settings ?? new CompletionSettings();
            _profile = profile ?? new FormatProfile();
            _version = sqlVersion <= 0 ? 170 : sqlVersion;
            if (formatting != null) _formatter = new SqlFormatter(_profile, formatting);
            _recaseSnippets = formatting != null && formatting.FormatWordsWhileTyping;
        }

        private static readonly string[] StatementKeywords =
        {
            "select", "insert into", "update", "delete from", "merge", "with", "declare", "set", "if", "else", "while", "begin",
            "end", "begin try", "end try", "begin catch", "end catch", "begin transaction", "commit transaction",
            "rollback transaction", "return", "exec", "create procedure", "create table", "create view", "create function",
            "create or alter procedure", "create or alter view", "create or alter function", "create index", "alter procedure",
            "alter table", "alter view", "alter function", "drop table", "drop procedure", "drop view", "drop function",
            "truncate table", "use", "print", "raiserror", "throw", "go", "waitfor delay", "open", "fetch next from", "close",
            "deallocate", "grant", "revoke", "deny", "break", "continue", "set nocount on", "set xact_abort on",
            "set transaction isolation level read uncommitted",
        };

        private static readonly string[] ExpressionKeywords =
        {
            "case", "when", "then", "else", "end", "null", "not", "exists", "distinct", "top", "select", "and", "or", "is null",
            "is not null", "in", "like", "between", "over", "partition by", "order by", "desc", "asc",
        };

        private static readonly string[] AfterOperandKeywords =
        {
            "and", "or", "as", "from", "where", "into", "is null", "is not null", "not", "in", "not in", "like", "not like",
            "between", "then", "when", "else", "end", "asc", "desc", "group by", "order by", "having", "union", "union all",
            "except", "intersect", "inner join", "left join", "right join", "full join", "cross join", "cross apply",
            "outer apply", "on", "collate", "over", "option",
        };

        private static readonly string[] AfterSourceKeywords =
        {
            "as", "join", "inner join", "left join", "left outer join", "right join", "full outer join", "cross join",
            "cross apply", "outer apply", "on", "where", "group by", "order by", "having", "with (nolock)", "union",
            "union all", "except", "intersect", "option", "pivot", "unpivot", "set", "output", "using", "when matched then",
            "when not matched then",
        };

        /// <summary>After GRANT, DENY or REVOKE: object permissions first, then the common database ones.</summary>
        private static readonly string[] PermissionKeywords =
        {
            "select", "insert", "update", "delete", "execute", "references", "alter", "control", "view definition",
            "take ownership", "view change tracking", "connect", "showplan", "impersonate", "view database state",
            "create table", "create view", "create procedure", "create function", "create schema", "create type",
            "create synonym", "create role", "alter any schema", "alter any user", "alter any role", "backup database",
            "backup log", "unmask",
        };

        /// <summary>Functions with no parentheses.</summary>
        private static readonly HashSet<string> Niladic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "current_timestamp", "current_user", "session_user", "system_user", "user",
        };

        /// <summary>Built-ins that take no arguments (caret goes after the parentheses).</summary>
        private static readonly HashSet<string> NoArgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "getdate", "getutcdate", "sysdatetime", "sysutcdatetime", "sysdatetimeoffset", "newid", "newsequentialid",
            "scope_identity", "pi", "error_number", "error_message", "error_severity", "error_state", "error_line",
            "error_procedure", "xact_state", "host_name", "host_id", "app_name", "original_login", "rowcount_big",
        };

        // ---------------------------------------------------------------- list

        public CompletionList Complete(string text, int caret, ICompletionMetadata metadata)
        {
            var c = SqlContext.Analyze(text, caret, metadata, _version);
            if (c.Suppressed) return CompletionList.Empty;
            var items = new List<CompletionItem>();
            var b = new Builder(this, c, items, metadata);
            b.Build();
            SnippetCompletion.AddItems(c, items, _snippets, _profile, _recaseSnippets, _version);
            return new CompletionList
            {
                ReplaceStart = c.ReplaceStart,
                ReplaceLength = c.ReplaceLength,
                Prefix = c.Prefix,
                Items = Dedupe(items),
                MetadataPending = metadata?.Current == null,
                Clause = c.Clause.ToString(),
                Context = c.Clause + (c.HasQualifier ? " q=" + string.Join(".", c.Qualifier) : "") + (c.AfterOperand ? " after-operand" : ""),
            };
        }

        private static List<CompletionItem> Dedupe(List<CompletionItem> items)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<CompletionItem>(items.Count);
            foreach (var i in items)
                if (seen.Add(i.Kind + "\u0001" + i.Label + "\u0001" + i.InsertText)) result.Add(i);
            return result;
        }

        private string Kw(string keyword)
        {
            switch (_profile.TextCase?.Keyword ?? CaseStyle.Lower)
            {
                case CaseStyle.Upper: return keyword.ToUpperInvariant();
                case CaseStyle.Lower: return keyword.ToLowerInvariant();
                case CaseStyle.InitialCaps: return keyword.Length == 0 ? keyword : char.ToUpperInvariant(keyword[0]) + keyword.Substring(1).ToLowerInvariant();
                case CaseStyle.InitialCapsEachWord:
                    return string.Join(" ", keyword.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w.Substring(1).ToLowerInvariant()));
                default: return keyword;
            }
        }

        private string Fn(string name)
        {
            switch (_profile.TextCase?.BuiltinFunction ?? CaseStyle.Lower)
            {
                case CaseStyle.Upper: return name.ToUpperInvariant();
                case CaseStyle.Lower: return name.ToLowerInvariant();
                default: return name;
            }
        }

        private string Id(string name) => Identifiers.Format(name, _s.Bracketing);

        private sealed class Builder
        {
            private readonly CompletionEngine _e;
            private readonly SqlContext _c;
            private readonly List<CompletionItem> _items;
            private readonly ICompletionMetadata _md;
            private CompletionSettings S => _e._s;

            public Builder(CompletionEngine e, SqlContext c, List<CompletionItem> items, ICompletionMetadata md)
            {
                _e = e;
                _c = c;
                _items = items;
                _md = md;
            }

            private DatabaseModel Db => _c.Db;

            public void Build()
            {
                // A variable being typed: only variables (and parameters).
                if (_c.WordIndex >= 0 && _c.T[_c.WordIndex].Kind == TokKind.Variable)
                {
                    if (_c.Clause == Clause.ExecParameters) AddExecParameters(0);
                    AddVariables(1);
                    return;
                }

                switch (_c.Clause)
                {
                    case Clause.StatementStart:
                        if (_c.HasQualifier) return;
                        AddKeywords(StatementKeywords, 0);
                        return;
                    case Clause.TableName:
                        AddTableNames();
                        return;
                    case Clause.AfterSource:
                    {
                        if (_c.HasQualifier) return;
                        // After a joined table: its ON conditions first ("on c.CustomerID = soh.CustomerID"). AS
                        // only while it has no alias yet.
                        var after = _c.AfterSourceOf;
                        bool on = _c.WantsOn(after);
                        if (on) AddOnConditions(after, 0, _e.Kw("on") + " ");
                        AddKeywords(after?.Alias != null ? AfterSourceKeywords.Where(k => k != "as") : AfterSourceKeywords, on ? 1 : 0);
                        return;
                    }
                    case Clause.JoinCondition:
                        AddJoinCondition();
                        return;
                    case Clause.Expression:
                    case Clause.SelectList:
                        AddExpression();
                        return;
                    case Clause.SetColumn:
                        AddSetColumns();
                        return;
                    case Clause.InsertColumns:
                        AddInsertColumns();
                        return;
                    case Clause.ExecTarget:
                        AddObjects(ObjectFilter.Procedures, 1, alias: false);
                        return;
                    case Clause.ExecParameters:
                        AddExecParameters(0);
                        AddVariables(1);
                        return;
                    case Clause.AlterTarget:
                        AddObjects(_c.Filter, 1, alias: false, expandsDefinition: _c.Filter != ObjectFilter.Tables && _c.Filter != ObjectFilter.TableTypes && _c.Filter != ObjectFilter.Synonyms && IsAlter());
                        return;
                    case Clause.Database:
                        if (!_c.HasQualifier) AddDatabases(0);
                        return;
                    case Clause.ObjectName:
                        AddObjects(_c.Filter, 0, alias: false, includeSchemas: !_c.QuoteNames && !_c.BareNames, includeDatabases: !_c.QuoteNames && !_c.CurrentDatabaseOnly);
                        return;
                    case Clause.SchemaName:
                        if (!_c.HasQualifier) AddSchemas(Db, 0);
                        return;
                    case Clause.Principal:
                        AddPrincipals(_c.Principals, 0);
                        return;
                    case Clause.TableColumns:
                        AddTableColumns();
                        return;
                    case Clause.Permission:
                        AddKeywords(PermissionKeywords, 0);
                        return;
                    case Clause.None:
                        // After BEGIN + new line, ELSE, BEGIN TRY, "declare @x int" + new line, ...
                        if (SnippetCompletion.StatementCanStart(_c)) AddKeywords(StatementKeywords, 0);
                        return;
                    default:
                        return;
                }
            }

            private bool IsAlter() => _c.StatementStart < _c.T.Count && _c.T[_c.StatementStart].Is("ALTER");

            // ------------------------------------------------------------ keywords and simple lists

            private void AddKeywords(IEnumerable<string> words, int group)
            {
                foreach (var w in words)
                {
                    var text = _e.Kw(w);
                    _items.Add(new CompletionItem { Label = text, InsertText = text, Kind = CompletionKind.Keyword, Group = group, Description = "keyword" });
                }
            }

            private void AddVariables(int group)
            {
                // Where a table name goes, a table variable takes an alias too ("@t.id" is not valid T-SQL).
                bool alias = _c.Clause == Clause.TableName && _c.AliasOnCommit && S.Aliases.GenerateOnCommit;
                foreach (var v in _c.Variables)
                {
                    bool table = v.Columns != null || string.Equals(v.DataType, "table", StringComparison.OrdinalIgnoreCase);
                    _items.Add(new CompletionItem
                    {
                        Label = v.Name,
                        InsertText = v.Name + (alias && table ? AliasSuffix(v.Name.TrimStart('@'), TakenAliases()) : ""),
                        FilterText = v.Name,
                        Kind = CompletionKind.Variable,
                        Group = group,
                        Description = v.Name + " " + (v.DataType ?? ""),
                    });
                }
            }

            private void AddDatabases(int group)
            {
                if (_md == null) return;
                foreach (var name in _md.DatabaseNames)
                {
                    if (S.ExcludedDatabases.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    _items.Add(new CompletionItem { Label = name, InsertText = _e.Id(name), Kind = CompletionKind.Database, Group = group, Description = "database" });
                }
            }

            private void AddSchemas(DatabaseModel db, int group, string suffixDescription = "schema")
            {
                if (db == null) return;
                foreach (var s in db.Schemas)
                    _items.Add(new CompletionItem { Label = s, InsertText = _e.Id(s), Kind = CompletionKind.Schema, Group = group, Description = suffixDescription });
            }

            // ------------------------------------------------------------ objects

            /// <summary>Which database and schema a qualifier names, for object lists. False when it names neither.</summary>
            private bool ResolveObjectQualifier(out DatabaseModel db, out string schema, out bool databaseOnly)
            {
                db = Db;
                schema = null;
                databaseOnly = false;
                var q = _c.Qualifier;
                if (q.Count == 0) return true;
                if (q.Count == 1)
                {
                    if (db != null && db.HasSchema(q[0]))
                    {
                        schema = q[0];
                        return true;
                    }
                    var other = OtherDb(q[0]);
                    if (other != null || IsDatabaseName(q[0]))
                    {
                        db = other;
                        databaseOnly = true;
                        return true;
                    }
                    return false;
                }
                if (q.Count == 2)
                {
                    db = OtherDb(q[0]) ?? (string.Equals(q[0], Db?.Name, StringComparison.OrdinalIgnoreCase) ? Db : null);
                    schema = string.IsNullOrEmpty(q[1]) ? db?.DefaultSchema ?? "dbo" : q[1];
                    return db != null;
                }
                return false;
            }

            private bool IsDatabaseName(string name) => _md != null && _md.DatabaseNames.Contains(name, StringComparer.OrdinalIgnoreCase);

            private DatabaseModel OtherDb(string name)
            {
                if (_md == null || string.IsNullOrEmpty(name)) return null;
                if (string.Equals(name, Db?.Name, StringComparison.OrdinalIgnoreCase)) return Db;
                if (!IsDatabaseName(name)) return null;
                return _md.GetDatabase(name);
            }

            private static bool Accepts(ObjectFilter f, DbObjectKind k)
            {
                switch (k)
                {
                    case DbObjectKind.Table: return (f & ObjectFilter.Tables) != 0;
                    case DbObjectKind.View: return (f & ObjectFilter.Views) != 0;
                    case DbObjectKind.TableFunction: return (f & ObjectFilter.TableFunctions) != 0;
                    case DbObjectKind.Procedure: return (f & ObjectFilter.Procedures) != 0;
                    case DbObjectKind.ScalarFunction: return (f & ObjectFilter.ScalarFunctions) != 0;
                    case DbObjectKind.Synonym: return (f & ObjectFilter.Synonyms) != 0;
                    case DbObjectKind.TableType: return (f & ObjectFilter.TableTypes) != 0;
                    case DbObjectKind.Trigger: return (f & ObjectFilter.Triggers) != 0;
                    default: return false;
                }
            }

            private static CompletionKind KindOf(DbObjectKind k)
            {
                switch (k)
                {
                    case DbObjectKind.Table: return CompletionKind.Table;
                    case DbObjectKind.View: return CompletionKind.View;
                    case DbObjectKind.Procedure: return CompletionKind.Procedure;
                    case DbObjectKind.ScalarFunction: return CompletionKind.ScalarFunction;
                    case DbObjectKind.TableFunction: return CompletionKind.TableFunction;
                    case DbObjectKind.Synonym: return CompletionKind.Synonym;
                    case DbObjectKind.TableType: return CompletionKind.TableType;
                    default: return CompletionKind.Trigger;
                }
            }

            /// <summary>
            /// Tables, views, procedures... for the filter, qualified as the settings say. Inside a string literal the
            /// names keep their quotes doubled; with QuoteNames each one goes in as a string ("exec sp_help |").
            /// </summary>
            private void AddObjects(ObjectFilter filter, int group, bool alias, bool expandsDefinition = false, bool includeSchemas = true, bool includeDatabases = true)
            {
                if (!ResolveObjectQualifier(out var db, out var schema, out bool databaseOnly)) return;
                if (databaseOnly)
                {
                    // "OtherDb." lists its objects with their schema ("OtherDb.Cust" completes to OtherDb.dbo.Customer),
                    // then its schemas; "OtherDb.." would have two parts.
                    if (!includeDatabases || db == null) return;
                }
                if (db == null) return;
                bool qualified = _c.HasQualifier;
                var taken = TakenAliases();
                foreach (var o in db.Objects)
                {
                    if (!Accepts(filter, o.Kind)) continue;
                    if (schema != null && !string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase)) continue;
                    bool showSchema = databaseOnly || (!qualified && !_c.BareNames && (S.IncludeDefaultSchema || !string.Equals(o.Schema, db.DefaultSchema, StringComparison.OrdinalIgnoreCase) || db.IsAmbiguous(o.Name)));
                    string name = _e.Id(o.Name);
                    string insert = showSchema ? _e.Id(o.Schema) + "." + name : name;
                    int? caretAt = null;
                    // Only where rows are read: "grant select on tvf" names the function without calling it.
                    bool rowsetPosition = _c.Clause != Clause.ObjectName && ((filter & ObjectFilter.Tables) != 0 || filter == ObjectFilter.TableFunctions);
                    if (o.Kind == DbObjectKind.TableFunction && S.AddParenthesesToFunctions && rowsetPosition)
                    {
                        if (o.Parameters.Count > 0) caretAt = insert.Length + 1;
                        insert += "()";
                    }
                    if (alias && S.Aliases.GenerateOnCommit && o.Kind != DbObjectKind.Procedure && o.Kind != DbObjectKind.ScalarFunction)
                        insert += AliasSuffix(o.Name, taken, o.Schema);
                    if (_c.InString) insert = insert.Replace("'", "''");
                    else if (_c.QuoteNames) insert = "'" + insert.Replace("'", "''") + "'";
                    _items.Add(new CompletionItem
                    {
                        Label = showSchema && !string.Equals(o.Schema, db.DefaultSchema, StringComparison.OrdinalIgnoreCase) ? o.Schema + "." + o.Name : o.Name,
                        FilterText = o.Name,
                        InsertText = insert,
                        CaretOffset = caretAt,
                        Kind = KindOf(o.Kind),
                        Group = group + (o.Kind == DbObjectKind.Table || o.Kind == DbObjectKind.View || o.Kind == DbObjectKind.Procedure ? 0 : 1),
                        Description = Describe(o),
                        Object = o,
                        ExpandsDefinition = expandsDefinition,
                    });
                }
                if (databaseOnly) AddSchemas(db, group + 2);
                else if (!qualified)
                {
                    if (includeSchemas) AddSchemas(db, group + 2);
                    if (includeDatabases) AddDatabases(group + 3);
                }
                else if (_c.Qualifier.Count == 1 && databaseOnly == false && schema != null)
                {
                    // nothing else lives under a schema
                }
            }

            private string AliasSuffix(string objectName, HashSet<string> taken, string schema = null)
            {
                var a = AliasGenerator.Generate(objectName.TrimStart('#'), S.Aliases, taken, schema);
                return (S.Aliases.UseAsKeyword ? " " + _e.Kw("as") + " " : " ") + a;
            }

            private HashSet<string> TakenAliases()
            {
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // The half-typed table name parses as a source too: "from a|" must not take "a".
                bool BeingTyped(Source s) => _c.WordIndex >= 0 && s.StartTok <= _c.WordIndex && _c.WordIndex <= s.EndTok;
                foreach (var s in _c.Sources) if (!BeingTyped(s) && !_c.IsDmlTargetAlias(s)) taken.Add(s.RefName);
                foreach (var s in _c.OuterSources) if (!BeingTyped(s)) taken.Add(s.RefName);
                // Every alias in the statement, so subqueries don't reuse an outer alias (other statements may).
                int end = Math.Min(_c.T.Count, _c.StatementEnd > _c.StatementStart ? _c.StatementEnd : _c.T.Count);
                for (int i = Math.Max(0, _c.StatementStart); i + 1 < end; i++)
                {
                    var t = _c.T[i];
                    if (t.Is("AS") && _c.T[i + 1].IsName) taken.Add(_c.T[i + 1].Name);
                }
                foreach (var cte in _c.Ctes) taken.Add(cte.Name);
                return taken;
            }

            private static string Describe(DbObject o)
            {
                var sb = new StringBuilder();
                sb.Append(KindName(o.Kind)).Append(' ').Append(o.Schema).Append('.').Append(o.Name);
                if (o.Parameters.Count > 0)
                    sb.Append('(').Append(string.Join(", ", o.Parameters.Select(p => p.Name + " " + p.DataType + (p.IsOutput ? " output" : "")))).Append(')');
                if (o.ReturnType != null) sb.Append(" returns ").Append(o.ReturnType);
                if (o.Columns.Count > 0)
                {
                    sb.Append('\n');
                    int shown = 0;
                    foreach (var c in o.Columns)
                    {
                        if (shown++ == 12)
                        {
                            sb.Append("\n  ... ").Append(o.Columns.Count - 12).Append(" more");
                            break;
                        }
                        sb.Append("\n  ").Append(c.Name).Append(' ').Append(c.DataType).Append(c.IsPrimaryKey ? " (PK)" : "");
                    }
                }
                if (o.BaseObjectName != null) sb.Append(" -> ").Append(o.BaseObjectName);
                return sb.ToString();
            }

            private static string KindName(DbObjectKind k)
            {
                switch (k)
                {
                    case DbObjectKind.ScalarFunction: return "function";
                    case DbObjectKind.TableFunction: return "table function";
                    case DbObjectKind.TableType: return "table type";
                    default: return k.ToString().ToLowerInvariant();
                }
            }

            // ------------------------------------------------------------ FROM / JOIN

            private void AddTableNames()
            {
                bool afterJoin = IsAfterJoinKeyword();
                if (!_c.HasQualifier)
                {
                    if (afterJoin) AddJoinSuggestions(0);
                    foreach (var cte in _c.Ctes)
                    {
                        string insert = _e.Id(cte.Name) + (_c.AliasOnCommit && S.Aliases.GenerateOnCommit ? AliasSuffix(cte.Name, TakenAliases()) : "");
                        _items.Add(new CompletionItem { Label = cte.Name, InsertText = insert, FilterText = cte.Name, Kind = CompletionKind.Cte, Group = 1, Description = "common table expression" });
                    }
                    foreach (var kv in _c.TempTables)
                    {
                        string insert = kv.Key + (_c.AliasOnCommit && S.Aliases.GenerateOnCommit ? AliasSuffix(kv.Key, TakenAliases()) : "");
                        _items.Add(new CompletionItem
                        {
                            Label = kv.Key,
                            InsertText = insert,
                            FilterText = kv.Key,
                            Kind = CompletionKind.TempTable,
                            Group = 1,
                            Description = "temp table\n" + string.Join("\n", kv.Value.Select(x => "  " + x.Name + " " + x.DataType)),
                        });
                    }
                    foreach (var v in _c.Variables.Where(v => v.Columns != null || string.Equals(v.DataType, "table", StringComparison.OrdinalIgnoreCase)))
                    {
                        // "@t.id" is not valid T-SQL: a table variable needs an alias to qualify its columns.
                        string insert = v.Name + (_c.AliasOnCommit && S.Aliases.GenerateOnCommit ? AliasSuffix(v.Name.TrimStart('@'), TakenAliases()) : "");
                        _items.Add(new CompletionItem { Label = v.Name, InsertText = insert, FilterText = v.Name, Kind = CompletionKind.Variable, Group = 1, Description = "table variable" });
                    }
                }
                AddObjects(_c.Filter == ObjectFilter.None ? ObjectFilter.Rowsets : _c.Filter, 2, alias: _c.AliasOnCommit);
                if (!_c.HasQualifier && _c.Filter == ObjectFilter.Rowsets && _c.WordIndex < 0) AddKeywords(new[] { "select" }, 9);
            }

            private bool IsAfterJoinKeyword()
            {
                int b = _c.Before;
                return b >= 0 && (_c.T[b].Is("JOIN") || _c.T[b].Is("APPLY")) && _c.Sources.Any(s => s.StartTok < _c.Pos && s.Object != null);
            }

            /// <summary>
            /// "Customer as c on c.CustomerID = soh.CustomerID": tables related to one already in FROM by a foreign key,
            /// then tables whose names say so (<see cref="JoinNaming"/>: a column named after the other table plus Id).
            /// </summary>
            private void AddJoinSuggestions(int group)
            {
                var db = Db;
                if (db == null) return;
                var taken = TakenAliases();
                var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var sources = _c.Sources.Where(s => s.StartTok < _c.Pos && s.Object != null && s.Object.Kind != DbObjectKind.TableType).ToList();
                foreach (var src in sources)
                {
                    foreach (var fk in db.ForeignKeysOf(src.Object))
                    {
                        bool srcIsParent = Same(fk.ParentSchema, fk.ParentTable, src.Object);
                        bool srcIsRef = Same(fk.ReferencedSchema, fk.ReferencedTable, src.Object);
                        if (srcIsParent) AddJoinSuggestion(db, src, fk, otherIsParent: false, taken, group, added);
                        if (srcIsRef) AddJoinSuggestion(db, src, fk, otherIsParent: true, taken, group, added);
                    }
                }
                foreach (var src in sources)
                {
                    var srcCols = src.Object.Columns;
                    var srcShape = srcCols.Select(c => (c.Name, c.DataType, c.IsPrimaryKey)).ToList();
                    foreach (var other in db.Objects)
                    {
                        if (other.Kind != DbObjectKind.Table || ReferenceEquals(other, src.Object)) continue;
                        // other has a column named after src: other.OrderId = src.Id (the best target only)
                        foreach (var oc in other.Columns)
                        {
                            var m = JoinNaming.Match(oc.Name, src.Object.Name, allowPrefix: false);
                            if (!m.Found) continue;
                            var t = JoinNaming.Targets(src.Object.Name, srcShape, oc.Name, oc.DataType, m.Ending).FirstOrDefault();
                            if (t.Column != null)
                                AddJoinItem(db, src, other, new[] { (oc.Name, t.Column) }, taken, group, 1 + t.Rank, Named(oc.Name, src.Object.Name, t.Column), added);
                        }
                        // src has a column named after other: other.Id = src.CustomerId
                        List<(string, string, bool)> otherShape = null;
                        foreach (var sc in srcCols)
                        {
                            var m = JoinNaming.Match(sc.Name, other.Name, allowPrefix: false);
                            if (!m.Found) continue;
                            otherShape = otherShape ?? other.Columns.Select(c => (c.Name, c.DataType, c.IsPrimaryKey)).ToList();
                            var t = JoinNaming.Targets(other.Name, otherShape, sc.Name, sc.DataType, m.Ending).FirstOrDefault();
                            if (t.Column != null)
                                AddJoinItem(db, src, other, new[] { (t.Column, sc.Name) }, taken, group, 1 + t.Rank, Named(sc.Name, other.Name, t.Column), added);
                        }
                    }
                }
            }

            private static string Named(string column, string table, string key) =>
                "join by naming: " + column + " looks like a reference to " + table + "." + key + " (no foreign key)";

            private void AddJoinSuggestion(DatabaseModel db, Source src, DbForeignKey fk, bool otherIsParent, HashSet<string> taken, int group, HashSet<string> added)
            {
                var other = otherIsParent ? db.Find(fk.ParentSchema, fk.ParentTable) : db.Find(fk.ReferencedSchema, fk.ReferencedTable);
                if (other == null) return;
                var pairs = fk.Columns.Select(p => otherIsParent ? (p.Key, p.Value) : (p.Value, p.Key));
                AddJoinItem(db, src, other, pairs, taken, group, 0, "join on foreign key " + fk.Name, added);
            }

            /// <summary>"Other as o on o.otherCol = src.srcCol": one join suggestion, skipped when the same text was offered.</summary>
            private void AddJoinItem(DatabaseModel db, Source src, DbObject other, IEnumerable<(string otherCol, string srcCol)> pairs, HashSet<string> taken, int group, int order, string why, HashSet<string> added)
            {
                bool showSchema = S.IncludeDefaultSchema || !string.Equals(other.Schema, db.DefaultSchema, StringComparison.OrdinalIgnoreCase) || db.IsAmbiguous(other.Name);
                string name = (showSchema ? _e.Id(other.Schema) + "." : "") + _e.Id(other.Name);
                string alias = AliasGenerator.Generate(other.Name, S.Aliases, taken, other.Schema);
                string srcRef = _e.Id(src.RefName);
                var parts = pairs.Select(p =>
                {
                    string left = alias + "." + _e.Id(p.otherCol);
                    string right = srcRef + "." + _e.Id(p.srcCol);
                    return S.ReverseJoinCondition ? left + " = " + right : right + " = " + left;
                });
                string condition = string.Join(" " + _e.Kw("and") + " ", parts);
                string insert = name + (S.Aliases.UseAsKeyword ? " " + _e.Kw("as") + " " : " ") + alias + " " + _e.Kw("on") + " " + condition;
                if (!added.Add(insert)) return;
                _items.Add(new CompletionItem
                {
                    Label = insert,
                    InsertText = insert,
                    FilterText = other.Name,
                    Kind = CompletionKind.Join,
                    Group = group,
                    Order = order,
                    Description = why,
                });
            }

            private static bool Same(string schema, string table, DbObject o) =>
                string.Equals(schema, o.Schema, StringComparison.OrdinalIgnoreCase) && string.Equals(table, o.Name, StringComparison.OrdinalIgnoreCase);

            private void AddJoinCondition()
            {
                if (_c.RightAfterOn && _c.JoinTarget != null) AddOnConditions(_c.JoinTarget, 0);
                AddExpression(baseGroup: 1);
            }

            /// <summary>
            /// ON conditions between the joined source and each earlier one: foreign keys; with none, names (a column
            /// named after the other table plus Id against that table's key, <see cref="JoinNaming"/>), then same-named
            /// key columns. All above the column list.
            /// </summary>
            private void AddOnConditions(Source joined, int group, string lead = "")
            {
                var db = Db;
                string jRef = _e.Id(joined.RefName);
                var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var other in _c.Sources.Where(s => s != joined && s.StartTok < joined.StartTok))
                {
                    string oRef = _e.Id(other.RefName);
                    bool any = false;
                    if (db != null && joined.Object != null && other.Object != null)
                    {
                        foreach (var fk in db.ForeignKeysOf(joined.Object))
                        {
                            bool jParent = Same(fk.ParentSchema, fk.ParentTable, joined.Object) && Same(fk.ReferencedSchema, fk.ReferencedTable, other.Object);
                            bool jRefd = Same(fk.ReferencedSchema, fk.ReferencedTable, joined.Object) && Same(fk.ParentSchema, fk.ParentTable, other.Object);
                            if (jParent) any |= AddCondition(fk.Columns.Select(p => (p.Key, p.Value)), jRef, oRef, group, "foreign key " + fk.Name, 0, added, lead);
                            if (jRefd) any |= AddCondition(fk.Columns.Select(p => (p.Value, p.Key)), jRef, oRef, group, "foreign key " + fk.Name, 0, added, lead);
                        }
                    }
                    if (any) continue;

                    // No foreign key. Names and types: joined.OrderId = other.Id, joined.Id = other.CustomerId,
                    // joined.Order_Guid = other.OrderGuid; a prefixed name (FromShipmentId) after the plain ones.
                    string jName = joined.Object?.Name ?? joined.Name, oName = other.Object?.Name ?? other.Name;
                    var jShape = joined.Columns.Select(c => (c.Name, c.DataType, c.IsPrimaryKey)).ToList();
                    var oShape = other.Columns.Select(c => (c.Name, c.DataType, c.IsPrimaryKey)).ToList();
                    bool self = joined.Object != null && ReferenceEquals(joined.Object, other.Object);
                    foreach (var jc in joined.Columns)
                    {
                        var m = JoinNaming.Match(jc.Name, oName, allowPrefix: true);
                        if (!m.Found) continue;
                        foreach (var t in JoinNaming.Targets(oName, oShape, jc.Name, jc.DataType, m.Ending))
                            if (!(self && string.Equals(t.Column, jc.Name, StringComparison.OrdinalIgnoreCase)))
                                AddCondition(new[] { (jc.Name, t.Column) }, jRef, oRef, group, Named(jc.Name, oName, t.Column), 1 + t.Rank + (m.Prefixed ? 8 : 0), added, lead);
                    }
                    foreach (var oc in other.Columns)
                    {
                        var m = JoinNaming.Match(oc.Name, jName, allowPrefix: true);
                        if (!m.Found) continue;
                        foreach (var t in JoinNaming.Targets(jName, jShape, oc.Name, oc.DataType, m.Ending))
                            if (!(self && string.Equals(t.Column, oc.Name, StringComparison.OrdinalIgnoreCase)))
                                AddCondition(new[] { (t.Column, oc.Name) }, jRef, oRef, group, Named(oc.Name, jName, t.Column), 1 + t.Rank + (m.Prefixed ? 8 : 0), added, lead);
                    }

                    // Then same-named columns where one side is a key, or named like an id (not two surrogate keys both called Id).
                    foreach (var jc in joined.Columns)
                    {
                        var oc = other.Columns.FirstOrDefault(x => string.Equals(x.Name, jc.Name, StringComparison.OrdinalIgnoreCase));
                        if (oc == null || JoinNaming.IsGeneric(jc.Name) || !JoinNaming.Compatible(jc.DataType, oc.DataType)) continue;
                        bool keyish = jc.IsPrimaryKey || oc.IsPrimaryKey || jc.Name.EndsWith("id", StringComparison.OrdinalIgnoreCase) || jc.Name.EndsWith("key", StringComparison.OrdinalIgnoreCase) || jc.Name.EndsWith("code", StringComparison.OrdinalIgnoreCase);
                        if (keyish) AddCondition(new[] { (jc.Name, oc.Name) }, jRef, oRef, group, "matching column names", 30, added, lead);
                    }
                }
            }

            private bool AddCondition(IEnumerable<(string joinedCol, string otherCol)> pairs, string jRef, string oRef, int group, string why, int order, HashSet<string> added, string lead = "")
            {
                var parts = pairs.Select(p =>
                {
                    string left = jRef + "." + _e.Id(p.joinedCol);
                    string right = oRef + "." + _e.Id(p.otherCol);
                    return S.ReverseJoinCondition ? left + " = " + right : right + " = " + left;
                }).ToList();
                if (parts.Count == 0) return false;
                string text = lead + string.Join(" " + _e.Kw("and") + " ", parts);
                if (!added.Add(text)) return true;
                _items.Add(new CompletionItem { Label = text, InsertText = text, FilterText = text, Kind = CompletionKind.Join, Group = group, Order = order, Description = why });
                return true;
            }

            // ------------------------------------------------------------ expressions

            private void AddExpression(int baseGroup = 0)
            {
                if (_c.HasQualifier)
                {
                    AddQualifiedMembers();
                    return;
                }
                if (_c.AfterOperand)
                {
                    AddKeywords(AfterOperandKeywords, baseGroup);
                    return;
                }
                var sources = VisibleSources();
                var nameCounts = sources.SelectMany(s => s.Columns.Select(c => c.Name)).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                foreach (var s in sources)
                {
                    foreach (var col in s.Columns)
                    {
                        string colId = _e.Id(col.Name);
                        bool qualify = s.Alias != null && S.QualifyColumnsWithAlias;
                        string insert = qualify ? _e.Id(s.Alias) + "." + colId : colId;
                        bool ambiguous = nameCounts.TryGetValue(col.Name, out int n) && n > 1;
                        _items.Add(new CompletionItem
                        {
                            Label = ambiguous ? s.RefName + "." + col.Name : col.Name,
                            FilterText = col.Name,
                            InsertText = insert,
                            Kind = CompletionKind.Column,
                            Group = baseGroup,
                            Description = col.Name + " " + (col.DataType ?? "") + (col.IsPrimaryKey ? " (PK)" : "") + "\n" + DescribeSource(s),
                        });
                    }
                }
                foreach (var s in sources)
                {
                    if (string.IsNullOrEmpty(s.RefName)) continue;
                    _items.Add(new CompletionItem { Label = s.RefName, InsertText = _e.Id(s.RefName), Kind = CompletionKind.Alias, Group = baseGroup + 1, Description = DescribeSource(s) });
                }
                AddVariables(baseGroup + 2);
                AddFunctions(baseGroup + 3);
                AddKeywords(ExpressionKeywords, baseGroup + 4);
                if (sources.Count == 0 && Db != null)
                {
                    // SELECT list before FROM: offer tables so "select ... from" can be typed out of order.
                    AddSchemas(Db, baseGroup + 6);
                }
            }

            private static string DescribeSource(Source s)
            {
                switch (s.Kind)
                {
                    case SourceKind.Derived: return "derived table " + s.RefName;
                    case SourceKind.Cte: return "CTE " + s.Name + (s.Alias != null ? " as " + s.Alias : "");
                    case SourceKind.Variable: return "table variable " + s.Name;
                    case SourceKind.Temp: return "temp table " + s.Name + (s.Alias != null ? " as " + s.Alias : "");
                    default: return (s.Object != null ? s.Object.FullName : s.Name) + (s.Alias != null ? " as " + s.Alias : "");
                }
            }

            /// <summary>Sources of the current query plus enclosing ones (correlated subqueries).</summary>
            private List<Source> VisibleSources()
            {
                var list = new List<Source>(_c.Sources);
                foreach (var o in _c.OuterSources)
                    if (!list.Any(x => string.Equals(x.RefName, o.RefName, StringComparison.OrdinalIgnoreCase))) list.Add(o);
                return list;
            }

            private void AddFunctions(int group)
            {
                foreach (var f in Keywords.FunctionNames.Where(n => !n.StartsWith("@@", StringComparison.Ordinal) && !n.StartsWith("sp_", StringComparison.OrdinalIgnoreCase)))
                {
                    string name = _e.Fn(f);
                    string insert = name;
                    int? caretAt = null;
                    if (S.AddParenthesesToFunctions && !Niladic.Contains(f))
                    {
                        insert = name + "()";
                        if (!NoArgs.Contains(f)) caretAt = name.Length + 1;
                    }
                    _items.Add(new CompletionItem { Label = name, InsertText = insert, CaretOffset = caretAt, Kind = CompletionKind.BuiltinFunction, Group = group, Description = "built-in function" });
                }
                var db = Db;
                if (db == null) return;
                foreach (var o in db.Objects.Where(o => o.Kind == DbObjectKind.ScalarFunction))
                {
                    // Scalar UDFs always need the schema.
                    string insert = _e.Id(o.Schema) + "." + _e.Id(o.Name);
                    int? caretAt = null;
                    if (S.AddParenthesesToFunctions)
                    {
                        if (o.Parameters.Count > 0) caretAt = insert.Length + 1;
                        insert += "()";
                    }
                    _items.Add(new CompletionItem
                    {
                        Label = o.Schema + "." + o.Name,
                        FilterText = o.Name,
                        InsertText = insert,
                        CaretOffset = caretAt,
                        Kind = CompletionKind.ScalarFunction,
                        Group = group,
                        Description = Describe(o),
                        Object = o,
                    });
                }
            }

            /// <summary>"alias." columns, "schema." functions, "db." schemas.</summary>
            private void AddQualifiedMembers()
            {
                var q = _c.Qualifier;
                var sources = VisibleSources();
                Source src = null;
                if (q.Count == 1)
                    src = sources.FirstOrDefault(s => string.Equals(s.RefName, q[0], StringComparison.OrdinalIgnoreCase));
                if (src == null)
                {
                    // schema.table or db.schema.table written out in full, without an alias.
                    string name = q[q.Count - 1];
                    string schema = q.Count >= 2 ? q[q.Count - 2] : null;
                    src = sources.FirstOrDefault(s => s.Alias == null && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)
                        && (schema == null || string.Equals(s.Object?.Schema ?? s.Schema, schema, StringComparison.OrdinalIgnoreCase)));
                }
                if (src == null && q.Count == 1 && (string.Equals(q[0], "inserted", StringComparison.OrdinalIgnoreCase) || string.Equals(q[0], "deleted", StringComparison.OrdinalIgnoreCase)))
                {
                    // OUTPUT inserted.|, or inserted.| in a trigger body.
                    src = _c.PseudoTable();
                }
                if (src == null && q.Count == 1)
                {
                    // A table that is not in FROM yet: list its columns anyway (typing the select list first).
                    var o = _c.ResolveObject(null, null, q[0]);
                    if (o != null && o.IsRowset && Db?.HasSchema(q[0]) != true)
                        src = new Source { Kind = SourceKind.Object, Name = o.Name, Object = o, Columns = o.Columns.Select(SqlContext.ToInfo).ToList() };
                }
                if (src != null)
                {
                    foreach (var col in src.Columns)
                    {
                        _items.Add(new CompletionItem
                        {
                            Label = col.Name,
                            InsertText = _e.Id(col.Name),
                            Kind = CompletionKind.Column,
                            Group = 0,
                            Description = col.Name + " " + (col.DataType ?? "") + (col.IsPrimaryKey ? " (PK)" : "") + "\n" + DescribeSource(src),
                        });
                    }
                    if (src.Columns.Count > 0)
                    {
                        // alias.* stays available as a choice.
                    }
                    return;
                }
                // schema. -> scalar and table functions (in expressions), db. -> schemas
                if (!ResolveObjectQualifier(out var db, out var sch, out bool databaseOnly)) return;
                if (databaseOnly)
                {
                    AddSchemas(db, 0);
                    return;
                }
                if (db == null || sch == null) return;
                foreach (var o in db.Objects.Where(o => string.Equals(o.Schema, sch, StringComparison.OrdinalIgnoreCase)))
                {
                    if (o.Kind != DbObjectKind.ScalarFunction && o.Kind != DbObjectKind.TableFunction && !o.IsRowset) continue;
                    string insert = _e.Id(o.Name);
                    int? caretAt = null;
                    if ((o.Kind == DbObjectKind.ScalarFunction || o.Kind == DbObjectKind.TableFunction) && S.AddParenthesesToFunctions)
                    {
                        if (o.Parameters.Count > 0) caretAt = insert.Length + 1;
                        insert += "()";
                    }
                    _items.Add(new CompletionItem
                    {
                        Label = o.Name,
                        InsertText = insert,
                        CaretOffset = caretAt,
                        Kind = KindOf(o.Kind),
                        Group = o.Kind == DbObjectKind.ScalarFunction ? 0 : 1,
                        Description = Describe(o),
                        Object = o,
                    });
                }
            }

            // ------------------------------------------------------------ DML column lists

            private void AddSetColumns()
            {
                if (_c.HasQualifier)
                {
                    AddQualifiedMembers();
                    return;
                }
                var target = _c.Target;
                if (target != null)
                {
                    if (target.Columns.Count == 0 && target.Object == null)
                    {
                        // UPDATE alias SET: the alias names a FROM source.
                        var named = _c.Sources.FirstOrDefault(s => string.Equals(s.RefName, target.Name, StringComparison.OrdinalIgnoreCase));
                        if (named != null) target = named;
                    }
                    foreach (var col in target.Columns.Where(x => !x.IsIdentity && !x.IsComputed))
                    {
                        _items.Add(new CompletionItem
                        {
                            Label = col.Name,
                            InsertText = _e.Id(col.Name),
                            Kind = CompletionKind.Column,
                            Group = 0,
                            Description = col.Name + " " + (col.DataType ?? "") + "\n" + DescribeSource(target),
                        });
                    }
                }
                AddVariables(1);
            }

            private void AddInsertColumns()
            {
                var target = _c.Target;
                if (target == null) return;
                var cols = target.Columns.Where(x => !x.IsIdentity && !x.IsComputed).ToList();
                if (cols.Count > 1 && _c.WordIndex < 0)
                {
                    string all = string.Join(", ", cols.Select(x => _e.Id(x.Name)));
                    _items.Add(new CompletionItem { Label = "(all columns)", FilterText = "*", InsertText = all, Kind = CompletionKind.Column, Group = 0, Description = all });
                }
                foreach (var col in cols)
                {
                    _items.Add(new CompletionItem
                    {
                        Label = col.Name,
                        InsertText = _e.Id(col.Name),
                        Kind = CompletionKind.Column,
                        Group = 1,
                        Description = col.Name + " " + (col.DataType ?? "") + (col.Nullable ? "" : " not null"),
                    });
                }
            }

            // ------------------------------------------------------------ DDL and permissions

            /// <summary>The columns of one table (CREATE INDEX ... ON t (|), ALTER TABLE t DROP COLUMN |, REFERENCES t (|)).</summary>
            private void AddTableColumns()
            {
                var target = _c.Target;
                // In a string the qualifier is the table itself (sp_rename 'Sales.Customer.|').
                if (target == null || (_c.HasQualifier && !_c.InString)) return;
                foreach (var col in target.Columns)
                {
                    _items.Add(new CompletionItem
                    {
                        Label = col.Name,
                        // A string argument (COL_LENGTH, sp_rename) takes the bare name.
                        InsertText = _c.InString ? col.Name.Replace("'", "''") : _e.Id(col.Name),
                        Kind = CompletionKind.Column,
                        Group = 0,
                        Description = col.Name + " " + (col.DataType ?? "") + (col.IsPrimaryKey ? " (PK)" : "") + "\n" + DescribeSource(target),
                    });
                }
            }

            /// <summary>Users and roles of the current database that fit the filter; fixed roles and public after the rest.</summary>
            private void AddPrincipals(PrincipalFilter filter, int group)
            {
                var db = Db;
                if (db == null || _c.HasQualifier) return;
                foreach (var p in db.Principals)
                {
                    bool isPublic = p.IsBuiltIn && string.Equals(p.Name, "public", StringComparison.OrdinalIgnoreCase);
                    PrincipalFilter kind = isPublic ? PrincipalFilter.Public
                        : p.IsBuiltIn ? PrincipalFilter.FixedRoles
                        : p.Kind == DbPrincipalKind.Role ? PrincipalFilter.Roles
                        : p.Kind == DbPrincipalKind.ApplicationRole ? PrincipalFilter.ApplicationRoles
                        : PrincipalFilter.Users;
                    if ((filter & kind) == 0) continue;
                    // EXECUTE AS USER = '...' and sp_addrolemember take the name as it is, not as an identifier.
                    string insert = _c.InString ? p.Name.Replace("'", "''") : isPublic ? _e.Kw("public") : _e.Id(p.Name);
                    _items.Add(new CompletionItem
                    {
                        Label = p.Name,
                        InsertText = insert,
                        Kind = CompletionKind.Principal,
                        Group = group + (p.IsBuiltIn ? 1 : 0),
                        Description = p.Name + " (" + DescribePrincipal(p) + ")",
                    });
                }
            }

            private static string DescribePrincipal(DbPrincipal p)
            {
                if (p.IsBuiltIn) return string.Equals(p.Name, "public", StringComparison.OrdinalIgnoreCase) ? "role every user belongs to" : "fixed database role";
                switch (p.Kind)
                {
                    case DbPrincipalKind.Group: return "group";
                    case DbPrincipalKind.Role: return "database role";
                    case DbPrincipalKind.ApplicationRole: return "application role";
                    default: return "user";
                }
            }

            // ------------------------------------------------------------ EXEC

            private void AddExecParameters(int group)
            {
                if (_c.ExecName == null) return;
                var o = _c.ResolveObject(null, _c.ExecSchema, _c.ExecName);
                if (o == null) return;
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = _c.StatementStart; i < _c.T.Count && i < _c.StatementEnd; i++)
                    if (_c.T[i].Kind == TokKind.Variable && i + 1 < _c.T.Count && _c.T[i + 1].Kind == TokKind.Equals && i != _c.WordIndex) used.Add(_c.T[i].Name);
                int order = 0;
                foreach (var p in o.Parameters)
                {
                    order++;
                    if (used.Contains(p.Name)) continue;
                    _items.Add(new CompletionItem
                    {
                        Order = order,
                        Label = p.Name,
                        InsertText = p.Name + " = ",
                        FilterText = p.Name,
                        Kind = CompletionKind.Parameter,
                        Group = group,
                        Description = p.Name + " " + p.DataType + (p.IsOutput ? " output" : "") + (p.HasDefault ? " (optional)" : ""),
                    });
                }
            }
        }

        /// <summary>The database named by the last USE before the caret (outside comments and strings), or null.</summary>
        public string DatabaseInUse(string text, int caret)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string db = null;
            var tokens = Parsing.SqlScript.Lex(text.Substring(0, Math.Max(0, Math.Min(caret, text.Length))), _version);
            for (int i = 0; i < tokens.Count; i++)
            {
                if (!string.Equals(tokens[i].Text, "USE", StringComparison.OrdinalIgnoreCase)) continue;
                int j = i + 1;
                while (j < tokens.Count && (tokens[j].TokenType == TSqlTokenType.WhiteSpace || tokens[j].TokenType == TSqlTokenType.MultilineComment)) j++;
                if (j >= tokens.Count) break;
                var t = tokens[j];
                if (t.TokenType == TSqlTokenType.Identifier || t.TokenType == TSqlTokenType.QuotedIdentifier)
                {
                    // Not "option (use hint ...)" or "with (use ...)": USE starts a statement.
                    int p = i - 1;
                    while (p >= 0 && (tokens[p].TokenType == TSqlTokenType.WhiteSpace || tokens[p].TokenType == TSqlTokenType.SingleLineComment || tokens[p].TokenType == TSqlTokenType.MultilineComment)) p--;
                    if (p >= 0 && tokens[p].TokenType == TSqlTokenType.LeftParenthesis) continue;
                    db = Identifiers.Unquote(t.Text);
                }
            }
            return db;
        }

        // ---------------------------------------------------------------- Tab expansions

        /// <summary>
        /// Tab at the caret: "*" or "alias.*" in a select list becomes the column list, "alter procedure name"
        /// becomes the object's full definition, and "exec proc" gets the procedure's parameters. Null when none
        /// applies.
        /// </summary>
        public ExpansionEdit TryExpand(string text, int caret, ICompletionMetadata metadata)
        {
            var c = SqlContext.Analyze(text, caret, metadata, _version);
            if (c.Suppressed || c.InString) return null;
            var edit = ExpandStar(c);
            if (edit != null)
            {
                edit.Kind = ExpansionKind.Columns;
                return edit;
            }
            edit = ExpandDefinition(c, metadata);
            if (edit != null)
            {
                edit.Kind = ExpansionKind.Definition;
                return edit;
            }
            edit = ExpandParameters(c, metadata);
            if (edit != null) edit.Kind = ExpansionKind.Parameters;
            return edit;
        }

        private ExpansionEdit ExpandStar(SqlContext c)
        {
            if (c.WordIndex >= 0 || c.Before < 0) return null;
            var star = c.T[c.Before];
            if (star.Kind != TokKind.Star || star.End != c.Caret) return null;
            int i = c.Before;
            string qualifier = null;
            int start = star.Start;
            if (i >= 2 && c.T[i - 1].Kind == TokKind.Dot && c.T[i - 2].IsName)
            {
                qualifier = c.T[i - 2].Name;
                start = c.T[i - 2].Start;
                // schema.table.* : take the last part.
                if (i >= 4 && c.T[i - 3].Kind == TokKind.Dot && c.T[i - 4].IsName) start = c.T[i - 4].Start;
                i -= 2;
            }
            var prev = i - 1 >= 0 ? c.T[i - 1] : null;
            // A select-list element starts after SELECT, DISTINCT, ALL, TOP n, or a comma.
            bool listStart = prev != null && (prev.Is("SELECT") || prev.Is("DISTINCT") || prev.Is("ALL") || prev.Kind == TokKind.Comma
                || prev.Kind == TokKind.Number || prev.Kind == TokKind.RParen || prev.Is("PERCENT") || prev.Is("TIES"));
            if (!listStart) return null;
            if (prev.Kind == TokKind.Number || prev.Kind == TokKind.RParen)
            {
                // TOP 10 * / TOP (10) *: make sure a TOP is there.
                int k = prev.Kind == TokKind.RParen && prev.Match >= 0 ? prev.Match - 1 : i - 2;
                if (k < 0 || !c.T[k].Is("TOP")) return null;
            }
            // count(*) and the like are not select-list stars.
            if (prev.Kind == TokKind.LParen) return null;

            List<Source> sources;
            if (qualifier != null)
            {
                var s = c.Sources.FirstOrDefault(x => string.Equals(x.RefName, qualifier, StringComparison.OrdinalIgnoreCase))
                    ?? c.Sources.FirstOrDefault(x => x.Alias == null && string.Equals(x.Name, qualifier, StringComparison.OrdinalIgnoreCase));
                if (s == null) return null;
                sources = new List<Source> { s };
            }
            else
            {
                sources = c.Sources.Where(s => s.Kind != SourceKind.Unknown).ToList();
            }
            if (sources.Count == 0 || sources.Any(s => s.Columns.Count == 0)) return null;

            bool many = c.Sources.Count > 1;
            var names = new List<string>();
            foreach (var s in sources)
            {
                foreach (var col in s.Columns)
                {
                    string id = Id(col.Name);
                    bool qualify = qualifier != null || (s.Alias != null && _s.QualifyColumnsWithAlias) || many;
                    names.Add(qualify && !string.IsNullOrEmpty(s.RefName) ? Id(s.RefName) + "." + id : id);
                }
            }
            string single = string.Join(", ", names);
            var plain = new ExpansionEdit { Start = start, Length = c.Caret - start, NewText = single, Caret = start + single.Length };
            return FormatExpanded(c.Text, plain) ?? StackColumns(c, start, prev, names);
        }

        /// <summary>
        /// Applies an expansion, then formats the statement around it with the profile. The result is one
        /// edit covering only what changed. Null when the statement cannot be formatted (it does not parse
        /// yet, or there is no formatter), so the caller can fall back to its own layout.
        /// </summary>
        private ExpansionEdit FormatExpanded(string text, ExpansionEdit edit)
        {
            if (_formatter == null) return null;
            string expanded = text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
            FormatResult r;
            try
            {
                r = _formatter.FormatRange(expanded, edit.Caret, edit.Caret, quiet: true);
            }
            catch (Exception)
            {
                return null;
            }
            if (r == null || !r.Success) return null;
            if (!r.Changed && _formatter.FindStatementAt(expanded, edit.Caret) == null) return null;
            string result = r.ApplyTo(expanded);
            int caret = Math.Max(0, Math.Min(result.Length, r.MapOffset(edit.Caret)));

            // One edit spanning only the changed part, so undo and the editor's change tracking stay small.
            int prefix = 0;
            int max = Math.Min(text.Length, result.Length);
            while (prefix < max && text[prefix] == result[prefix]) prefix++;
            int suffix = 0;
            while (suffix < max - prefix && text[text.Length - 1 - suffix] == result[result.Length - 1 - suffix]) suffix++;
            return new ExpansionEdit
            {
                Start = prefix,
                Length = text.Length - prefix - suffix,
                NewText = result.Substring(prefix, result.Length - prefix - suffix),
                Caret = caret,
            };
        }

        /// <summary>
        /// Lays the expanded columns out one per line, the way the formatter stacks a select list:
        /// a break after SELECT, the list indented one level, the profile's comma style, and
        /// whatever followed the star on its line (usually FROM) moved to a line of its own.
        /// </summary>
        private ExpansionEdit StackColumns(SqlContext c, int start, Tok prev, List<string> names)
        {
            string text = c.Text;
            string eol = DocEol(text);
            var textOptions = _profile.Text ?? new TextOptions();
            string unit = textOptions.UseTabs ? "\t" : new string(' ', Math.Max(1, textOptions.IndentSize));
            var selectList = _profile.Select?.SelectList ?? new SelectListOptions();
            var lists = _profile.Lists ?? new ListOptions();

            // The SELECT this list belongs to: walk back over balanced parens.
            Tok select = null;
            for (int j = c.T.IndexOf(prev); j >= 0; j--)
            {
                var t = c.T[j];
                if (t.Kind == TokKind.RParen && t.Match >= 0 && t.Match < j) { j = t.Match; continue; }
                if (t.Kind == TokKind.LParen || t.Kind == TokKind.Semicolon) break;
                if (t.Is("SELECT")) { select = t; break; }
            }
            string baseIndent = LineIndent(text, select != null ? select.Start : start);

            bool onSelectLine = select != null && !IsLineBreakBetween(text, select.End, start);
            bool first = prev.Kind != TokKind.Comma;
            string itemIndent = onSelectLine ? baseIndent + (selectList.IndentList?.Enabled != false ? unit : "") : LineIndent(text, start);

            // Lists.AlignFirstItem: a first column on a line of its own lines up with the ones after the commas.
            string lead = "";
            string pad = lists.FirstItemPad();
            bool startsLine = onSelectLine ? selectList.BreakBeforeFirstColumn : AtLineStart(text, start);
            if (first && pad.Length > 0 && startsLine && (names.Count > 1 || CommaFollows(text, c.Caret)))
            {
                // A star already padded (formatted that way): the commas go a pad to its left.
                if (!onSelectLine && Padded(itemIndent, pad, textOptions)) itemIndent = itemIndent.Substring(0, itemIndent.Length - pad.Length);
                else lead = pad;
            }
            string separator = lists.CommaBeforeItem
                ? eol + itemIndent + "," + (lists.NoSpaceAfterLeadingComma ? "" : " ")
                : "," + eol + itemIndent;

            var sb = new StringBuilder();
            int editStart = start;
            if (onSelectLine && first && selectList.BreakBeforeFirstColumn)
            {
                // "select *" -> "select" + break: drop the space after the keyword.
                editStart = prev.End;
                sb.Append(eol).Append(itemIndent);
            }
            sb.Append(lead).Append(string.Join(separator, names));
            int caret = editStart + sb.Length;

            // Text after the star on the same line.
            int end = c.Caret;
            int k = end;
            while (k < text.Length && (text[k] == ' ' || text[k] == '\t')) k++;
            bool restOnLine = k < text.Length && text[k] != '\r' && text[k] != '\n';
            if (restOnLine)
            {
                char ch = text[k];
                if (ch == ',')
                {
                    // "*, other": the comma starts the next stacked line.
                    if (lists.CommaBeforeItem)
                    {
                        k++;
                        while (k < text.Length && (text[k] == ' ' || text[k] == '\t')) k++;
                        sb.Append(separator);
                        end = k;
                    }
                }
                else if (ch != ')' && ch != ';' && !(ch == '-' && k + 1 < text.Length && text[k + 1] == '-'))
                {
                    sb.Append(eol).Append(baseIndent);
                    end = k;
                }
            }
            string newText = sb.ToString();
            return new ExpansionEdit { Start = editStart, Length = end - editStart, NewText = newText, Caret = caret };
        }

        private static string DocEol(string text) => text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n";

        /// <summary>Only spaces and tabs between the start of the line and <paramref name="pos"/>.</summary>
        private static bool AtLineStart(string text, int pos)
        {
            for (int i = Math.Min(pos, text.Length) - 1; i >= 0 && text[i] != '\n' && text[i] != '\r'; i--)
                if (text[i] != ' ' && text[i] != '\t') return false;
            return true;
        }

        /// <summary>The next thing after <paramref name="pos"/> on its line is a comma.</summary>
        private static bool CommaFollows(string text, int pos)
        {
            int k = pos;
            while (k < text.Length && (text[k] == ' ' || text[k] == '\t')) k++;
            return k < text.Length && text[k] == ',';
        }

        /// <summary>
        /// <paramref name="indent"/> is a whole number of indent levels plus <paramref name="pad"/> (a first item
        /// already lined up with the leading commas under it).
        /// </summary>
        private static bool Padded(string indent, string pad, TextOptions t)
        {
            if (!indent.EndsWith(pad, StringComparison.Ordinal)) return false;
            int tab = Math.Max(1, t.TabSize), columns = 0;
            for (int i = 0; i < indent.Length - pad.Length; i++) columns = indent[i] == '\t' ? (columns / tab + 1) * tab : columns + 1;
            return columns % Math.Max(1, t.IndentSize) == 0;
        }

        private static string LineIndent(string text, int pos)
        {
            int ls = Math.Min(pos, text.Length);
            while (ls > 0 && text[ls - 1] != '\n' && text[ls - 1] != '\r') ls--;
            int e = ls;
            while (e < text.Length && (text[e] == ' ' || text[e] == '\t')) e++;
            return text.Substring(ls, e - ls);
        }

        /// <summary>
        /// What Tab would expand at the caret, without expanding it: cheap enough for a hint. A definition counts
        /// only when the object is in the loaded metadata; its text is not fetched.
        /// </summary>
        public ExpansionKind ExpansionAt(string text, int caret, ICompletionMetadata metadata)
        {
            var c = SqlContext.Analyze(text, caret, metadata, _version);
            if (c.Suppressed || c.InString) return ExpansionKind.None;
            if (ExpandStar(c) != null) return ExpansionKind.Columns;
            if (metadata == null) return ExpansionKind.None;
            if (DefinitionTarget(c, out var parts, out _))
            {
                var o = c.ResolveObject(parts.Count >= 3 ? parts[0] : null, parts.Count >= 2 ? parts[parts.Count - 2] : null, parts[parts.Count - 1]);
                return o != null && o.Kind != DbObjectKind.Table && o.Kind != DbObjectKind.TableType && o.Kind != DbObjectKind.Synonym
                    ? ExpansionKind.Definition : ExpansionKind.None;
            }
            return ExecTarget(c, out var execParts) && ExecProcedure(c, execParts) != null ? ExpansionKind.Parameters : ExpansionKind.None;
        }

        // ---------------------------------------------------------------- EXEC parameters

        /// <summary>
        /// EXEC [@rc =] [db.][schema.]proc&lt;caret&gt; with nothing but whitespace after the name in the statement
        /// (no parameters yet): the name's parts.
        /// </summary>
        private static bool ExecTarget(SqlContext c, out List<string> parts)
        {
            parts = null;
            int last = c.WordIndex >= 0 ? c.WordIndex : c.Before;
            if (last < 0 || !c.T[last].IsName || c.T[last].End != c.Caret) return false;
            int k = last;
            var names = new List<string> { c.T[k].Name };
            while (k >= 2 && c.T[k - 1].Kind == TokKind.Dot && c.T[k - 2].IsName)
            {
                names.Insert(0, c.T[k - 2].Name);
                k -= 2;
            }
            if (names.Count > 3 || k < 1) return false;
            var b = c.T[k - 1];
            if (b.Kind == TokKind.Equals && k >= 3 && c.T[k - 2].Kind == TokKind.Variable) b = c.T[k - 3];
            if (!(b.Is("EXEC") || b.Is("EXECUTE"))) return false;
            int next = last + 1;
            if (next < c.T.Count && next < c.StatementEnd && c.T[next].Kind != TokKind.Semicolon) return false;
            parts = names;
            return true;
        }

        /// <summary>The procedure an EXEC names, when it has parameters to fill in.</summary>
        private static DbObject ExecProcedure(SqlContext c, List<string> parts)
        {
            var o = c.ResolveObject(parts.Count >= 3 ? parts[0] : null, parts.Count >= 2 ? parts[parts.Count - 2] : null, parts[parts.Count - 1]);
            return o != null && o.Kind == DbObjectKind.Procedure && o.Parameters.Count > 0 ? o : null;
        }

        /// <summary>
        /// "exec proc" + Tab: every parameter as "@p = value", the value being its default from the procedure's
        /// definition, null when it has none, or DEFAULT when it has one that could not be read. OUTPUT parameters
        /// get "@p = @p output" (a constant cannot take OUTPUT). The statement is then laid out by the profile.
        /// </summary>
        private ExpansionEdit ExpandParameters(SqlContext c, ICompletionMetadata md)
        {
            if (md == null || !ExecTarget(c, out var parts)) return null;
            var proc = ExecProcedure(c, parts);
            if (proc == null) return null;
            string database = parts.Count >= 3 ? parts[0] : md.Current?.Name;
            Dictionary<string, string> defaults;
            try
            {
                defaults = ProcedureDefaults.Parse(md.GetDefinition(database, proc.Schema, proc.Name), _version);
            }
            catch (Exception)
            {
                defaults = null;
            }
            var items = new List<string>();
            foreach (var p in proc.Parameters)
            {
                string value;
                if (p.IsOutput) value = p.Name + " " + Kw("output");
                else if (defaults != null && defaults.TryGetValue(p.Name, out var d)) value = d ?? Kw("null");
                else value = p.HasDefault ? Kw("default") : Kw("null");
                items.Add(p.Name + " = " + value);
            }
            string single = " " + string.Join(", ", items);
            var plain = new ExpansionEdit { Start = c.Caret, Length = 0, NewText = single, Caret = c.Caret + single.Length };
            return FormatExpanded(c.Text, plain) ?? StackParameters(c, items);
        }

        /// <summary>
        /// Lays the parameters out as the formatter does an EXEC when the statement cannot be formatted: one per
        /// line under the name, indented, with the profile's comma style.
        /// </summary>
        private ExpansionEdit StackParameters(SqlContext c, List<string> items)
        {
            string eol = DocEol(c.Text);
            var textOptions = _profile.Text ?? new TextOptions();
            var exec = _profile.Execute ?? new ExecuteOptions();
            var lists = _profile.Lists ?? new ListOptions();
            string newText;
            if (exec.Stack == StackMode.None || exec.Stack == StackMode.SingleLine)
            {
                newText = " " + string.Join(", ", items);
            }
            else
            {
                string unit = exec.IndentParameters?.Enabled == false ? ""
                    : textOptions.UseTabs ? "\t"
                    : new string(' ', Math.Max(1, exec.IndentParameters?.Size > 0 ? exec.IndentParameters.Size : textOptions.IndentSize));
                string indent = LineIndent(c.Text, c.Caret) + unit;
                string separator = lists.CommaBeforeItem
                    ? eol + indent + "," + (lists.NoSpaceAfterLeadingComma ? "" : " ")
                    : "," + eol + indent;
                // Lists.AlignFirstItem: the first parameter, on a line of its own, lines up with the ones after the commas.
                string lead = items.Count > 1 ? lists.FirstItemPad() : "";
                newText = (exec.BreakBeforeParameters ? eol + indent + lead : " ") + string.Join(separator, items);
            }
            return new ExpansionEdit { Start = c.Caret, Length = 0, NewText = newText, Caret = c.Caret + newText.Length };
        }

        /// <summary>
        /// ALTER [PROC|PROCEDURE|FUNCTION|VIEW|TRIGGER] [db.][schema.]name&lt;caret&gt;, with nothing after it on the line
        /// and no definition following yet: the name's parts and the ALTER token.
        /// </summary>
        private static bool DefinitionTarget(SqlContext c, out List<string> parts, out Tok alter)
        {
            parts = null;
            alter = null;
            int last = c.WordIndex >= 0 ? c.WordIndex : c.Before;
            if (last < 0 || !c.T[last].IsName || c.T[last].End != c.Caret) return false;
            int k = last;
            parts = new List<string> { c.T[k].Name };
            while (k >= 2 && c.T[k - 1].Kind == TokKind.Dot && c.T[k - 2].IsName)
            {
                parts.Insert(0, c.T[k - 2].Name);
                k -= 2;
            }
            if (parts.Count > 3 || k < 2) return false;
            var kind = c.T[k - 1];
            alter = c.T[k - 2];
            if (!(kind.Is("PROC") || kind.Is("PROCEDURE") || kind.Is("FUNCTION") || kind.Is("VIEW") || kind.Is("TRIGGER"))) return false;
            if (!alter.Is("ALTER")) return false;
            if (k - 3 >= 0 && !IsLineBreakBetween(c.Text, c.T[k - 3].End, alter.Start) && c.T[k - 3].Kind != TokKind.Semicolon) return false;
            if (last + 1 < c.T.Count && !IsLineBreakBetween(c.Text, c.T[last].End, c.T[last + 1].Start)) return false;
            // The definition is already there (parameters, AS, RETURNS, ON ...): Tab again must not fill it in twice.
            if (last + 1 < c.T.Count && ContinuesDefinition(c.T[last + 1])) return false;
            return true;
        }

        private ExpansionEdit ExpandDefinition(SqlContext c, ICompletionMetadata md)
        {
            if (md == null || !DefinitionTarget(c, out var parts, out var alter)) return null;

            string name = parts[parts.Count - 1];
            string schema = parts.Count >= 2 ? parts[parts.Count - 2] : null;
            string database = parts.Count >= 3 ? parts[0] : md.Current?.Name;
            if (schema == null)
            {
                var o = c.ResolveObject(parts.Count >= 3 ? parts[0] : null, null, name);
                schema = o?.Schema;
            }
            string definition = md.GetDefinition(database, schema ?? md.Current?.DefaultSchema ?? "dbo", name);
            if (string.IsNullOrWhiteSpace(definition)) return null;

            string alterWord = alter.Text;
            string body = ToAlter(definition, alterWord, _version);
            if (body == null) return null;
            body = NormalizeNewlines(body, DocEol(c.Text));
            // The caret stays where it was: right after the object's name.
            int nameEnd = NameEndInAlter(body, _version);
            return new ExpansionEdit { Start = alter.Start, Length = c.Caret - alter.Start, NewText = body, Caret = alter.Start + (nameEnd >= 0 ? nameEnd : body.Length) };
        }

        private static bool ContinuesDefinition(Tok t) =>
            t.Kind == TokKind.Variable || t.Kind == TokKind.LParen || t.Kind == TokKind.Comma || t.Kind == TokKind.Equals
            || t.Is("AS") || t.Is("RETURNS") || t.Is("ON") || t.Is("WITH") || t.Is("FOR") || t.Is("AFTER") || t.Is("INSTEAD");

        /// <summary>
        /// Where the object's name ends in an "ALTER kind [schema.]name ..." definition, or -1 when the
        /// text does not start that way.
        /// </summary>
        internal static int NameEndInAlter(string body, int version)
        {
            var tokens = Parsing.SqlScript.Lex(body, version);
            int i = NextSolid(tokens, 0);
            if (i < 0 || !string.Equals(tokens[i].Text, "ALTER", StringComparison.OrdinalIgnoreCase)) return -1;
            i = NextSolid(tokens, i + 1); // PROCEDURE, FUNCTION, VIEW, TRIGGER
            if (i < 0) return -1;
            i = NextSolid(tokens, i + 1);
            int end = -1;
            while (i >= 0 && (tokens[i].TokenType == TSqlTokenType.Identifier || tokens[i].TokenType == TSqlTokenType.QuotedIdentifier))
            {
                end = tokens[i].Offset + tokens[i].Text.Length;
                int dot = NextSolid(tokens, i + 1);
                if (dot < 0 || tokens[dot].TokenType != TSqlTokenType.Dot) break;
                i = NextSolid(tokens, dot + 1);
            }
            return end;
        }

        private static int NextSolid(IList<TSqlParserToken> tokens, int from)
        {
            for (int i = from; i < tokens.Count; i++)
            {
                var t = tokens[i].TokenType;
                if (t != TSqlTokenType.WhiteSpace && t != TSqlTokenType.SingleLineComment && t != TSqlTokenType.MultilineComment) return i;
            }
            return -1;
        }

        private static bool IsLineBreakBetween(string text, int from, int to)
        {
            for (int i = Math.Max(0, from); i < to && i < text.Length; i++)
                if (text[i] == '\n' || text[i] == '\r') return true;
            return false;
        }

        /// <summary>Turns a stored "CREATE [OR ALTER] ..." definition into "ALTER ..."; keeps everything else as written.</summary>
        public static string ToAlter(string definition, string alterWord, int version)
        {
            if (definition == null) return null;
            var tokens = Parsing.SqlScript.Lex(definition, version);
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.TokenType == TSqlTokenType.WhiteSpace
                    || t.TokenType == TSqlTokenType.SingleLineComment
                    || t.TokenType == TSqlTokenType.MultilineComment) continue;
                if (!string.Equals(t.Text, "CREATE", StringComparison.OrdinalIgnoreCase)) return null;
                int end = t.Offset + t.Text.Length;
                // CREATE OR ALTER: drop the "OR ALTER".
                int j = i + 1;
                while (j < tokens.Count && tokens[j].TokenType == TSqlTokenType.WhiteSpace) j++;
                if (j < tokens.Count && string.Equals(tokens[j].Text, "OR", StringComparison.OrdinalIgnoreCase))
                {
                    int m = j + 1;
                    while (m < tokens.Count && tokens[m].TokenType == TSqlTokenType.WhiteSpace) m++;
                    if (m < tokens.Count && string.Equals(tokens[m].Text, "ALTER", StringComparison.OrdinalIgnoreCase)) end = tokens[m].Offset + tokens[m].Text.Length;
                }
                string head = definition.Substring(0, t.Offset);
                string tail = definition.Substring(end);
                // Leading blank lines in sys.sql_modules come from how the object was scripted; drop them.
                head = head.TrimStart('\r', '\n', ' ', '\t');
                return (head + alterWord + tail).TrimEnd();
            }
            return null;
        }

        private static string NormalizeNewlines(string s, string eol)
        {
            s = s.Replace("\r\n", "\n").Replace("\r", "\n");
            return eol == "\n" ? s : s.Replace("\n", eol);
        }
    }
}
