using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Quill.Core.Analysis
{
    /// <summary>What a stretch of T-SQL is, for coloring it the way SSMS's editor does.</summary>
    public enum SqlTokenKind
    {
        Keyword,
        /// <summary>A word SSMS colors as an operator: AND, OR, NOT, IN, LIKE, JOIN, NULL...</summary>
        Operator,
        /// <summary>Commas, parentheses, dots, =, * and the other symbols.</summary>
        Punctuation,
        String,
        Number,
        Comment,
        Variable,
        /// <summary>A built-in function, or a @@ system variable.</summary>
        Function,
        Type,
    }

    /// <summary>A colored stretch of text: where it starts, how long it is and what it is.</summary>
    public struct SqlSpan
    {
        public SqlSpan(int start, int length, SqlTokenKind kind)
        {
            Start = start;
            Length = length;
            Kind = kind;
        }

        public int Start { get; }
        public int Length { get; }
        public int End => Start + Length;
        public SqlTokenKind Kind { get; }
    }

    /// <summary>
    /// Splits T-SQL into colored spans by ScriptDom's tokens. Plain identifiers and white space get no span. Used by
    /// every SQL preview (the settings window, the tab list, execution history), so they all color alike.
    /// </summary>
    public static class SqlHighlighter
    {
        private static readonly HashSet<string> Types = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bigint", "int", "smallint", "tinyint", "bit", "decimal", "numeric", "money", "smallmoney", "float", "real",
            "date", "datetime", "datetime2", "datetimeoffset", "smalldatetime", "time", "char", "varchar", "nchar",
            "nvarchar", "text", "ntext", "binary", "varbinary", "image", "uniqueidentifier", "xml", "sql_variant",
            "rowversion", "timestamp", "hierarchyid", "geography", "geometry", "sysname", "cursor",
        };

        private static readonly HashSet<string> Functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "getdate", "getutcdate", "sysdatetime", "sysutcdatetime", "sysdatetimeoffset", "current_timestamp",
            "dateadd", "datediff", "datediff_big", "datepart", "datename", "datefromparts", "datetimefromparts",
            "datetime2fromparts", "timefromparts", "eomonth", "isdate", "year", "month", "day",
            "isnull", "coalesce", "nullif", "cast", "convert", "try_cast", "try_convert", "parse", "try_parse",
            "count", "count_big", "sum", "min", "max", "avg", "stdev", "stdevp", "var", "varp", "grouping",
            "checksum_agg", "approx_count_distinct", "string_agg",
            "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value", "last_value", "percent_rank",
            "cume_dist", "percentile_cont", "percentile_disc",
            "iif", "choose", "len", "datalength", "left", "right", "substring", "replace", "ltrim", "rtrim", "trim",
            "upper", "lower", "concat", "concat_ws", "format", "charindex", "patindex", "stuff", "reverse", "replicate",
            "space", "str", "quotename", "ascii", "unicode", "soundex", "difference", "translate", "string_escape",
            "abs", "round", "floor", "ceiling", "power", "sqrt", "square", "sign", "rand", "log", "log10", "exp", "pi",
            "newid", "newsequentialid", "checksum", "binary_checksum", "hashbytes", "isnumeric",
            "scope_identity", "ident_current", "error_message", "error_number", "error_line", "error_procedure",
            "error_severity", "error_state", "xact_state", "suser_sname", "suser_name", "user_name", "original_login",
            "host_name", "app_name", "current_user", "session_user", "system_user",
            "object_id", "object_name", "object_schema_name", "object_definition", "schema_name", "schema_id",
            "db_name", "db_id", "type_name", "col_name", "col_length", "columnproperty", "objectproperty",
            "string_split", "json_value", "json_query", "json_modify", "isjson", "openjson", "openquery", "openrowset",
        };

        private static readonly HashSet<string> SoftKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "returns", "output", "nocount", "try", "catch", "rows", "only", "offset", "fetch", "next", "partition", "over",
            "local", "fast_forward", "schemabinding", "recompile", "owner", "matched", "target", "source", "action",
            "maxdop", "page", "data_compression", "json", "path", "after", "instead", "inserted", "deleted", "holdlock",
            "nolock", "readuncommitted", "rowlock", "updlock", "first", "last", "preceding", "following", "unbounded",
        };

        /// <summary>Words SSMS colors as operators rather than keywords.</summary>
        private static readonly HashSet<string> Operators = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "all", "and", "any", "between", "cross", "exists", "in", "inner", "join", "left", "like", "not", "null", "or",
            "outer", "pivot", "right", "some", "unpivot",
        };

        /// <summary>The spans of <paramref name="text"/>, in order and not overlapping; empty if it cannot be read.</summary>
        public static List<SqlSpan> Spans(string text)
        {
            var spans = new List<SqlSpan>();
            if (string.IsNullOrEmpty(text)) return spans;
            IList<TSqlParserToken> tokens;
            try
            {
                tokens = new TSql170Parser(true).GetTokenStream(new StringReader(text), out _);
            }
            catch (Exception)
            {
                return spans;
            }
            if (tokens == null) return spans;
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.Offset < 0 || t.Offset >= text.Length || string.IsNullOrEmpty(t.Text)) continue;
                var kind = Classify(tokens, i);
                if (kind == null) continue;
                int length = Math.Min(text.Length - t.Offset, t.Text.Length);
                if (spans.Count > 0 && spans[spans.Count - 1].End > t.Offset) continue;
                spans.Add(new SqlSpan(t.Offset, length, kind.Value));
            }
            return spans;
        }

        private static SqlTokenKind? Classify(IList<TSqlParserToken> tokens, int i)
        {
            var t = tokens[i];
            switch (t.TokenType)
            {
                case TSqlTokenType.SingleLineComment:
                case TSqlTokenType.MultilineComment:
                    return SqlTokenKind.Comment;
                case TSqlTokenType.AsciiStringLiteral:
                case TSqlTokenType.UnicodeStringLiteral:
                case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                    return SqlTokenKind.String;
                case TSqlTokenType.Integer:
                case TSqlTokenType.Numeric:
                case TSqlTokenType.Real:
                case TSqlTokenType.Money:
                case TSqlTokenType.HexLiteral:
                    return SqlTokenKind.Number;
                case TSqlTokenType.Variable:
                    return t.Text.StartsWith("@@", StringComparison.Ordinal) ? SqlTokenKind.Function : SqlTokenKind.Variable;
                case TSqlTokenType.Identifier:
                    if (FollowsDot(tokens, i)) return null; // dbo.Left is a name, not the function
                    if (Types.Contains(t.Text)) return SqlTokenKind.Type;
                    if (Functions.Contains(t.Text)) return SqlTokenKind.Function;
                    if (SoftKeywords.Contains(t.Text)) return SqlTokenKind.Keyword;
                    return null;
                case TSqlTokenType.QuotedIdentifier:
                case TSqlTokenType.WhiteSpace:
                case TSqlTokenType.EndOfFile:
                    return null;
            }
            bool letters = true, symbols = true;
            foreach (char c in t.Text)
            {
                if (!char.IsLetter(c) && c != '_') letters = false;
                if (char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) || c == '_' || c == '$' || c == '#') symbols = false;
            }
            if (symbols) return SqlTokenKind.Punctuation;
            if (!letters || FollowsDot(tokens, i)) return null; // t.Left and x.[Key] are names
            bool call = NextIsParenthesis(tokens, i);
            if (Operators.Contains(t.Text) && !(call && Functions.Contains(t.Text))) return SqlTokenKind.Operator;
            if (Functions.Contains(t.Text) && (call || !Types.Contains(t.Text))) return SqlTokenKind.Function;
            if (Types.Contains(t.Text)) return SqlTokenKind.Type;
            return SqlTokenKind.Keyword;
        }

        private static bool NextIsParenthesis(IList<TSqlParserToken> tokens, int i)
        {
            for (int j = i + 1; j < tokens.Count; j++)
            {
                var type = tokens[j].TokenType;
                if (type == TSqlTokenType.WhiteSpace) continue;
                return type == TSqlTokenType.LeftParenthesis;
            }
            return false;
        }

        private static bool FollowsDot(IList<TSqlParserToken> tokens, int i)
        {
            for (int j = i - 1; j >= 0; j--)
            {
                var type = tokens[j].TokenType;
                if (type == TSqlTokenType.WhiteSpace) continue;
                return type == TSqlTokenType.Dot;
            }
            return false;
        }
    }
}
