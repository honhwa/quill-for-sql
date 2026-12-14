using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;

namespace Quill.Core.Completion
{
    internal enum TokKind { Word, Quoted, Variable, String, Number, Dot, Comma, LParen, RParen, Semicolon, Star, Equals, Op }

    /// <summary>A significant token (no whitespace or comments), with document offsets and paren structure.</summary>
    internal sealed class Tok
    {
        public TokKind Kind;
        public string Text;
        public int Start;
        public int End;
        /// <summary>A reserved keyword (ScriptDom gives it its own token type).</summary>
        public bool Reserved;
        public string Upper;
        /// <summary>Unquoted name for words, quoted identifiers and variables.</summary>
        public string Name;
        /// <summary>Matching paren index, or -1.</summary>
        public int Match = -1;

        public bool IsName => Kind == TokKind.Word || Kind == TokKind.Quoted;
        public bool Is(string upper) => Kind == TokKind.Word && Upper == upper;
        public bool IsAny(ISet<string> set) => Kind == TokKind.Word && set.Contains(Upper);
        public override string ToString() => Text;
    }

    internal enum SourceKind { Object, Derived, Cte, Variable, Temp, Function, Unknown }

    /// <summary>A row source visible in a query: table, view, function, CTE, derived table, @table or #temp.</summary>
    internal sealed class Source
    {
        public SourceKind Kind;
        public string Database;
        public string Schema;
        public string Name;
        public string Alias;
        public int StartTok;
        public int EndTok;
        /// <summary>Introduced by a JOIN or APPLY (rather than FROM or a comma).</summary>
        public bool Joined;
        public DbObject Object;
        public List<ColumnInfo> Columns = new List<ColumnInfo>();
        /// <summary>Name columns are qualified with: the alias, else the object name.</summary>
        public string RefName => Alias ?? Name;
        public string Display => Object != null ? Object.FullName : Name;
        public override string ToString() => $"{Kind} {Name}{(Alias != null ? " as " + Alias : "")}";
    }

    internal sealed class ColumnInfo
    {
        public string Name;
        public string DataType;
        public bool IsIdentity;
        public bool IsComputed;
        public bool IsPrimaryKey;
        public bool Nullable = true;
    }

    internal sealed class CteInfo
    {
        public string Name;
        public List<string> ExplicitColumns = new List<string>();
        public int BodyStart;
        public int BodyEnd;
    }

    internal sealed class VariableInfo
    {
        public string Name;
        public string DataType;
        /// <summary>Table variables: their columns.</summary>
        public List<ColumnInfo> Columns;
    }

    /// <summary>What the caret is expected to be in.</summary>
    internal enum Clause
    {
        None,
        StatementStart,
        SelectList,
        TableName,
        /// <summary>Right after a table source: an alias or a keyword comes next.</summary>
        AfterSource,
        JoinCondition,
        Expression,
        SetColumn,
        InsertColumns,
        ExecTarget,
        ExecParameters,
        AlterTarget,
        Database,
        NewName,
    }

    /// <summary>Which object kinds a TableName or AlterTarget position accepts.</summary>
    [Flags]
    internal enum ObjectFilter
    {
        None = 0,
        Tables = 1,
        Views = 2,
        TableFunctions = 4,
        Procedures = 8,
        ScalarFunctions = 16,
        Synonyms = 32,
        TableTypes = 64,
        Triggers = 128,
        Rowsets = Tables | Views | TableFunctions | Synonyms,
        Updatable = Tables | Views | Synonyms,
    }

    /// <summary>
    /// The analysis of a document around the caret. Works on lexer tokens only, so half-typed SQL is fine;
    /// statement and clause boundaries are found from keywords and parentheses.
    /// </summary>
    internal sealed class SqlContext
    {
        private static readonly HashSet<string> StatementStarts = Set(
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "WITH", "DECLARE", "SET", "IF", "ELSE", "WHILE", "BEGIN", "END",
            "RETURN", "EXEC", "EXECUTE", "CREATE", "ALTER", "DROP", "TRUNCATE", "USE", "PRINT", "RAISERROR", "THROW", "GOTO",
            "BREAK", "CONTINUE", "OPEN", "FETCH", "CLOSE", "DEALLOCATE", "GRANT", "DENY", "REVOKE", "COMMIT", "ROLLBACK", "SAVE",
            "WAITFOR", "BACKUP", "RESTORE", "DBCC", "CHECKPOINT", "KILL", "RECONFIGURE", "BULK", "ENABLE", "DISABLE");

        private static readonly HashSet<string> SetOperators = Set("UNION", "EXCEPT", "INTERSECT");

