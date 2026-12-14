using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Quill.Core.Settings;

namespace Quill.Core.Completion
{
    /// <summary>A placeholder in an expanded snippet, in document offsets after the edit.</summary>
    public sealed class SnippetField
    {
        public string Name { get; set; } = "";
        public int Start { get; set; }
        public int Length { get; set; }
        public override string ToString() => $"{Name} [{Start}+{Length}]";
    }

    /// <summary>A snippet ready to insert: the replacement, where the caret goes, and the placeholders.</summary>
    public sealed class SnippetExpansion
    {
        /// <summary>The replaced span of the original document (the shortcut).</summary>
        public int Start { get; set; }
        public int Length { get; set; }
        public string NewText { get; set; } = "";
        /// <summary>Caret offset after the edit: the first placeholder, else $end$, else the end of the text.</summary>
        public int Caret { get; set; }
        /// <summary>Characters to select from <see cref="Caret"/> (the first placeholder's text), 0 for none.</summary>
        public int SelectionLength { get; set; }
        /// <summary>Every placeholder occurrence, in document order (same-named ones repeat).</summary>
        public IReadOnlyList<SnippetField> Fields { get; set; } = Array.Empty<SnippetField>();
        /// <summary>The $end$ offset after the edit (the end of the inserted text when the body has none).</summary>
        public int End { get; set; }

        /// <summary>The document with the expansion applied.</summary>
        public string ApplyTo(string text) => text.Substring(0, Start) + NewText + text.Substring(Start + Length);

        public override string ToString() => $"[{Start}+{Length}] {NewText}";
    }

    /// <summary>
    /// Turns a snippet body into the text to insert. Markers:
    /// <list type="bullet">
    /// <item><c>$end$</c> (or SQL Complete's <c>$CARET$</c>): where the caret goes;</item>
    /// <item><c>$selected$</c> (or <c>$SELECTEDTEXT$</c>): the selected text;</item>
    /// <item><c>$name$</c>: a placeholder inserted as "name"; <c>$name:text$</c> gives it a default. Every occurrence
    /// of a name gets the same text (the first default given for it);</item>
    /// <item><c>$$</c>: a literal dollar sign. A <c>$</c> that does not start a marker is kept as is.</item>
    /// </list>
    /// Lines follow the document's newline style; lines after the first get the indentation of the line the
    /// snippet goes on, and each leading tab of a body line becomes one indent unit of the profile.
    /// </summary>
    public static class SnippetExpander
    {
        private static readonly System.Text.RegularExpressions.Regex Word = new System.Text.RegularExpressions.Regex(@"[A-Za-z_][A-Za-z0-9_]*");

        /// <summary>
        /// Keywords, functions and types the snippet itself wrote follow the profile's case, as if typed
        /// ("select * from" becomes "SELECT * FROM" with upper-case keywords). Field values and the selected
        /// text are left as they are. Only the case changes, so offsets stay valid. Hosts ask for this when
        /// keyword case while typing is on (formatting.formatWordsWhileTyping).
        /// </summary>
        private static string Recase(string text, List<(int Start, int End)> written, FormatProfile profile, int sqlVersion)
        {
            if (profile == null || written.Count == 0) return text;
            var typing = new Formatting.TypingCase(profile, sqlVersion <= 0 ? 170 : sqlVersion);
            var probe = new StringBuilder(text).Append(' ');
            bool changed = false;
            foreach (var (from, to) in written)
            {
                foreach (System.Text.RegularExpressions.Match m in Word.Matches(text.Substring(from, to - from)))
                {
                    int end = from + m.Index + m.Length;
                    if (!Formatting.TypingCase.IsDelimiter(probe[end])) continue;
                    if (from + m.Index > 0 && (char.IsLetterOrDigit(probe[from + m.Index - 1]) || probe[from + m.Index - 1] == '_')) continue;
                    var edit = typing.WordBeforeCaret(probe.ToString(), end + 1);
                    if (edit == null || edit.Value.Length != edit.Value.NewText.Length) continue;
                    for (int k = 0; k < edit.Value.Length; k++) probe[edit.Value.Start + k] = edit.Value.NewText[k];
                    changed = true;
                }
            }
            return changed ? probe.ToString(0, text.Length) : text;
        }

        private enum SegKind { Text, Field, End, Selected }

        private struct Segment
        {
            public SegKind Kind;
            public string Text;
            public string Name;
            public string Default;
        }

        /// <summary>Replaces [start, start + length) of <paramref name="text"/> with the expanded snippet.</summary>
        public static SnippetExpansion Expand(Snippet snippet, string text, int start, int length, FormatProfile profile, string selectedText = null, bool recase = false, int sqlVersion = 170)
        {
            text = text ?? "";
            start = Math.Max(0, Math.Min(start, text.Length));
            length = Math.Max(0, Math.Min(length, text.Length - start));
            string eol = DocEol(text);
            string baseIndent = LineIndent(text, start);
            var options = profile?.Text ?? new TextOptions();
            string unit = options.UseTabs ? "\t" : new string(' ', Math.Max(1, options.IndentSize));

            var lines = Normalize(snippet?.Body).Split('\n');
            var parsed = new List<Segment>[lines.Length];
            var tabs = new int[lines.Length];
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                int t = 0;
                while (t < lines[i].Length && lines[i][t] == '\t') t++;
                tabs[i] = t;
                parsed[i] = Parse(lines[i].Substring(t));
                foreach (var seg in parsed[i])
                    if (seg.Kind == SegKind.Field && seg.Default != null && !defaults.ContainsKey(seg.Name)) defaults[seg.Name] = seg.Default;
            }

