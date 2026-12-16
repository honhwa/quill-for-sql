using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;
using Quill.Core.Settings;

namespace Quill.Core.Tabs
{
    /// <summary>What a name's label says the window does, for the badge's color.</summary>
    public enum TabBadge { None, Defines, Runs, Changes, Removes }

    /// <summary>
    /// A short name for a query window from what it holds, for tabs that have no name of their own (SSMS's
    /// SQLQuery1.sql, SQLQuery2.sql ...):
    /// - a procedure, view, function or trigger the script creates or alters, whatever
    ///   header comment comes before it ("SP GetOrders");
    /// - else a comment the text starts with that reads as a title ("-- month-end totals"). In a header block,
    ///   fields like "Created By:" and "Updated On:", commented-out code ("-- EXEC dbo.p ...") and rulers are
    ///   passed over; a "Description:" or "Purpose:" line gives its text;
    /// - else the first statement that does something, by what it touches: "Orders, Customers" for a SELECT,
    ///   "UPDATE Customers", "EXEC GetOrders".
    /// What a name starts with (SP, FN, VIEW, TRG, EXEC, UPDATE ...) is a label, in capitals whatever the
    /// keyword case: Quill's tab list shows it as a colored badge (<see cref="SplitBadge"/>), a tab as text.
    /// Works from the lexer alone, so half-typed SQL still gets a name. Null when nothing names it (empty,
    /// SELECT 1, only declarations).
    /// </summary>
    public static class TabNamer
    {
        public const int DefaultMaxLength = 40;

        /// <summary>The labels a name may start with, by what the window does.</summary>
        private static readonly Dictionary<string, TabBadge> Badges = new Dictionary<string, TabBadge>(StringComparer.Ordinal)
        {
            ["SP"] = TabBadge.Defines, ["FN"] = TabBadge.Defines, ["VIEW"] = TabBadge.Defines, ["TRG"] = TabBadge.Defines,
            ["TABLE"] = TabBadge.Defines, ["INDEX"] = TabBadge.Defines, ["TYPE"] = TabBadge.Defines, ["SCHEMA"] = TabBadge.Defines,
            ["EXEC"] = TabBadge.Runs,
            ["UPDATE"] = TabBadge.Changes, ["INSERT"] = TabBadge.Changes, ["MERGE"] = TabBadge.Changes,
            ["DELETE"] = TabBadge.Removes, ["TRUNCATE"] = TabBadge.Removes,
        };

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
        private const int MaxScan = 100000;

        public static string Suggest(string sql, int maxLength = DefaultMaxLength, int sqlVersion = 170)
        {
            if (string.IsNullOrWhiteSpace(sql)) return null;
            if (sql.Length > MaxScan) sql = sql.Substring(0, MaxScan);
            IList<TSqlParserToken> tokens;
            try
            {
                tokens = SqlScript.Lex(sql, sqlVersion);
            }
            catch (Exception)
            {
                return null;
            }
            if (tokens == null) return null;
            string statement = FromStatements(tokens.Where(IsCode).Select(t => new Tok(t)).ToList(), out bool module);
            string name = module ? statement : LeadingComment(tokens) ?? statement;
            return name == null ? null : Clip(name, Math.Max(8, maxLength));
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

        // ---------------------------------------------------------------- the first statement that does something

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

        private static readonly HashSet<string> Verbs = new HashSet<string>
        {
            "SELECT", "UPDATE", "DELETE", "INSERT", "MERGE", "EXEC", "EXECUTE", "CREATE", "ALTER", "TRUNCATE",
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

        /// <summary>The first statement's name; <paramref name="module"/>: it creates or alters a procedure, view, function or trigger.</summary>
        private static string FromStatements(List<Tok> code, out bool module)
        {
            module = false;
            var ctes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < code.Count; i++)
            {
                int start = i;
                if (code[i].Upper == "WITH" && i + 1 < code.Count && code[i + 1].IsName && (At(code, i + 2, "AS", "(") || At(code, i + 2, "(")))
                {
                    // WITH a AS (...) SELECT ...: the statement after the CTEs, reading the CTEs' tables too.
                    i = CteNames(code, i, ctes);
                    if (i >= code.Count) return null;
                }
                if (!Verbs.Contains(code[i].Upper)) continue;
                string name = Statement(code, start, i, ctes);
                if (name == null) continue;
                module = (code[i].Upper == "CREATE" || code[i].Upper == "ALTER") && IsModule(code, i + 1);
                return name;
            }
            return null;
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

        /// <summary>The name for the statement whose verb is at <paramref name="v"/> (its WITH, if any, at <paramref name="start"/>).</summary>
        private static string Statement(List<Tok> code, int start, int v, HashSet<string> ctes)
        {
            string verb = code[v].Upper;
            string K(string word) => word;
            switch (verb)
            {
                case "SELECT":
                {
                    var tables = Tables(code, start, v, ctes, out _);
                    if (tables.Count == 0) return null;
                    return tables.Count <= 2 ? string.Join(", ", tables) : string.Join(", ", tables.Take(2)) + " +" + (tables.Count - 2);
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
                    Tables(code, start, v, ctes, out var aliases);
                    if (aliases.TryGetValue(target, out var table)) target = table;
                    return K(verb) + " " + target;
                }
                case "INSERT":
                {
                    int i = v + 1;
                    if (At(code, i, "TOP")) i = SkipTop(code, i);
                    if (At(code, i, "INTO")) i++;
                    string target = ReadName(code, ref i);
                    return target == null ? null : K("INSERT") + " " + target;
                }
                case "MERGE":
                {
                    int i = v + 1;
                    if (At(code, i, "TOP")) i = SkipTop(code, i);
                    if (At(code, i, "INTO")) i++;
                    string target = ReadName(code, ref i);
                    return target == null ? null : K("MERGE") + " " + target;
                }
                case "TRUNCATE":
                {
                    int i = v + 1;
                    if (!At(code, i, "TABLE")) return null;
                    i++;
                    string target = ReadName(code, ref i);
                    return target == null ? null : K("TRUNCATE") + " " + target;
                }
                case "EXEC":
                case "EXECUTE":
                {
                    int i = v + 1;
                    // EXEC @rc = dbo.p; EXEC ('dynamic') and EXEC @sql have no name.
                    if (i + 1 < code.Count && code[i].Type == TSqlTokenType.Variable && code[i + 1].Type == TSqlTokenType.EqualsSign) i += 2;
                    if (i >= code.Count || code[i].Type == TSqlTokenType.Variable || code[i].Type == TSqlTokenType.LeftParenthesis) return null;
                    string proc = ReadName(code, ref i);
                    return proc == null ? null : K("EXEC") + " " + proc;
                }
                default: // CREATE / ALTER
                {
                    int i = v + 1;
                    if (At(code, i, "OR") && At(code, i + 1, "ALTER")) i += 2;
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
                    return name == null ? null : K(kind) + " " + name;
                }
            }
        }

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
                if (code[i + 1].IsName)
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
