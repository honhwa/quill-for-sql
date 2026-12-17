using System.Collections.Generic;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;

namespace Quill.Core.Compare
{
    /// <summary>
    /// Whether two versions of a script differ only in ways that do not change what it does: comments, white
    /// space, letter case outside strings (as on a case-insensitive collation), [brackets] or "quotes" around
    /// names, and semicolons between statements. String literals must match, but for their line ends (CRLF or LF)
    /// and spaces at the end of their lines: dynamic SQL saved from another editor differs only in those.
    /// </summary>
    public static class Cosmetic
    {
        public static bool Same(string a, string b, int version = 170)
        {
            if (a == null || b == null) return a == b;
            if (a == b) return true;
            var x = Key(a, version);
            var y = Key(b, version);
            if (x.Count != y.Count) return false;
            for (int i = 0; i < x.Count; i++)
                if (x[i] != y[i]) return false;
            return true;
        }

        /// <summary>The tokens that matter, each as it compares.</summary>
        private static List<string> Key(string text, int version)
        {
            var key = new List<string>();
            foreach (var t in SqlScript.Lex(text, version))
            {
                switch (t.TokenType)
                {
                    case TSqlTokenType.WhiteSpace:
                    case TSqlTokenType.SingleLineComment:
                    case TSqlTokenType.MultilineComment:
                    case TSqlTokenType.Semicolon:
                    case TSqlTokenType.EndOfFile:
                        continue;
                    case TSqlTokenType.AsciiStringLiteral:
                    case TSqlTokenType.UnicodeStringLiteral:
                        key.Add(LineEnds.Replace(t.Text ?? "", "\n"));
                        break;
                    case TSqlTokenType.QuotedIdentifier:
                        key.Add(Unquote(t.Text).ToUpperInvariant());
                        break;
                    default:
                        key.Add((t.Text ?? "").ToUpperInvariant());
                        break;
                }
            }
            return key;
        }

        /// <summary>A line end in a string, with the spaces and tabs before it.</summary>
        private static readonly Regex LineEnds = new Regex(@"[ \t]*(\r\n|\r|\n)", RegexOptions.Compiled);

        private static string Unquote(string name)
        {
            if (name.Length >= 2 && name[0] == '[' && name[name.Length - 1] == ']') return name.Substring(1, name.Length - 2).Replace("]]", "]");
            if (name.Length >= 2 && name[0] == '"' && name[name.Length - 1] == '"') return name.Substring(1, name.Length - 2).Replace("\"\"", "\"");
            return name;
        }

        /// <summary>A line as it compares when cosmetic differences are ignored: white space runs as one, case ignored.</summary>
        public static string LineKey(string line)
        {
            var chars = new char[line.Length];
            int n = 0;
            bool space = false;
            foreach (char ch in line)
            {
                if (char.IsWhiteSpace(ch))
                {
                    space = n > 0;
                    continue;
                }
                if (space) chars[n++] = ' ';
                space = false;
                chars[n++] = char.ToUpperInvariant(ch);
            }
            return new string(chars, 0, n);
        }
    }
}
