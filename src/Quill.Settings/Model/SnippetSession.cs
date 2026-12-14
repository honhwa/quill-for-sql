using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Json;

namespace Quill.Settings.Model
{
    /// <summary>
    /// snippets.json being edited. Saving replaces only the "snippets" list in the file, so its comments and any
    /// other keys stay, and keys a snippet has that Quill does not know stay on that snippet.
    /// </summary>
    public sealed class SnippetSession
    {
        private static readonly HashSet<string> Known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "shortcut", "description", "body", "context" };

        private readonly Dictionary<Snippet, List<KeyValuePair<string, JsonNode>>> _extras = new Dictionary<Snippet, List<KeyValuePair<string, JsonNode>>>();
        private string _savedKey;

        /// <param name="fileText">snippets.json as it is on disk, or null when there is none (Quill's built-in snippets).</param>
        public SnippetSession(string fileText) => Load(fileText);

        public List<Snippet> Snippets { get; private set; }
        public string FileText { get; private set; }
        public bool HasFile => FileText != null;

        /// <summary>Raised after the list or a snippet changes; the snippet when only it did, null for the whole list.</summary>
        public event Action<Snippet> Changed;

        public bool IsDirty => Key(Snippets) != _savedKey;

        private void Load(string fileText)
        {
            FileText = fileText;
            _extras.Clear();
            Snippets = fileText == null ? SnippetLibrary.CreateDefaults() : SnippetFile.Parse(fileText);
            _savedKey = Key(Snippets);
            if (fileText != null) RememberExtras(fileText);
        }

        public void Touch(Snippet s) => Changed?.Invoke(s);

        public Snippet Add(int index, Snippet s)
        {
            Snippets.Insert(Math.Max(0, Math.Min(index, Snippets.Count)), s);
            Changed?.Invoke(null);
            return s;
        }

        public void Remove(Snippet s)
        {
            if (Snippets.Remove(s)) Changed?.Invoke(null);
        }

        /// <summary>Problems that keep a snippet from working: an empty shortcut or body, or a shortcut used twice.</summary>
        public string Problem(Snippet s)
        {
            if (string.IsNullOrWhiteSpace(s.Shortcut)) return "Needs a shortcut (it is not saved without one).";
            if (string.IsNullOrEmpty(s.Body)) return "Needs a body (it is not saved without one).";
            if (Snippets.Count(x => string.Equals(x.Shortcut.Trim(), s.Shortcut.Trim(), StringComparison.OrdinalIgnoreCase)) > 1)
                return "Another snippet has this shortcut.";
            return null;
        }

        /// <summary>The text to write: <paramref name="diskText"/> (or the file as opened) with its snippet list replaced; a new file when there is none.</summary>
        public string BuildSaveText(string diskText = null)
        {
            diskText = diskText ?? FileText;
            if (diskText != null)
            {
                try
                {
                    if (JsonNode.Parse(diskText) is JsonObject)
                    {
                        var editor = new JsonTextEditor(diskText);
                        var array = new JsonArray();
                        foreach (var s in Snippets) array.Add(ToJson(s, editor));
                        editor.Set(new[] { "snippets" }, array);
                        return editor.Text;
                    }
                }
                catch (JsonException)
                {
                    // Not readable as JSON: write a whole new file below.
                }
            }
            return SnippetFile.Write(Snippets);
        }

        private JsonObject ToJson(Snippet s, JsonTextEditor editor)
        {
            var o = new JsonObject
            {
                ["shortcut"] = new JsonString(s.Shortcut.Trim()),
                ["description"] = new JsonString(s.Description ?? ""),
            };
            if (s.Context != SnippetContext.Statement) o["context"] = new JsonString(JsonBinder.EnumName(s.Context));
            var lines = (s.Body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Length == 1) o["body"] = new JsonString(lines[0]);
            else
            {
                var body = new JsonArray();
                foreach (var line in lines) body.Add(new JsonString(line));
                editor.Expand(body);
                o["body"] = body;
            }
            if (_extras.TryGetValue(s, out var extras))
                foreach (var kv in extras) o[kv.Key] = kv.Value;
            editor.Expand(o);
            return o;
        }

        public void MarkSaved(string text)
        {
            FileText = text;
            _savedKey = Key(Snippets);
        }

        public void Revert(string fileTextOnDisk)
        {
            Load(fileTextOnDisk);
            Changed?.Invoke(null);
        }

        private void RememberExtras(string fileText)
        {
            try
            {
                var root = JsonNode.Parse(fileText);
                var array = root as JsonArray ?? (root as JsonObject)?["snippets"] as JsonArray;
                if (array == null) return;
                int i = 0;
                foreach (var item in array.OfType<JsonObject>())
                {
                    // Parse skips entries without a shortcut or body: skip them here too, so the rows line up.
                    var parsed = SnippetFile.Parse("[" + item.ToJson(false) + "]");
                    if (parsed.Count == 0) continue;
                    if (i >= Snippets.Count) break;
                    var extras = item.Where(kv => !Known.Contains(kv.Key)).ToList();
                    if (extras.Count > 0) _extras[Snippets[i]] = extras;
                    i++;
                }
            }
            catch (JsonException)
            {
                // Nothing to keep.
            }
        }

        private static string Key(IEnumerable<Snippet> list) =>
            string.Join("\u0001", list.Select(s => s.Shortcut + "\u0002" + s.Description + "\u0002" + s.Context + "\u0002" + (s.Body ?? "").Replace("\r\n", "\n")));
    }
}
