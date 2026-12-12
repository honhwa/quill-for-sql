using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// One pass over a parsed batch that records what the emitter needs to know about individual
    /// tokens: which are identifiers, data types, built-in functions or aliases (for text case), which
    /// are followed by a call parenthesis (for spacing), what kind of context each subquery sits in,
    /// and where fragments with a dedicated layout start.
    /// </summary>
    internal sealed class BatchAnalysis
    {
        private readonly IList<TSqlParserToken> _tokens;
        private readonly TextCaseOptions _case;

        public readonly HashSet<int> IdentifierTokens = new HashSet<int>();
        public readonly HashSet<int> DataTypeTokens = new HashSet<int>();
        public readonly HashSet<int> BuiltinTokens = new HashSet<int>();
        /// <summary>Tokens directly followed by an argument list: f(…), varchar(30), cast(…).</summary>
        public readonly HashSet<int> CalleeTokens = new HashSet<int>();
        public readonly HashSet<int> AliasDeclarationTokens = new HashSet<int>();
        /// <summary>Alias references and the spelling of their declaration.</summary>
        public readonly Dictionary<int, string> AliasReferences = new Dictionary<int, string>();
        public readonly Dictionary<TSqlFragment, SubqueryKind> SubqueryKinds = new Dictionary<TSqlFragment, SubqueryKind>();
        /// <summary>Identifier tokens and their spelling in the database ("Identifier case: as in database").</summary>
        public readonly Dictionary<int, string> IdentifierSpellings = new Dictionary<int, string>();
        private readonly Dictionary<int, List<TSqlFragment>> _handlerStarts = new Dictionary<int, List<TSqlFragment>>();

        /// <param name="names">Database spellings; only used when the identifier case is "as in database".</param>
        public BatchAnalysis(TSqlFragment root, IList<TSqlParserToken> tokens, TextCaseOptions textCase, IdentifierCatalog names = null)
        {
            _tokens = tokens;
            _case = textCase;
            var v = new Collector(this);
            root.Accept(v);
            v.ResolveAliases();
            if (names != null && textCase.Identifier == CaseStyle.AsDeclared)
                NameResolver.Resolve(root, tokens, names, IdentifierSpellings, i => DataTypeTokens.Contains(i) || BuiltinTokens.Contains(i));
            foreach (var list in _handlerStarts.Values)
                list.Sort((a, b) => (b.LastTokenIndex - b.FirstTokenIndex).CompareTo(a.LastTokenIndex - a.FirstTokenIndex));
        }

        /// <summary>The outermost fragment with a dedicated layout that starts at a token, is not being emitted already, and ends before a limit.</summary>
        public TSqlFragment HandlerAt(int tokenIndex, int endExclusive, HashSet<TSqlFragment> active)
        {
            if (!_handlerStarts.TryGetValue(tokenIndex, out var list)) return null;
            foreach (var f in list)
                if (!active.Contains(f) && f.LastTokenIndex < endExclusive) return f;
            return null;
        }

        public SubqueryKind KindOf(TSqlFragment subquery) =>
            SubqueryKinds.TryGetValue(subquery, out var k) ? k : SubqueryKind.Other;

        // ------------------------------------------------------------------ text case

        public string CaseFor(int index)
        {
            var t = _tokens[index];
            var text = t.Text;
            switch (t.TokenType)
            {
                case TSqlTokenType.Variable:
                    return ApplyCase(_case.Variable, text);
                case TSqlTokenType.QuotedIdentifier:
                    if (!_case.ApplyToQuotedIdentifiers || text.Length < 2) return text;
                    return text[0] + ApplyIdentifierRole(index, text.Substring(1, text.Length - 2)) + text[text.Length - 1];
                case TSqlTokenType.Identifier:
                    if (IdentifierTokens.Contains(index) || DataTypeTokens.Contains(index) || BuiltinTokens.Contains(index) || AliasDeclarationTokens.Contains(index) || AliasReferences.ContainsKey(index))
                        return ApplyIdentifierRole(index, text);
                    return Keywords.IsNonReserved(text) ? ApplyCase(_case.Keyword, text) : text;
                case TSqlTokenType.AsciiStringLiteral:
                case TSqlTokenType.UnicodeStringLiteral:
                case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                case TSqlTokenType.SingleLineComment:
                case TSqlTokenType.MultilineComment:
                case TSqlTokenType.WhiteSpace:
                case TSqlTokenType.Integer:
                case TSqlTokenType.Numeric:
                case TSqlTokenType.Real:
                case TSqlTokenType.Money:
                case TSqlTokenType.HexLiteral:
                case TSqlTokenType.Label:
                case TSqlTokenType.SqlCommandIdentifier:
                case TSqlTokenType.PseudoColumn:
                case TSqlTokenType.DollarPartition:
                    return text;
            }
            if (text.Length == 0 || !char.IsLetter(text[0])) return text;
            if (BuiltinTokens.Contains(index)) return ApplyCase(_case.BuiltinFunction, text);
            if (DataTypeTokens.Contains(index)) return ApplyCase(_case.DataType, text);
            return ApplyCase(_case.Keyword, text);
        }

        private string ApplyIdentifierRole(int index, string text)
        {
            if (AliasReferences.TryGetValue(index, out var declared))
            {
                if (_case.Alias == CaseStyle.AsDeclared) return StripBrackets(declared);
                return ApplyCase(_case.Alias, text);
            }
            if (AliasDeclarationTokens.Contains(index)) return _case.Alias == CaseStyle.AsDeclared ? text : ApplyCase(_case.Alias, text);
            if (DataTypeTokens.Contains(index)) return ApplyCase(_case.DataType, text);
            if (BuiltinTokens.Contains(index)) return ApplyCase(_case.BuiltinFunction, text);
            // As in the database: the catalog's spelling when the host passed one and the name is known.
            if (_case.Identifier == CaseStyle.AsDeclared) return IdentifierSpellings.TryGetValue(index, out var spelled) ? spelled : text;
            return ApplyCase(_case.Identifier, text);
        }

        private static string StripBrackets(string s) =>
            s.Length >= 2 && (s[0] == '[' || s[0] == '"') ? s.Substring(1, s.Length - 2) : s;

        public static string ApplyCase(CaseStyle style, string text)
        {
            switch (style)
            {
                case CaseStyle.Upper: return text.ToUpperInvariant();
                case CaseStyle.Lower: return text.ToLowerInvariant();
                case CaseStyle.InitialCaps:
                    return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1).ToLowerInvariant();
                case CaseStyle.InitialCapsEachWord:
                    return InitialCapsEachWord(text);
                default:
                    return text;
            }
        }

        private static string InitialCapsEachWord(string text)
        {
            // Without a dictionary we can only split on existing boundaries: underscores and case changes.
            var sb = new System.Text.StringBuilder(text.Length);
            bool start = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '_' || c == ' ' || c == '-') { sb.Append(c); start = true; continue; }
                bool boundary = i > 0 && char.IsUpper(c) && char.IsLower(text[i - 1]);
                sb.Append(start || boundary ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                start = false;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ collector

        private static bool HasHandler(TSqlFragment f) => Emitter.HasLayout(f);

        private sealed class Collector : TSqlFragmentVisitor
        {
            private readonly BatchAnalysis _a;
            private readonly Dictionary<string, string> _tableAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private readonly List<Identifier> _aliasCandidates = new List<Identifier>();

            public Collector(BatchAnalysis a) { _a = a; }

            public override void Visit(TSqlFragment node)
            {
                if (node.FirstTokenIndex >= 0 && HasHandler(node))
                {
                    if (!_a._handlerStarts.TryGetValue(node.FirstTokenIndex, out var list))
                        _a._handlerStarts[node.FirstTokenIndex] = list = new List<TSqlFragment>();
                    list.Add(node);
                }
            }

            public override void Visit(Identifier node) => AddRange(_a.IdentifierTokens, node);

            public override void Visit(SqlDataTypeReference node)
            {
                if (node.Name != null)
                {
                    AddRange(_a.DataTypeTokens, node.Name);
                    if (node.Parameters.Count > 0) _a.CalleeTokens.Add(node.Name.LastTokenIndex);
                }
            }

            public override void Visit(XmlDataTypeReference node)
            {
                if (node.Name != null)
                {
                    AddRange(_a.DataTypeTokens, node.Name);
                    if (node.XmlSchemaCollection != null) _a.CalleeTokens.Add(node.Name.LastTokenIndex);
                }
            }

            public override void Visit(UserDataTypeReference node)
            {
                if (node.Name != null && node.Parameters.Count > 0) _a.CalleeTokens.Add(node.Name.LastTokenIndex);
                // Unqualified names of built-in types parse as user types in some positions (e.g. sysname).
                if (node.Name != null && node.Name.SchemaIdentifier == null && Keywords.IsBuiltinType(node.Name.BaseIdentifier?.Value))
                    AddRange(_a.DataTypeTokens, node.Name);
            }

            public override void Visit(FunctionCall node)
            {
                if (node.FunctionName == null) return;
                _a.CalleeTokens.Add(node.FunctionName.LastTokenIndex);
                if (node.CallTarget == null && Keywords.IsBuiltinFunction(node.FunctionName.Value))
                    _a.BuiltinTokens.Add(node.FunctionName.FirstTokenIndex);
            }

            public override void Visit(CastCall node) => Callee(node);
            public override void Visit(TryCastCall node) => Callee(node);
            public override void Visit(ConvertCall node) => Callee(node);
            public override void Visit(TryConvertCall node) => Callee(node);
            public override void Visit(ParseCall node) => Callee(node);
            public override void Visit(TryParseCall node) => Callee(node);
            public override void Visit(CoalesceExpression node) => Callee(node);
            public override void Visit(NullIfExpression node) => Callee(node);
            public override void Visit(IIfCall node) => Callee(node);
            public override void Visit(LeftFunctionCall node) => Callee(node);
            public override void Visit(RightFunctionCall node) => Callee(node);
            public override void Visit(IdentityFunctionCall node) => Callee(node);
            public override void Visit(FullTextPredicate node) => _a.CalleeTokens.Add(FirstWord(node));
            public override void Visit(OpenJsonTableReference node) => Callee(node);
            public override void Visit(OpenXmlTableReference node) => Callee(node);
            public override void Visit(OpenRowsetTableReference node) => Callee(node);
            public override void Visit(OpenQueryTableReference node) => Callee(node);
            public override void Visit(BulkOpenRowset node) => Callee(node);

            public override void Visit(SchemaObjectFunctionTableReference node)
            {
                if (node.SchemaObject != null) _a.CalleeTokens.Add(node.SchemaObject.LastTokenIndex);
            }

            public override void Visit(GlobalFunctionTableReference node)
            {
                if (node.Name != null)
                {
                    _a.CalleeTokens.Add(node.Name.LastTokenIndex);
                    _a.BuiltinTokens.Add(node.Name.FirstTokenIndex);
                }
            }

            private void Callee(TSqlFragment node)
            {
                if (node.FirstTokenIndex < 0) return;
                _a.CalleeTokens.Add(node.FirstTokenIndex);
                _a.BuiltinTokens.Add(node.FirstTokenIndex);
            }

            private int FirstWord(TSqlFragment node)
            {
                for (int i = node.FirstTokenIndex; i <= node.LastTokenIndex; i++)
                    if (_a._tokens[i].TokenType != TSqlTokenType.WhiteSpace) return i;
                return node.FirstTokenIndex;
            }

            public override void Visit(InPredicate node)
            {
                if (node.Subquery != null) _a.SubqueryKinds[node.Subquery] = SubqueryKind.In;
            }

            public override void Visit(ExistsPredicate node)
            {
                if (node.Subquery != null) _a.SubqueryKinds[node.Subquery] = SubqueryKind.ExistsAllAnySome;
            }

            public override void Visit(SubqueryComparisonPredicate node)
            {
                if (node.Subquery != null) _a.SubqueryKinds[node.Subquery] = SubqueryKind.ExistsAllAnySome;
            }

            public override void Visit(QueryDerivedTable node)
            {
                _a.SubqueryKinds[node] = SubqueryKind.FromList;
            }

            public override void Visit(TableReferenceWithAlias node)
            {
                if (node.Alias == null) return;
                _a.AliasDeclarationTokens.Add(node.Alias.FirstTokenIndex);
                if (!_tableAliases.ContainsKey(node.Alias.Value))
                    _tableAliases[node.Alias.Value] = node.Alias.Value;
            }

            public override void Visit(SelectScalarExpression node)
            {
                var id = node.ColumnName?.Identifier;
                if (id != null) _a.AliasDeclarationTokens.Add(id.FirstTokenIndex);
            }

            public override void Visit(ColumnReferenceExpression node)
            {
                var ids = node.MultiPartIdentifier?.Identifiers;
                if (ids != null && ids.Count == 2) _aliasCandidates.Add(ids[0]);
            }

            public override void Visit(SelectStarExpression node)
            {
                var ids = node.Qualifier?.Identifiers;
                if (ids != null && ids.Count == 1) _aliasCandidates.Add(ids[0]);
            }

            public override void Visit(UpdateSpecification node) => TargetAlias(node.Target);
            public override void Visit(DeleteSpecification node) => TargetAlias(node.Target);

            private void TargetAlias(TableReference target)
            {
                if (target is NamedTableReference n && n.Alias == null && n.SchemaObject?.Identifiers.Count == 1)
                    _aliasCandidates.Add(n.SchemaObject.Identifiers[0]);
            }

            public void ResolveAliases()
            {
                foreach (var id in _aliasCandidates)
                {
                    if (id.FirstTokenIndex < 0) continue;
                    if (_tableAliases.TryGetValue(id.Value, out var declared))
                        _a.AliasReferences[id.FirstTokenIndex] = declared;
                }
            }

            private static void AddRange(HashSet<int> set, TSqlFragment f)
            {
                if (f == null || f.FirstTokenIndex < 0) return;
                for (int i = f.FirstTokenIndex; i <= f.LastTokenIndex; i++) set.Add(i);
            }
        }
    }

    internal static class Keywords
    {
        // Words that ScriptDom lexes as identifiers but that are keywords in context. Only these get
        // keyword case; any other unclassified identifier-like token is left exactly as written.
        private static readonly HashSet<string> NonReserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "nocount", "xact_abort", "ansi_nulls", "quoted_identifier", "ansi_padding", "ansi_warnings", "arithabort",
            "concat_null_yields_null", "numeric_roundabort", "ansi_null_dflt_on", "ansi_null_dflt_off", "ansi_defaults",
            "cursor_close_on_commit", "implicit_transactions", "fmtonly", "noexec", "parseonly", "showplan_xml",
            "showplan_text", "showplan_all", "io", "time", "profile", "xml", "datefirst", "dateformat", "language",
            "deadlock_priority", "lock_timeout", "context_info", "isolation", "level", "committed", "uncommitted",
            "repeatable", "serializable", "snapshot", "nolock", "readpast", "updlock", "rowlock", "tablock", "tablockx",
            "paglock", "xlock", "readcommitted", "readuncommitted", "readcommittedlock", "nowait", "forceseek", "forcescan",
            "recompile", "maxdop", "optimize", "unknown", "fast", "force", "loop", "hash", "keep", "keepfixed", "robust",
            "expand", "views", "querytraceon", "maxrecursion", "use", "hint", "try", "catch", "throw", "returns", "output",
            "out", "readonly", "schemabinding", "encryption", "caller", "self", "owner", "native_compilation", "atomic",
            "called", "input", "inline", "local", "global", "forward_only", "scroll", "static", "keyset", "dynamic",
            "fast_forward", "read_only", "scroll_locks", "optimistic", "type_warning", "partition", "rows", "range",
            "unbounded", "preceding", "following", "row", "first", "next", "last", "prior", "absolute", "relative",
            "only", "ties", "matched", "target", "source", "json", "auto", "path", "raw", "explicit", "root", "elements",
            "include_null_values", "without_array_wrapper", "xmlschema", "xmldata", "binary", "base64", "type",
            "data_compression", "page", "none", "nonclustered", "include", "pad_index", "online", "sort_in_tempdb",
            "ignore_dup_key", "statistics_norecompute", "allow_row_locks", "allow_page_locks", "drop_existing",
            "filestream_on", "textimage_on", "sparse", "persisted", "rowguidcol", "sequence", "start", "increment",
            "cycle", "cache", "minvalue", "maxvalue", "no", "action", "enable", "disable", "rebuild", "reorganize",
            "apply", "within", "at", "zone", "system_time", "period", "generated", "always", "hidden", "masked",
            "result", "sets", "undefined", "delay", "timeout", "compatibility_level", "recovery", "simple", "full",
            "bulk_logged", "single_user", "multi_user", "restricted_user", "immediate", "after", "instead", "logon",
            "max", "login", "role", "member", "password", "default_schema", "server", "event", "notification",
            "queue", "service", "contract", "message", "conversation", "dialog", "receive", "send", "certificate",
            "asymmetric", "symmetric", "key", "master", "credential", "external", "data_source", "location",
            "filename", "size", "maxsize", "filegrowth", "name", "move", "replace", "stats", "norecovery", "checksum",
            "compression", "copy_only", "format", "init", "noinit", "noformat", "skip", "noskip", "rewind", "norewind",
            "unload", "nounload", "differential", "standby", "stopat", "marked", "concat", "cube", "rollup", "grouping",
            "sets", "lob_compaction", "maxdop", "ordered", "columnstore", "compression_delay", "statistics_incremental",
            "resumable", "max_duration", "wait_at_low_priority", "abort_after_wait", "blockers", "cast", "parse",
            "iif", "string_agg", "approx_count_distinct", "openjson", "with", "value", "schema", "cursor", "status",
            "statistics", "inserted", "deleted",
        };

        private static readonly HashSet<string> BuiltinFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // aggregates and windows
            "avg", "checksum_agg", "count", "count_big", "grouping", "grouping_id", "max", "min", "stdev", "stdevp", "sum",
            "var", "varp", "string_agg", "approx_count_distinct", "approx_percentile_cont", "approx_percentile_disc",
            "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value", "last_value", "cume_dist",
            "percent_rank", "percentile_cont", "percentile_disc",
            // date and time
            "getdate", "getutcdate", "sysdatetime", "sysutcdatetime", "sysdatetimeoffset", "current_timestamp", "dateadd",
            "datediff", "datediff_big", "datename", "datepart", "day", "month", "year", "eomonth", "datefromparts",
            "datetimefromparts", "datetime2fromparts", "datetimeoffsetfromparts", "smalldatetimefromparts", "timefromparts",
            "switchoffset", "todatetimeoffset", "isdate", "date_bucket", "datetrunc",
            // strings
            "ascii", "char", "charindex", "concat", "concat_ws", "difference", "format", "left", "len", "lower", "ltrim",
            "nchar", "patindex", "quotename", "replace", "replicate", "reverse", "right", "rtrim", "soundex", "space", "str",
            "string_escape", "string_split", "stuff", "substring", "translate", "trim", "unicode", "upper", "datalength",
            // math
            "abs", "acos", "asin", "atan", "atn2", "ceiling", "cos", "cot", "degrees", "exp", "floor", "log", "log10", "pi",
            "power", "radians", "rand", "round", "sign", "sin", "sqrt", "square", "tan", "greatest", "least",
            // conversion and logic
            "cast", "convert", "try_cast", "try_convert", "parse", "try_parse", "coalesce", "nullif", "isnull", "iif",
            "choose", "isnumeric",
            // json and xml
            "isjson", "json_value", "json_query", "json_modify", "json_object", "json_array", "openjson",
            // system and metadata
            "object_id", "object_name", "object_schema_name", "object_definition", "objectproperty", "objectpropertyex",
            "schema_id", "schema_name", "db_id", "db_name", "col_name", "col_length", "columnproperty", "type_id",
            "type_name", "typeproperty", "user_id", "user_name", "suser_id", "suser_name", "suser_sname", "suser_sid",
            "session_user", "system_user", "current_user", "original_login", "host_name", "host_id", "app_name",
            "newid", "newsequentialid", "scope_identity", "ident_current", "ident_incr", "ident_seed", "@@identity",
            "error_number", "error_message", "error_severity", "error_state", "error_line", "error_procedure",
            "xact_state", "trancount", "serverproperty", "databaseproperty", "databasepropertyex", "has_perms_by_name",
            "is_member", "is_rolemember", "is_srvrolemember", "permissions", "checksum", "binary_checksum", "hashbytes",
            "compress", "decompress", "formatmessage", "context_info", "session_context", "sp_executesql",
            "string_split", "generate_series", "isnull", "rowcount_big", "compression_estimate",
        };

        private static readonly HashSet<string> BuiltinTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bigint", "int", "smallint", "tinyint", "bit", "decimal", "numeric", "money", "smallmoney", "float", "real",
            "date", "datetime", "datetime2", "datetimeoffset", "smalldatetime", "time", "char", "varchar", "text",
            "nchar", "nvarchar", "ntext", "binary", "varbinary", "image", "cursor", "rowversion", "timestamp",
            "hierarchyid", "uniqueidentifier", "sql_variant", "xml", "table", "geography", "geometry", "sysname", "json",
            "vector",
        };

        public static bool IsNonReserved(string word) => word != null && NonReserved.Contains(word);
        public static bool IsBuiltinFunction(string name) => name != null && BuiltinFunctions.Contains(name);
        public static bool IsBuiltinType(string name) => name != null && BuiltinTypes.Contains(name);

        /// <summary>Non-reserved keywords and built-in type names (bracketed by the "if keyword" completion rule).</summary>
        public static bool IsKeywordLike(string word) => IsNonReserved(word) || IsBuiltinType(word);

        public static IEnumerable<string> FunctionNames => BuiltinFunctions;
        public static IEnumerable<string> TypeNames => BuiltinTypes;
    }
}
