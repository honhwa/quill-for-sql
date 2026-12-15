using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Quill.Core.Completion
{
    /// <summary>Turns SQL from the editor into a snippet body (Quill > New Snippet from Selection).</summary>
    public static class SnippetBody
    {
        private static readonly HashSet<string> StatementStarts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "select", "insert", "update", "delete", "merge", "with", "declare", "set", "if", "while", "begin", "end",
            "create", "alter", "drop", "truncate", "exec", "execute", "use", "print", "raiserror", "throw", "return",
            "open", "fetch", "close", "deallocate", "commit", "rollback", "save", "grant", "revoke", "deny", "go",
            "waitfor", "break", "continue", "goto", "backup", "restore", "dbcc", "bulk", "enable", "disable",
        };

        /// <summary>
        /// The body for <paramref name="text"/>: blank lines at either end and trailing spaces go, the indent
        /// all lines share goes, each remaining <paramref name="indentSize"/> columns of a line's indent become a
        /// tab (one indent level wherever the snippet is inserted), and a $ that would read as a marker becomes $$.
        /// </summary>
        public static string FromText(string text, int tabSize = 4, int indentSize = 4)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (tabSize < 1) tabSize = 4;
            if (indentSize < 1) indentSize = 4;
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count == 0) return "";

            int shared = lines.Where(l => l.Length > 0).Min(l => Indent(l, tabSize, out _));
            var sb = new StringBuilder();
            for (int n = 0; n < lines.Count; n++)
            {
                if (n > 0) sb.Append('\n');
                string line = lines[n];
                if (line.Length == 0) continue;
                int columns = Indent(line, tabSize, out int chars) - shared;
                sb.Append('\t', columns / indentSize).Append(' ', columns % indentSize);
                sb.Append(Escape(line.Substring(chars)));
            }
            return sb.ToString();
        }

        /// <summary>Where a snippet of this SQL should be offered: where a statement starts, or anywhere.</summary>
        public static SnippetContext GuessContext(string body)
        {
            var s = (body ?? "").TrimStart();
            int end = 0;
            while (end < s.Length && (char.IsLetter(s[end]) || s[end] == '_')) end++;
            return end > 0 && StatementStarts.Contains(s.Substring(0, end)) ? SnippetContext.Statement : SnippetContext.Any;
        }

        /// <summary>The width of a line's leading spaces and tabs in columns, and how many characters they are.</summary>
        private static int Indent(string line, int tabSize, out int chars)
        {
            int col = 0, i = 0;
            for (; i < line.Length && (line[i] == ' ' || line[i] == '\t'); i++)
                col = line[i] == '\t' ? (col / tabSize + 1) * tabSize : col + 1;
            chars = i;
            return col;
        }

        /// <summary>Doubles each $ that would start a marker ($$, $name$, $name:text$); $action and $5 stay as they are.</summary>
        private static string Escape(string s)
        {
            if (s.IndexOf('$') < 0) return s;
            var sb = new StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                sb.Append(ch);
                if (ch != '$') continue;
                int j = i + 1;
                while (j < s.Length && (char.IsLetter(s[j]) || s[j] == '_' || (j > i + 1 && char.IsDigit(s[j])))) j++;
                bool marker = (j < s.Length && s[j] == '$') || (j > i + 1 && j < s.Length && s[j] == ':' && s.IndexOf('$', j + 1) >= 0);
                if (marker) sb.Append('$');
            }
            return sb.ToString();
        }
    }
}
