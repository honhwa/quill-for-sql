using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Quill.Core.Json;

namespace Quill.Settings.Model
{
    /// <summary>
    /// Changes values in a JSON (with comments) document by editing its text, so everything else stays as it
    /// was written: comments, key order, unknown keys, indentation and line endings. A value that is there is
    /// replaced in place; a missing key is added at the end of its object, with any missing objects around it.
    /// </summary>
    public sealed class JsonTextEditor
    {
        private readonly HashSet<JsonNode> _built = new HashSet<JsonNode>();

        public JsonTextEditor(string text)
        {
            Text = string.IsNullOrWhiteSpace(text) ? "{}" : text;
        }

        public string Text { get; private set; }

        private string NewLine => Text.Contains("\r\n") ? "\r\n" : "\n";

        /// <summary>The value at a path (keys compared ignoring case, as Quill reads them), or null.</summary>
        public JsonNode Get(IReadOnlyList<string> path)
        {
            JsonNode node = JsonNode.Parse(Text);
            foreach (var key in path)
            {
                if (!(node is JsonObject o)) return null;
                node = o[key];
                if (node == null) return null;
            }
            return node;
        }

        public void Set(IReadOnlyList<string> path, JsonNode value)
        {
            if (path == null || path.Count == 0) throw new ArgumentException("Empty path", nameof(path));
            var root = new SpanParser(Text).ParseDocument();
            if (root.Kind != SpanKind.Object) throw new FormatException("The file does not hold a JSON object.");
            var obj = root;
            for (int i = 0; i < path.Count; i++)
            {
                var member = obj.Members.LastOrDefault(m => string.Equals(m.Key, path[i], StringComparison.OrdinalIgnoreCase));
                if (member == null)
                {
                    InsertMember(obj, path[i], Nest(path, i + 1, value));
                    return;
                }
                if (i == path.Count - 1 || member.Value.Kind != SpanKind.Object)
                {
                    Replace(member.Value, i == path.Count - 1 ? value : Nest(path, i + 1, value), LineIndent(member.KeyStart));
                    return;
                }
                obj = member.Value;
            }
        }

        /// <summary>{ path[from]: { ... : value } }, or the value itself at the end of the path.</summary>
        private JsonNode Nest(IReadOnlyList<string> path, int from, JsonNode value)
        {
            if (from >= path.Count) return value;
            var o = new JsonObject { [path[from]] = Nest(path, from + 1, value) };
            _built.Add(o);
            return o;
        }

        private void Replace(Span span, JsonNode value, string lineIndent)
        {
            string json = Write(value, lineIndent);
            Text = Text.Substring(0, span.Start) + json + Text.Substring(span.End);
        }

        private void InsertMember(Span obj, string key, JsonNode value)
        {
            string closeIndent = LineIndent(obj.Start);
            if (obj.Members.Count == 0)
            {
                string inner = Text.Substring(obj.Start + 1, obj.End - 1 - (obj.Start + 1));
                string memberIndent = closeIndent + Unit();
                string member = NewLine + memberIndent + Quote(key) + ": " + Write(value, memberIndent) + NewLine + closeIndent;
                if (string.IsNullOrWhiteSpace(inner))
                    Text = Text.Substring(0, obj.Start + 1) + member + Text.Substring(obj.End - 1);
                else
                    Text = Text.Substring(0, obj.Start + 1) + member + Text.Substring(obj.Start + 1);
                return;
            }

            var last = obj.Members[obj.Members.Count - 1];
            int valueEnd = last.Value.End;
            int close = obj.End - 1;
            bool multiline = Text.IndexOf('\n', valueEnd, close - valueEnd) >= 0;

            // After the last value: an optional comma, then anything else on that line (a trailing comment).
            int k = valueEnd;
            while (k < close && (Text[k] == ' ' || Text[k] == '\t')) k++;
            bool hasComma = k < close && Text[k] == ',';
            if (hasComma) k++;

            if (!multiline)
            {
                string inline = (hasComma ? " " : ", ") + Quote(key) + ": " + Write(value, closeIndent);
                Text = Text.Substring(0, k) + inline + Text.Substring(k);
                return;
            }

            int lineEnd = k;
            while (lineEnd < close && Text[lineEnd] != '\r' && Text[lineEnd] != '\n')
            {
                if (Text[lineEnd] == '/' && lineEnd + 1 < Text.Length && Text[lineEnd + 1] == '*')
                {
                    int endComment = Text.IndexOf("*/", lineEnd + 2, StringComparison.Ordinal);
                    if (endComment < 0) break;
                    lineEnd = endComment + 2;
                    continue;
                }
                lineEnd++;
            }
            while (lineEnd > k && (Text[lineEnd - 1] == ' ' || Text[lineEnd - 1] == '\t')) lineEnd--;

            string indent = MemberIndent(obj);
            string text = NewLine + indent + Quote(key) + ": " + Write(value, indent);
            // Later position first so the earlier one stays valid.
            Text = Text.Substring(0, lineEnd) + text + Text.Substring(lineEnd);
            if (!hasComma) Text = Text.Substring(0, valueEnd) + "," + Text.Substring(valueEnd);
        }

        /// <summary>The indentation of the object's members: the first one's, or one unit past the brace's line.</summary>
        private string MemberIndent(Span obj)
        {
            foreach (var m in obj.Members)
            {
                if (StartsLine(m.KeyStart)) return LineIndent(m.KeyStart);
            }
            return LineIndent(obj.Start) + Unit();
        }

        /// <summary>The file's indent unit, from its first top-level key that starts a line; two spaces otherwise.</summary>
        private string Unit()
        {
            var root = new SpanParser(Text).ParseDocument();
            foreach (var m in root.Members)
            {
                if (!StartsLine(m.KeyStart)) continue;
                string indent = LineIndent(m.KeyStart);
                if (indent.Length > 0) return indent;
            }
            return "  ";
        }