        private static readonly HashSet<string> JoinWords = Set("JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "APPLY");

        /// <summary>Words that can never be an alias after a table name.</summary>
        private static readonly HashSet<string> NotAlias = Set(
            "ON", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "APPLY", "WHERE", "GROUP", "ORDER", "HAVING",
            "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "WITH", "SET", "OUTPUT", "USING", "WHEN", "THEN", "PIVOT",
            "UNPIVOT", "TABLESAMPLE", "VALUES", "SELECT", "INTO", "AS", "FROM", "INSERT", "UPDATE", "DELETE", "MERGE",
            "EXEC", "EXECUTE", "DECLARE", "IF", "ELSE", "BEGIN", "END", "WHILE", "RETURN", "GO", "AND", "OR", "NOT");

        private static readonly HashSet<string> ModuleKinds = Set("PROC", "PROCEDURE", "FUNCTION", "VIEW", "TRIGGER", "TABLE", "TYPE", "SYNONYM");

        public readonly string Text;
        public readonly int Caret;
        public readonly List<Tok> T = new List<Tok>();

        /// <summary>The partial word at the caret: token index, or -1.</summary>
        public int WordIndex = -1;
        public string Prefix = "";
        public int ReplaceStart;
        public int ReplaceLength;
        /// <summary>Index of the last token before the word (or before the caret).</summary>
        public int Before = -1;
        /// <summary>Index the caret "is at" in token terms (the word, or the token after the caret).</summary>
        public int Pos;
        /// <summary>Qualifier parts before the word: "o." gives ["o"]; "db.dbo." gives ["db", "dbo"]. Empty parts for "db..".</summary>
        public readonly List<string> Qualifier = new List<string>();
        public bool HasQualifier => Qualifier.Count > 0;
        /// <summary>Token index where the qualifier starts (the caret word's first name part).</summary>
        public int QualifierStart = -1;
        /// <summary>Caret inside a comment or string: no completion at all.</summary>
        public bool Suppressed;

        public int ScopeStart;
        public int ScopeEnd;
        public int StatementStart;
        public int StatementEnd;
        /// <summary>First token of the main statement after any CTE list.</summary>
        public int MainStart;
        public int SpecStart;
        public int SpecEnd;
        public string Head = "";
        public readonly List<CteInfo> Ctes = new List<CteInfo>();
        public readonly List<Source> Sources = new List<Source>();
        /// <summary>Sources of enclosing queries, visible in correlated subqueries.</summary>
        public readonly List<Source> OuterSources = new List<Source>();
        public readonly List<VariableInfo> Variables = new List<VariableInfo>();
        public readonly Dictionary<string, List<ColumnInfo>> TempTables = new Dictionary<string, List<ColumnInfo>>(StringComparer.OrdinalIgnoreCase);
        public Clause Clause = Clause.None;
        public ObjectFilter Filter = ObjectFilter.None;
        /// <summary>Generate an alias when a table is committed here (FROM, JOIN, APPLY, USING).</summary>
        public bool AliasOnCommit;
        /// <summary>The JOIN source being completed (JoinTable) or the one the ON belongs to (JoinCondition).</summary>
        public Source JoinTarget;
        /// <summary>JoinCondition with nothing typed after ON yet.</summary>
        public bool RightAfterOn;
        /// <summary>UPDATE / INSERT / MERGE target (SET and INSERT column lists).</summary>
        public Source Target;
        /// <summary>The procedure named after EXEC (for its parameters).</summary>
        public string ExecSchema;
        public string ExecName;
        /// <summary>The token before the caret is a complete operand (column, literal, ')'), so an operator or keyword comes next.</summary>
        public bool AfterOperand;

        private readonly ICompletionMetadata _md;
        private int _depthGuard;

        private SqlContext(string text, int caret, ICompletionMetadata md)
        {
            Text = text ?? "";
            Caret = Math.Max(0, Math.Min(caret, Text.Length));
            _md = md;
        }

        public DatabaseModel Db => _md?.Current;

        public static SqlContext Analyze(string text, int caret, ICompletionMetadata md, int version)
        {
            var c = new SqlContext(text, caret, md);
            c.Run(version);
            return c;
        }

        /// <summary>
        /// Only the tokens of the batch holding the caret, with paren matches; no clause analysis (parameter info,
        /// highlight occurrences). <see cref="Suppressed"/> is set when the caret is in a comment or string, but
        /// every token is still there. [windowStart, windowEnd) limits the batch search to part of the text.
        /// </summary>
        internal static SqlContext TokensOnly(string text, int caret, ICompletionMetadata md, int version, int windowStart = 0, int windowEnd = -1)
        {
            var c = new SqlContext(text, caret, md);
            int ws = Math.Max(0, Math.Min(windowStart, c.Text.Length));
            int we = windowEnd < 0 ? c.Text.Length : Math.Max(ws, Math.Min(windowEnd, c.Text.Length));
            var seg = SqlScript.Split(c.Text.Substring(ws, we - ws), version)
                .FirstOrDefault(s => s.Kind == SegmentKind.Batch && s.Start + ws <= c.Caret && c.Caret <= s.End + ws);
            if (seg == null)
            {
                c.Suppressed = true;
                return c;
            }
            c.Lex(new Segment(SegmentKind.Batch, seg.Start + ws, seg.Length), version, c.T, checkCaret: true);
            BuildParens(c.T);
            return c;
        }

        private static HashSet<string> Set(params string[] words) => new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------- lexing

        private void Run(int version)
        {
            var segments = SqlScript.Split(Text, version);
            var seg = segments.FirstOrDefault(s => s.Kind == SegmentKind.Batch && s.Start <= Caret && Caret <= s.End);
            if (seg == null)
            {
                Suppressed = true;
                return;
            }

            // Temp tables can come from earlier batches of the document.
            foreach (var earlier in segments.Where(s => s.Kind == SegmentKind.Batch && s.End <= seg.Start))
                CollectTempTables(Lex(earlier, version), int.MaxValue);

            Lex(seg, version, T, checkCaret: true);
            if (Suppressed) return;
            BuildParens(T);
            FindWord();
            CollectTempTables(T, Caret);
            CollectVariables();
            FindScope();
            FindStatement();
            ParseCtes();
            FindSpec();
            CollectSources(SpecStart, SpecEnd, Sources, statementLevel: true);
            AddDmlTargets();
            ResolveColumns(Sources);
            CollectOuterSources();
            DetermineClause();
        }

        private List<Tok> Lex(Segment seg, int version)
        {
            var list = new List<Tok>();
            Lex(seg, version, list, checkCaret: false);
            BuildParens(list);
            return list;
        }

        private void Lex(Segment seg, int version, List<Tok> into, bool checkCaret)
        {
            string batch = Text.Substring(seg.Start, seg.Length);
            var tokens = SqlScript.Lex(batch, version);
            foreach (var t in tokens)
            {
                if (t.TokenType == TSqlTokenType.EndOfFile || t.Text == null) continue;
                int start = seg.Start + t.Offset;
                int end = start + t.Text.Length;
                switch (t.TokenType)
                {
                    case TSqlTokenType.WhiteSpace:
                        continue;
                    case TSqlTokenType.SingleLineComment:
                        if (checkCaret && Caret > start && Caret <= end) Suppressed = true;
                        continue;
                    case TSqlTokenType.MultilineComment:
                        if (checkCaret && Caret > start && (Caret < end || !t.Text.EndsWith("*/", StringComparison.Ordinal))) Suppressed = true;
                        continue;
                    case TSqlTokenType.AsciiStringLiteral:
                    case TSqlTokenType.UnicodeStringLiteral:
                        if (checkCaret && Caret > start && (Caret < end || t.Text.Length < 2 || t.Text[t.Text.Length - 1] != '\'')) Suppressed = true;
                        into.Add(new Tok { Kind = TokKind.String, Text = t.Text, Start = start, End = end });
                        continue;
                }
                into.Add(Classify(t, start, end));
            }
        }

        private static Tok Classify(TSqlParserToken t, int start, int end)
        {
            var tok = new Tok { Text = t.Text, Start = start, End = end };
            switch (t.TokenType)
            {
                case TSqlTokenType.Identifier:
                    tok.Kind = TokKind.Word;
                    tok.Name = t.Text;
                    break;
                case TSqlTokenType.QuotedIdentifier:
                    tok.Kind = TokKind.Quoted;
                    tok.Name = Identifiers.Unquote(t.Text);
                    break;
                case TSqlTokenType.Variable:
                    tok.Kind = TokKind.Variable;
                    tok.Name = t.Text;
                    break;
                case TSqlTokenType.Integer:
                case TSqlTokenType.Numeric:
                case TSqlTokenType.Real:
                case TSqlTokenType.Money:
                case TSqlTokenType.HexLiteral:
                    tok.Kind = TokKind.Number;
                    break;
                case TSqlTokenType.Dot:
                    tok.Kind = TokKind.Dot;
                    break;
                case TSqlTokenType.Comma:
                    tok.Kind = TokKind.Comma;
                    break;
                case TSqlTokenType.LeftParenthesis:
                    tok.Kind = TokKind.LParen;
                    break;
                case TSqlTokenType.RightParenthesis:
                    tok.Kind = TokKind.RParen;
                    break;
                case TSqlTokenType.Semicolon:
                    tok.Kind = TokKind.Semicolon;
                    break;
                case TSqlTokenType.Star:
                    tok.Kind = TokKind.Star;
                    break;
                case TSqlTokenType.EqualsSign:
                    tok.Kind = TokKind.Equals;
                    break;
                default:
                    if (t.Text.Length > 0 && (char.IsLetter(t.Text[0]) || t.Text[0] == '_'))
                    {
                        tok.Kind = TokKind.Word;
                        tok.Reserved = true;
                        tok.Name = t.Text;
                    }
                    else if (t.Text.StartsWith("[", StringComparison.Ordinal))
                    {
                        // An unterminated [name at the caret.
                        tok.Kind = TokKind.Quoted;
                        tok.Name = Identifiers.Unquote(t.Text);
                    }
                    else
                    {
                        tok.Kind = TokKind.Op;
                    }
                    break;
            }
            if (tok.Kind == TokKind.Word) tok.Upper = t.Text.ToUpperInvariant();
            return tok;
        }

        private static void BuildParens(List<Tok> toks)
        {
            var stack = new Stack<int>();
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].Kind == TokKind.LParen) stack.Push(i);
                else if (toks[i].Kind == TokKind.RParen && stack.Count > 0)
                {
                    int open = stack.Pop();
                    toks[open].Match = i;
                    toks[i].Match = open;
                }
            }
        }

        /// <summary>The index after a token, jumping over a parenthesised group that starts there.</summary>
        private int Skip(int i) => T[i].Kind == TokKind.LParen ? (T[i].Match >= 0 ? T[i].Match + 1 : T.Count) : i + 1;

        /// <summary>
        /// Whether the FROM at <paramref name="fromTok"/> is DELETE's own ("delete from Orders", "delete top (10)
        /// from Orders", also after a WITH): it names the target, which takes no alias. A FROM after a name or
        /// another FROM lists sources that may ("delete o from Orders o", "delete from Orders from Orders o join").
        /// </summary>
        private bool NamesTheDeleteTarget(int fromTok)
        {
            // Back to the DELETE keyword over parenthesized groups (a CTE's body, TOP's count).
            int k = fromTok - 1;
            while (k >= StatementStart && k >= 0)
            {
                var t = T[k];
                if (t.Kind == TokKind.RParen && t.Match >= 0 && t.Match < k) { k = t.Match - 1; continue; }
                if (t.Is("DELETE")) break;
                if (t.Is("FROM") || t.Is("SELECT") || t.Is("UPDATE") || t.Is("INSERT") || t.Is("MERGE") || t.Kind == TokKind.Semicolon) return false;
                k--;
            }
            if (k < 0 || k < StatementStart || !T[k].Is("DELETE")) return false;
            for (int j = k + 1; j < fromTok && j < T.Count; j = Skip(j))
            {
                var t = T[j];
                if (t.Is("TOP") || t.Is("PERCENT") || t.Kind == TokKind.LParen) continue;
                if (t.Is("FROM") || t.IsName) return false;
            }
            return true;
        }

        /// <summary>
        /// The name right after DELETE or UPDATE when a FROM follows: an alias declared in that FROM ("delete o
        /// from Orders o"), not one already in use.
        /// </summary>
        public bool IsDmlTargetAlias(Source s)
        {
            if (s == null || s.Object != null || s.StartTok <= 0 || s.StartTok >= T.Count) return false;
            int k = s.StartTok - 1;
            if (T[k].Kind == TokKind.RParen && T[k].Match > 0) k = T[k].Match - 1; // TOP (n)
            if (k >= 0 && T[k].Is("PERCENT")) k--;
            if (k >= 0 && T[k].Is("TOP")) k--;
            return k >= 0 && (T[k].Is("DELETE") || T[k].Is("UPDATE"));
        }

        private Tok At(int i) => i >= 0 && i < T.Count ? T[i] : null;

        // ---------------------------------------------------------------- caret word and qualifier

        private void FindWord()
        {
            ReplaceStart = Caret;
            ReplaceLength = 0;
            Before = -1;
            for (int i = 0; i < T.Count; i++)
            {
                var t = T[i];
                if (t.Start >= Caret) break;
                if (t.End >= Caret && (t.Kind == TokKind.Word || t.Kind == TokKind.Quoted || t.Kind == TokKind.Variable))
                {
                    WordIndex = i;
                    Prefix = Caret - t.Start <= t.Text.Length ? t.Text.Substring(0, Caret - t.Start) : t.Text;
                    if (t.Kind == TokKind.Quoted) Prefix = Prefix.TrimStart('[', '"');
                    ReplaceStart = t.Start;
                    ReplaceLength = t.End - t.Start;
                    break;
                }
                if (t.End <= Caret) Before = i;
                else break;
            }
            if (WordIndex >= 0) Before = WordIndex - 1;
            Pos = WordIndex >= 0 ? WordIndex : Before + 1;

            // Qualifier: name . name . <word>
            int j = Before;
            while (j >= 0 && T[j].Kind == TokKind.Dot)
            {
                if (j - 1 >= 0 && T[j - 1].IsName && T[j - 1].End == T[j].Start)
                {
                    Qualifier.Insert(0, T[j - 1].Name);
                    j -= 2;
                }
                else if (j - 1 >= 0 && T[j - 1].Kind == TokKind.Dot)
                {
                    Qualifier.Insert(0, "");
                    j -= 1;
                }
                else break;
            }
            if (Qualifier.Count > 3) Qualifier.RemoveRange(0, Qualifier.Count - 3);
            if (Qualifier.Count > 0) QualifierStart = j + 1;
        }

        // ---------------------------------------------------------------- scope and statement

        private bool Contains(int open)
        {
            var t = T[open];
            if (t.End > Caret) return false;
            return t.Match < 0 || T[t.Match].Start >= Caret;
        }

        private bool StartsQuery(int open)
        {
            var n = At(open + 1);
            return n != null && (n.Is("SELECT") || n.Is("WITH"));
        }

        /// <summary>The innermost subquery (or the whole batch) around the caret.</summary>
        private void FindScope()
        {
            ScopeStart = 0;
            ScopeEnd = T.Count;
            for (int i = 0; i < T.Count && T[i].Start < Caret; i++)
            {
                if (T[i].Kind != TokKind.LParen || !Contains(i) || !StartsQuery(i)) continue;
                ScopeStart = i + 1;
                ScopeEnd = T[i].Match >= 0 ? T[i].Match : T.Count;
            }
        }

        /// <summary>Statement ranges at the top level of [start, end).</summary>
        internal List<(int start, int end)> SplitStatements(int start, int end)
        {
            var result = new List<(int, int)>();
            int stmt = start;
            string head = null;
            string kind = null;
            bool sawValues = false;
            bool inHeader = false;
            int caseDepth = 0;
            int i = start;
            while (i < end)
            {
                var t = T[i];
                if (t.Kind == TokKind.Semicolon)
                {
                    result.Add((stmt, i + 1));
                    stmt = i + 1;
                    head = null;
                    i++;
                    continue;
                }
                if (t.Kind == TokKind.Word)
                {
                    if (t.Upper == "CASE") caseDepth++;
                    else if (t.Upper == "END" && caseDepth > 0)
                    {
                        caseDepth--;
                        i++;
                        continue;
                    }

                    if (head == null)
                    {
                        head = t.Upper;
                        kind = null;
                        sawValues = false;
                        inHeader = false;
                        if (head == "CREATE" || head == "ALTER")
                        {
                            int k = i + 1;
                            if (At(k)?.Is("OR") == true) k += 2;
                            kind = At(k)?.Upper;
                            if (kind == "PROC" || kind == "PROCEDURE" || kind == "FUNCTION" || kind == "TRIGGER") inHeader = true;
                        }
                    }
                    else if (inHeader)
                    {
                        // The routine header runs to the AS that starts its body (not EXECUTE AS).
                        var prev = At(i - 1);
                        if (t.Upper == "AS" && !(prev != null && (prev.Is("EXECUTE") || prev.Is("EXEC"))))
                        {
                            result.Add((stmt, i + 1));
                            stmt = i + 1;
                            head = null;
                        }
                    }
                    else if (caseDepth == 0 && StatementStarts.Contains(t.Upper) && !Continues(t.Upper, head, kind, i, ref sawValues))
                    {
                        result.Add((stmt, i));
                        stmt = i;
                        head = t.Upper;
                        kind = null;
                        sawValues = false;
                        if (head == "CREATE" || head == "ALTER")
                        {
                            int k = i + 1;
                            if (At(k)?.Is("OR") == true) k += 2;
                            kind = At(k)?.Upper;
                            if (kind == "PROC" || kind == "PROCEDURE" || kind == "FUNCTION" || kind == "TRIGGER") inHeader = true;
                        }
                    }
                    else if (t.Upper == "VALUES") sawValues = true;
                }
                i = Skip(i);
            }
            if (stmt < end) result.Add((stmt, end));
            return result;
        }

        /// <summary>Does a statement-start keyword continue the current statement instead?</summary>
        private bool Continues(string word, string head, string kind, int i, ref bool sawValues)
        {
            var prev = At(i - 1);
            var next = At(i + 1);
            switch (word)
            {
                case "SELECT":
                    if (prev != null && (prev.IsAny(SetOperators) || prev.Is("ALL"))) return true;
                    if (head == "INSERT" && !sawValues) return true;
                    if (head == "WITH" && prev != null && prev.Kind == TokKind.RParen) return true;
                    if (head == "DECLARE" && prev != null && prev.Is("FOR")) return true;
                    if ((head == "CREATE" || head == "ALTER") && kind == "VIEW") return true;
                    return false;
                case "INSERT":
                case "UPDATE":
                case "DELETE":
                    return head == "MERGE" || (head == "WITH" && prev != null && prev.Kind == TokKind.RParen) || (word == "UPDATE" && prev != null && prev.Is("FOR"));
                case "SET":
                    return head == "UPDATE" || head == "MERGE" || (head == "WITH" && sawValues == false && IsCteMainUpdate(i));
                case "WITH":
                    // A CTE starts "with name as (" or "with name (cols) as ("; anything else is a hint or option.
                    if (next == null || !next.IsName) return true;
                    var after = At(i + 2);
                    if (after != null && after.Kind == TokKind.LParen && after.Match > 0) after = At(after.Match + 1);
                    return !(after != null && after.Is("AS")) || (prev != null && prev.Is("EXECUTE"));
                case "EXEC":
                case "EXECUTE":
                    return head == "INSERT" || (prev != null && (prev.Is("WITH") || prev.Kind == TokKind.Comma));
                case "DROP":
                    return head == "ALTER";
                case "FETCH":
                    return prev != null && (prev.Is("ROWS") || prev.Is("ROW"));
                case "OPEN":
                case "CLOSE":
                    return false;
                case "ELSE":
                case "END":
                case "BEGIN":
                    return false;
                case "CREATE":
                    return false;
                case "RETURN":
                    return false;
                case "USE":
                    return prev != null && prev.Is("OPTION");
                default:
                    return false;
            }
        }

        private bool IsCteMainUpdate(int i)
        {
            for (int k = i - 1; k >= StatementStart && k >= 0; k--)
                if (T[k].Is("UPDATE")) return true;
            return false;
        }

        private void FindStatement()
        {
            var stmts = SplitStatements(ScopeStart, ScopeEnd);
            StatementStart = ScopeStart;
            StatementEnd = ScopeEnd;
            foreach (var (s, e) in stmts)
            {
                if (s <= Pos && (Pos < e || e == ScopeEnd || (e > s && T[e - 1].Kind != TokKind.Semicolon && Pos == e)))
                {
                    StatementStart = s;
                    StatementEnd = e;
                }
            }
            // The caret after a ';' belongs to the next (empty) statement.
            if (StatementEnd > StatementStart && T[StatementEnd - 1].Kind == TokKind.Semicolon && Pos >= StatementEnd)
            {
                StatementStart = StatementEnd = Pos;
            }
            Head = StatementStart < T.Count && StatementStart < StatementEnd ? (T[StatementStart].Upper ?? "") : "";
        }

        private void ParseCtes()
        {
            MainStart = StatementStart;
            // CTEs of enclosing statements are visible inside their subqueries too.
            CollectEnclosingCtes();
            if (!At(StatementStart)?.Is("WITH") ?? true) return;
            int i = StatementStart + 1;
            while (i < StatementEnd)
            {
                var name = At(i);
                if (name == null || !name.IsName) break;
                var cte = new CteInfo { Name = name.Name };
                i++;
                if (At(i)?.Kind == TokKind.LParen)
                {
                    int close = T[i].Match >= 0 ? T[i].Match : StatementEnd;
                    for (int k = i + 1; k < close; k++)
                        if (T[k].IsName) cte.ExplicitColumns.Add(T[k].Name);
                    i = close + 1;
                }
                if (!(At(i)?.Is("AS") ?? false)) break;
                i++;
                if (At(i)?.Kind != TokKind.LParen) break;
                cte.BodyStart = i + 1;
                cte.BodyEnd = T[i].Match >= 0 ? T[i].Match : StatementEnd;
                if (!Ctes.Any(c => string.Equals(c.Name, cte.Name, StringComparison.OrdinalIgnoreCase))) Ctes.Add(cte);
                i = cte.BodyEnd + 1;
                if (At(i)?.Kind == TokKind.Comma)
                {
                    i++;
                    continue;
                }
                break;
            }
            MainStart = Math.Min(i, StatementEnd);
        }

        private void CollectEnclosingCtes()
        {
            // Walk the enclosing subquery parens outwards; for each, the statement it sits in may start with WITH.
            for (int open = ScopeStart - 1; open >= 0; open--)
            {
                if (T[open].Kind != TokKind.LParen || !Contains(open)) continue;
                int outerStart = 0;
                for (int k = open - 1; k >= 0; k--)
                {
                    if (T[k].Kind == TokKind.LParen && Contains(k) && StartsQuery(k))
                    {
                        outerStart = k + 1;
                        break;
                    }
                }
                foreach (var (s, e) in SplitStatements(outerStart, T.Count))
                {
                    if (s > open || e <= open || !T[s].Is("WITH")) continue;
                    int i = s + 1;
                    while (i < e)
                    {
                        var name = At(i);
                        if (name == null || !name.IsName) break;
                        var cte = new CteInfo { Name = name.Name };
                        i++;
                        if (At(i)?.Kind == TokKind.LParen)
                        {
                            int close = T[i].Match >= 0 ? T[i].Match : e;
                            for (int k = i + 1; k < close; k++)
                                if (T[k].IsName) cte.ExplicitColumns.Add(T[k].Name);
                            i = close + 1;
                        }
                        if (!(At(i)?.Is("AS") ?? false) || At(i + 1)?.Kind != TokKind.LParen) break;
                        cte.BodyStart = i + 2;
                        cte.BodyEnd = T[i + 1].Match >= 0 ? T[i + 1].Match : e;
                        if (!Ctes.Any(c => string.Equals(c.Name, cte.Name, StringComparison.OrdinalIgnoreCase))) Ctes.Add(cte);
                        i = cte.BodyEnd + 1;
                        if (At(i)?.Kind == TokKind.Comma) i++;
                        else break;
                    }
                }
            }
        }

        /// <summary>The query specification (SELECT ... between set operators) holding the caret.</summary>
        private void FindSpec()
        {
            SpecStart = MainStart;
            SpecEnd = StatementEnd;
            int start = MainStart;
            for (int i = MainStart; i < StatementEnd; i = Skip(i))
            {
                if (!T[i].IsAny(SetOperators)) continue;
                if (Pos <= i)
                {
                    SpecStart = start;
                    SpecEnd = i;
                    return;
                }
                start = i + 1;
                if (At(start)?.Is("ALL") == true) start++;
            }
            SpecStart = start;
            SpecEnd = StatementEnd;
        }

        /// <summary>The first token after a "WITH a AS (...), b AS (...)" list, or s when there is none.</summary>
        private int AfterCtes(int s, int e)
        {
            if (!(At(s)?.Is("WITH") ?? false)) return s;
            int i = s + 1;
            while (i < e)
            {
                if (!(At(i)?.IsName ?? false)) return i;
                i++;
                if (At(i)?.Kind == TokKind.LParen) i = Skip(i);
                if (!(At(i)?.Is("AS") ?? false) || At(i + 1)?.Kind != TokKind.LParen) return i;
                i = Skip(i + 1);
                if (At(i)?.Kind == TokKind.Comma) i++;
                else return i;
            }
            return Math.Min(i, e);
        }

        /// <summary>Query specification of [s, e) that holds token index pos.</summary>
        private (int start, int end) SpecAround(int s, int e, int pos)
        {
            int start = s;
            for (int i = s; i < e; i = Skip(i))
            {
                // Skip() jumps over the paren holding pos, so pos is "inside" the element starting at i.
                if (!T[i].IsAny(SetOperators)) continue;
                if (pos <= i) return (start, i);
                start = i + 1;
                if (At(start)?.Is("ALL") == true) start++;
            }
            return (start, e);
        }

        private void CollectOuterSources()
        {
            if (ScopeStart == 0) return;
            var opens = new List<int>();
            for (int i = 0; i < T.Count && T[i].Start < Caret; i++)
                if (T[i].Kind == TokKind.LParen && Contains(i) && StartsQuery(i)) opens.Add(i);
            for (int n = opens.Count - 1; n >= 0; n--)
            {
                int open = opens[n];
                int outerStart = n > 0 ? opens[n - 1] + 1 : 0;
                int outerEnd = n > 0 ? (T[opens[n - 1]].Match >= 0 ? T[opens[n - 1]].Match : T.Count) : T.Count;
                foreach (var (s, e) in SplitStatements(outerStart, outerEnd))
                {
                    if (s > open || e <= open) continue;
                    var (specStart, specEnd) = SpecAround(AfterCtes(s, e), e, open);
                    var list = new List<Source>();
                    CollectSources(specStart, specEnd, list, statementLevel: false);
                    // The derived table that holds the caret is not visible inside itself.
                    list.RemoveAll(x => x.Kind == SourceKind.Derived && x.StartTok <= open + 1 && x.EndTok >= open);
                    ResolveColumns(list);
                    foreach (var src in list)
                        if (!Sources.Concat(OuterSources).Any(x => string.Equals(x.RefName, src.RefName, StringComparison.OrdinalIgnoreCase))) OuterSources.Add(src);
                }
            }
        }

        // ---------------------------------------------------------------- sources

        /// <summary>Row sources of a query range: FROM lists, JOINs and APPLYs at its top level.</summary>
        private void CollectSources(int start, int end, List<Source> into, bool statementLevel)
        {
            bool inFrom = false;
            bool expectSource = false;
            bool joined = false;
            int i = start;
            while (i < end)
            {
                var t = T[i];
                if (t.Kind == TokKind.Word)
                {
                    switch (t.Upper)
                    {
                        case "FROM":
                        case "USING":
                            inFrom = true;
                            expectSource = true;
                            joined = false;
                            i++;
                            continue;
                        case "JOIN":
                        case "APPLY":
                            if (inFrom)
                            {
                                expectSource = true;
                                joined = true;
                            }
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
                            inFrom = false;
                            expectSource = false;
                            i = Skip(i);
                            continue;
                        case "ON":
                            expectSource = false;
                            i++;
                            continue;
                    }
                }
                if (inFrom && t.Kind == TokKind.Comma)
                {
                    expectSource = true;
                    joined = false;
                    i++;
                    continue;
                }
                if (inFrom && expectSource)
                {
                    var src = ParseSource(i, end, out int next);
                    if (src != null)
                    {
                        src.Joined = joined;
                        into.Add(src);
                    }
                    expectSource = false;
                    i = Math.Max(next, i + 1);
                    continue;
                }
                i = Skip(i);
            }
        }

        /// <summary>Parses "[db.][schema.]name [as] alias", "(subquery) [as] alias", "@t [alias]", "fn(args) [as] alias".</summary>
        private Source ParseSource(int i, int end, out int next, bool allowFunction = true)
        {
            next = i + 1;
            var t = At(i);
            if (t == null || i >= end) return null;
            Source src;
            if (t.Kind == TokKind.LParen)
            {
                int close = t.Match >= 0 ? t.Match : end;
                src = new Source { Kind = StartsQuery(i) ? SourceKind.Derived : SourceKind.Unknown, StartTok = i + 1, EndTok = close, Name = "" };
                next = Math.Min(close + 1, end);
            }
            else if (t.Kind == TokKind.Variable)
            {
                src = new Source { Kind = SourceKind.Variable, Name = t.Name, StartTok = i, EndTok = i + 1 };
                next = i + 1;
                if (At(next)?.Is("AS") == true) next++;
            }
            else if (t.IsName && !(t.Reserved && t.Upper != "TABLE"))
            {
                var parts = new List<string> { t.Name };
                int k = i + 1;
                while (k + 1 < end && T[k].Kind == TokKind.Dot)
                {
                    if (T[k + 1].IsName)
                    {
                        parts.Add(T[k + 1].Name);
                        k += 2;
                    }
                    else if (T[k + 1].Kind == TokKind.Dot)
                    {
                        parts.Add("");
                        k += 1;
                    }
                    else break;
                }
                src = new Source { Kind = SourceKind.Object, StartTok = i, EndTok = k };
                src.Name = parts[parts.Count - 1];
                if (parts.Count >= 2) src.Schema = parts[parts.Count - 2];
                if (parts.Count >= 3) src.Database = parts[parts.Count - 3];
                if (src.Name.StartsWith("#", StringComparison.Ordinal)) src.Kind = SourceKind.Temp;
                if (allowFunction && At(k)?.Kind == TokKind.LParen)
                {
                    src.Kind = SourceKind.Function;
                    k = T[k].Match >= 0 ? T[k].Match + 1 : end;
                }
                next = k;
            }
            else
            {
                return null;
            }

            // Alias: AS name, or a bare name that is not a keyword.
            var a = At(next);
            if (a != null && next < end && a.Is("AS"))
            {
                var n = At(next + 1);
                if (n != null && n.IsName)
                {
                    src.Alias = n.Name;
                    next += 2;
                }
                else next += 1;
            }
            else if (a != null && next < end && a.IsName && !a.Reserved && !a.IsAny(NotAlias))
            {
                src.Alias = a.Name;
                next += 1;
            }
            // Derived table column list: (subquery) as d (a, b)
            if (src.Kind == SourceKind.Derived && At(next)?.Kind == TokKind.LParen && next < end)
            {
                int close = T[next].Match >= 0 ? T[next].Match : end;
                var names = new List<string>();
                for (int k = next + 1; k < close; k++)
                    if (T[k].IsName) names.Add(T[k].Name);
                src.Columns = names.Select(n => new ColumnInfo { Name = n }).ToList();
                next = close + 1;
            }
            // Table hints: with (nolock)
            if (At(next)?.Is("WITH") == true && At(next + 1)?.Kind == TokKind.LParen)
                next = T[next + 1].Match >= 0 ? T[next + 1].Match + 1 : end;
            src.EndTok = Math.Max(src.EndTok, Math.Min(next, end));
            return src;
        }

        /// <summary>UPDATE / DELETE / INSERT / MERGE targets, unless they name a FROM alias.</summary>
        private void AddDmlTargets()
        {
            int i = MainStart;
            if (i >= StatementEnd) return;
            var head = T[i];
            if (!head.IsName) return;
            int at;
            switch (head.Upper)
            {
                case "UPDATE":
                    at = i + 1;
                    if (At(at)?.Is("TOP") == true) at = At(at + 1)?.Kind == TokKind.LParen ? Skip(at + 1) : at + 2;
                    break;
                case "DELETE":
                    at = i + 1;
                    if (At(at)?.Is("TOP") == true) at = At(at + 1)?.Kind == TokKind.LParen ? Skip(at + 1) : at + 2;
                    if (At(at)?.Is("FROM") == true) at++;
                    break;
                case "INSERT":
                case "MERGE":
                    at = i + 1;
                    if (At(at)?.Is("TOP") == true) at = At(at + 1)?.Kind == TokKind.LParen ? Skip(at + 1) : at + 2;
                    if (At(at)?.Is("INTO") == true) at++;
                    break;
                default:
                    return;
            }
            if (at >= StatementEnd) return;
            var src = ParseSource(at, StatementEnd, out _, allowFunction: head.Upper != "INSERT");
            if (src == null || src.Kind == SourceKind.Derived) return;
            if (head.Upper == "INSERT") src.Alias = null;
            var existing = Sources.FirstOrDefault(s => string.Equals(s.RefName, src.Name, StringComparison.OrdinalIgnoreCase) && src.Schema == null);
            if (existing != null)
            {
                Target = existing;
                return;
            }
            Target = src;
            if (head.Upper == "MERGE" || head.Upper == "UPDATE" || head.Upper == "DELETE")
            {
                if (!Sources.Any(s => s.StartTok == src.StartTok)) Sources.Insert(0, src);
            }
            else
            {
                ResolveColumns(new List<Source> { src });
            }
        }

        // ---------------------------------------------------------------- columns

        private void ResolveColumns(List<Source> sources)
        {
            foreach (var s in sources)
            {
                if (s.Columns.Count > 0 && s.Kind == SourceKind.Derived) continue;
                if (s.Columns.Count > 0 && s.Object != null) continue;
                s.Columns = ColumnsOf(s) ?? new List<ColumnInfo>();
            }
        }

        private List<ColumnInfo> ColumnsOf(Source s)
        {
            if (_depthGuard > 8) return null;
            _depthGuard++;
            try
            {
                switch (s.Kind)
                {
                    case SourceKind.Derived:
                        return SelectListColumns(s.StartTok, s.EndTok);
                    case SourceKind.Variable:
                        return Variables.FirstOrDefault(v => string.Equals(v.Name, s.Name, StringComparison.OrdinalIgnoreCase))?.Columns;
                    case SourceKind.Temp:
                        return TempTables.TryGetValue(s.Name, out var tc) ? tc : null;
                    case SourceKind.Object:
                    case SourceKind.Function:
                        if (s.Schema == null && s.Database == null)
                        {
                            var cte = Ctes.FirstOrDefault(c => string.Equals(c.Name, s.Name, StringComparison.OrdinalIgnoreCase));
                            if (cte != null)
                            {
                                s.Kind = SourceKind.Cte;
                                return CteColumns(cte);
                            }
                        }
                        s.Object = ResolveObject(s.Database, s.Schema, s.Name);
                        return s.Object?.Columns.Select(ToInfo).ToList();
                    default:
                        return null;
                }
            }
            finally
            {
                _depthGuard--;
            }
        }

        public static ColumnInfo ToInfo(DbColumn c) => new ColumnInfo
        {
            Name = c.Name,
            DataType = c.DataType,
            IsIdentity = c.IsIdentity,
            IsComputed = c.IsComputed,
            IsPrimaryKey = c.IsPrimaryKey,
            Nullable = c.Nullable,
        };

        public DbObject ResolveObject(string database, string schema, string name)
        {
            var db = string.IsNullOrEmpty(database) ? Db : (string.Equals(database, Db?.Name, StringComparison.OrdinalIgnoreCase) ? Db : _md?.GetDatabase(database));
            var o = db?.Find(string.IsNullOrEmpty(schema) ? null : schema, name);
            if (o?.Kind == DbObjectKind.Synonym && !string.IsNullOrEmpty(o.BaseObjectName))
            {
                var parts = SplitName(o.BaseObjectName);
                var target = parts.Count >= 3 && !string.Equals(parts[parts.Count - 3], db?.Name, StringComparison.OrdinalIgnoreCase)
                    ? _md?.GetDatabase(parts[parts.Count - 3])
                    : db;
                var resolved = target?.Find(parts.Count >= 2 ? parts[parts.Count - 2] : null, parts[parts.Count - 1]);
                if (resolved != null) return resolved;
            }
            return o;
        }

        /// <summary>"[db].[dbo].[t]" -> db, dbo, t.</summary>
        public static List<string> SplitName(string name)
        {
            var parts = new List<string>();
            var sb = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (quoted)
                {
                    if (c == ']' && i + 1 < name.Length && name[i + 1] == ']') { sb.Append(']'); i++; }
                    else if (c == ']') quoted = false;
                    else sb.Append(c);
                }
                else if (c == '[') quoted = true;
                else if (c == '.') { parts.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            parts.Add(sb.ToString());
            return parts;
        }

        private List<ColumnInfo> CteColumns(CteInfo cte)
        {
            var cols = SelectListColumns(cte.BodyStart, cte.BodyEnd) ?? new List<ColumnInfo>();
            if (cte.ExplicitColumns.Count == 0) return cols;
            return cte.ExplicitColumns.Select((n, i) => new ColumnInfo { Name = n, DataType = i < cols.Count ? cols[i].DataType : null }).ToList();
        }

        /// <summary>Output column names of a query range (first query specification of it).</summary>
        private List<ColumnInfo> SelectListColumns(int start, int end)
        {
            int sel = -1;
            for (int i = start; i < end; i = Skip(i))
            {
                if (T[i].Is("SELECT"))
                {
                    sel = i;
                    break;
                }
            }
            if (sel < 0) return null;

            // The spec's own sources, for * and alias.*
            int specEnd = end;
            for (int i = sel; i < end; i = Skip(i))
            {
                if (T[i].IsAny(SetOperators))
                {
                    specEnd = i;
                    break;
                }
            }
            var inner = new List<Source>();
            CollectSources(sel, specEnd, inner, statementLevel: false);
            ResolveColumns(inner);

            int i0 = sel + 1;
            if (At(i0)?.Is("DISTINCT") == true || At(i0)?.Is("ALL") == true) i0++;
            if (At(i0)?.Is("TOP") == true)
            {
                i0 = At(i0 + 1)?.Kind == TokKind.LParen ? Skip(i0 + 1) : i0 + 2;
                if (At(i0)?.Is("PERCENT") == true) i0++;
                if (At(i0)?.Is("WITH") == true && At(i0 + 1)?.Is("TIES") == true) i0 += 2;
            }
            int listEnd = specEnd;
            for (int i = i0; i < specEnd; i = Skip(i))
            {
                if (T[i].Is("FROM") || T[i].Is("INTO") || T[i].Is("WHERE") || T[i].Is("GROUP") || T[i].Is("ORDER") || T[i].Is("HAVING") || T[i].Is("OPTION"))
                {
                    listEnd = i;
                    break;
                }
            }

            var result = new List<ColumnInfo>();
            int el = i0;
            for (int i = i0; i <= listEnd; i = i < listEnd ? Skip(i) : i + 1)
            {
                if (i < listEnd && T[i].Kind != TokKind.Comma) continue;
                AddElementColumns(el, i, inner, result);
                el = i + 1;
            }
            return result;
        }

        private void AddElementColumns(int a, int b, List<Source> sources, List<ColumnInfo> into)
        {
            if (b <= a) return;
            var first = T[a];
            var last = T[b - 1];
            if (last.Kind == TokKind.Star)
            {
                if (b - a >= 3 && T[b - 2].Kind == TokKind.Dot && T[b - 3].IsName)
                {
                    var src = sources.FirstOrDefault(s => string.Equals(s.RefName, T[b - 3].Name, StringComparison.OrdinalIgnoreCase));
                    if (src != null) into.AddRange(src.Columns);
                }
                else
                {
                    foreach (var s in sources) into.AddRange(s.Columns);
                }
                return;
            }
            if (b - a >= 3 && first.IsName && T[a + 1].Kind == TokKind.Equals && first.Kind != TokKind.Variable)
            {
                into.Add(new ColumnInfo { Name = first.Name });
                return;
            }
            if (first.Kind == TokKind.Variable && b - a >= 2 && T[a + 1].Kind == TokKind.Equals) return;
            if (last.IsName)
            {
                var prev = b - 2 >= a ? T[b - 2] : null;
                if (prev == null || prev.Is("AS") || prev.Kind == TokKind.Dot || prev.Kind == TokKind.RParen || prev.IsName || prev.Kind == TokKind.Number || prev.Kind == TokKind.String)
                {
                    var type = (prev == null || prev.Kind == TokKind.Dot) ? FindColumnType(sources, b - 2 >= a + 1 && prev?.Kind == TokKind.Dot ? T[b - 3].Name : null, last.Name) : null;
                    into.Add(new ColumnInfo { Name = last.Name, DataType = type });
                }
            }
            else if (last.Kind == TokKind.String && b - 2 >= a && T[b - 2].Is("AS"))
            {
                into.Add(new ColumnInfo { Name = last.Text.Trim('\'') });
            }
        }

        private static string FindColumnType(List<Source> sources, string qualifier, string column)
        {
            foreach (var s in sources)
            {
                if (qualifier != null && !string.Equals(s.RefName, qualifier, StringComparison.OrdinalIgnoreCase)) continue;
                var c = s.Columns.FirstOrDefault(x => string.Equals(x.Name, column, StringComparison.OrdinalIgnoreCase));
                if (c != null) return c.DataType;
            }
            return null;
        }

        // ---------------------------------------------------------------- variables and temp tables

        private void CollectVariables()
        {
            // Routine parameters: CREATE/ALTER PROC|FUNCTION name @a int, ... AS
            for (int i = 0; i < T.Count && T[i].Start < Caret; i++)
            {
                var t = T[i];
                if (!(t.Is("CREATE") || t.Is("ALTER"))) continue;
                int k = i + 1;
                if (At(k)?.Is("OR") == true) k += 2;
                var kind = At(k)?.Upper;
                if (kind != "PROC" && kind != "PROCEDURE" && kind != "FUNCTION") continue;
                k++;
                while (k < T.Count && (T[k].IsName || T[k].Kind == TokKind.Dot)) k++;
                int limit = k;
                if (At(k)?.Kind == TokKind.LParen) limit = T[k].Match >= 0 ? T[k].Match : T.Count;
                else
                {
                    while (limit < T.Count && !T[limit].Is("AS")) limit++;
                }
                for (int p = k; p < limit && p < T.Count; p++)
                {
                    if (T[p].Kind == TokKind.Variable && (p == k || T[p - 1].Kind == TokKind.Comma || T[p - 1].Kind == TokKind.LParen))
                        Variables.Add(new VariableInfo { Name = T[p].Name, DataType = TypeText(p + 1) });
                }
            }

            // DECLARE @a int, @t table (...), @tt dbo.TableType
            for (int i = 0; i < T.Count && T[i].Start < Caret; i++)
            {
                if (!T[i].Is("DECLARE")) continue;
                int k = i + 1;
                while (k < T.Count && T[k].Kind == TokKind.Variable)
                {
                    var v = new VariableInfo { Name = T[k].Name };
                    int p = k + 1;
                    if (At(p)?.Is("AS") == true) p++;
                    if (At(p)?.Is("TABLE") == true && At(p + 1)?.Kind == TokKind.LParen)
                    {
                        v.DataType = "table";
                        v.Columns = ColumnDefinitions(p + 1);
                        p = T[p + 1].Match >= 0 ? T[p + 1].Match + 1 : T.Count;
                    }
                    else if (At(p)?.Is("CURSOR") == true)
                    {
                        v.DataType = "cursor";
                        p++;
                    }
                    else
                    {
                        v.DataType = TypeText(p);
                        var typeObj = TableTypeAt(p);
                        if (typeObj != null) v.Columns = typeObj.Columns.Select(ToInfo).ToList();
                    }
                    Variables.Add(v);
                    // Skip to the next ',' at this level (past "= value").
                    while (p < T.Count && T[p].Kind != TokKind.Comma && !(T[p].Kind == TokKind.Word && StatementStarts.Contains(T[p].Upper)) && T[p].Kind != TokKind.Semicolon)
                        p = Skip(p);
                    if (At(p)?.Kind == TokKind.Comma && At(p + 1)?.Kind == TokKind.Variable) k = p + 1;
                    else break;
                }
            }
        }

        private DbObject TableTypeAt(int p)
        {
            var t = At(p);
            if (t == null || !t.IsName) return null;
            string schema = null, name = t.Name;
            if (At(p + 1)?.Kind == TokKind.Dot && At(p + 2)?.IsName == true)
            {
                schema = name;
                name = T[p + 2].Name;
            }
            var o = Db?.Find(schema, name);
            return o?.Kind == DbObjectKind.TableType ? o : null;
        }

        private string TypeText(int p)
        {
            var t = At(p);
            if (t == null || !(t.IsName)) return null;
            string s = t.Text;
            if (At(p + 1)?.Kind == TokKind.Dot && At(p + 2)?.IsName == true) s += "." + T[p + 2].Text;
            else if (At(p + 1)?.Kind == TokKind.LParen && T[p + 1].Match > 0)
                s += Text.Substring(T[p + 1].Start, T[T[p + 1].Match].End - T[p + 1].Start).Replace(" ", "");
            return s;
        }

        /// <summary>Column definitions inside "( name type, ..., constraint ... )".</summary>
        private List<ColumnInfo> ColumnDefinitions(int open) => ColumnDefinitions(T, open, Text);

        private static List<ColumnInfo> ColumnDefinitions(List<Tok> toks, int open, string text)
        {
            var cols = new List<ColumnInfo>();
            if (open >= toks.Count || toks[open].Kind != TokKind.LParen) return cols;
            int close = toks[open].Match >= 0 ? toks[open].Match : toks.Count;
            bool atStart = true;
            for (int i = open + 1; i < close; i++)
            {
                var t = toks[i];
                if (t.Kind == TokKind.LParen)
                {
                    i = t.Match >= 0 ? t.Match : close;
                    continue;
                }
                if (t.Kind == TokKind.Comma)
                {
                    atStart = true;
                    continue;
                }
                if (!atStart) continue;
                atStart = false;
                if (!t.IsName) continue;
                if (t.Kind == TokKind.Word && (t.Upper == "CONSTRAINT" || t.Upper == "PRIMARY" || t.Upper == "UNIQUE" || t.Upper == "INDEX" || t.Upper == "CHECK" || t.Upper == "FOREIGN" || t.Upper == "PERIOD")) continue;
                string type = null;
                if (i + 1 < close && toks[i + 1].IsName)
                {
                    type = toks[i + 1].Text;
                    if (i + 2 < close && toks[i + 2].Kind == TokKind.LParen && toks[i + 2].Match > 0)
                        type += text.Substring(toks[i + 2].Start, toks[toks[i + 2].Match].End - toks[i + 2].Start).Replace(" ", "");
                }
                cols.Add(new ColumnInfo { Name = t.Name, DataType = type });
            }
            return cols;
        }

        private void CollectTempTables(List<Tok> toks, int beforeOffset)
        {
            for (int i = 0; i + 2 < toks.Count && toks[i].Start < beforeOffset; i++)
            {
                // CREATE TABLE #t ( ... )
                if (toks[i].Is("CREATE") && toks[i + 1].Is("TABLE") && toks[i + 2].IsName && toks[i + 2].Name.StartsWith("#", StringComparison.Ordinal))
                {
                    int open = i + 3;
                    if (open < toks.Count && toks[open].Kind == TokKind.LParen)
                        TempTables[toks[i + 2].Name] = ColumnDefinitions(toks, open, Text);
                }
            }
            if (!ReferenceEquals(toks, T)) return;
            // SELECT ... INTO #t FROM ...: columns of that select list.
            for (int i = 0; i + 1 < T.Count && T[i].Start < beforeOffset; i++)
            {
                if (!T[i].Is("INTO") || !T[i + 1].IsName || !T[i + 1].Name.StartsWith("#", StringComparison.Ordinal)) continue;
                if (TempTables.ContainsKey(T[i + 1].Name)) continue;
                int sel = -1;
                for (int k = i - 1; k >= 0; k--)
                {
                    if (T[k].Kind == TokKind.RParen && T[k].Match >= 0) { k = T[k].Match; continue; }
                    if (T[k].Is("SELECT")) { sel = k; break; }
                    if (T[k].Kind == TokKind.Semicolon) break;
                }
                if (sel < 0) continue;
                int end = i + 2;
                while (end < T.Count && !(T[end].Kind == TokKind.Semicolon) && !(T[end].Kind == TokKind.Word && StatementStarts.Contains(T[end].Upper) && !T[end].Is("SELECT"))) end = Skip(end);
                var cols = SelectListColumnsForInto(sel, end);
                if (cols != null) TempTables[T[i + 1].Name] = cols;
            }
        }

        private List<ColumnInfo> SelectListColumnsForInto(int sel, int end)
        {
            try
            {
                return SelectListColumns(sel, end);
            }
            catch
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- clause at the caret

        private void DetermineClause()
        {
            if (Pos <= StatementStart || StatementStart >= StatementEnd && Pos >= StatementStart)
            {
                Clause = WordIndex >= 0 && Before >= 0 && Before >= StatementStart ? Clause.None : Clause.StatementStart;
                if (StatementStart == Pos) Clause = Clause.StatementStart;
                return;
            }

            // Inside a non-query paren group (function arguments, IN lists, column lists)?
            int innerOpen = -1;
            for (int i = ScopeStart; i < Pos && i < T.Count; i++)
                if (T[i].Kind == TokKind.LParen && Contains(i) && !StartsQuery(i)) innerOpen = i;

            var head = At(StatementStart);
            string h = head?.Upper ?? "";

            if (h == "USE")
            {
                Clause = Pos == StatementStart + 1 ? Clause.Database : Clause.None;
                return;
            }
            if (h == "EXEC" || h == "EXECUTE" || (h == "INSERT" && ExecAfterInsert()))
            {
                ExecClause();
                return;
            }
            if ((h == "ALTER" || h == "DROP" || h == "CREATE" || h == "TRUNCATE") && RoutineTarget(h)) return;
            if (h == "DECLARE" || h == "CREATE")
            {
                Clause = Clause.None;
                return;
            }

            if (innerOpen >= 0)
            {
                // INSERT INTO t ( | )
                if (Target != null && h == "INSERT" && innerOpen == Target.EndTok && innerOpen < Pos)
                {
                    Clause = Clause.InsertColumns;
                    return;
                }
                Clause = Clause.Expression;
                SetAfterOperand();
                return;
            }

            // Walk the top level of the query spec (or the statement for DML) up to the caret.
            int from = h == "WITH" ? MainStart : StatementStart;
            if (SpecStart > from && SpecStart <= Pos) from = SpecStart;
            var clause = Clause.None;
            bool sourceDone = false;
            bool expectSource = false;
            bool afterOn = false;
            bool setAssigned = false;
            Source lastSource = null;
            int walkEnd = HasQualifier && QualifierStart >= 0 ? QualifierStart : Pos;
            for (int i = from; i < walkEnd && i < T.Count; i = Skip(i))
            {
                var t = T[i];
                if (t.Kind == TokKind.Word)
                {
                    switch (t.Upper)
                    {
                        case "SELECT":
                            clause = Clause.SelectList;
                            continue;
                        case "FROM":
                            clause = Clause.TableName;
                            Filter = ObjectFilter.Rowsets;
                            AliasOnCommit = !NamesTheDeleteTarget(i);
                            expectSource = true;
                            sourceDone = false;
                            continue;
                        case "USING":
                            clause = Clause.TableName;
                            Filter = ObjectFilter.Rowsets;
                            AliasOnCommit = true;
                            expectSource = true;
                            sourceDone = false;
                            continue;
                        case "JOIN":
                        case "APPLY":
                            clause = Clause.TableName;
                            Filter = t.Upper == "APPLY" ? ObjectFilter.TableFunctions : ObjectFilter.Rowsets;
                            AliasOnCommit = true;
                            expectSource = true;
                            sourceDone = false;
                            JoinTarget = null;
                            continue;
                        case "INNER":
                        case "LEFT":
                        case "RIGHT":
                        case "FULL":
                        case "OUTER":
                        case "CROSS":
                            continue;
                        case "ON":
                            clause = Clause.JoinCondition;
                            afterOn = true;
                            JoinTarget = lastSource;
                            continue;
                        case "WHERE":
                        case "HAVING":
                        case "WHEN":
                        case "THEN":
                            clause = Clause.Expression;
                            continue;
                        case "BY":
                            clause = Clause.Expression;
                            continue;
                        case "UPDATE":
                            if (h == "MERGE") { clause = Clause.None; continue; }
                            clause = Clause.TableName;
                            Filter = ObjectFilter.Updatable;
                            AliasOnCommit = false;
                            expectSource = true;
                            sourceDone = false;
                            continue;
                        case "DELETE":
                            clause = Clause.TableName;
                            Filter = ObjectFilter.Updatable;
                            AliasOnCommit = false;
                            expectSource = true;
                            sourceDone = false;
                            continue;
                        case "INSERT":
                            clause = h == "MERGE" ? Clause.None : Clause.TableName;
                            Filter = ObjectFilter.Updatable;
                            AliasOnCommit = false;
                            expectSource = h != "MERGE";
                            sourceDone = false;
                            continue;
                        case "INTO":
                            if (h == "INSERT" || h == "MERGE")
                            {
                                clause = Clause.TableName;
                                Filter = ObjectFilter.Updatable;
                                AliasOnCommit = h == "MERGE";
                                expectSource = true;
                                sourceDone = false;
                            }
                            else clause = Clause.NewName;
                            continue;
                        case "MERGE":
                            clause = Clause.TableName;
                            Filter = ObjectFilter.Updatable;
                            AliasOnCommit = true;
                            expectSource = true;
                            sourceDone = false;
                            continue;
                        case "SET":
                            clause = (h == "UPDATE" || h == "MERGE" || h == "WITH") ? Clause.SetColumn : Clause.Expression;
                            setAssigned = false;
                            continue;
                        case "VALUES":
                        case "OUTPUT":
                        case "RETURN":
                        case "IF":
                        case "WHILE":
                        case "PRINT":
                        case "CASE":
                        case "ELSE":
                            clause = Clause.Expression;
                            continue;
                        case "AS":
                            if (clause == Clause.SelectList && i == Before) clause = Clause.NewName;
                            continue;
                        case "OPTION":
                        case "FOR":
                            clause = Clause.None;
                            continue;
                    }
                }

                if (clause == Clause.TableName || clause == Clause.AfterSource)
                {
                    if (t.Kind == TokKind.Comma && (Filter & ObjectFilter.Rowsets) != 0 && AliasOnCommit)
                    {
                        clause = Clause.TableName;
                        expectSource = true;
                        sourceDone = false;
                        continue;
                    }
                    if (expectSource && (t.IsName || t.Kind == TokKind.Variable || t.Kind == TokKind.LParen))
                    {
                        lastSource = Sources.FirstOrDefault(s => s.StartTok == i || (t.Kind == TokKind.LParen && s.StartTok == i + 1)) ?? lastSource;
                        var parsed = ParseSource(i, walkEnd, out int next);
                        expectSource = false;
                        if (next <= walkEnd && (next < walkEnd || (WordIndex < 0 && !HasQualifier)))
                        {
                            sourceDone = true;
                            clause = Clause.AfterSource;
                            if (next > i + 1) i = next - 1;
                        }
                        else if (WordIndex >= 0 && parsed != null && parsed.Alias != null && T[WordIndex].Name == parsed.Alias)
                        {
                            sourceDone = true;
                            clause = Clause.AfterSource;
                        }
                        continue;
                    }
                }
                if (clause == Clause.SetColumn && t.Kind == TokKind.Equals) setAssigned = true;
                if (clause == Clause.SetColumn && t.Kind == TokKind.Comma) setAssigned = false;
                if (clause == Clause.JoinCondition) afterOn = false;
            }

            if (clause == Clause.TableName && WordIndex >= 0 && !expectSource && sourceDone) clause = Clause.AfterSource;
            if (clause == Clause.SetColumn && setAssigned) clause = Clause.Expression;
            if (clause == Clause.SelectList) clause = Clause.Expression;
            if (clause == Clause.TableName && HasQualifier && WordIndex < 0 && !expectSource && !sourceDone) { }
            Clause = clause;
            if (Clause == Clause.JoinCondition)
            {
                RightAfterOn = afterOn && !HasQualifier;
                if (JoinTarget == null) JoinTarget = Sources.LastOrDefault(s => s.StartTok < Pos);
            }
            if (Clause == Clause.TableName && (Filter & ObjectFilter.Rowsets) != 0 && AliasOnCommit && Sources.Count > 0)
            {
                // JOIN: remember which sources come before, for FK suggestions.
                var prevTok = At(Before);
                if (prevTok != null && (prevTok.Is("JOIN") || prevTok.Is("APPLY"))) JoinTarget = null;
            }
            if (Clause == Clause.Expression || Clause == Clause.JoinCondition) SetAfterOperand();
        }

        private void SetAfterOperand()
        {
            if (HasQualifier) return;
            var b = At(Before);
            if (b == null) return;
            AfterOperand = b.Kind == TokKind.Number || b.Kind == TokKind.String || b.Kind == TokKind.RParen
                || b.Kind == TokKind.Quoted || b.Kind == TokKind.Variable
                || (b.Kind == TokKind.Word && !b.Reserved && !Formatting.Keywords.IsNonReserved(b.Name))
                || (b.Kind == TokKind.Star && At(Before - 1)?.Kind != TokKind.Dot && At(Before - 1)?.IsName == false);
            if (b.Kind == TokKind.Word && !b.Reserved && WordIndex < 0 && Prefix.Length == 0 && b.End == Caret) AfterOperand = false;
        }

        private bool ExecAfterInsert()
        {
            for (int i = StatementStart; i < Pos && i < T.Count; i = Skip(i))
                if (T[i].Is("EXEC") || T[i].Is("EXECUTE")) return true;
            return false;
        }

        private void ExecClause()
        {
            int e = StatementStart;
            while (e < Pos && !(T[e].Is("EXEC") || T[e].Is("EXECUTE"))) e++;
            int k = e + 1;
            // exec @rc = proc
            if (At(k)?.Kind == TokKind.Variable && At(k + 1)?.Kind == TokKind.Equals) k += 2;
            if (Pos <= k || (Pos > k && Before < k))
            {
                Clause = Clause.ExecTarget;
                Filter = ObjectFilter.Procedures;
                return;
            }
            // Name parts end where the dots end.
            var parts = new List<string>();
            int p = k;
            while (p < Pos && At(p)?.IsName == true)
            {
                parts.Add(T[p].Name);
                if (At(p + 1)?.Kind == TokKind.Dot) p += 2;
                else { p++; break; }
            }
            if (p >= Pos && WordIndex >= 0 && WordIndex >= k)
            {
                Clause = Clause.ExecTarget;
                Filter = ObjectFilter.Procedures;
                return;
            }
            if (parts.Count == 0)
            {
                Clause = Clause.None;
                return;
            }
            ExecName = parts[parts.Count - 1];
            ExecSchema = parts.Count >= 2 ? parts[parts.Count - 2] : null;
            Clause = Clause.ExecParameters;
            // After "@p =" a value is expected, not a parameter name.
            var b = At(Before);
            if (b != null && b.Kind == TokKind.Equals) Clause = Clause.Expression;
        }

        /// <summary>ALTER/DROP PROCEDURE|FUNCTION|VIEW|TRIGGER|TABLE name, TRUNCATE TABLE name.</summary>
        private bool RoutineTarget(string h)
        {
            int k = StatementStart + 1;
            if (At(k)?.Is("OR") == true) k += 2;
            var kindTok = At(k);
            if (kindTok == null || !kindTok.IsAny(ModuleKinds)) return false;
            if (h == "CREATE")
            {
                Clause = Pos > k ? Clause.NewName : Clause.None;
                return Pos > k && Pos <= k + 3;
            }
            int nameStart = k + 1;
            if (Pos < nameStart) return false;
            // The name is at most db.schema.name right after the kind word.
            int p = nameStart;
            int lastNamePos = nameStart;
            while (p < T.Count && p <= Pos)
            {
                if (T[p].IsName) { lastNamePos = p; p++; }
                else if (T[p].Kind == TokKind.Dot) p++;
                else break;
            }
            if (Pos > lastNamePos + 1 || (Pos == lastNamePos + 1 && WordIndex < 0 && !HasQualifier && At(Before)?.Kind != TokKind.Dot && Before >= nameStart)) return false;
            Clause = Clause.AlterTarget;
            switch (kindTok.Upper)
            {
                case "PROC":
                case "PROCEDURE":
                    Filter = ObjectFilter.Procedures;
                    break;
                case "FUNCTION":
                    Filter = ObjectFilter.ScalarFunctions | ObjectFilter.TableFunctions;
                    break;
                case "VIEW":
                    Filter = ObjectFilter.Views;
                    break;
                case "TABLE":
                    Filter = ObjectFilter.Tables;
                    break;
                case "TYPE":
                    Filter = ObjectFilter.TableTypes;
                    break;
                case "SYNONYM":
                    Filter = ObjectFilter.Synonyms;
                    break;
                case "TRIGGER":
                    Filter = ObjectFilter.Triggers;
                    break;
                default:
                    Filter = ObjectFilter.None;
                    break;
            }
            return true;
        }

        /// <summary>Is the token at index the start of a new statement (used by tab expansions)?</summary>
        public bool IsStatementStartWord(int index) => At(index)?.Kind == TokKind.Word && StatementStarts.Contains(T[index].Upper);
    }
}
