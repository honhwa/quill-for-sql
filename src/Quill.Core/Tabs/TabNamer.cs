using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;

namespace Quill.Core.Tabs
{
    /// <summary>What a label says the window does, for its tag's color.</summary>
    public enum TabBadge { None, Defines, Runs, Changes, Removes, Reads }

    /// <summary>What <see cref="TabNamer.Describe"/> makes of a window's SQL.</summary>
    public sealed class TabSummary
    {
        public static readonly TabSummary Empty = new TabSummary(null, new string[0]);

        public TabSummary(string name, IReadOnlyList<string> tags)
        {
            Name = name;
            Tags = tags;
        }

        /// <summary>The name for the tab ("DELETE Orders, Customers"); null when nothing names it.</summary>
        public string Name { get; }
        /// <summary>What the script does, most telling first: ALTER SP, DROP TABLE, DELETE, UPDATE, EXEC, SELECT ... (each once).</summary>
        public IReadOnlyList<string> Tags { get; }
    }

    /// <summary>
    /// A short name for a query window from what it holds, for tabs that have no name of their own (SSMS's
    /// SQLQuery1.sql, SQLQuery2.sql ...), and tags for what it does. Every statement counts, most telling first:
    /// a procedure, view, function or trigger it creates or alters, then DROP / DELETE / TRUNCATE, UPDATE /
    /// INSERT / MERGE, CREATE TABLE and the like, EXEC, and last SELECT.
    /// - The name is the first one's label and the objects the script touches, as many as fit: "SP GetOrders,
    ///   Orders", "DELETE Orders, Customers +2", "Orders, Customers" for SELECTs alone. #temp tables and table
    ///   variables count only when nothing else does. A module's body is its own, so it adds nothing.
    /// - A comment the text starts with that reads as a title ("-- month-end totals") names it instead, except
    ///   for a module. In a header block, fields like "Created By:" and "Updated On:", commented-out code ("--
    ///   EXEC dbo.p ...") and rulers are passed over; a "Description:" or "Purpose:" line gives its text.
    /// Labels are capitals whatever the keyword case: Quill's tab list shows them as colored tags
    /// (<see cref="SplitBadge"/>, <see cref="KindOf"/>), a tab as text. Works from the lexer alone, so half-typed
    /// SQL still gets a name. Null when nothing names it (empty, SELECT 1, only declarations).
    /// </summary>
    public static class TabNamer
    {
        public const int DefaultMaxLength = 40;
        /// <summary>Goes up when names or tags come out differently, so kept windows are described again.</summary>
        public const int Version = 3;
        private const int MaxScan = 100000;

        /// <summary>The labels a name may start with (SELECT never does), by what the window does.</summary>
        private static readonly Dictionary<string, TabBadge> Badges = new Dictionary<string, TabBadge>(StringComparer.Ordinal)
        {
            ["SP"] = TabBadge.Defines, ["FN"] = TabBadge.Defines, ["VIEW"] = TabBadge.Defines, ["TRG"] = TabBadge.Defines,
            ["TABLE"] = TabBadge.Defines, ["INDEX"] = TabBadge.Defines, ["TYPE"] = TabBadge.Defines, ["SCHEMA"] = TabBadge.Defines,
            ["EXEC"] = TabBadge.Runs,
            ["UPDATE"] = TabBadge.Changes, ["INSERT"] = TabBadge.Changes, ["MERGE"] = TabBadge.Changes,
            ["DELETE"] = TabBadge.Removes, ["TRUNCATE"] = TabBadge.Removes, ["DROP"] = TabBadge.Removes,
        };

        /// <summary>A tag's kind, for its color: SELECT reads, ALTER SP and CREATE TABLE define, DROP TABLE and DELETE remove ...</summary>
        public static TabBadge KindOf(string label)
        {
            if (label == null) return TabBadge.None;
            if (label == "SELECT") return TabBadge.Reads;
            if (label.StartsWith("DROP", StringComparison.Ordinal)) return TabBadge.Removes;
            if (label.StartsWith("CREATE", StringComparison.Ordinal) || label.StartsWith("ALTER", StringComparison.Ordinal)) return TabBadge.Defines;
            return Badges.TryGetValue(label, out var kind) ? kind : TabBadge.None;
        }

