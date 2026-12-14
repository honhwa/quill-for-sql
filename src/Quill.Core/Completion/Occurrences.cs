using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Formatting;
using Quill.Core.Parsing;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Highlight occurrences: every reference to the identifier at the caret, in its scope.
    /// - @variables, #temp tables, cursors and object names (tables, views, procedures, functions, schemas):
    ///   the whole batch;
    /// - table aliases, CTE names and columns: the statement (a column only where it resolves to the same row
    ///   source, as far as the text and the metadata tell).
    /// Keywords, literals, comments, strings and built-in function names give nothing. Works on lexer tokens of
    /// the batch around the caret only.
    /// </summary>
    internal sealed class Occurrences
    {
        private static readonly IReadOnlyList<TextSpan> None = Array.Empty<TextSpan>();

        /// <summary>Words ScriptDom lexes as identifiers that are (practically) always keywords.</summary>
        private static readonly HashSet<string> KeywordOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NOCOUNT", "XACT_ABORT", "ANSI_NULLS", "QUOTED_IDENTIFIER", "ANSI_PADDING", "ANSI_WARNINGS", "ARITHABORT",
            "CONCAT_NULL_YIELDS_NULL", "NUMERIC_ROUNDABORT", "ANSI_NULL_DFLT_ON", "ANSI_NULL_DFLT_OFF", "ANSI_DEFAULTS",
            "CURSOR_CLOSE_ON_COMMIT", "IMPLICIT_TRANSACTIONS", "FMTONLY", "NOEXEC", "PARSEONLY", "SHOWPLAN_XML",
            "SHOWPLAN_TEXT", "SHOWPLAN_ALL", "DATEFIRST", "DATEFORMAT", "DEADLOCK_PRIORITY", "LOCK_TIMEOUT", "ISOLATION",
            "LEVEL", "COMMITTED", "UNCOMMITTED", "REPEATABLE", "SERIALIZABLE", "SNAPSHOT", "NOLOCK", "READPAST", "UPDLOCK",
            "ROWLOCK", "TABLOCK", "TABLOCKX", "PAGLOCK", "XLOCK", "READCOMMITTED", "READUNCOMMITTED", "READCOMMITTEDLOCK",
            "NOWAIT", "FORCESEEK", "FORCESCAN", "RECOMPILE", "MAXDOP", "OPTIMIZE", "QUERYTRACEON", "MAXRECURSION", "TRY",
            "CATCH", "THROW", "RETURNS", "OUTPUT", "OUT", "READONLY", "SCHEMABINDING", "ENCRYPTION", "NATIVE_COMPILATION",
            "PARTITION", "ROWS", "RANGE", "UNBOUNDED", "PRECEDING", "FOLLOWING", "ONLY", "TIES", "MATCHED", "FORWARD_ONLY",
            "FAST_FORWARD", "READ_ONLY", "SCROLL_LOCKS", "OPTIMISTIC", "TYPE_WARNING", "WITHIN", "MAX", "CUBE", "ROLLUP",
            "SETS", "INCLUDE", "PERSISTED", "NEXT", "ABSOLUTE", "RELATIVE", "PRIOR", "DELAY", "ROW", "ZONE", "SYSTEM_TIME",
        };

        /// <summary>Words that can never be a bare alias after a table name.</summary>
        private static readonly HashSet<string> NotAlias = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ON", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "APPLY", "WHERE", "GROUP", "ORDER", "HAVING",
            "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "WITH", "SET", "OUTPUT", "USING", "WHEN", "THEN", "PIVOT",
            "UNPIVOT", "TABLESAMPLE", "VALUES", "SELECT", "INTO", "AS", "FROM", "INSERT", "UPDATE", "DELETE", "MERGE",
            "EXEC", "EXECUTE", "DECLARE", "IF", "ELSE", "BEGIN", "END", "WHILE", "RETURN", "GO", "AND", "OR", "NOT", "WINDOW",
        };

        /// <summary>Words after which a name is an object being created, altered or dropped.</summary>
        private static readonly HashSet<string> ObjectWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TABLE", "VIEW", "PROC", "PROCEDURE", "FUNCTION", "TRIGGER", "TYPE", "SYNONYM", "SEQUENCE", "REFERENCES",
        };

        // ---------------------------------------------------------------- model

        /// <summary>A row source: table, view, function, CTE reference, derived table, @table or #temp.</summary>
        private sealed class Src
        {
            /// <summary>The query parenthesis whose FROM holds it, or -1 for the statement's top level.</summary>
            public int Level = -1;
            /// <summary>Its first token (the name's first part, the derived table's parenthesis, the @table).</summary>
            public int At = -1;
            public int NameTok = -1;
            public int AliasTok = -1;
            public string Db, Schema, Name, Alias;
            public bool Derived, Variable, Target;
            /// <summary>INSERT target: owns its column list only, invisible to the SELECT that feeds it.</summary>
            public bool InsertTarget;
            /// <summary>INSERT INTO t (a, b): the parenthesis of the column list.</summary>
            public int ColumnList = -1;
            public List<int> Chain = new List<int>();
            public DbObject Object;
            public bool Resolved;
            public string RefName => Alias ?? Name;
            public override string ToString() => $"{Name}{(Alias != null ? " " + Alias : "")} @{Level}";
        }

        /// <summary>An object name outside FROM: EXEC target, DDL name, function call.</summary>
        private sealed class ObjRef
        {
            public List<int> Chain;
            public string Db, Schema, Name;
        }

        private sealed class Stmt
        {
            public int Start, End;
            public readonly List<Src> Sources = new List<Src>();
            public readonly Dictionary<int, Src> ChainTok = new Dictionary<int, Src>();
            public readonly Dictionary<int, Src> AliasDefs = new Dictionary<int, Src>();
            /// <summary>"update o set" / "delete o from": tokens that name an alias rather than a table.</summary>
            public readonly HashSet<int> AliasRefs = new HashSet<int>();
            public readonly Dictionary<string, int> Ctes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public readonly List<int> QueryParens = new List<int>();
            /// <summary>
            /// UNION / EXCEPT / INTERSECT keywords and the query level they split: each member of a set operation is
            /// a scope of its own ("select c.a from A c union select c.b from B c" has two unrelated c).
            /// </summary>
            public readonly List<(int level, int tok)> Splits = new List<(int level, int tok)>();
            /// <summary>Object references keyed by their last name token.</summary>
            public readonly Dictionary<int, ObjRef> Objects = new Dictionary<int, ObjRef>();
        }

        private readonly SqlContext _c;
        private readonly List<Tok> T;
        private List<(int start, int end)> _statements;
        private readonly Dictionary<int, Stmt> _models = new Dictionary<int, Stmt>();

        private Occurrences(SqlContext c)
        {
            _c = c;
            T = c.T;
        }

        public static IReadOnlyList<TextSpan> Find(string text, int caret, ICompletionMetadata md, int version)
        {
            text = text ?? "";
            var (ws, we) = BatchWindow.Around(text, caret);
            var c = SqlContext.TokensOnly(text, caret, md, version, ws, we);
            if (c.Suppressed || c.T.Count == 0) return None;
            var result = new Occurrences(c).Run(c.Caret);
            if (result.Count == 0) return None;
            return result.Distinct().OrderBy(i => i).Select(i => new TextSpan(c.T[i].Start, c.T[i].End - c.T[i].Start)).ToList();
        }

        /// <summary>A table alias: where it is declared and every token that names it (see <see cref="AliasAt"/>).</summary>
        internal sealed class AliasTokens
        {
            public string Name;
            public TextSpan Declaration;
            public bool DeclarationQuoted;
            /// <summary>The other tokens naming it, in text order: qualifiers (c.Col, [c].Col, c.*) and UPDATE / DELETE targets.</summary>
            public List<(TextSpan span, bool quoted)> References = new List<(TextSpan, bool)>();
        }

        /// <summary>
        /// The table alias whose declaration (or, unless <paramref name="declarationOnly"/>, one of whose
        /// references) is at <paramref name="offset"/>: inside the token, at its end or at its start. References are
        /// bound strictly by scope: an inner query that declares the same name keeps its own, a correlated subquery
        /// that does not sees the outer one, each member of a UNION is separate. Null when the token is not an alias.
        /// </summary>
        internal static AliasTokens AliasAt(string text, int offset, int version, bool declarationOnly)
        {
            text = text ?? "";
            var (ws, we) = BatchWindow.Around(text, offset);
            var c = SqlContext.TokensOnly(text, offset, null, version, ws, we);
            if (c.T.Count == 0) return null;
            return new Occurrences(c).Alias(Math.Max(0, Math.Min(offset, text.Length)), declarationOnly);
        }

        private AliasTokens Alias(int offset, bool declarationOnly)
        {
            int w = TargetToken(offset);
            if (w < 0 || !T[w].IsName) return null;
            var st = Model(StatementOf(w));
            Src s = null;
            if (st.AliasDefs.TryGetValue(w, out var declared)) s = declared;
            else if (!declarationOnly && !PrecededByDot(w) && !st.ChainTok.ContainsKey(w) && (FollowedByDot(w) || st.AliasRefs.Contains(w)))
                s = ResolveRef(st, T[w].Name, w, strict: true);
            if (s == null || s.AliasTok < 0) return null;

            var decl = T[s.AliasTok];
            var result = new AliasTokens
            {
                Name = decl.Name,
                Declaration = new TextSpan(decl.Start, decl.End - decl.Start),
                DeclarationQuoted = decl.Kind == TokKind.Quoted,
            };
            foreach (int i in AliasSpans(st, s, strict: true).Distinct().OrderBy(i => i))
            {
                if (i == s.AliasTok) continue;
                result.References.Add((new TextSpan(T[i].Start, T[i].End - T[i].Start), T[i].Kind == TokKind.Quoted));
            }
            return result;
        }

        // ---------------------------------------------------------------- classification

        private List<int> Run(int caret)
        {
            int w = TargetToken(caret);
            if (w < 0) return new List<int>();
            var tok = T[w];
            string name = tok.Name ?? "";

            if (tok.Kind == TokKind.Variable)
                return name.StartsWith("@@", StringComparison.Ordinal) ? new List<int>() : All(0, T.Count, i => T[i].Kind == TokKind.Variable && Eq(T[i].Name, name));
            if (!IsIdentifier(w)) return new List<int>();
            if (name.StartsWith("#", StringComparison.Ordinal)) return All(0, T.Count, i => T[i].IsName && Eq(T[i].Name, name));

            var st = Model(StatementOf(w));
            if (!Dotted(w) && IsCursor(name)) return All(0, T.Count, i => T[i].IsName && !Dotted(i) && Eq(T[i].Name, name));

            var chain = Chain(w);
            int idx = chain.IndexOf(w);
            int n = chain.Count;

            // CTE: its definition, FROM references and cte.column qualifiers.
            if (idx == 0 && st.Ctes.ContainsKey(name))
                return All(st.Start, st.End, i => T[i].IsName && !PrecededByDot(i) && Eq(T[i].Name, name));

            if (st.AliasDefs.TryGetValue(w, out var aliased)) return AliasSpans(st, aliased);
            if (st.AliasRefs.Contains(w))
            {
                var s = ResolveRef(st, name, w);
                if (s != null) return AliasSpans(st, s);
            }

            if (st.ChainTok.TryGetValue(w, out var source))
            {
                if (source.Derived || source.Variable) return new List<int>();
                if (w == source.NameTok) return ObjectSpans(source.Db, source.Schema, source.Name, w);
                return PartSpans(name, source.Chain.Count - 1 - source.Chain.IndexOf(w));
            }
            if (st.Objects.TryGetValue(w, out var obj)) return ObjectSpans(obj.Db, obj.Schema, obj.Name, w);

            if (idx < n - 1)
            {
                // A qualifier. alias.column or table.column (or schema.table.column)?
                if (idx == n - 2)
                {
                    var s = ResolveRef(st, name, w);
                    if (s != null)
                    {
                        if (s.Alias != null || s.Derived) return AliasSpans(st, s);
                        return ObjectSpans(s.Db, s.Schema, s.Name, w);
                    }
                }
                // The schema (or database) part of an object name.
                var last = chain[n - 1];
                if (st.Objects.ContainsKey(last) || st.ChainTok.ContainsKey(last)) return PartSpans(name, n - 1 - idx);
                return All(st.Start, st.End, i => T[i].IsName && Eq(T[i].Name, name) && FollowedByDot(i) && !PrecededByDot(i));
            }
            return ColumnSpans(st, w, chain);
        }

        /// <summary>The identifier at the caret: inside it, at its end, or at its start.</summary>
        private int TargetToken(int caret)
        {
            int atStart = -1;
            for (int i = 0; i < T.Count; i++)
            {
                var t = T[i];
                if (t.Start > caret) break;
                if (t.Kind != TokKind.Word && t.Kind != TokKind.Quoted && t.Kind != TokKind.Variable) continue;
                if (t.Start < caret && caret <= t.End) return i;
                if (t.Start == caret) atStart = i;
            }
            return atStart;
        }

        /// <summary>Not a keyword, a built-in function name or a type name in a type position.</summary>
        private bool IsIdentifier(int i)
        {
            var t = T[i];
            if (t.Kind == TokKind.Quoted || t.Kind == TokKind.Variable) return true;
            if (t.Kind != TokKind.Word || t.Reserved) return false;
            if (Dotted(i)) return true;
            if (KeywordOnly.Contains(t.Upper)) return false;
            if (At(i + 1)?.Kind == TokKind.LParen && (Keywords.IsBuiltinFunction(t.Name) || BuiltinSignatures.Function(t.Name) != null)) return false;
            if (Keywords.IsBuiltinType(t.Name) && InTypePosition(i)) return false;
            return true;
        }

        private bool InTypePosition(int i)
        {
            var p = At(i - 1);
            if (p == null) return false;
            if (p.Is("AS") || p.Is("RETURNS") || p.Kind == TokKind.Variable) return true;
            var pp = At(i - 2);
            if (p.Kind == TokKind.LParen && pp != null && (pp.Is("CONVERT") || pp.Is("TRY_CONVERT"))) return true;
            // Column definitions: "(id int, name varchar(10))", "add c int", "alter column c int".
            return p.IsName && !p.Reserved && pp != null && (pp.Kind == TokKind.LParen || pp.Kind == TokKind.Comma || pp.Is("ADD") || pp.Is("COLUMN"));
        }

        private bool IsCursor(string name)
        {
            for (int i = 0; i + 2 < T.Count; i++)
            {
                if (!T[i].Is("DECLARE") || !T[i + 1].IsName || !Eq(T[i + 1].Name, name)) continue;
                for (int k = i + 2; k < T.Count && k < i + 6; k++)
                    if (T[k].Is("CURSOR")) return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- spans per kind

        private List<int> AliasSpans(Stmt st, Src s, bool strict = false)
        {
            var result = new List<int>();
            if (s.AliasTok >= 0) result.Add(s.AliasTok);
            string name = s.RefName;
            for (int i = st.Start; i < st.End; i++)
            {
                if (!T[i].IsName || !Eq(T[i].Name, name) || PrecededByDot(i)) continue;
                if (!(FollowedByDot(i) || st.AliasRefs.Contains(i))) continue;
                if (st.ChainTok.ContainsKey(i)) continue;
                if (ReferenceEquals(ResolveRef(st, name, i, strict), s)) result.Add(i);
            }
            return result;
        }

        /// <summary>Every reference to an object in the batch: FROM/JOIN/targets, EXEC, DDL, calls and table.column qualifiers.</summary>
        private List<int> ObjectSpans(string db, string schema, string name, int target)
        {
            var result = new List<int> { target };
            DbObject targetObject = Resolve(db, schema, name);
            bool Same(string d, string s, string n)
            {
                if (!Eq(n, name)) return false;
                if (schema != null && s != null && !Eq(schema, s)) return false;
                if (db != null && d != null && !Eq(db, d)) return false;
                if (targetObject == null) return true;
                var o = Resolve(d, s, n);
                return o == null || ReferenceEquals(o, targetObject);
            }

            foreach (var range in Statements())
            {
                var st = Model(range);
                foreach (var src in st.Sources)
                {
                    if (src.Derived || src.Variable || !Same(src.Db, src.Schema, src.Name)) continue;
                    if (src.Schema == null && src.Db == null && st.Ctes.ContainsKey(src.Name)) continue;
                    result.Add(src.NameTok);
                    if (src.Alias != null) continue;
                    // table.column without an alias.
                    for (int i = st.Start; i < st.End; i++)
                    {
                        if (i == src.NameTok || !T[i].IsName || !Eq(T[i].Name, src.Name) || !FollowedByDot(i) || st.ChainTok.ContainsKey(i)) continue;
                        var ch = Chain(i);
                        if (ch.IndexOf(i) != ch.Count - 2) continue;
                        if (ReferenceEquals(ResolveRef(st, src.Name, i), src)) result.Add(i);
                    }
                }
                foreach (var kv in st.Objects)
                    if (Same(kv.Value.Db, kv.Value.Schema, kv.Value.Name)) result.Add(kv.Key);
            }
            return result;
        }

        /// <summary>Schema (distance 1 from the name) or database (distance 2) parts of object names in the batch.</summary>
        private List<int> PartSpans(string name, int distance)
        {
            var result = new List<int>();
            foreach (var range in Statements())
            {
                var st = Model(range);
                foreach (var chain in st.Sources.Where(s => !s.Derived && !s.Variable).Select(s => s.Chain).Concat(st.Objects.Values.Select(o => o.Chain)))
                {
                    int k = chain.Count - 1 - distance;
                    if (k >= 0 && Eq(T[chain[k]].Name, name)) result.Add(chain[k]);
                }
            }
            return result;
        }

        private List<int> ColumnSpans(Stmt st, int w, List<int> chain)
        {
            string name = T[w].Name;
            var owner = OwnerOf(st, w, chain, out bool isColumn);
            if (!isColumn)
            {
                // Qualified by something that is not a row source here (inserted.x, a schema): the same text.
                var text = string.Join(".", chain.Select(i => T[i].Name));
                return All(st.Start, st.End, i => T[i].IsName && Eq(T[i].Name, name) && !FollowedByDot(i) &&
                    string.Equals(string.Join(".", Chain(i).Select(k => T[k].Name)), text, StringComparison.OrdinalIgnoreCase));
            }
            var result = new List<int> { w };
            for (int i = st.Start; i < st.End; i++)
            {
                if (i == w || !T[i].IsName || !Eq(T[i].Name, name) || FollowedByDot(i)) continue;
                if (st.ChainTok.ContainsKey(i) || st.AliasDefs.ContainsKey(i) || st.Objects.ContainsKey(i) || st.AliasRefs.Contains(i)) continue;
                if (At(i + 1)?.Kind == TokKind.LParen || !IsIdentifier(i)) continue;
                if (st.Ctes.TryGetValue(name, out int def) && def == i) continue;
                var other = OwnerOf(st, i, Chain(i), out bool col);
                if (!col) continue;
                if (owner == null || other == null || ReferenceEquals(owner, other)) result.Add(i);
            }
            return result;
        }

        /// <summary>The row source a column reference belongs to (null when unknown or ambiguous).</summary>
        private Src OwnerOf(Stmt st, int i, List<int> chain, out bool isColumn)
        {
            int idx = chain.IndexOf(i);
            if (idx > 0)
            {
                var s = ResolveRef(st, T[chain[idx - 1]].Name, i);
                isColumn = s != null;
                return s;
            }
            isColumn = true;
            foreach (var src in st.Sources)
            {
                var list = src.ColumnList >= 0 ? T[src.ColumnList] : null;
                if (list != null && i > src.ColumnList && (list.Match < 0 || i < list.Match)) return src;
            }
            string name = T[i].Name;
            foreach (int level in LevelsOf(st, i))
            {
                var here = st.Sources.Where(s => s.Level == level && Visible(st, s)).ToList();
                if (here.Count == 0) continue;
                var candidates = here.Where(s => HasColumn(st, s, name) != false).ToList();
                if (candidates.Count == 1) return candidates[0];
                if (candidates.Count == 0) continue;
                return null;
            }
            return null;
        }

        /// <summary>
        /// Sources an unqualified column can belong to: not an INSERT target, and an UPDATE/DELETE target only
        /// when FROM does not list the same table again.
        /// </summary>
        private static bool Visible(Stmt st, Src s)
        {
            if (s.InsertTarget) return false;
            if (!s.Target) return true;
            return !st.Sources.Any(o => !o.Target && o.Level == s.Level && Eq(o.RefName, s.Name));
        }

        /// <summary>True/false from the metadata; null when the source's columns are not known.</summary>
        private bool? HasColumn(Stmt st, Src s, string column)
        {
            if (s.Derived || s.Variable || s.Name == null || s.Name.StartsWith("#", StringComparison.Ordinal)) return null;
            if (!s.Resolved)
            {
                s.Resolved = true;
                s.Object = s.Schema == null && s.Db == null && st.Ctes.ContainsKey(s.Name) ? null : Resolve(s.Db, s.Schema, s.Name);
            }
            if (s.Object == null || s.Object.Columns.Count == 0) return null;
            return s.Object.Columns.Any(c => Eq(c.Name, column));
        }

        private DbObject Resolve(string db, string schema, string name)
        {
            try
            {
                return _c.ResolveObject(db, schema, name);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// The source an alias or table name means at a token: the nearest query level first, and at each level
        /// only the member of a UNION / EXCEPT / INTERSECT the token is in. Unless <paramref name="strict"/>, a name
        /// nothing in scope declares falls back to any source with that name in the statement (highlights in
        /// unfinished SQL); a rename wants only what is really in scope.
        /// </summary>
        private Src ResolveRef(Stmt st, string name, int at, bool strict = false)
        {
            foreach (int level in LevelsOf(st, at))
            {
                int branch = Branch(st, level, at);
                var s = st.Sources.FirstOrDefault(x => x.Level == level && !x.InsertTarget && Eq(x.RefName, name) && Branch(st, level, x.At) == branch);
                if (s != null) return s;
            }
            return strict ? null : st.Sources.FirstOrDefault(x => Eq(x.RefName, name));
        }

        /// <summary>Which member of a set operation at <paramref name="level"/> a token is in (0 before any UNION).</summary>
        private static int Branch(Stmt st, int level, int tok)
        {
            int n = 0;
            foreach (var split in st.Splits)
                if (split.level == level && split.tok < tok) n++;
            return n;
        }

        /// <summary>Query parentheses around a token, innermost first, then -1 (the statement level).</summary>
        private IEnumerable<int> LevelsOf(Stmt st, int i)
        {
            for (int k = st.QueryParens.Count - 1; k >= 0; k--)
            {
                int q = st.QueryParens[k];
                if (q < i && (T[q].Match < 0 || T[q].Match > i)) yield return q;
            }
            yield return -1;
        }

        // ---------------------------------------------------------------- statements and sources

        private List<(int start, int end)> Statements() => _statements ?? (_statements = _c.SplitStatements(0, T.Count));

        private (int start, int end) StatementOf(int i)
        {
            foreach (var r in Statements())
                if (r.start <= i && i < r.end) return r;
            return (0, T.Count);
        }

        private Stmt Model((int start, int end) range)
        {
            if (_models.TryGetValue(range.start, out var st)) return st;
            st = new Stmt { Start = range.start, End = range.end };
            _models[range.start] = st;
            int body = Ctes(st);
            Collect(st, body, st.End, -1);
            // "update o set ... from t o": o is the alias, not a second table.
            foreach (var target in st.Sources.Where(s => s.Target && s.Schema == null && s.Db == null && s.NameTok >= 0).ToList())
            {
                if (!st.Sources.Any(s => !s.Target && s.Alias != null && Eq(s.Alias, target.Name))) continue;
                st.AliasRefs.Add(target.NameTok);
                st.Sources.Remove(target);
                st.ChainTok.Remove(target.NameTok);
            }
            st.QueryParens.Sort();
            CollectObjects(st);
            return st;
        }

        /// <summary>WITH a [(cols)] AS (...), b AS (...): records the names, collects the bodies, returns the main statement start.</summary>
        private int Ctes(Stmt st)
        {
            int i = st.Start;
            if (!(At(i)?.Is("WITH") ?? false)) return i;
            i++;
            while (i < st.End)
            {
                var name = At(i);
                if (name == null || !name.IsName) break;
                int def = i;
                i++;
                if (At(i)?.Kind == TokKind.LParen) i = SkipParen(i, st.End);
                if (!(At(i)?.Is("AS") ?? false) || At(i + 1)?.Kind != TokKind.LParen) break;
                if (!st.Ctes.ContainsKey(name.Name)) st.Ctes[name.Name] = def;
                int open = i + 1;
                int close = T[open].Match >= 0 ? Math.Min(T[open].Match, st.End) : st.End;
                st.QueryParens.Add(open);
                Collect(st, open + 1, close, open);
                i = close + 1;
                if (At(i)?.Kind == TokKind.Comma && i < st.End) i++;
                else break;
            }
            return Math.Min(i, st.End);
        }

        /// <summary>Row sources of [start, end) at every depth; subqueries get their own level.</summary>
        private void Collect(Stmt st, int start, int end, int level)
        {
            bool inFrom = false, expect = false;
            int i = start;
            while (i < end)
            {
                var t = T[i];
                if (inFrom && expect && (t.IsName && !t.Reserved || t.Kind == TokKind.Variable || t.Kind == TokKind.LParen))
                {
                    var src = ParseSource(st, i, end, level, allowAlias: true, out int next);
                    if (src != null) Add(st, src);
                    expect = false;
                    i = Math.Max(next, i + 1);
                    continue;
                }
                if (t.Kind == TokKind.LParen)
                {
                    int close = t.Match >= 0 ? Math.Min(t.Match, end) : end;
                    bool query = StartsQuery(i);
                    if (query) st.QueryParens.Add(i);
                    Collect(st, i + 1, close, query ? i : level);
                    i = close + 1;
                    continue;
                }
                if (t.Kind == TokKind.Comma && inFrom)
                {
                    expect = true;
                    i++;
                    continue;
                }
                if (t.Kind == TokKind.Word)
                {
                    switch (t.Upper)
                    {
                        case "FROM":
                        case "USING":
                            inFrom = true;
                            expect = true;
                            i++;
                            continue;
                        case "JOIN":
                        case "APPLY":
                            if (inFrom) expect = true;
                            i++;
                            continue;
                        case "ON":
                            expect = false;
                            i++;
                            continue;
                        case "WHERE":
                        case "GROUP":
                        case "HAVING":
                        case "ORDER":
                        case "OPTION":
                        case "WINDOW":
                        case "WHEN":
                        case "OUTPUT":
                        case "SET":
                        case "SELECT":
                        case "VALUES":
                        case "FOR":
                            inFrom = false;
                            expect = false;
                            i++;
                            continue;
                        case "UNION":
                        case "EXCEPT":
                        case "INTERSECT":
                            st.Splits.Add((level, i));
                            inFrom = false;
                            expect = false;
                            i++;
                            continue;
                        case "UPDATE":
                        case "DELETE":
                        case "INSERT":
                        case "MERGE":
                            if (At(i - 1)?.Is("FOR") == true || At(i - 1)?.Is("ON") == true) break;
                            i = Target(st, i, end, level);
                            inFrom = false;
                            expect = false;
                            continue;
                    }
                }
                i++;
            }
        }

        /// <summary>UPDATE t / DELETE [TOP (n)] t / INSERT [INTO] t [(cols)] / MERGE [INTO] t [AS] x. Returns the next index.</summary>
        private int Target(Stmt st, int at, int end, int level)
        {
            string head = T[at].Upper;
            int k = at + 1;
            if (At(k)?.Is("TOP") == true && k < end) k = At(k + 1)?.Kind == TokKind.LParen ? SkipParen(k + 1, end) : k + 2;
            if (head == "DELETE" && At(k)?.Is("FROM") == true) return k;
            if ((head == "INSERT" || head == "MERGE") && At(k)?.Is("INTO") == true) k++;
            if (k >= end) return end;
            var t = T[k];
            if (head == "INSERT" && t.Kind == TokKind.LParen)
            {
                // MERGE ... WHEN NOT MATCHED THEN INSERT (cols): the merge target's columns.
                var mergeTarget = st.Sources.LastOrDefault(s => s.Target && s.Level == level);
                if (mergeTarget != null && mergeTarget.ColumnList < 0) mergeTarget.ColumnList = k;
                return SkipParen(k, end);
            }
            if (!(t.IsName && !t.Reserved || t.Kind == TokKind.Variable)) return k;
            var src = ParseSource(st, k, end, level, allowAlias: head == "MERGE", out int next, allowCall: head != "INSERT");
            if (src == null) return Math.Max(k, at + 1);
            src.Target = true;
            src.InsertTarget = head == "INSERT";
            if (head == "INSERT" && At(next)?.Kind == TokKind.LParen && next < end)
            {
                src.ColumnList = next;
                next = SkipParen(next, end);
            }
            Add(st, src);
            return Math.Max(next, at + 1);
        }

        /// <summary>"[db.][schema.]name [AS] alias", "(subquery) [AS] alias [(cols)]", "@t [alias]", "fn(args) [AS] alias".</summary>
        private Src ParseSource(Stmt st, int i, int end, int level, bool allowAlias, out int next, bool allowCall = true)
        {
            next = i + 1;
            var t = T[i];
            var src = new Src { Level = level, At = i };
            if (t.Kind == TokKind.LParen)
            {
                int close = t.Match >= 0 ? Math.Min(t.Match, end) : end;
                bool query = StartsQuery(i);
                if (query) st.QueryParens.Add(i);
                Collect(st, i + 1, close, query ? i : level);
                src.Derived = true;
                next = Math.Min(close + 1, end);
            }
            else if (t.Kind == TokKind.Variable)
            {
                src.Variable = true;
                src.Name = t.Name;
                src.NameTok = i;
                src.Chain.Add(i);
            }
            else if (t.IsName && !t.Reserved)
            {
                var parts = new List<string>();
                int k = i;
                while (k < end && T[k].IsName)
                {
                    parts.Add(T[k].Name);
                    src.Chain.Add(k);
                    k++;
                    if (k + 1 < end && T[k].Kind == TokKind.Dot && (T[k + 1].IsName || T[k + 1].Kind == TokKind.Dot))
                    {
                        k++;
                        while (k < end && T[k].Kind == TokKind.Dot)
                        {
                            parts.Add("");
                            k++;
                        }
                        continue;
                    }
                    break;
                }
                src.NameTok = src.Chain[src.Chain.Count - 1];
                src.Name = parts[parts.Count - 1];
                if (parts.Count >= 2) src.Schema = NullIfEmpty(parts[parts.Count - 2]);
                if (parts.Count >= 3) src.Db = NullIfEmpty(parts[parts.Count - 3]);
                if (allowCall && At(k)?.Kind == TokKind.LParen && k < end)
                {
                    int close = T[k].Match >= 0 ? Math.Min(T[k].Match, end) : end;
                    Collect(st, k + 1, close, level);
                    k = close + 1;
                }
                next = k;
            }
            else
            {
                return null;
            }

            if (allowAlias && next < end)
            {
                var a = T[next];
                if (a.Is("AS"))
                {
                    if (next + 1 < end && T[next + 1].IsName)
                    {
                        src.Alias = T[next + 1].Name;
                        src.AliasTok = next + 1;
                        next += 2;
                    }
                    else next++;
                }
                else if (a.IsName && !a.Reserved && !NotAlias.Contains(a.Text))
                {
                    src.Alias = a.Name;
                    src.AliasTok = next;
                    next++;
                }
            }
            if (src.Derived && next < end && T[next].Kind == TokKind.LParen) next = SkipParen(next, end);
            if (next + 1 < end && T[next].Is("WITH") && T[next + 1].Kind == TokKind.LParen) next = SkipParen(next + 1, end);
            return src;
        }

        private static void Add(Stmt st, Src src)
        {
            st.Sources.Add(src);
            foreach (int k in src.Chain) st.ChainTok[k] = src;
            if (src.AliasTok >= 0) st.AliasDefs[src.AliasTok] = src;
        }

        /// <summary>EXEC targets, names after CREATE/ALTER/DROP TABLE|VIEW|..., SELECT INTO targets and function calls.</summary>
        private void CollectObjects(Stmt st)
        {
            for (int i = st.Start; i < st.End; i++)
            {
                var t = T[i];
                if (t.Kind != TokKind.Word) continue;
                int k = -1;
                if ((t.Is("EXEC") || t.Is("EXECUTE")) && At(i + 1) != null && !At(i + 1).Is("AS") && At(i + 1).Kind != TokKind.LParen)
                {
                    k = i + 1;
                    if (At(k)?.Kind == TokKind.Variable && At(k + 1)?.Kind == TokKind.Equals) k += 2;
                }
                else if (ObjectWords.Contains(t.Upper))
                {
                    k = i + 1;
                    if (At(k)?.Is("IF") == true && At(k + 1)?.Is("EXISTS") == true) k += 2;
                }
                else if (t.Is("INTO") && !(At(i - 1)?.Is("INSERT") ?? false) && !(At(i - 1)?.Is("MERGE") ?? false))
                {
                    k = i + 1;
                }
                if (k >= 0 && k < st.End && T[k].IsName && !T[k].Reserved && !st.ChainTok.ContainsKey(k)) AddObject(st, k, st.End);
            }
            // Calls: name( or schema.name( that are not built-ins, types, keywords, CTE column lists or sources.
            for (int i = st.Start; i + 1 < st.End; i++)
            {
                if (T[i + 1].Kind != TokKind.LParen || !T[i].IsName || st.ChainTok.ContainsKey(i) || st.Objects.ContainsKey(i)) continue;
                var chain = Chain(i);
                if (chain[chain.Count - 1] != i) continue;
                if (chain.Count == 1)
                {
                    var t = T[i];
                    if (t.Kind == TokKind.Word && (t.Reserved || Keywords.IsBuiltinFunction(t.Name) || BuiltinSignatures.Function(t.Name) != null ||
                        Keywords.IsBuiltinType(t.Name) || Keywords.IsNonReserved(t.Name))) continue;
                    if (st.Ctes.TryGetValue(t.Name, out int def) && def == i) continue;
                    if (st.Sources.Any(s => s.ColumnList == i + 1)) continue;
                }
                // alias.xmlcolumn.value(...): a method call on a column, not an object.
                if (chain.Take(chain.Count - 1).Any(k => ResolveRef(st, T[k].Name, i) != null)) continue;
                AddObject(st, chain[0], st.End);
            }
        }

        private void AddObject(Stmt st, int first, int end)
        {
            var chain = new List<int>();
            var parts = new List<string>();
            int k = first;
            while (k < end && T[k].IsName)
            {
                chain.Add(k);
                parts.Add(T[k].Name);
                k++;
                if (k + 1 < end && T[k].Kind == TokKind.Dot && (T[k + 1].IsName || T[k + 1].Kind == TokKind.Dot))
                {
                    k++;
                    while (k < end && T[k].Kind == TokKind.Dot)
                    {
                        parts.Add("");
                        k++;
                    }
                    continue;
                }
                break;
            }
            if (chain.Count == 0) return;
            var r = new ObjRef
            {
                Chain = chain,
                Name = parts[parts.Count - 1],
                Schema = parts.Count >= 2 ? NullIfEmpty(parts[parts.Count - 2]) : null,
                Db = parts.Count >= 3 ? NullIfEmpty(parts[parts.Count - 3]) : null,
            };
            st.Objects[chain[chain.Count - 1]] = r;
        }

        // ---------------------------------------------------------------- tokens

        private Tok At(int i) => i >= 0 && i < T.Count ? T[i] : null;

        private bool PrecededByDot(int i) => i > 0 && T[i - 1].Kind == TokKind.Dot;

        private bool FollowedByDot(int i) => i + 1 < T.Count && T[i + 1].Kind == TokKind.Dot;

        private bool Dotted(int i) => PrecededByDot(i) || FollowedByDot(i);

        /// <summary>The dotted name a token is part of ("db.schema.table.column"), as token indices.</summary>
        private List<int> Chain(int i)
        {
            int first = i;
            while (first >= 2 && T[first - 1].Kind == TokKind.Dot && T[first - 2].IsName) first -= 2;
            var chain = new List<int> { first };
            int k = first;
            while (k + 2 < T.Count && T[k + 1].Kind == TokKind.Dot && T[k + 2].IsName)
            {
                k += 2;
                chain.Add(k);
            }
            return chain;
        }

        private bool StartsQuery(int open) => open + 1 < T.Count && (T[open + 1].Is("SELECT") || T[open + 1].Is("WITH"));

        private int SkipParen(int open, int end) => T[open].Match >= 0 ? Math.Min(T[open].Match + 1, end) : end;

        private List<int> All(int start, int end, Func<int, bool> match)
        {
            var result = new List<int>();
            for (int i = start; i < end && i < T.Count; i++)
                if (match(i)) result.Add(i);
            return result;
        }

        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;
    }

    /// <summary>
    /// The part of a document worth lexing for a caret position: the whole text when it is small, otherwise
    /// the lines between the GO separators around the caret (found by a cheap line scan).
    /// </summary>
    internal static class BatchWindow
    {
        /// <summary>Up to this size the lexer splits the whole document (exact).</summary>
        internal const int ExactLimit = 256 * 1024;

        public static (int start, int end) Around(string text, int caret)
        {
            text = text ?? "";
            if (text.Length <= ExactLimit) return (0, text.Length);
            caret = Math.Max(0, Math.Min(caret, text.Length));
            int start = 0, end = text.Length;

            int line = SqlScript.LineStart(text, caret);
            while (line > 0)
            {
                int prevStart = SqlScript.LineStart(text, line - 1);
                if (IsGoLine(text, prevStart))
                {
                    start = line;
                    break;
                }
                line = prevStart;
            }

            int next = NextLine(text, caret);
            while (next < text.Length)
            {
                if (IsGoLine(text, next))
                {
                    end = next;
                    break;
                }
                next = NextLine(text, next);
            }
            return (start, end);
        }

        private static int NextLine(string text, int offset)
        {
            int i = text.IndexOf('\n', Math.Min(offset, text.Length));
            return i < 0 ? text.Length : i + 1;
        }

        /// <summary>"GO", "go 5", "GO -- comment" alone on a line.</summary>
        internal static bool IsGoLine(string text, int lineStart)
        {
            int end = SqlScript.LineEnd(text, lineStart);
            int i = lineStart;
            while (i < end && char.IsWhiteSpace(text[i])) i++;
            if (i + 2 > end || char.ToUpperInvariant(text[i]) != 'G' || char.ToUpperInvariant(text[i + 1]) != 'O') return false;
            i += 2;
            if (i < end && !char.IsWhiteSpace(text[i]) && text[i] != '-') return false;
            while (i < end && char.IsWhiteSpace(text[i])) i++;
            while (i < end && char.IsDigit(text[i])) i++;
            while (i < end && char.IsWhiteSpace(text[i])) i++;
            return i == end || (i + 1 < end && text[i] == '-' && text[i + 1] == '-');
        }
    }
}
