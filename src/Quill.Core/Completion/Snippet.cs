using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Quill.Core.Json;

namespace Quill.Core.Completion
{
    /// <summary>Where a snippet is offered in the completion list.</summary>
    public enum SnippetContext
    {
        /// <summary>Where a statement can start (the default).</summary>
        Statement,
        /// <summary>Where an expression can start: select lists, conditions, SET values.</summary>
        Expression,
        /// <summary>Both of the above.</summary>
        Any,
    }

    /// <summary>
    /// A code snippet: typing <see cref="Shortcut"/> offers it in the completion list, and committing it inserts
    /// <see cref="Body"/>. Body markers: <c>$end$</c> (caret), <c>$selected$</c> (the selected text),
    /// <c>$name$</c> / <c>$name:default$</c> (placeholders) and <c>$$</c> (a literal dollar sign); a tab at the
    /// start of a body line is one indent level. See <see cref="SnippetExpander"/>.
    /// </summary>
    public sealed class Snippet
    {
        public string Shortcut { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>The text to insert, lines separated by "\n".</summary>
        public string Body { get; set; } = "";
        public SnippetContext Context { get; set; }

        public Snippet()
        {
        }

        public Snippet(string shortcut, string description, string body, SnippetContext context = SnippetContext.Statement)
        {
            Shortcut = shortcut;
            Description = description;
            Body = body;
            Context = context;
        }

        /// <summary>Offered at a position of this kind (Statement or Expression)?</summary>
        public bool FitsIn(SnippetContext place) => Context == SnippetContext.Any || Context == place;

        public override string ToString() => Shortcut;
    }

    /// <summary>
    /// The snippets.json file: <c>{ "snippets": [ { "shortcut", "description", "body", "context" } ] }</c>.
    /// A body is a string or an array of lines. Comments and trailing commas are allowed, like settings.json.
    /// </summary>
    public static class SnippetFile
    {
        /// <summary>Reads snippets.json text. Entries without a shortcut or body are skipped. Throws <see cref="JsonException"/> on bad JSON.</summary>
        public static List<Snippet> Parse(string json)
        {
            var root = JsonNode.Parse(json);
            var array = root as JsonArray ?? (root as JsonObject)?["snippets"] as JsonArray;
            if (array == null)
            {
                if (root is JsonObject o && o["snippets"] == null) return new List<Snippet>();
                throw new JsonException("Expected { \"snippets\": [ ... ] }");
            }
            var result = new List<Snippet>();
            foreach (var node in array)
            {
                if (!(node is JsonObject item)) continue;
                var s = new Snippet
                {
                    Shortcut = (Text(item["shortcut"]) ?? "").Trim(),
                    Description = Text(item["description"]) ?? "",
                    Body = BodyOf(item["body"]),
                    Context = ContextOf(Text(item["context"])),
                };
                if (s.Shortcut.Length == 0 || string.IsNullOrEmpty(s.Body)) continue;
                result.Add(s);
            }
            return result;
        }

        /// <summary>
        /// Writes snippets.json: a comment that explains the format, then one object per snippet. Multi-line bodies
        /// are written as arrays of lines so the file stays readable.
        /// </summary>
        public static string Write(IEnumerable<Snippet> snippets)
        {
            var sb = new StringBuilder();
            foreach (var line in Header) sb.Append("// ").Append(line).Append('\n');
            sb.Append("{\n  \"snippets\": [");
            bool first = true;
            foreach (var s in snippets ?? Enumerable.Empty<Snippet>())
            {
                sb.Append(first ? "\n" : ",\n");
                first = false;
                sb.Append("    {\n");
                sb.Append("      \"shortcut\": ").Append(Quote(s.Shortcut)).Append(",\n");
                sb.Append("      \"description\": ").Append(Quote(s.Description)).Append(",\n");
                if (s.Context != SnippetContext.Statement)
                    sb.Append("      \"context\": ").Append(Quote(JsonBinder.EnumName(s.Context))).Append(",\n");
                var lines = Lines(s.Body);
                if (lines.Count == 1)
                {
                    sb.Append("      \"body\": ").Append(Quote(lines[0])).Append('\n');
                }
                else
                {
                    sb.Append("      \"body\": [\n");
                    for (int i = 0; i < lines.Count; i++)
                        sb.Append("        ").Append(Quote(lines[i])).Append(i + 1 < lines.Count ? ",\n" : "\n");
                    sb.Append("      ]\n");
                }
                sb.Append("    }");
            }
            sb.Append(first ? "]\n}\n" : "\n  ]\n}\n");
            return sb.ToString();
        }

        private static readonly string[] Header =
        {
            "Quill snippets. Type a shortcut where a statement can start and pick it from the completion list",
            "(Tab or Enter). This file is reloaded when it is saved; delete it to get the built-in set back.",
            "",
            "  shortcut     what you type (matched like any list item, camel humps included: \"ct\" finds CreateTable)",
            "  description  shown in the list's tooltip",
            "  body         the text inserted: a string, or an array of lines",
            "  context      \"statement\" (default), \"expression\" (select lists, conditions) or \"any\"",
            "",
            "Body markers:",
            "  $end$            where the caret goes",
            "  $name$           a placeholder, inserted as \"name\"; the first one is selected, Tab moves to the next",
            "  $name:default$   a placeholder with its own default text",
            "  $selected$       the selected text, if any",
            "  $$               a literal $",
            "A tab at the start of a body line is one indent level (a tab or spaces, as the profile says).",
            "Lines after the first follow the indentation of the line the snippet is inserted on.",
        };

        private static string Quote(string s) => new JsonString(s ?? "").ToJson(false);

        private static List<string> Lines(string body) =>
            (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();

        private static string Text(JsonNode n) => n is JsonString s ? s.Value : n == null || n is JsonNull ? null : n.ToJson(false);

        private static string BodyOf(JsonNode n)
        {
            if (n is JsonArray a) return string.Join("\n", a.Select(x => Text(x) ?? ""));
            return (Text(n) ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private static SnippetContext ContextOf(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return SnippetContext.Statement;
            foreach (SnippetContext c in Enum.GetValues(typeof(SnippetContext)))
                if (string.Equals(c.ToString(), s.Trim(), StringComparison.OrdinalIgnoreCase)) return c;
            if (string.Equals(s.Trim(), "anywhere", StringComparison.OrdinalIgnoreCase)) return SnippetContext.Any;
            return SnippetContext.Statement;
        }
    }
}
