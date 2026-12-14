using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Json;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>
    /// One settings file being edited: the working copy the options change, the copy as saved, and the file text
    /// the changes are written back into (only the changed values, so comments and unknown keys stay).
    /// </summary>
    public abstract class OptionSession
    {
        private string _fileText;
        // Keys in the file that a row of a table option does not know, by the row they were read into, so a
        // rewritten list keeps them.
        private readonly Dictionary<object, List<KeyValuePair<string, JsonNode>>> _rowExtras =
            new Dictionary<object, List<KeyValuePair<string, JsonNode>>>(ReferenceComparer.Instance);

        protected OptionSession(string name, OptionCatalog catalog, object defaults)
        {
            Name = name;
            Catalog = catalog;
            Defaults = defaults;
        }

        public string Name { get; protected set; }
        public OptionCatalog Catalog { get; }
        /// <summary>Quill's own defaults, for "differs from default" and Reset.</summary>
        public object Defaults { get; }

        /// <summary>False while the file does not exist (the built-in Default profile, no settings.json yet).</summary>
        public bool HasFile => _fileText != null;

        /// <summary>The working copy.</summary>
        public object Root { get; private set; }
        public object SavedRoot { get; private set; }
        public string FileText => _fileText;

        /// <summary>Raised after an option changes (by the UI, Reset or Revert); null when everything may have.</summary>
        public event Action<OptionDef> Changed;

        /// <summary>The file's text read into a new root object. Throws on bad JSON.</summary>
        protected abstract object Read(string fileText);

        /// <summary>The whole file to write when there is none yet.</summary>
        protected abstract string NewFileText(object root);

        protected void Load(string fileText)
        {
            _fileText = fileText;
            SavedRoot = Read(fileText);
            Root = Read(fileText);
            _rowExtras.Clear();
            if (fileText != null) RememberRowExtras(fileText);
        }

        public object Get(OptionDef d) => d.GetValue(Root);

        public void Set(OptionDef d, object value)
        {
            if (d.SameValue(d.GetValue(Root), value)) return;
            d.SetValue(Root, value);
            Changed?.Invoke(d);
        }

        /// <summary>A table or list option was changed in place (a row added, edited, moved or removed).</summary>
        public void Touch(OptionDef d) => Changed?.Invoke(d);

        public void ResetToDefault(OptionDef d) => Set(d, d.GetValue(Defaults));

        /// <summary>Changed since the last save.</summary>
        public bool IsDirty(OptionDef d) => !d.SameValue(d.GetValue(Root), d.GetValue(SavedRoot));

        /// <summary>Not Quill's default value.</summary>
        public bool IsCustomized(OptionDef d) => !d.SameValue(d.GetValue(Root), d.GetValue(Defaults));

        public List<OptionDef> DirtyOptions() => Catalog.Options.Where(IsDirty).ToList();

        public bool AnyDirty() => Catalog.Options.Any(IsDirty);

        /// <summary>
        /// The text to write: <paramref name="diskText"/> (the file as it is now, so a change made elsewhere since
        /// it was opened stays) with only the changed values replaced or added; with no file, a new one.
        /// </summary>
        public string BuildSaveText(string diskText)
        {
            if (diskText == null) diskText = _fileText;
            if (diskText == null) return NewFileText(Root);
            var editor = new JsonTextEditor(diskText);
            foreach (var d in DirtyOptions())
                editor.Set(d.Segments, ValueJson(d));
            return editor.Text;
        }

        public string BuildSaveText() => BuildSaveText(null);

        private JsonNode ValueJson(OptionDef d)
        {
            var value = d.GetValue(Root);
            if (d.Kind != OptionKind.Table || !(value is IList rows)) return d.ToJson(value);
            var array = new JsonArray();
            foreach (var row in rows)
            {
                var node = JsonBinder.ToNode(row);
                if (node is JsonObject o && _rowExtras.TryGetValue(row, out var extras))
                    foreach (var kv in extras) o[kv.Key] = kv.Value;
                array.Add(node);
            }
            return array;
        }

        private void RememberRowExtras(string fileText)
        {
            JsonNode doc;
            try
            {
                doc = JsonNode.Parse(fileText);
            }
            catch (JsonException)
            {
                return;
            }
            foreach (var d in Catalog.Options.Where(o => o.Kind == OptionKind.Table))
            {
                JsonNode node = doc;
                foreach (var seg in d.Segments) node = (node as JsonObject)?[seg];
                if (!(node is JsonArray array) || !(d.GetValue(Root) is IList rows)) continue;
                var known = new HashSet<string>(d.Columns.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Math.Min(array.Items.Count, rows.Count); i++)
                {
                    if (!(array.Items[i] is JsonObject item)) continue;
                    var extras = item.Where(kv => !known.Contains(kv.Key)).ToList();
                    if (extras.Count > 0) _rowExtras[rows[i]] = extras;
                }
            }
        }

        /// <summary>After the text from <see cref="BuildSaveText(string)"/> was written: it is the new saved state.</summary>
        public void MarkSaved(string text)
        {
            _fileText = text;
            SavedRoot = Read(text);
        }

        /// <summary>Throws away the unsaved changes.</summary>
        public void Revert(string fileTextOnDisk)
        {
            Load(fileTextOnDisk);
            Changed?.Invoke(null);
        }

        /// <summary>
        /// The file was written by someone else (Use this profile writes the active profile at once): with no unsaved
        /// changes it is simply reloaded; otherwise the saved copy follows it and the unsaved changes stay.
        /// </summary>
        public void FileWritten(string newFileText)
        {
            if (!AnyDirty())
            {
                Revert(newFileText);
                return;
            }
            _fileText = newFileText;
            SavedRoot = Read(newFileText);
            AfterExternalWrite(newFileText);
        }

        /// <summary>Lets a session copy values it does not show as options (the active profile) into the working copy.</summary>
        protected virtual void AfterExternalWrite(string newFileText)
        {
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }

    /// <summary>A formatting profile being edited (profiles/&lt;name&gt;.json).</summary>
    public sealed class ProfileSession : OptionSession
    {
        public static readonly FormatProfile DefaultProfile = new FormatProfile();

        /// <param name="fileText">The profile file as it is on disk, or null when there is no file (the built-in Default).</param>
        public ProfileSession(string name, string fileText, OptionCatalog catalog = null)
            : base(name, catalog ?? OptionCatalog.Build(), DefaultProfile)
        {
            Load(fileText);
        }

        public FormatProfile Profile => (FormatProfile)Root;
        public FormatProfile Saved => (FormatProfile)SavedRoot;

        protected override object Read(string fileText)
        {
            var profile = fileText == null ? new FormatProfile() : JsonBinder.Read<FormatProfile>(fileText);
            if (string.IsNullOrWhiteSpace(profile.Name)) profile.Name = Name;
            return profile;
        }

        /// <summary>The whole profile, as Open Active Profile writes it.</summary>
        protected override string NewFileText(object root)
        {
            var copy = ((FormatProfile)root).Clone();
            copy.Name = Name;
            return JsonBinder.Write(copy) + "\n";
        }
    }

    /// <summary>settings.json being edited.</summary>
    public sealed class SettingsSession : OptionSession
    {
        public static readonly QuillSettings DefaultSettings = new QuillSettings();

        /// <param name="fileText">settings.json as it is on disk, or null when there is none yet.</param>
        public SettingsSession(string fileText, OptionCatalog catalog = null)
            : base(SettingsStore.SettingsFileName, catalog ?? OptionCatalog.BuildSettings(), DefaultSettings)
        {
            Load(fileText);
        }

        public QuillSettings Settings => (QuillSettings)Root;
        public QuillSettings Saved => (QuillSettings)SavedRoot;

        protected override object Read(string fileText) =>
            fileText == null ? new QuillSettings() : JsonBinder.Read<QuillSettings>(fileText);

        protected override void AfterExternalWrite(string newFileText) =>
            Settings.Formatting.ActiveProfile = Saved.Formatting.ActiveProfile;

        /// <summary>A new settings.json holds only what differs from Quill's defaults, so later default changes still reach it.</summary>
        protected override string NewFileText(object root)
        {
            var editor = new JsonTextEditor("{\n}\n");
            foreach (var d in DirtyOptions()) editor.Set(d.Segments, d.ToJson(d.GetValue(root)));
            return editor.Text;
        }
    }
}
