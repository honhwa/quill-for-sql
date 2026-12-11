using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Quill.Core.Json
{
    // A deliberately small JSON implementation. Quill.Core must not depend on System.Text.Json or
    // Newtonsoft.Json because SSMS loads its own (older) copies of both and a second version in the
    // same process causes binding failures. Supports comments and trailing commas so settings files
    // can be hand-edited comfortably.

    public abstract class JsonNode
    {
        public static JsonNode Parse(string text) => new JsonReader(text).ReadDocument();

        public string ToJson(bool indented = true)
        {
            var sb = new StringBuilder();
            JsonWriter.Write(this, sb, indented, 0);
            return sb.ToString();
        }

        public override string ToString() => ToJson(false);
    }

    public sealed class JsonObject : JsonNode, IEnumerable<KeyValuePair<string, JsonNode>>
    {
        private readonly List<KeyValuePair<string, JsonNode>> _items = new List<KeyValuePair<string, JsonNode>>();

        public int Count => _items.Count;

        public JsonNode this[string key]
        {
            get
            {
                foreach (var kv in _items)
                    if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
                return null;
            }
            set
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (string.Equals(_items[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        _items[i] = new KeyValuePair<string, JsonNode>(_items[i].Key, value);
                        return;
                    }
                }
                _items.Add(new KeyValuePair<string, JsonNode>(key, value));
            }
        }

        public bool ContainsKey(string key) => this[key] != null;

        public IEnumerator<KeyValuePair<string, JsonNode>> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class JsonArray : JsonNode, IEnumerable<JsonNode>
    {
        public List<JsonNode> Items { get; } = new List<JsonNode>();
        public void Add(JsonNode n) => Items.Add(n);
        public IEnumerator<JsonNode> GetEnumerator() => Items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class JsonString : JsonNode
    {
        public JsonString(string value) { Value = value; }
        public string Value { get; }
    }

    public sealed class JsonNumber : JsonNode
    {
        public JsonNumber(double value) { Value = value; }
        public double Value { get; }
    }

    public sealed class JsonBool : JsonNode
    {
        public static readonly JsonBool True = new JsonBool(true);
        public static readonly JsonBool False = new JsonBool(false);
        private JsonBool(bool value) { Value = value; }
        public bool Value { get; }
        public static JsonBool Of(bool b) => b ? True : False;
    }

    public sealed class JsonNull : JsonNode
    {
        public static readonly JsonNull Instance = new JsonNull();
        private JsonNull() { }
    }

    public sealed class JsonException : Exception
    {
        public JsonException(string message) : base(message) { }
    }

    internal sealed class JsonReader
    {
        private readonly string _s;
        private int _i;

        public JsonReader(string s) { _s = s ?? ""; }

        public JsonNode ReadDocument()
        {
            SkipTrivia();
            if (_i < _s.Length && _s[_i] == '﻿') { _i++; SkipTrivia(); }
            var v = ReadValue();
            SkipTrivia();
            if (_i < _s.Length) throw Error("Unexpected text after JSON value");
            return v;
        }

        private JsonException Error(string msg)
        {
            int line = 1, col = 1;
            for (int k = 0; k < _i && k < _s.Length; k++)
            {
                if (_s[k] == '\n') { line++; col = 1; } else col++;
            }
            return new JsonException($"{msg} at line {line}, column {col}");
        }

        private void SkipTrivia()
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

        private JsonNode ReadValue()
        {
            SkipTrivia();
            if (_i >= _s.Length) throw Error("Unexpected end of JSON");
            char c = _s[_i];
            switch (c)
            {
                case '{': return ReadObject();
                case '[': return ReadArray();
                case '"': return new JsonString(ReadString());
                case 't': Expect("true"); return JsonBool.True;
                case 'f': Expect("false"); return JsonBool.False;
                case 'n': Expect("null"); return JsonNull.Instance;
                default:
                    if (c == '-' || char.IsDigit(c)) return ReadNumber();
                    throw Error($"Unexpected character '{c}'");
            }
        }

        private void Expect(string word)
        {
            if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw Error($"Expected '{word}'");
            _i += word.Length;
        }

        private JsonObject ReadObject()
        {
            var obj = new JsonObject();
            _i++; // {
            while (true)
            {
                SkipTrivia();
                if (_i >= _s.Length) throw Error("Unterminated object");
                if (_s[_i] == '}') { _i++; return obj; }
                if (_s[_i] != '"') throw Error("Expected property name");
                var key = ReadString();
                SkipTrivia();
                if (_i >= _s.Length || _s[_i] != ':') throw Error("Expected ':'");
                _i++;
                obj[key] = ReadValue();
                SkipTrivia();
                if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                SkipTrivia();
                if (_i < _s.Length && _s[_i] == '}') { _i++; return obj; }
                throw Error("Expected ',' or '}'");
            }
        }

        private JsonArray ReadArray()
        {
            var arr = new JsonArray();
            _i++; // [
            while (true)
            {
                SkipTrivia();
                if (_i >= _s.Length) throw Error("Unterminated array");
                if (_s[_i] == ']') { _i++; return arr; }
                arr.Add(ReadValue());
                SkipTrivia();
                if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                SkipTrivia();
                if (_i < _s.Length && _s[_i] == ']') { _i++; return arr; }
                throw Error("Expected ',' or ']'");
            }
        }

        private string ReadString()
        {
            var sb = new StringBuilder();
            _i++; // opening quote
            while (_i < _s.Length)
            {
                char c = _s[_i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (_i >= _s.Length) break;
                char e = _s[_i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (_i + 4 > _s.Length) throw Error("Bad unicode escape");
                        sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _i += 4;
                        break;
                    default: throw Error($"Bad escape '\\{e}'");
                }
            }
            throw Error("Unterminated string");
        }

        private JsonNumber ReadNumber()
        {
            int start = _i;
            while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
            var text = _s.Substring(start, _i - start);
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                throw Error($"Bad number '{text}'");
            return new JsonNumber(d);
        }
    }

    internal static class JsonWriter
    {
        public static void Write(JsonNode node, StringBuilder sb, bool indented, int depth)
        {
            switch (node)
            {
                case null:
                case JsonNull _:
                    sb.Append("null");
                    break;
                case JsonBool b:
                    sb.Append(b.Value ? "true" : "false");
                    break;
                case JsonNumber n:
                    sb.Append(n.Value.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case JsonString s:
                    WriteString(s.Value, sb);
                    break;
                case JsonArray a:
                    if (a.Items.Count == 0) { sb.Append("[]"); break; }
                    bool simple = a.Items.All(x => !(x is JsonObject) && !(x is JsonArray));
                    sb.Append('[');
                    for (int i = 0; i < a.Items.Count; i++)
                    {
                        if (i > 0) sb.Append(simple || !indented ? ", " : ",");
                        if (indented && !simple) NewLine(sb, depth + 1);
                        Write(a.Items[i], sb, indented, depth + 1);
                    }
                    if (indented && !simple) NewLine(sb, depth);
                    sb.Append(']');
                    break;
                case JsonObject o:
                    if (o.Count == 0) { sb.Append("{}"); break; }
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in o)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        if (indented) NewLine(sb, depth + 1); else sb.Append(' ');
                        WriteString(kv.Key, sb);
                        sb.Append(": ");
                        Write(kv.Value, sb, indented, depth + 1);
                    }
                    if (indented) NewLine(sb, depth); else sb.Append(' ');
                    sb.Append('}');
                    break;
            }
        }

        private static void NewLine(StringBuilder sb, int depth)
        {
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        private static void WriteString(string s, StringBuilder sb)
        {
            sb.Append('"');
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    /// <summary>Lets an options type choose its own JSON shape (for example a bool shorthand).</summary>
    public interface IJsonConvertible
    {
        void ReadJson(JsonNode node);
        JsonNode WriteJson();
    }

    /// <summary>Maps JSON to plain option classes by reflection. Missing properties keep their defaults.</summary>
    public static class JsonBinder
    {
        public static T Read<T>(string json) where T : new() => (T)Bind(JsonNode.Parse(json), typeof(T), new T());

        public static string Write(object value) => ToNode(value).ToJson(true);

        public static object Bind(JsonNode node, Type type, object existing = null)
        {
            if (node == null || node is JsonNull) return existing ?? DefaultOf(type);

            var underlying = Nullable.GetUnderlyingType(type);
            if (underlying != null) type = underlying;

            if (typeof(IJsonConvertible).IsAssignableFrom(type))
            {
                var target = (IJsonConvertible)(existing ?? Activator.CreateInstance(type));
                target.ReadJson(node);
                return target;
            }
            if (type == typeof(string)) return node is JsonString s ? s.Value : node.ToJson(false);
            if (type == typeof(bool)) return node is JsonBool b ? b.Value : node is JsonString bs && bool.TryParse(bs.Value, out var bv) ? bv : existing ?? false;
            if (type == typeof(int)) return node is JsonNumber n ? (int)n.Value : existing ?? 0;
            if (type == typeof(long)) return node is JsonNumber nl ? (long)nl.Value : existing ?? 0L;
            if (type == typeof(double)) return node is JsonNumber nd ? nd.Value : existing ?? 0d;
            if (type.IsEnum) return ParseEnum(type, node, existing);

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                var itemType = type.GetGenericArguments()[0];
                var list = (IList)Activator.CreateInstance(type);
                if (node is JsonArray arr)
                    foreach (var item in arr) list.Add(Bind(item, itemType));
                return list;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var valueType = type.GetGenericArguments()[1];
                var dict = (IDictionary)Activator.CreateInstance(type, StringComparer.OrdinalIgnoreCase);
                if (node is JsonObject o)
                    foreach (var kv in o) dict[kv.Key] = Bind(kv.Value, valueType);
                return dict;
            }

            if (!(node is JsonObject obj)) return existing ?? DefaultOf(type);
            var instance = existing ?? Activator.CreateInstance(type);
            foreach (var prop in WritableProperties(type))
            {
                var child = obj[prop.Name];
                if (child == null) continue;
                var current = prop.GetValue(instance);
                var bound = Bind(child, prop.PropertyType, IsComplex(prop.PropertyType) ? current : null);
                prop.SetValue(instance, bound);
            }
            return instance;
        }

        public static JsonNode ToNode(object value)
        {
            switch (value)
            {
                case null: return JsonNull.Instance;
                case IJsonConvertible c: return c.WriteJson();
                case string s: return new JsonString(s);
                case bool b: return JsonBool.Of(b);
                case int i: return new JsonNumber(i);
                case long l: return new JsonNumber(l);
                case double d: return new JsonNumber(d);
                case Enum e: return new JsonString(EnumName(e));
                case IDictionary dict:
                    var dobj = new JsonObject();
                    foreach (DictionaryEntry kv in dict) dobj[kv.Key.ToString()] = ToNode(kv.Value);
                    return dobj;
                case IEnumerable seq:
                    var arr = new JsonArray();
                    foreach (var item in seq) arr.Add(ToNode(item));
                    return arr;
            }
            var obj = new JsonObject();
            foreach (var prop in WritableProperties(value.GetType()))
                obj[CamelCase(prop.Name)] = ToNode(prop.GetValue(value));
            return obj;
        }

        public static string CamelCase(string name) =>
            string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);

        public static string EnumName(Enum e) => CamelCase(e.ToString());

        private static object ParseEnum(Type type, JsonNode node, object existing)
        {
            if (node is JsonNumber n) return Enum.ToObject(type, (int)n.Value);
            if (node is JsonString s)
            {
                var wanted = s.Value.Replace("-", "").Replace("_", "").Replace(" ", "");
                foreach (var name in Enum.GetNames(type))
                    if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)) return Enum.Parse(type, name);
            }
            return existing ?? Activator.CreateInstance(type);
        }

        private static bool IsComplex(Type t) =>
            t.IsClass && t != typeof(string) && !t.IsArray;

        private static object DefaultOf(Type t) => t.IsValueType ? Activator.CreateInstance(t) : null;

        private static IEnumerable<PropertyInfo> WritableProperties(Type t) =>
            t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
             .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                         && p.GetCustomAttribute<JsonIgnoreAttribute>() == null);
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class JsonIgnoreAttribute : Attribute { }
}
