using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Reads code snippets in the Visual Studio .snippet XML format, which dbForge SQL Complete uses for its own and
    /// its users' snippets (with or without the VS namespace). Literal defaults become <c>$name:default$</c>,
    /// SQL Complete's <c>$CARET$</c> becomes <c>$end$</c> and <c>$SELECTEDTEXT$</c> becomes <c>$selected$</c>; the
    /// code itself is kept as written.
    /// </summary>
    public static class SnippetImporter
    {
        /// <summary>The snippets in one .snippet file (a file may hold several). Throws on malformed XML.</summary>
        public static List<Snippet> Import(string xml)
        {
            var doc = XDocument.Parse(xml ?? "");
            var result = new List<Snippet>();
            foreach (var snippet in doc.Descendants().Where(e => e.Name.LocalName == "CodeSnippet"))
            {
                var header = Child(snippet, "Header");
                string title = Text(Child(header, "Title"));
                string shortcut = Text(Child(header, "Shortcut"));
                if (string.IsNullOrWhiteSpace(shortcut)) shortcut = title;
                shortcut = new string((shortcut ?? "").Where(ch => char.IsLetterOrDigit(ch) || ch == '_').ToArray());
                var body = Child(snippet, "Snippet");
                var code = Child(body, "Code");
                if (shortcut.Length == 0 || code == null) continue;

                var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var declarations = Child(body, "Declarations");
                if (declarations != null)
                {
                    foreach (var literal in declarations.Elements().Where(e => e.Name.LocalName == "Literal" || e.Name.LocalName == "Object"))
                    {
                        string id = Text(Child(literal, "ID"));
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        defaults[id.Trim()] = Text(Child(literal, "Default"));
                    }
                }

                string description = Text(Child(header, "Description"));
                result.Add(new Snippet
                {
                    Shortcut = shortcut,
                    Description = string.IsNullOrWhiteSpace(description) ? title ?? "" : description.Trim(),
                    Body = ConvertCode(code.Value, defaults),
                });
            }
            return result;
        }

        /// <summary>
        /// Rewrites the markers of a .snippet body into Quill's: the first occurrence of each declared literal carries
        /// its default (when it differs from the name), $CARET$ / $end$ and $SELECTEDTEXT$ / $selected$ map across.
        /// </summary>
        internal static string ConvertCode(string code, IDictionary<string, string> defaults)
        {
            code = (code ?? "").Replace("\r\n", "\n").Replace('\r', '\n').TrimStart('\n').TrimEnd('\n', ' ', '\t');
            var sb = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int i = 0;
            while (i < code.Length)
            {
                char ch = code[i];
                if (ch != '$')
                {
                    sb.Append(ch);
                    i++;
                    continue;
                }
                if (i + 1 < code.Length && code[i + 1] == '$')
                {
                    sb.Append("$$");
                    i += 2;
                    continue;
                }
                int j = i + 1;
                while (j < code.Length && (char.IsLetterOrDigit(code[j]) || code[j] == '_')) j++;
                if (j == i + 1 || j >= code.Length || code[j] != '$' || char.IsDigit(code[i + 1]))
                {
                    // A dollar sign that is not a marker ("$action"): Quill keeps those as they are.
                    sb.Append('$');
                    i++;
                    continue;
                }
                string name = code.Substring(i + 1, j - i - 1);
                i = j + 1;
                if (Is(name, "CARET") || Is(name, "end")) sb.Append("$end$");
                else if (Is(name, "SELECTEDTEXT") || Is(name, "selected")) sb.Append("$selected$");
                else if (seen.Add(name) && defaults != null && defaults.TryGetValue(name, out var d) && d != null && d != name && d.IndexOf('$') < 0 && d.IndexOf('\n') < 0)
                    sb.Append('$').Append(name).Append(':').Append(d).Append('$');
                else sb.Append('$').Append(name).Append('$');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Adds imported snippets to a list: an imported shortcut replaces an existing one with the same name
        /// (case-insensitive), new ones go at the end. Returns how many were replaced.
        /// </summary>
        public static int Merge(List<Snippet> into, IEnumerable<Snippet> imported)
        {
            int replaced = 0;
            foreach (var s in imported)
            {
                int at = into.FindIndex(x => string.Equals(x.Shortcut, s.Shortcut, StringComparison.OrdinalIgnoreCase));
                if (at >= 0)
                {
                    into[at] = s;
                    replaced++;
                }
                else into.Add(s);
            }
            return replaced;
        }

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static XElement Child(XElement e, string localName) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == localName);

        private static string Text(XElement e) => e?.Value;
    }
}
