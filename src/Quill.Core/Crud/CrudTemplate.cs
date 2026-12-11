using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.Core.Crud
{
    /// <summary>
    /// The StringTemplate subset SQL Complete's CRUD templates use:
    /// <c>$name$</c>, <c>$name; format="id"$</c>, <c>$if(name)$</c>, <c>$if(!name)$</c>, <c>$else$</c>, <c>$endif$</c>.
    /// A <c>$word$</c> that is not a known placeholder stays as it is, so a dollar sign in SQL is safe.
    /// Whitespace rules (as in Mustache): a line holding only control tags disappears; a line holding only a
    /// placeholder disappears when the value is empty, and a multi-line value gets the placeholder's indentation.
    /// </summary>
    public static class CrudTemplate
    {
        private static readonly Regex Tag = new Regex(
            @"\$(?:if\((?<neg>!)?\s*(?<cond>[A-Za-z_]\w*)\s*\)|(?<else>else)|(?<endif>endif)|(?<name>[A-Za-z_]\w*)(?:\s*;\s*format\s*=\s*""(?<fmt>[^""]*)"")?)\$",
            RegexOptions.Compiled);

        private enum Kind { Text, Value, If, Else, EndIf }

        private sealed class Token
        {
            public Kind Kind;
            public string Text;
            public string Name;
            public string Format;
            public bool Negate;
            /// <summary>A placeholder alone on its line: the line's indentation and line break.</summary>
            public bool Standalone;
            public string Indent;
            public string LineBreak;
        }

        private abstract class Node { }

        private sealed class TextNode : Node
        {
            public string Text;
        }

        private sealed class ValueNode : Node
        {
            public Token Tag;
        }

        private sealed class IfNode : Node
        {
            public string Condition;
            public bool Negate;
            public readonly List<Node> Then = new List<Node>();
            public readonly List<Node> Else = new List<Node>();
        }

        /// <summary>
        /// Renders a template. Values are strings or booleans; names are case-insensitive. <c>format="id"</c>
        /// brackets a name per <paramref name="bracketing"/>, <c>format="string"</c> also doubles single quotes
        /// (for names inside N'...'), <c>format="quoted"</c> always brackets.
        /// </summary>
        public static string Render(string template, IDictionary<string, object> values, IdentifierBracketing bracketing)
        {
            var vars = new Dictionary<string, object>(values ?? new Dictionary<string, object>(), StringComparer.OrdinalIgnoreCase);
            var tokens = Tokenize((template ?? "").Replace("\r\n", "\n"), vars);
            var root = Build(tokens);
            var sb = new StringBuilder();
            RenderNodes(root, vars, bracketing, sb);
            return sb.ToString();
        }

        /// <summary>Renders one placeholder value with a format ("id", "string", "quoted" or none).</summary>
        public static string ApplyFormat(string value, string format, IdentifierBracketing bracketing)
        {
            if (string.IsNullOrEmpty(value) || string.IsNullOrEmpty(format)) return value ?? "";
            switch (format.Trim().ToLowerInvariant())
            {
                case "id":
                    return Identifiers.Format(value, bracketing);
                case "quoted":
                    return Identifiers.Quote(value);
                case "string":
                    return Identifiers.Format(value, bracketing).Replace("'", "''");
                default:
                    return value;
            }
        }

        // ------------------------------------------------------------------ parsing

        private static List<Token> Tokenize(string template, Dictionary<string, object> vars)
        {
            var tokens = new List<Token>();
            int pos = 0;
            while (pos < template.Length)
            {
                int nl = template.IndexOf('\n', pos);
                int end = nl < 0 ? template.Length : nl;
                string line = template.Substring(pos, end - pos);
                string lineBreak = nl < 0 ? "" : "\n";
                TokenizeLine(line, lineBreak, vars, tokens);
                pos = nl < 0 ? template.Length : nl + 1;
            }
            return tokens;
        }

        private static void TokenizeLine(string line, string lineBreak, Dictionary<string, object> vars, List<Token> tokens)
        {
            var tags = new List<(Match m, Token t)>();
            foreach (Match m in Tag.Matches(line))
            {
                var t = ToToken(m, vars);
                if (t != null) tags.Add((m, t));
            }

            if (tags.Count > 0)
            {
                // Is the rest of the line whitespace?
                var rest = new StringBuilder();
                int at = 0;
                foreach (var (m, _) in tags)
                {
                    rest.Append(line, at, m.Index - at);
                    at = m.Index + m.Length;
                }
                rest.Append(line, at, line.Length - at);
                if (rest.ToString().Trim().Length == 0)
                {
                    bool allControl = tags.TrueForAll(x => x.t.Kind != Kind.Value);
                    if (allControl)
                    {
                        foreach (var (_, t) in tags) tokens.Add(t);
                        return;
                    }
                    if (tags.Count == 1)
                    {
                        var t = tags[0].t;
                        t.Standalone = true;
                        t.Indent = line.Substring(0, tags[0].m.Index);
                        t.LineBreak = lineBreak;
                        tokens.Add(t);
                        return;
                    }
                }
            }

            int p = 0;
            foreach (var (m, t) in tags)
            {
                if (m.Index > p) tokens.Add(new Token { Kind = Kind.Text, Text = line.Substring(p, m.Index - p) });
                tokens.Add(t);
                p = m.Index + m.Length;
            }
            if (p < line.Length) tokens.Add(new Token { Kind = Kind.Text, Text = line.Substring(p) });
            if (lineBreak.Length > 0) tokens.Add(new Token { Kind = Kind.Text, Text = lineBreak });
        }

        private static Token ToToken(Match m, Dictionary<string, object> vars)
        {
            if (m.Groups["cond"].Success)
                return new Token { Kind = Kind.If, Name = m.Groups["cond"].Value, Negate = m.Groups["neg"].Success };
            if (m.Groups["else"].Success) return new Token { Kind = Kind.Else };
            if (m.Groups["endif"].Success) return new Token { Kind = Kind.EndIf };
            string name = m.Groups["name"].Value;
            if (!vars.ContainsKey(name)) return null; // not a placeholder: keep the text
            return new Token { Kind = Kind.Value, Name = name, Format = m.Groups["fmt"].Success ? m.Groups["fmt"].Value : null };
        }

        private static List<Node> Build(List<Token> tokens)
        {
            var root = new List<Node>();
            var stack = new Stack<(IfNode node, bool inElse)>();
            List<Node> Current() => stack.Count == 0 ? root : stack.Peek().inElse ? stack.Peek().node.Else : stack.Peek().node.Then;

            foreach (var t in tokens)
            {
                switch (t.Kind)
                {
                    case Kind.Text:
                        Current().Add(new TextNode { Text = t.Text });
                        break;
                    case Kind.Value:
                        Current().Add(new ValueNode { Tag = t });
                        break;
                    case Kind.If:
                        var node = new IfNode { Condition = t.Name, Negate = t.Negate };
                        Current().Add(node);
                        stack.Push((node, false));
                        break;
                    case Kind.Else:
                        if (stack.Count > 0) stack.Push((stack.Pop().node, true));
                        break;
                    case Kind.EndIf:
                        if (stack.Count > 0) stack.Pop();
                        break;
                }
            }
            return root;
        }

        // ------------------------------------------------------------------ rendering

        private static void RenderNodes(List<Node> nodes, Dictionary<string, object> vars, IdentifierBracketing bracketing, StringBuilder sb)
        {
            foreach (var n in nodes)
            {
                switch (n)
                {
                    case TextNode text:
                        sb.Append(text.Text);
                        break;
                    case ValueNode value:
                        RenderValue(value.Tag, vars, bracketing, sb);
                        break;
                    case IfNode branch:
                        bool on = IsTrue(vars.TryGetValue(branch.Condition, out var v) ? v : null);
                        if (branch.Negate) on = !on;
                        RenderNodes(on ? branch.Then : branch.Else, vars, bracketing, sb);
                        break;
                }
            }
        }

        private static void RenderValue(Token tag, Dictionary<string, object> vars, IdentifierBracketing bracketing, StringBuilder sb)
        {
            vars.TryGetValue(tag.Name, out var raw);
            string value = raw is bool b ? (b ? "true" : "") : raw?.ToString() ?? "";
            value = ApplyFormat(value.Replace("\r\n", "\n"), tag.Format, bracketing);
            if (!tag.Standalone)
            {
                sb.Append(value);
                return;
            }
            if (value.Trim().Length == 0) return;
            var lines = value.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append('\n');
                if (lines[i].Length > 0) sb.Append(tag.Indent);
                sb.Append(lines[i]);
            }
            sb.Append(tag.LineBreak);
        }

        private static bool IsTrue(object value)
        {
            switch (value)
            {
                case null: return false;
                case bool b: return b;
                case string s: return s.Trim().Length > 0;
                default: return true;
            }
        }
    }
}