        private bool StartsLine(int pos)
        {
            int i = pos - 1;
            while (i >= 0 && (Text[i] == ' ' || Text[i] == '\t')) i--;
            return i < 0 || Text[i] == '\n' || Text[i] == '\r';
        }

        private string LineIndent(int pos)
        {
            int start = pos;
            while (start > 0 && Text[start - 1] != '\n' && Text[start - 1] != '\r') start--;
            int end = start;
            while (end < Text.Length && (Text[end] == ' ' || Text[end] == '\t')) end++;
            return Text.Substring(start, end - start);
        }

        /// <summary>
        /// Objects this editor built to hold a new key are written one member per line; any other object (a
        /// value such as an indent with a size) on one line.
        /// </summary>
        private string Write(JsonNode node, string indent)
        {
            if (node is JsonObject o && _built.Contains(o))
            {
                var unit = Unit();
                var sb = new StringBuilder("{");
                bool first = true;
                foreach (var kv in o)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(NewLine).Append(indent).Append(unit).Append(Quote(kv.Key)).Append(": ").Append(Write(kv.Value, indent + unit));
                }
                sb.Append(NewLine).Append(indent).Append('}');
                return sb.ToString();
            }
            if (node is JsonArray a && a.Items.Count > 0)
            {
                // Short lists of plain values stay on one line; anything else gets a line per item.
                string inline = a.ToJson(false);
                bool plain = a.Items.All(i => !(i is JsonObject) && !(i is JsonArray));
                if (plain && !_built.Contains(a) && inline.Length + indent.Length <= 100) return inline;
                var unit = Unit();
                var sb = new StringBuilder("[");
                for (int i = 0; i < a.Items.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(NewLine).Append(indent).Append(unit).Append(Write(a.Items[i], indent + unit));
                }
                sb.Append(NewLine).Append(indent).Append(']');
                return sb.ToString();
            }
            return (node ?? JsonNull.Instance).ToJson(false);
        }

        /// <summary>Write this object or list one member per line when it is set (a snippet, its lines), not on one line.</summary>
        public void Expand(JsonNode node) => _built.Add(node);

        private static string Quote(string key) => new JsonString(key).ToJson(false);

        // ---------------------------------------------------------------- spans

        private enum SpanKind { Object, Array, Scalar }

        private sealed class Span
        {
            public SpanKind Kind;
            public int Start;
            public int End;
            public readonly List<Member> Members = new List<Member>();
        }

        private sealed class Member
        {
            public string Key;
            public int KeyStart;
            public Span Value;
        }

        /// <summary>Finds where each value starts and ends. Accepts what Quill's reader accepts: comments and trailing commas.</summary>
        private sealed class SpanParser
        {
            private readonly string _s;
            private int _i;

            public SpanParser(string s)
            {
                _s = s;
            }

            public Span ParseDocument()
            {
                Skip();
                var v = Value();
                return v;
            }

            private Span Value()
            {
                Skip();
                if (_i >= _s.Length) throw new FormatException("Unexpected end of JSON");
                char c = _s[_i];
                if (c == '{') return Object();
                if (c == '[') return Array();
                int start = _i;
                if (c == '"') String();
                else
                {
                    while (_i < _s.Length && ",}] \t\r\n/".IndexOf(_s[_i]) < 0) _i++;
                }
                return new Span { Kind = SpanKind.Scalar, Start = start, End = _i };
            }

            private Span Object()
            {
                var span = new Span { Kind = SpanKind.Object, Start = _i };
                _i++;
                while (true)
                {
                    Skip();
                    if (_i >= _s.Length) throw new FormatException("Unclosed object");
                    if (_s[_i] == '}') { _i++; break; }
                    if (_s[_i] == ',') { _i++; continue; }
                    int keyStart = _i;
                    string key = _s[_i] == '"' ? String() : Bare();
                    Skip();
                    if (_i >= _s.Length || _s[_i] != ':') throw new FormatException("Expected ':' after a key");
                    _i++;
                    var value = Value();
                    span.Members.Add(new Member { Key = key, KeyStart = keyStart, Value = value });
                }
                span.End = _i;
                return span;
            }

            private Span Array()
            {
                var span = new Span { Kind = SpanKind.Array, Start = _i };
                _i++;
                while (true)
                {
                    Skip();
                    if (_i >= _s.Length) throw new FormatException("Unclosed array");
                    if (_s[_i] == ']') { _i++; break; }
                    if (_s[_i] == ',') { _i++; continue; }
                    Value();
                }
                span.End = _i;
                return span;
            }

            private string String()
            {
                var sb = new StringBuilder();
                _i++;
                while (_i < _s.Length && _s[_i] != '"')
                {
                    if (_s[_i] == '\\' && _i + 1 < _s.Length)
                    {
                        sb.Append(_s[_i + 1]);
                        _i += 2;
                        continue;
                    }
                    sb.Append(_s[_i++]);
                }
                _i++;
                return sb.ToString();
            }

            private string Bare()
            {
                int start = _i;
                while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_' || _s[_i] == '$')) _i++;
                return _s.Substring(start, _i - start);
            }

            private void Skip()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (char.IsWhiteSpace(c) || c == '﻿') { _i++; continue; }
                    if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '/')
                    {
                        while (_i < _s.Length && _s[_i] != '\n') _i++;
                        continue;
                    }
                    if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '*')
                    {
                        int end = _s.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                        _i = end < 0 ? _s.Length : end + 2;
                        continue;
                    }
                    break;
                }
            }
        }
    }
}