            var sb = new StringBuilder();
            var written = new List<(int Start, int End)>();
            var fields = new List<SnippetField>();
            int end = -1;
            string selected = Normalize(selectedText);
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append(eol);
                // Blank body lines stay blank: no trailing whitespace.
                if (parsed[i].Count == 0) continue;
                string indent = (i > 0 ? baseIndent : "") + Repeat(unit, tabs[i]);
                sb.Append(i > 0 ? indent : Repeat(unit, tabs[i]));
                foreach (var seg in parsed[i])
                {
                    switch (seg.Kind)
                    {
                        case SegKind.Text:
                            written.Add((sb.Length, sb.Length + seg.Text.Length));
                            sb.Append(seg.Text);
                            break;
                        case SegKind.End:
                            if (end < 0) end = sb.Length;
                            break;
                        case SegKind.Selected:
                            sb.Append(selected.Replace("\n", eol + indent));
                            break;
                        case SegKind.Field:
                            string value = defaults.TryGetValue(seg.Name, out var d) ? d : seg.Name;
                            fields.Add(new SnippetField { Name = seg.Name, Start = start + sb.Length, Length = value.Length });
                            sb.Append(value);
                            break;
                    }
                }
            }

            string newText = recase ? Recase(sb.ToString(), written, profile, sqlVersion) : sb.ToString();
            var result = new SnippetExpansion
            {
                Start = start,
                Length = length,
                NewText = newText,
                Fields = fields,
                End = start + (end >= 0 ? end : newText.Length),
            };
            if (fields.Count > 0)
            {
                result.Caret = fields[0].Start;
                result.SelectionLength = fields[0].Length;
            }
            else
            {
                result.Caret = result.End;
            }
            return result;
        }

        /// <summary>The body as it would be inserted at the start of an empty line, with "\n" line breaks (for tooltips).</summary>
        public static string Preview(Snippet snippet, FormatProfile profile) =>
            Expand(snippet, "\n", 0, 0, profile).NewText;

        /// <summary>Placeholder names in order of first appearance.</summary>
        public static List<string> FieldNames(Snippet snippet)
        {
            var names = new List<string>();
            foreach (var line in Normalize(snippet?.Body).Split('\n'))
                foreach (var seg in Parse(line))
                    if (seg.Kind == SegKind.Field && !names.Contains(seg.Name, StringComparer.OrdinalIgnoreCase)) names.Add(seg.Name);
            return names;
        }

        private static List<Segment> Parse(string s)
        {
            var result = new List<Segment>();
            var text = new StringBuilder();

            void Flush()
            {
                if (text.Length == 0) return;
                result.Add(new Segment { Kind = SegKind.Text, Text = text.ToString() });
                text.Clear();
            }

            int i = 0;
            while (i < s.Length)
            {
                char ch = s[i];
                if (ch != '$')
                {
                    text.Append(ch);
                    i++;
                    continue;
                }
                if (i + 1 < s.Length && s[i + 1] == '$')
                {
                    text.Append('$');
                    i += 2;
                    continue;
                }
                int j = i + 1;
                while (j < s.Length && (char.IsLetter(s[j]) || s[j] == '_' || (j > i + 1 && char.IsDigit(s[j])))) j++;
                if (j == i + 1 || j >= s.Length || (s[j] != '$' && s[j] != ':'))
                {
                    // "$action", "$5": not a marker.
                    text.Append('$');
                    i++;
                    continue;
                }
                string name = s.Substring(i + 1, j - i - 1);
                string def = null;
                if (s[j] == ':')
                {
                    int close = s.IndexOf('$', j + 1);
                    if (close < 0)
                    {
                        text.Append('$');
                        i++;
                        continue;
                    }
                    def = s.Substring(j + 1, close - j - 1);
                    j = close;
                }
                Flush();
                if (def == null && (Is(name, "end") || Is(name, "caret"))) result.Add(new Segment { Kind = SegKind.End });
                else if (def == null && (Is(name, "selected") || Is(name, "selectedtext"))) result.Add(new Segment { Kind = SegKind.Selected });
                else result.Add(new Segment { Kind = SegKind.Field, Name = name, Default = def });
                i = j + 1;
            }
            Flush();
            return result;
        }

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string Normalize(string s) => (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

        private static string Repeat(string unit, int count)
        {
            if (count <= 0) return "";
            var sb = new StringBuilder(unit.Length * count);
            for (int i = 0; i < count; i++) sb.Append(unit);
            return sb.ToString();
        }

        /// <summary>CRLF unless the document already uses bare LF (an empty document gets CRLF).</summary>
        internal static string DocEol(string text) => text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n";

        /// <summary>The whitespace at the start of the line that contains <paramref name="pos"/>.</summary>
        internal static string LineIndent(string text, int pos)
        {
            int ls = Math.Min(pos, text.Length);
            while (ls > 0 && text[ls - 1] != '\n' && text[ls - 1] != '\r') ls--;
            int e = ls;
            while (e < text.Length && e < pos && (text[e] == ' ' || text[e] == '\t')) e++;
            return text.Substring(ls, e - ls);
        }
    }
}