        /// <summary>
        /// "SP GetOrders" -> badge "SP" (<paramref name="kind"/> Defines) and "GetOrders". False, the name whole in
        /// <paramref name="rest"/>, when it starts with no label (a SELECT's tables, a comment, a name typed in).
        /// </summary>
        public static bool SplitBadge(string name, out string badge, out string rest, out TabBadge kind)
        {
            badge = null;
            rest = name ?? "";
            kind = TabBadge.None;
            if (string.IsNullOrEmpty(name)) return false;
            int space = name.IndexOf(' ');
            if (space <= 0 || space == name.Length - 1) return false;
            string first = name.Substring(0, space);
            if (!Badges.TryGetValue(first, out kind)) return false;
            badge = first;
            rest = name.Substring(space + 1).TrimStart();
            return true;
        }

        public static string Suggest(string sql, int maxLength = DefaultMaxLength, int sqlVersion = 170) =>
            Describe(sql, maxLength, sqlVersion).Name;

        /// <summary>The window's name and tags. Never null (<see cref="TabSummary.Empty"/>).</summary>
        public static TabSummary Describe(string sql, int maxLength = DefaultMaxLength, int sqlVersion = 170)
        {
            if (string.IsNullOrWhiteSpace(sql)) return TabSummary.Empty;
            if (sql.Length > MaxScan) sql = sql.Substring(0, MaxScan);
            IList<TSqlParserToken> tokens;
            try
            {
                tokens = SqlScript.Lex(sql, sqlVersion);
            }
            catch (Exception)
            {
                return TabSummary.Empty;
            }
            if (tokens == null) return TabSummary.Empty;
            int max = Math.Max(8, maxLength);
            var entries = Entries(tokens.Where(IsCode).Select(t => new Tok(t)).ToList());
            var real = entries.Where(e => !e.Scratch).ToList();
            // Only #temp tables and table variables: the first statement still names it, as it is all there is.
            bool scratch = real.Count == 0;
            var ordered = (scratch ? entries.Take(1) : real).OrderBy(Rank).ThenBy(e => e.Order).ToList();
            var tags = ordered.Select(e => e.Tag).Distinct().ToList();
            string fromCode = Compose(ordered, scratch, max);
            string name = ordered.Any(e => e.Module) ? fromCode : LeadingComment(tokens) ?? fromCode;
            return new TabSummary(name == null ? null : Clip(name, max), tags);
        }

        // ---------------------------------------------------------------- a leading comment

        private static string LeadingComment(IList<TSqlParserToken> tokens)
        {
            foreach (var t in tokens)
            {
                if (t.TokenType == TSqlTokenType.WhiteSpace) continue;
                if (t.TokenType == TSqlTokenType.SingleLineComment)
                {
                    var text = Meaningful(t.Text.Substring(2));
                    if (text != null) return text;
                    continue; // a ruler line (-----): look at the next comment
                }
                if (t.TokenType == TSqlTokenType.MultilineComment)
                {
                    string body = t.Text.Length >= 4 ? t.Text.Substring(2, t.Text.Length - 4) : "";
                    foreach (var line in body.Split('\n'))
                    {
                        var text = Meaningful(line);
                        if (text != null) return text;
                    }
                    continue;
                }
                return null;
            }
            return null;
        }

        /// <summary>
        /// The comment line as a title, or null: a ruler or blank line ("-----", "*****", "===="), a header field
        /// ("Created By : someone", "Updated On: 1 May"), or commented-out code. A Description or Purpose field
        /// gives its text.
        /// </summary>
        private static string Meaningful(string line)
        {
            var text = line.Trim().Trim('*', '-', '=', '#', '/', '~', '+', '_').Trim();
            if (!text.Any(char.IsLetterOrDigit)) return null;
            var field = HeaderField.Match(text);
            if (field.Success)
            {
                if (!Described.IsMatch(field.Groups[1].Value)) return null;
                text = text.Substring(field.Length).Trim().Trim('*', '-', '=', '#', '~', '+', '_').Trim();
                return text.Any(char.IsLetterOrDigit) ? text : null;
            }
            return LooksLikeCode(text) ? null : text;
        }

