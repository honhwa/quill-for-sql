using System;
using System.Collections.Generic;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Completion;
using Quill.Core.Parsing;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// Keyword case while typing: when a word is finished by a space, line break, tab, '(', ')', ',' or ';',
    /// the word gets the profile's keyword, built-in function or data type case. Deliberately conservative:
    /// reserved keywords always qualify, but a word ScriptDom lexes as an identifier (nocount, try, cast, int,
    /// partition, ...) only does in a context where it cannot be a table, column or alias name. Words in
    /// comments, strings, [quoted] or "quoted" names and noformat regions are never touched.
    /// </summary>
    internal sealed class TypingCase
    {
        /// <summary>How far back (in characters) the lexer looks for context.</summary>
        private const int Window = 3000;
        private const int MaxWordLength = 64;

        private readonly TextCaseOptions _case;
        private readonly MiscOptions _misc;
        private readonly int _version;

        public TypingCase(FormatProfile profile, int version)
        {
            _case = profile.TextCase;
            _misc = profile.Misc;
            _version = version;
        }

        /// <summary>The characters that finish a word.</summary>
        public static bool IsDelimiter(char c) =>
            c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '(' || c == ')' || c == ',' || c == ';';

        /// <summary>
        /// Cheap pre-check (no lexing of the document): is the word a keyword, function or type name at all,
        /// and would any of the case styles change it? Hosts call this before fetching the document text.
        /// </summary>
        public bool MayRecase(string word)
        {
            if (!IsWord(word)) return false;
            if (BatchAnalysis.ApplyCase(_case.Keyword, word) == word
                && BatchAnalysis.ApplyCase(_case.BuiltinFunction, word) == word
                && BatchAnalysis.ApplyCase(_case.DataType, word) == word) return false;
            return Keywords.IsNonReserved(word) || Keywords.IsBuiltinFunction(word) || Keywords.IsBuiltinType(word)
                || Identifiers.IsReserved(word);
        }

        /// <summary>The edit that recases the word finished by the character before <paramref name="caret"/>, or null.</summary>
        public TextEdit? WordBeforeCaret(string text, int caret)
        {
            if (caret <= 1 || caret > text.Length) return null;
            char d = text[caret - 1];
            if (!IsDelimiter(d)) return null;

            // The gap between the word and the caret: optional whitespace (one line break at most), then the delimiter.
            int end = caret - 1;
            if (char.IsWhiteSpace(d)) end = caret;
            int newlines = 0;
            while (end > 0 && char.IsWhiteSpace(text[end - 1]))
            {
                if (text[end - 1] == '\n' && ++newlines > 1) return null;
                end--;
            }
            int start = end;
            while (start > 0 && end - start <= MaxWordLength && IsWordChar(text[start - 1])) start--;
            if (start == end || end - start > MaxWordLength) return null;
            if (start > 0 && !CanPrecedeWord(text[start - 1])) return null;
            var word = text.Substring(start, end - start);
            if (!MayRecase(word)) return null;

            int safe = ScanFrom(text, start);
            if (safe < 0) return null; // in a comment, string, quoted name or noformat region

            var tokens = SqlScript.Lex(text.Substring(safe, caret - safe), _version);
            var sig = new List<TSqlParserToken>();
            int w = -1;
            foreach (var t in tokens)
            {
                if (t.TokenType == TSqlTokenType.WhiteSpace || t.TokenType == TSqlTokenType.SingleLineComment
                    || t.TokenType == TSqlTokenType.MultilineComment || t.TokenType == TSqlTokenType.EndOfFile) continue;
                if (t.Offset == start - safe)
                {
                    if (t.Text == null || t.Text.Length != word.Length) return null;
                    w = sig.Count;
                }
                sig.Add(t);
                if (w >= 0) break;
            }
            if (w < 0) return null;

            var style = StyleFor(new Context(sig, w, d));
            if (style == null) return null;
            var cased = BatchAnalysis.ApplyCase(style.Value, word);
            return cased == word ? (TextEdit?)null : new TextEdit(start, word.Length, cased);
        }

        // ------------------------------------------------------------------ word and document scanning

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';

        private static bool IsWord(string word)
        {
            if (string.IsNullOrEmpty(word) || word.Length > MaxWordLength || !char.IsLetter(word[0])) return false;
            foreach (var c in word)
                if (!(char.IsLetterOrDigit(c) || c == '_')) return false;
            return true;
        }

        /// <summary>A word right after a dot, quote, bracket, colon or variable sigil is a name, not a keyword.</summary>
        private static bool CanPrecedeWord(char c) =>
            !(c == '.' || c == '[' || c == ']' || c == '"' || c == '\'' || c == ':' || c == '@' || c == '#' || c == '$' || c == '`');

        /// <summary>
        /// Walks the document up to the word, skipping comments, strings and quoted names. Returns a line start
        /// (outside any of those) at most <see cref="Window"/> characters before the word to lex from, or -1 when
        /// the word itself is inside a comment, string, quoted name or noformat region.
        /// </summary>
        private int ScanFrom(string text, int wordStart)
        {
            int safe = 0;
            bool noFormat = false;
            int i = 0;
            while (i < wordStart)
            {
                char c = text[i];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                int stop;
                if (c == '-' && next == '-')
                {
                    stop = text.IndexOf('\n', i);
                    if (stop < 0 || stop >= wordStart) return -1;
                    noFormat = Tag(text.Substring(i, stop - i), noFormat);
                    i = stop;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    stop = BlockCommentEnd(text, i);
                    if (stop < 0 || stop > wordStart) return -1;
                    noFormat = Tag(text.Substring(i, stop - i), noFormat);
                    i = stop;
                    continue;
                }
                if (c == '\'' || c == '[' || c == '"')
                {
                    stop = QuotedEnd(text, i, c == '[' ? ']' : c);
                    if (stop < 0 || stop > wordStart) return -1;
                    i = stop;
                    continue;
                }
                if (c == '\n' && i + 1 <= wordStart - Window) safe = i + 1;
                i++;
            }
            return noFormat ? -1 : safe;
        }

        private bool Tag(string comment, bool inside)
        {
            var body = TagRegions.CommentBody(comment);
            if (!inside) return string.Equals(body, _misc.NoFormatStartTag, StringComparison.OrdinalIgnoreCase);
            return !string.Equals(body, _misc.NoFormatEndTag, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Index after the "*/" closing a (nestable) block comment, or -1.</summary>
        private static int BlockCommentEnd(string text, int start)
        {
            int depth = 0;
            for (int i = start; i + 1 < text.Length; i++)
            {
                if (text[i] == '/' && text[i + 1] == '*') { depth++; i++; }
                else if (text[i] == '*' && text[i + 1] == '/')
                {
                    i++;
                    if (--depth == 0) return i + 1;
                }
            }
            return -1;
        }

        /// <summary>Index after the closing quote (a doubled quote is an escape), or -1.</summary>
        private static int QuotedEnd(string text, int start, char close)
        {
            for (int i = start + 1; i < text.Length; i++)
            {
                if (text[i] != close) continue;
                if (i + 1 < text.Length && text[i + 1] == close) { i++; continue; }
                return i + 1;
            }
            return -1;
        }

        // ------------------------------------------------------------------ classification

        private CaseStyle? StyleFor(Context c)
        {
            var word = c.Word;
            if (word.TokenType != TSqlTokenType.Identifier)
            {
                if (!IsReservedToken(word)) return null;
                if (c.IsTypeContext() && Keywords.IsBuiltinType(word.Text)) return _case.DataType;
                if (Keywords.IsBuiltinFunction(word.Text) && (c.Delimiter == '(' || IsParameterlessFunction(word.Text))) return _case.BuiltinFunction;
                return _case.Keyword;
            }

            bool type = c.IsTypeContext();
            if (type && Keywords.IsBuiltinType(word.Text)) return _case.DataType;
            if (c.IsNonReservedKeyword()) return _case.Keyword;
            if (type) return null; // a user-defined type
            if (c.Delimiter == '(' && c.IsCall())
            {
                if (Keywords.IsBuiltinFunction(word.Text)) return _case.BuiltinFunction;
                if (Keywords.IsBuiltinType(word.Text)) return _case.DataType;
            }
            return null;
        }

        private static bool IsReservedToken(TSqlParserToken t)
        {
            if (string.IsNullOrEmpty(t.Text) || !char.IsLetter(t.Text[0])) return false;
            switch (t.TokenType)
            {
                case TSqlTokenType.Identifier:
                case TSqlTokenType.QuotedIdentifier:
                case TSqlTokenType.Variable:
                case TSqlTokenType.Label:
                case TSqlTokenType.Go: // the formatter keeps batch separators as written
                case TSqlTokenType.SqlCommandIdentifier:
                case TSqlTokenType.PseudoColumn:
                case TSqlTokenType.DollarPartition:
                case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                case TSqlTokenType.AsciiStringLiteral:
                case TSqlTokenType.UnicodeStringLiteral:
                case TSqlTokenType.Integer:
                case TSqlTokenType.Numeric:
                case TSqlTokenType.Real:
                case TSqlTokenType.Money:
                case TSqlTokenType.HexLiteral:
                case TSqlTokenType.None:
                    return false;
                default:
                    return true;
            }
        }

        /// <summary>Reserved words that are function calls without parentheses.</summary>
        private static bool IsParameterlessFunction(string word) =>
            Is(word, "current_timestamp") || Is(word, "current_user") || Is(word, "session_user") || Is(word, "system_user");

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static readonly HashSet<string> SetOptions = Set(
            "nocount", "xact_abort", "ansi_nulls", "quoted_identifier", "ansi_padding", "ansi_warnings", "arithabort",
            "concat_null_yields_null", "numeric_roundabort", "ansi_null_dflt_on", "ansi_null_dflt_off", "ansi_defaults",
            "cursor_close_on_commit", "implicit_transactions", "fmtonly", "noexec", "parseonly", "showplan_xml",
            "showplan_text", "showplan_all", "datefirst", "dateformat", "deadlock_priority", "lock_timeout");

        private static readonly HashSet<string> CursorOptions = Set(
            "local", "global", "forward_only", "scroll", "static", "keyset", "dynamic", "fast_forward", "read_only",
            "scroll_locks", "optimistic", "type_warning");

        private static readonly HashSet<string> WithOptions = Set(
            "nowait", "recompile", "encryption", "schemabinding", "native_compilation", "ties");

        private static readonly HashSet<string> WindowWords = Set(
            "partition", "rows", "range", "unbounded", "preceding", "following", "row");

        private static readonly HashSet<string> HintWords = Set(
            "nolock", "readpast", "updlock", "rowlock", "tablock", "tablockx", "paglock", "xlock", "readcommitted",
            "readuncommitted", "readcommittedlock", "nowait", "forceseek", "forcescan", "noexpand", "serializable",
            "snapshot", "repeatableread", "pad_index", "sort_in_tempdb", "ignore_dup_key", "statistics_norecompute",
            "allow_row_locks", "allow_page_locks", "drop_existing", "data_compression", "optimize_for_sequential_key",
            "maxdop");

        private static readonly HashSet<string> QueryHintWords = Set(
            "recompile", "maxdop", "optimize", "fast", "force", "keep", "keepfixed", "robust", "expand", "views",
            "querytraceon", "maxrecursion", "hint", "unknown", "loop", "hash", "concat", "use");

        private static HashSet<string> Set(params string[] words) => new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);

        /// <summary>The significant tokens up to the word, and questions about what precedes it.</summary>
        private sealed class Context
        {
            private readonly List<TSqlParserToken> _t;
            private readonly int _w;

            public Context(List<TSqlParserToken> tokens, int word, char delimiter)
            {
                _t = tokens;
                _w = word;
                Delimiter = delimiter;
            }

            public TSqlParserToken Word => _t[_w];
            public char Delimiter { get; }

            private TSqlParserToken Prev(int n) => _w - n >= 0 ? _t[_w - n] : null;
            private static string Text(TSqlParserToken t) => t?.Text ?? "";
            private bool PrevIs(int n, string text) => Is(Text(Prev(n)), text);
            private bool PrevIs(int n, TSqlTokenType type) => Prev(n)?.TokenType == type;
            private bool WordIs(params string[] words)
            {
                foreach (var x in words)
                    if (Is(Word.Text, x)) return true;
                return false;
            }

            /// <summary>The innermost '(' before the word that is not closed yet, or -1.</summary>
            private int OpenParen()
            {
                int depth = 0;
                for (int k = _w - 1; k >= 0; k--)
                {
                    var type = _t[k].TokenType;
                    if (type == TSqlTokenType.RightParenthesis) depth++;
                    else if (type == TSqlTokenType.LeftParenthesis && depth-- == 0) return k;
                }
                return -1;
            }

            private string BeforeOpenParen()
            {
                int open = OpenParen();
                return open > 0 ? Text(_t[open - 1]) : "";
            }

            /// <summary>Looks back (within the statement) for a word, stopping at any of the stop words or ';'.</summary>
            private bool Behind(string word, int limit, params string[] stops)
            {
                for (int k = _w - 1; k >= 0 && k >= _w - limit; k--)
                {
                    var text = Text(_t[k]);
                    if (_t[k].TokenType == TSqlTokenType.Semicolon) return false;
                    if (Is(text, word)) return true;
                    foreach (var s in stops)
                        if (Is(text, s)) return false;
                }
                return false;
            }

            private static bool IsName(TSqlParserToken t) =>
                t != null && (t.TokenType == TSqlTokenType.Identifier || t.TokenType == TSqlTokenType.QuotedIdentifier);

            /// <summary>Is the word in a place where only a data type can go?</summary>
            public bool IsTypeContext()
            {
                var p = Prev(1);
                if (p == null) return false;
                if (p.TokenType == TSqlTokenType.Variable) return true; // declare @x int, @p int output
                if (Is(p.Text, "returns")) return true;
                if (p.TokenType == TSqlTokenType.As)
                {
                    if (PrevIs(2, TSqlTokenType.Variable)) return true; // declare @x as int
                    var f = BeforeOpenParen();
                    return Is(f, "cast") || Is(f, "try_cast");
                }
                if (p.TokenType == TSqlTokenType.LeftParenthesis)
                {
                    var f = _w >= 2 ? Text(_t[_w - 2]) : "";
                    return Is(f, "convert") || Is(f, "try_convert"); // convert(int, x)
                }
                if (IsName(p))
                {
                    var p2 = Prev(2);
                    if (Is(Text(p2), "add") || Is(Text(p2), "column")) return true; // alter table t add c int
                    if (p2 != null && (p2.TokenType == TSqlTokenType.LeftParenthesis || p2.TokenType == TSqlTokenType.Comma))
                        return InTableDefinition();
                }
                return false;
            }

            /// <summary>Inside the column list of CREATE TABLE name ( or DECLARE @t TABLE ( .</summary>
            private bool InTableDefinition()
            {
                int open = OpenParen();
                if (open < 1) return false;
                int k = open - 1;
                if (_t[k].TokenType == TSqlTokenType.Table) return true;
                while (k >= 0 && IsName(_t[k]))
                {
                    k--;
                    if (k >= 0 && _t[k].TokenType == TSqlTokenType.Dot) k--;
                    else break;
                }
                return k >= 0 && k < open - 1 && _t[k].TokenType == TSqlTokenType.Table;
            }

            /// <summary>Is the identifier before '(' a function call (not a table or CTE with a column list)?</summary>
            public bool IsCall()
            {
                var p = Prev(1);
                if (p == null) return true;
                switch (p.TokenType)
                {
                    case TSqlTokenType.Into:
                    case TSqlTokenType.Table:
                    case TSqlTokenType.View:
                    case TSqlTokenType.Function:
                    case TSqlTokenType.Procedure:
                    case TSqlTokenType.Proc:
                    case TSqlTokenType.Trigger:
                    case TSqlTokenType.References:
                    case TSqlTokenType.On:
                    case TSqlTokenType.Insert:
                    case TSqlTokenType.Update:
                    case TSqlTokenType.With:
                    case TSqlTokenType.Merge:
                    case TSqlTokenType.Variable:
                        return false;
                }
                return !IsName(p);
            }

            /// <summary>A non-reserved keyword (lexed as an identifier) in a context where it cannot be a name.</summary>
            public bool IsNonReservedKeyword()
            {
                var w = Word.Text;
                var p = Text(Prev(1));
                var p2 = Text(Prev(2));
                var prevType = Prev(1)?.TokenType ?? TSqlTokenType.None;

                if (Is(p, "set") && SetOptions.Contains(w)) return true;
                if (Is(p, "statistics") && WordIs("io", "time", "xml", "profile")) return true;
                if (Is(p, "transaction") && WordIs("isolation")) return true;
                if (Is(p, "isolation") && WordIs("level")) return true;
                if (Is(p, "read") && WordIs("committed", "uncommitted")) return true;
                if (Is(p, "level") && WordIs("serializable", "snapshot", "repeatable")) return true;
                if ((Is(p, "begin") || Is(p, "end")) && WordIs("try", "catch")) return true;
                if ((Is(p, "cross") || Is(p, "outer")) && WordIs("apply")) return true;
                if (Is(p, "fetch") && WordIs("next", "first", "prior", "last", "absolute", "relative")) return true;
                if ((Is(p, "when") || Is(p, "not")) && WordIs("matched")) return true;
                if (Is(p, "by") && Is(p2, "matched") && WordIs("target", "source")) return true;
                if (Is(p, "current") && WordIs("row")) return true;
                if (Is(p, "unbounded") && WordIs("preceding", "following")) return true;
                if (Is(p, "between") && WordIs("unbounded") && Is(BeforeOpenParen(), "over")) return true;
                if (prevType == TSqlTokenType.Integer && WordIs("preceding", "following")) return true;
                if (Is(p, "for") && WordIs("xml", "json")) return true;
                if (Is(p, "xml") && Is(p2, "for") && WordIs("auto", "path", "raw", "explicit")) return true;
                if (Is(p, "json") && Is(p2, "for") && WordIs("auto", "path")) return true;
                if ((Is(p, "cursor") || (CursorOptions.Contains(p) && Behind("cursor", 6))) && CursorOptions.Contains(w)) return true;
                if (Is(p, "with") && WithOptions.Contains(w)) return true;
                if (Is(p, "waitfor") && WordIs("delay", "time")) return true;
                if ((prevType == TSqlTokenType.Integer || prevType == TSqlTokenType.Variable) && WordIs("rows", "row")
                    && (Is(p2, "offset") || Is(p2, "next") || Is(p2, "first"))) return true;
                if ((Is(p, "rows") || Is(p, "row")) && WordIs("only")) return true;
                if (WordIs("max") && prevType == TSqlTokenType.LeftParenthesis && Keywords.IsBuiltinType(p2)) return true; // varchar(max)
                if (Is(p, "as") && (Is(p2, "execute") || Is(p2, "exec")) && WordIs("caller", "self", "owner")) return true;
                if (WordIs("throw") && (Prev(1) == null || prevType == TSqlTokenType.Semicolon || Is(p, "begin") || Is(p, "try") || Is(p, "catch") || Is(p, "else"))) return true;
                if (WordIs("after", "instead") && Behind("trigger", 40, "as", "begin")) return true;
                if (WordIs("returns") && prevType == TSqlTokenType.RightParenthesis && Behind("function", 400, "as", "begin")) return true;
                if (WordIs("output", "out")
                    && (prevType == TSqlTokenType.Variable || prevType == TSqlTokenType.Integer || prevType == TSqlTokenType.Numeric
                        || prevType == TSqlTokenType.AsciiStringLiteral || prevType == TSqlTokenType.UnicodeStringLiteral
                        || prevType == TSqlTokenType.Null || (IsName(Prev(1)) && Keywords.IsBuiltinType(p) && Prev(2)?.TokenType == TSqlTokenType.Variable)
                        || (prevType == TSqlTokenType.RightParenthesis && WordIs("output")))) return true;

                var opener = BeforeOpenParen();
                if (Is(opener, "over") && WindowWords.Contains(w)) return true;
                if (Is(opener, "with") && HintWords.Contains(w) && (prevType == TSqlTokenType.LeftParenthesis || prevType == TSqlTokenType.Comma)) return true;
                if (Is(opener, "option") && QueryHintWords.Contains(w)) return true;
                return false;
            }
        }
    }
}