        /// <summary>"Created By :", "Author:", "Change history:": a label from a header block, then a colon.</summary>
        private static readonly System.Text.RegularExpressions.Regex HeaderField = new System.Text.RegularExpressions.Regex(
            @"^((?:created|create|creation|author|authored|written|modified|modify|updated|update|changed|change|changes|revised|revision|" +
            @"reviewed|requested|date|history|version|ticket|jira|task|issue|bug|story|copyright|object|procedure|proc|function|view|trigger|" +
            @"name|sp|parameters?|params|returns?|output|example|examples|usage|exec|execute|test|tested|notes?|comments?|" +
            @"description|desc|purpose|summary|title|details)\b[\w .()/-]{0,20}?)\s*:\s*",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Header fields whose text says what the script is for.</summary>
        private static readonly System.Text.RegularExpressions.Regex Described = new System.Text.RegularExpressions.Regex(
            @"^(description|desc|purpose|summary|title)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// Commented-out SQL: EXEC, DECLARE, USE or GO, or another statement word followed by code (a dot, a
        /// bracket, *, @, = or a parenthesis), so a title like "Update customer emails" still counts.
        /// </summary>
        private static bool LooksLikeCode(string text)
        {
            int space = text.IndexOfAny(new[] { ' ', '\t', '[', '(' });
            string first = (space < 0 ? text : text.Substring(0, space)).ToUpperInvariant();
            if (first == "EXEC" || first == "EXECUTE" || first == "DECLARE" || first == "USE" || first == "GO") return true;
            if (!StatementStarts.Contains(first) && first != "DROP" && first != "FROM" && first != "WHERE") return false;
            return text.IndexOfAny(new[] { '.', '[', '*', '@', '=', '(' }) >= 0;
        }

        // ---------------------------------------------------------------- what each statement does

        private sealed class Tok
        {
            public Tok(TSqlParserToken t)
            {
                Type = t.TokenType;
                Text = t.Text;
                Upper = t.TokenType == TSqlTokenType.QuotedIdentifier ? "" : t.Text.ToUpperInvariant();
            }

            public TSqlTokenType Type;
            public string Text;
            /// <summary>The word in upper case, for keywords ("" for a [quoted] name, which is never a keyword).</summary>
            public string Upper;
            public bool IsName => Type == TSqlTokenType.Identifier || Type == TSqlTokenType.QuotedIdentifier || Type == TSqlTokenType.Variable;
        }

        /// <summary>One statement: its label (SP, DELETE, SELECT ...) and the objects it touches, its target first.</summary>
        private sealed class Entry
        {
            public Entry(string label, params string[] objects)
            {
                Label = label;
                foreach (var o in objects) Add(o);
            }

            /// <summary>For the name: SP, TABLE, DROP, DELETE, SELECT ...</summary>
            public string Label;
            /// <summary>For the tags, with the verb where it tells something: ALTER SP, CREATE TABLE, DROP VIEW (else the label).</summary>
            public string Tag
            {
                get => _tag ?? Label;
                set => _tag = value;
            }
            private string _tag;
            /// <summary>Creates or alters a procedure, view, function or trigger.</summary>
            public bool Module;
            public readonly List<string> Objects = new List<string>();
            public int Order;
            /// <summary>Touches only #temp tables and table variables.</summary>
            public bool Scratch => Objects.Count > 0 && Objects.All(IsScratch);

            public void Add(string name)
            {
                if (!string.IsNullOrEmpty(name) && !Objects.Contains(name, StringComparer.OrdinalIgnoreCase)) Objects.Add(name);
            }
        }

        private static bool IsScratch(string name) => name.StartsWith("#", StringComparison.Ordinal) || name.StartsWith("@", StringComparison.Ordinal);

        /// <summary>Modules first, then what removes, changes, defines, runs and reads.</summary>
        private static int Rank(Entry e)
        {
            if (e.Module) return 0;
            switch (KindOf(e.Label))
            {
                case TabBadge.Removes: return 1;
                case TabBadge.Changes: return 2;
                case TabBadge.Defines: return 3;
                case TabBadge.Runs: return 4;
                default: return 5;
            }
        }

        /// <summary>The first entry's label, then the objects, as many as fit in <paramref name="max"/>, and "+N" for the rest.</summary>
        private static string Compose(List<Entry> ordered, bool scratch, int max)
        {
            if (ordered.Count == 0) return null;
            var objects = new List<string>();
            foreach (var e in ordered)
            {
                foreach (var o in e.Objects)
                {
                    if ((scratch || !IsScratch(o)) && !objects.Contains(o, StringComparer.OrdinalIgnoreCase)) objects.Add(o);
                }
            }
            if (objects.Count == 0) return null;
            string label = ordered[0].Label;
            string name = (label == "SELECT" ? "" : label + " ") + objects[0];
            int shown = 1;
            while (shown < objects.Count)
            {
                string next = name + ", " + objects[shown];
                int left = objects.Count - shown - 1;
                if (next.Length + (left > 0 ? (" +" + left).Length : 0) > max) break;
                name = next;
                shown++;
            }
            return shown < objects.Count ? name + " +" + (objects.Count - shown) : name;
        }

        private static readonly HashSet<string> Verbs = new HashSet<string>
        {
            "SELECT", "UPDATE", "DELETE", "INSERT", "MERGE", "EXEC", "EXECUTE", "CREATE", "ALTER", "TRUNCATE", "DROP",
        };

        /// <summary>Words that start another statement, so a SELECT's tables end there.</summary>
        private static readonly HashSet<string> StatementStarts = new HashSet<string>
        {
            "SELECT", "UPDATE", "DELETE", "INSERT", "MERGE", "EXEC", "EXECUTE", "CREATE", "ALTER", "DROP", "DECLARE",
            "SET", "IF", "WHILE", "RETURN", "PRINT", "USE", "GO", "TRUNCATE", "BEGIN", "WITH", "THROW", "RAISERROR",
        };

        private static readonly HashSet<string> NotAliases = new HashSet<string>
        {
            "ON", "WHERE", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER", "JOIN", "GROUP", "ORDER", "HAVING", "UNION",
            "EXCEPT", "INTERSECT", "SET", "OUTPUT", "WITH", "OPTION", "FOR", "WHEN", "THEN", "USING", "VALUES", "SELECT",
            "AS", "APPLY", "PIVOT", "UNPIVOT", "TABLESAMPLE", "WINDOW", "INTO", "FROM", "DEFAULT", "EXEC", "EXECUTE",
        };

        /// <summary>Every statement that does something, in order. A module's body (up to GO) is skipped.</summary>
        private static List<Entry> Entries(List<Tok> code)
        {
            var list = new List<Entry>();
            var ctes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < code.Count; i++)
            {
                int start = i;
                if (code[i].Upper == "WITH" && i + 1 < code.Count && code[i + 1].IsName && (At(code, i + 2, "AS", "(") || At(code, i + 2, "(")))
                {
                    // WITH a AS (...) SELECT ...: the statement after the CTEs, reading the CTEs' tables too.
                    i = CteNames(code, i, ctes);
                    if (i >= code.Count) break;
                }
                if (!Verbs.Contains(code[i].Upper)) continue;
                var entry = Statement(code, start, i, ctes);
                if (entry != null)
                {
                    entry.Order = list.Count;
                    list.Add(entry);
                }
                int end = entry != null && entry.Module ? NextGo(code, i) : End(code, i);
                if (end > i + 1) i = end - 1;
            }
            return list;
        }

        /// <summary>
        /// Where the statement whose verb is at <paramref name="v"/> ends: a semicolon, GO or the next statement
        /// (SET in an UPDATE, a UNION'd SELECT, INSERT ... SELECT go on), or the parenthesis around it.
        /// </summary>
        private static int End(List<Tok> code, int v)
        {
            string verb = code[v].Upper;
            bool insert = verb == "INSERT";
            int depth = 0;
            for (int i = v + 1; i < code.Count; i++)
            {
                var t = code[i];
                if (t.Type == TSqlTokenType.LeftParenthesis) depth++;
                else if (t.Type == TSqlTokenType.RightParenthesis)
                {
                    if (--depth < 0) return i;
                }
                else if (t.Type == TSqlTokenType.Semicolon && depth == 0) return i + 1;
                else if (depth == 0 && StatementStarts.Contains(t.Upper) && !Continues(code, i, verb, insert)) return i;
            }
            return code.Count;
        }

        private static int NextGo(List<Tok> code, int from)
        {
            for (int i = from + 1; i < code.Count; i++)
            {
                if (code[i].Upper == "GO") return i;
            }
            return code.Count;
        }

        /// <summary>After CREATE / ALTER (and OR ALTER): PROC, PROCEDURE, VIEW, FUNCTION or TRIGGER.</summary>
        private static bool IsModule(List<Tok> code, int i)
        {
            if (At(code, i, "OR", "ALTER")) i += 2;
            if (i >= code.Count) return false;
            string kind = code[i].Upper;
            return kind == "PROC" || kind == "PROCEDURE" || kind == "VIEW" || kind == "FUNCTION" || kind == "TRIGGER";
        }

        /// <summary>The CTE names of a WITH (not tables): "WITH a AS (...), b (x, y) AS (...)". Returns the index after them.</summary>
        private static int CteNames(List<Tok> code, int with, HashSet<string> ctes)
        {
            int i = with + 1;
            while (i < code.Count && code[i].IsName)
            {
                ctes.Add(Unquote(code[i].Text));
                i++;
                if (i < code.Count && code[i].Type == TSqlTokenType.LeftParenthesis) i = SkipParens(code, i);
                if (i < code.Count && code[i].Upper == "AS") i++;
                if (i < code.Count && code[i].Type == TSqlTokenType.LeftParenthesis) i = SkipParens(code, i);
                if (i < code.Count && code[i].Type == TSqlTokenType.Comma) i++;
                else break;
            }
            return i;
        }

        /// <summary>What the statement whose verb is at <paramref name="v"/> does (its WITH, if any, at <paramref name="start"/>); null for nothing to name.</summary>
        private static Entry Statement(List<Tok> code, int start, int v, HashSet<string> ctes)
        {
            string verb = code[v].Upper;
            switch (verb)
            {
                case "SELECT":
                {
                    var tables = Tables(code, start, v, ctes, out _);
                    return tables.Count == 0 ? null : new Entry("SELECT", tables.ToArray());
                }
                case "UPDATE":
                case "DELETE":
                {
                    int i = v + 1;
                    if (verb == "DELETE" && At(code, i, "FROM")) i++;
                    if (At(code, i, "TOP")) i = SkipTop(code, i);
                    string target = ReadName(code, ref i);
                    if (target == null) return null;
                    // UPDATE c SET ... FROM dbo.Customers AS c: the alias stands for a table in FROM.
                    var tables = Tables(code, start, v, ctes, out var aliases);
                    if (aliases.TryGetValue(target, out var table)) target = table;
                    return Change(verb, target, tables);
                }
                case "INSERT":
                case "MERGE":
                {
                    int i = v + 1;
                    if (At(code, i, "TOP")) i = SkipTop(code, i);
                    if (At(code, i, "INTO")) i++;
                    string target = ReadName(code, ref i);
                    if (target == null) return null;
                    // INSERT ... SELECT FROM Staging, MERGE ... USING Source: what it reads comes next.
                    return Change(verb, target, Tables(code, start, v, ctes, out _));
                }
                case "TRUNCATE":
                {
                    int i = v + 1;
                    if (!At(code, i, "TABLE")) return null;
                    i++;
                    string target = ReadName(code, ref i);
                    return target == null ? null : new Entry("TRUNCATE", target);
                }
                case "DROP":
                {
                    int i = v + 1;
                    if (i >= code.Count || !DropKinds.Contains(code[i].Upper)) return null;
                    string what = Short(code[i].Upper);
                    i++;
                    if (At(code, i, "IF", "EXISTS")) i += 2;
                    var entry = new Entry("DROP") { Tag = "DROP " + what };
                    while (true)
                    {
                        entry.Add(ReadName(code, ref i));
                        if (i < code.Count && code[i].Type == TSqlTokenType.Comma) i++;
                        else break;
                    }
                    return entry.Objects.Count == 0 ? null : entry;
                }
                case "EXEC":
                case "EXECUTE":
                {
                    int i = v + 1;
                    // EXEC @rc = dbo.p; EXEC ('dynamic') and EXEC @sql have no name.
                    if (i + 1 < code.Count && code[i].Type == TSqlTokenType.Variable && code[i + 1].Type == TSqlTokenType.EqualsSign) i += 2;
                    if (i >= code.Count || code[i].Type == TSqlTokenType.Variable || code[i].Type == TSqlTokenType.LeftParenthesis) return null;
                    string proc = ReadName(code, ref i);
                    return proc == null ? null : new Entry("EXEC", proc);
                }
                default: // CREATE / ALTER
                {
                    int i = v + 1;
                    bool module = IsModule(code, i);
                    string how = verb;
                    if (At(code, i, "OR") && At(code, i + 1, "ALTER"))
                    {
                        i += 2;
                        how = "CREATE/ALTER";
                    }
                    while (i < code.Count && (code[i].Upper == "UNIQUE" || code[i].Upper == "CLUSTERED" || code[i].Upper == "NONCLUSTERED")) i++;
                    if (i >= code.Count) return null;
                    string kind;
                    switch (code[i].Upper)
                    {
                        case "PROC":
                        case "PROCEDURE": kind = "SP"; break;
                        case "VIEW": kind = "VIEW"; break;
                        case "FUNCTION": kind = "FN"; break;
                        case "TRIGGER": kind = "TRG"; break;
                        case "TABLE": kind = "TABLE"; break;
                        case "INDEX": kind = "INDEX"; break;
                        case "TYPE": kind = "TYPE"; break;
                        case "SCHEMA": kind = "SCHEMA"; break;
                        default: return null;
                    }
                    i++;
                    string name = ReadName(code, ref i);
                    return name == null ? null : new Entry(kind, name) { Module = module, Tag = how + " " + kind };
                }
            }
        }

        /// <summary>A change to <paramref name="target"/>, reading <paramref name="tables"/>. Into a #temp table or table variable, it is a read of those tables.</summary>
        private static Entry Change(string verb, string target, IEnumerable<string> tables)
        {
            var entry = new Entry(verb, target);
            foreach (var t in tables) entry.Add(t);
            if (!IsScratch(target)) return entry;
            var read = new Entry("SELECT", entry.Objects.Skip(1).Where(o => !IsScratch(o)).ToArray());
            return read.Objects.Count > 0 ? read : entry;
        }

        /// <summary>The short word for a kind of object: SP for PROC and PROCEDURE, FN for FUNCTION, TRG for TRIGGER.</summary>
        private static string Short(string kind)
        {
            switch (kind)
            {
                case "PROC":
                case "PROCEDURE": return "SP";
                case "FUNCTION": return "FN";
                case "TRIGGER": return "TRG";
                default: return kind;
            }
        }

        private static readonly HashSet<string> DropKinds = new HashSet<string>
        {
            "TABLE", "VIEW", "PROC", "PROCEDURE", "FUNCTION", "TRIGGER", "INDEX", "TYPE", "SCHEMA", "SYNONYM", "SEQUENCE",
        };

        /// <summary>
        /// The tables a statement reads, in order, without its CTEs: names after FROM, JOIN, APPLY-less joins and
        /// USING, up to the next statement. Aliases map to their table.
        /// </summary>
        private static List<string> Tables(List<Tok> code, int start, int v, HashSet<string> ctes, out Dictionary<string, string> aliases)
        {
            aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tables = new List<string>();
            bool insert = code[v].Upper == "INSERT";
            int depth = 0;
            for (int i = start + 1; i < code.Count; i++)
            {
                if (i == v) continue;
                var t = code[i];
                if (t.Type == TSqlTokenType.LeftParenthesis) depth++;
                else if (t.Type == TSqlTokenType.RightParenthesis)
                {
                    if (--depth < 0) break; // the end of the subquery the statement is in
                }
                else if (t.Type == TSqlTokenType.Semicolon && depth == 0) break;
                else if (depth == 0 && StatementStarts.Contains(t.Upper) && !Continues(code, i, code[v].Upper, insert)) break;

                bool tableNext = t.Upper == "FROM" || t.Upper == "JOIN" || t.Upper == "USING" || (t.Type == TSqlTokenType.Comma && InFromList(code, i));
                if (!tableNext) continue;
                int j = i + 1;
                if (j < code.Count && code[j].Type == TSqlTokenType.LeftParenthesis) continue; // a derived table
                string name = ReadName(code, ref j);
                if (name == null) continue;
                if (j < code.Count && code[j].Type == TSqlTokenType.LeftParenthesis) continue; // a table-valued function
                if (!ctes.Contains(name) && !tables.Contains(name, StringComparer.OrdinalIgnoreCase)) tables.Add(name);
                if (At(code, j, "AS")) j++;
                if (j < code.Count && code[j].IsName && !NotAliases.Contains(code[j].Upper)) aliases[Unquote(code[j].Text)] = name;
            }
            return tables;
        }

        /// <summary>The word goes on with this statement: SET in an UPDATE, UNION'd SELECTs, INSERT ... SELECT / EXEC.</summary>
        private static bool Continues(List<Tok> code, int i, string verb, bool insert)
        {
            string word = code[i].Upper;
            if (word == "SET" && (verb == "UPDATE" || verb == "MERGE")) return true;
            if (word == "SELECT")
            {
                string before = i > 0 ? code[i - 1].Upper : "";
                if (before == "UNION" || before == "ALL" || before == "EXCEPT" || before == "INTERSECT") return true;
                if (insert) return true;
            }
            if ((word == "EXEC" || word == "EXECUTE") && insert) return true;
            if ((word == "UPDATE" || word == "DELETE" || word == "INSERT") && verb == "MERGE") return true; // WHEN MATCHED THEN UPDATE
            return false;
        }

        /// <summary>A comma in an old-style FROM list (FROM a, b): one after FROM with no other clause between.</summary>
        private static bool InFromList(List<Tok> code, int comma)
        {
            int depth = 0;
            for (int k = comma - 1; k >= 0; k--)
            {
                var t = code[k];
                if (t.Type == TSqlTokenType.RightParenthesis) depth++;
                else if (t.Type == TSqlTokenType.LeftParenthesis)
                {
                    if (--depth < 0) return false;
                }
                else if (depth == 0)
                {
                    if (t.Upper == "FROM") return true;
                    if (t.Upper == "SELECT" || t.Upper == "WHERE" || t.Upper == "ON" || t.Upper == "GROUP" || t.Upper == "ORDER" || t.Upper == "SET" ||
                        t.Upper == "VALUES" || t.Upper == "JOIN" || t.Type == TSqlTokenType.Semicolon) return false;
                }
            }
            return false;
        }

        /// <summary>A possibly qualified name (server.db.schema.object): its last part, unquoted. Moves past it.</summary>
        private static string ReadName(List<Tok> code, ref int i)
        {
            if (i >= code.Count || !code[i].IsName) return null;
            string last = Unquote(code[i].Text);
            i++;
            while (i + 1 < code.Count && code[i].Type == TSqlTokenType.Dot)
            {
                // After a dot any word is a name, keywords too (dbo.Open, sales.[Order]).
                if (code[i + 1].IsName || IsWord(code[i + 1].Text))
                {
                    last = Unquote(code[i + 1].Text);
                    i += 2;
                }
                else if (code[i + 1].Type == TSqlTokenType.Dot)
                {
                    i++; // db..table
                }
                else break;
            }
            return last.Length == 0 ? null : last;
        }

        private static bool IsWord(string text) =>
            !string.IsNullOrEmpty(text) && (char.IsLetter(text[0]) || text[0] == '_') && text.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#' || c == '@');

                private static int SkipTop(List<Tok> code, int top)
        {
            int i = top + 1;
            if (i < code.Count && code[i].Type == TSqlTokenType.LeftParenthesis) i = SkipParens(code, i);
            else i++;
            if (At(code, i, "PERCENT")) i++;
            return i;
        }

        private static int SkipParens(List<Tok> code, int open)
        {
            int depth = 0;
            for (int i = open; i < code.Count; i++)
            {
                if (code[i].Type == TSqlTokenType.LeftParenthesis) depth++;
                else if (code[i].Type == TSqlTokenType.RightParenthesis && --depth == 0) return i + 1;
            }
            return code.Count;
        }

        private static bool At(List<Tok> code, int i, params string[] words)
        {
            for (int k = 0; k < words.Length; k++)
            {
                if (i + k >= code.Count) return false;
                var t = code[i + k];
                bool match = words[k] == "(" ? t.Type == TSqlTokenType.LeftParenthesis : t.Upper == words[k];
                if (!match) return false;
            }
            return true;
        }

        private static bool IsCode(TSqlParserToken t) =>
            t.TokenType != TSqlTokenType.WhiteSpace && t.TokenType != TSqlTokenType.SingleLineComment &&
            t.TokenType != TSqlTokenType.MultilineComment && t.TokenType != TSqlTokenType.EndOfFile && !string.IsNullOrEmpty(t.Text);

        private static string Unquote(string name)
        {
            if (name.Length >= 2 && ((name[0] == '[' && name[name.Length - 1] == ']') || (name[0] == '"' && name[name.Length - 1] == '"')))
                return name.Substring(1, name.Length - 2).Replace("]]", "]");
            return name;
        }

        private static string Clip(string name, int max)
        {
            name = string.Join(" ", name.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            return name.Length <= max ? name : name.Substring(0, max - 1).TrimEnd() + "…";
        }
    }
}
