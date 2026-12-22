using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Quill.Core.Json;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>
    /// What kind of editor an option gets. Color is a string holding a color name or #rrggbb; StringList a list
    /// of strings (edited as one comma-separated line); Table a list of objects (one row each, one cell per
    /// property); Code a multi-line template.
    /// </summary>
    public enum OptionKind { Bool, Int, Enum, Indent, Text, Color, StringList, Table, Code }

    /// <summary>One option: a leaf of <see cref="FormatProfile"/> or <see cref="QuillSettings"/>, found by reflection.</summary>
    public sealed class OptionDef
    {
        internal OptionDef(OptionGroup group, PropertyInfo[] chain, OptionKind kind)
        {
            Group = group;
            Chain = chain;
            Kind = kind;
            Segments = chain.Select(p => JsonBinder.CamelCase(p.Name)).ToArray();
            Path = string.Join(".", Segments);
        }

        /// <summary>JSON path in its file, for example "select.from.joins.breakBeforeOn" or "completion.aliases.rules".</summary>
        public string Path { get; }
        public string[] Segments { get; }
        public PropertyInfo[] Chain { get; }
        public PropertyInfo Property => Chain[Chain.Length - 1];
        public string Name => Property.Name;
        public OptionKind Kind { get; }
        public Type ValueType => Property.PropertyType;
        public OptionGroup Group { get; }
        /// <summary>The catalog the option belongs to (the formatter's or settings.json's).</summary>
        public OptionCatalog Catalog { get; internal set; }
        public string Label { get; internal set; }
        public string Description { get; internal set; }
        public int Min { get; internal set; }
        public int Max { get; internal set; }
        /// <summary>The values to pick from (Kind Enum), with labels and descriptions. Not always an enum: a few strings and numbers have a fixed set too.</summary>
        public IReadOnlyList<EnumChoice> Choices { get; internal set; } = Array.Empty<EnumChoice>();
        /// <summary>Long text (a title pattern, a folder): edited full width under the label.</summary>
        public bool Wide { get; internal set; }

        /// <summary>
        /// Shows the "back to Quill's default" button when changed. Off for lists of the user's own things and for
        /// text whose description says blank means the default: there, emptying it is the obvious way back.
        /// </summary>
        public bool CanReset { get; internal set; } = true;
        /// <summary>An on/off option that has to be on for this one to do anything (Keep the text, for the save prompts); null for none.</summary>
        public OptionDef Requires { get; internal set; }
        internal string RequiresPath { get; set; }
        /// <summary>Picked from a list: an enum, or a string or number with a fixed set of values.</summary>
        public bool HasChoices => Choices.Count > 0;
        /// <summary>The type of one row (Kind Table) or one item (Kind StringList).</summary>
        public Type ElementType { get; internal set; }
        /// <summary>One per property of a row (Kind Table).</summary>
        public IReadOnlyList<ColumnDef> Columns { get; internal set; } = Array.Empty<ColumnDef>();

        public object GetValue(object root)
        {
            object o = root;
            foreach (var p in Chain)
            {
                if (o == null) return null;
                o = p.GetValue(o);
            }
            return o;
        }

        public void SetValue(object root, object value)
        {
            object o = root;
            for (int i = 0; i < Chain.Length - 1; i++)
            {
                var next = Chain[i].GetValue(o);
                if (next == null)
                {
                    next = Activator.CreateInstance(Chain[i].PropertyType);
                    Chain[i].SetValue(o, next);
                }
                o = next;
            }
            Property.SetValue(o, CloneValue(value));
        }

        /// <summary>A copy that shares nothing with <paramref name="value"/> (lists and their rows, indents).</summary>
        public object CloneValue(object value)
        {
            if (value == null) return null;
            if (value is Indent indent) return new Indent(indent.Enabled, indent.Size);
            if (value is IList) return JsonBinder.Bind(JsonBinder.ToNode(value), ValueType);
            return value;
        }

        /// <summary>The value as it is written to the file.</summary>
        public JsonNode ToJson(object value) => JsonBinder.ToNode(value);

        public bool SameValue(object a, object b) => ToJson(a).ToJson(false) == ToJson(b).ToJson(false);

        /// <summary>A value as the options list words it ("On", a choice's label, "2 columns").</summary>
        public string ValueText(object d)
        {
            if (HasChoices) return Choices.FirstOrDefault(c => Equals(c.Value, d))?.Label;
            switch (Kind)
            {
                case OptionKind.Bool: return (bool)d ? "On" : "Off";
                case OptionKind.Indent:
                    var i = (Indent)d;
                    return !i.Enabled ? "Off" : i.Size > 0 ? i.Size + " columns" : "One indent";
                case OptionKind.Table:
                    int n = (d as System.Collections.IList)?.Count ?? 0;
                    return n == 0 ? "none" : n == 1 ? "1 row" : n + " rows";
                case OptionKind.StringList: return string.Join(", ", (d as IEnumerable<string>) ?? Enumerable.Empty<string>());
                case OptionKind.Code: return (d as string)?.Length > 0 ? "its own text" : "the built-in one";
                default:
                    var text = Convert.ToString(d, System.Globalization.CultureInfo.InvariantCulture);
                    return text.Length == 0 ? "empty" : text;
            }
        }

        /// <summary>Label of the groups above this option, outermost first ("SELECT > FROM > JOINs").</summary>
        public string Breadcrumb => Group.Breadcrumb;

        public override string ToString() => Path;
    }

    /// <summary>A column of a table option: one property of its row type.</summary>
    public sealed class ColumnDef
    {
        internal ColumnDef(PropertyInfo property, OptionKind kind)
        {
            Property = property;
            Kind = kind;
            Key = JsonBinder.CamelCase(property.Name);
        }

        public PropertyInfo Property { get; }
        public string Key { get; }
        public OptionKind Kind { get; }
        public string Label { get; internal set; }
        public string Description { get; internal set; }
        public int Min { get; internal set; }
        public int Max { get; internal set; }
        public IReadOnlyList<EnumChoice> Choices { get; internal set; } = Array.Empty<EnumChoice>();

        public object Get(object row) => Property.GetValue(row);
        public void Set(object row, object value) => Property.SetValue(row, value);
        public override string ToString() => Key;
    }

    public sealed class EnumChoice
    {
        public EnumChoice(object value, string label, string description)
        {
            Value = value;
            Label = label;
            Description = description;
        }

        public object Value { get; }
        public string Label { get; }
        public string Description { get; }
        public override string ToString() => Label;
    }

    /// <summary>An options class inside the file (SELECT, its FROM clause, the JOINs in it ...), or a page of settings.json.</summary>
    public sealed class OptionGroup
    {
        internal OptionGroup(OptionGroup parent, PropertyInfo property, string label, string path = null)
        {
            Parent = parent;
            Property = property;
            Label = label;
            Path = path ?? (parent == null || parent.Depth < 0 ? (property == null ? "" : JsonBinder.CamelCase(property.Name))
                : parent.Path + "." + JsonBinder.CamelCase(property.Name));
            Depth = parent == null ? -1 : parent.Depth + 1;
        }

        public OptionGroup Parent { get; }
        /// <summary>Null for the root, and for a settings page made of several properties.</summary>
        public PropertyInfo Property { get; }
        public string Label { get; }
        /// <summary>For a section: its key ("select", "environments").</summary>
        public string Path { get; }
        /// <summary>0 for the top-level sections, -1 for the root.</summary>
        public int Depth { get; }
        public List<OptionGroup> Groups { get; } = new List<OptionGroup>();
        public List<OptionDef> Options { get; } = new List<OptionDef>();
        public string Description { get; internal set; }

        /// <summary>The top-level section this group belongs to.</summary>
        public OptionGroup Section
        {
            get
            {
                var g = this;
                while (g.Parent != null && g.Parent.Depth >= 0) g = g.Parent;
                return g;
            }
        }

        public string Breadcrumb
        {
            get
            {
                var parts = new List<string>();
                for (var g = this; g != null && g.Depth >= 0; g = g.Parent) parts.Insert(0, g.Label);
                return string.Join(" > ", parts);
            }
        }

        /// <summary>Every option in this group and the groups under it, in display order.</summary>
        public IEnumerable<OptionDef> AllOptions()
        {
            foreach (var o in Options) yield return o;
            foreach (var g in Groups)
                foreach (var o in g.AllOptions()) yield return o;
        }

        public override string ToString() => Path;
    }

    /// <summary>
    /// Every option of a settings file, grouped the way the file nests them: the formatter's
    /// (<see cref="FormatProfile"/>, a profile file) or the rest of Quill's (<see cref="QuillSettings"/>,
    /// settings.json). Built by reflection, so a new option in Quill.Core shows up here without any change;
    /// labels and descriptions come from <see cref="OptionText"/>, <see cref="SettingsText"/> and the doc comments
    /// of Quill.Core.
    /// </summary>
    public sealed class OptionCatalog
    {
        private static readonly HashSet<string> RootSkip = new HashSet<string> { "Name", "Description" };

        private OptionCatalog(Type rootType, OptionGroup root, List<OptionDef> options)
        {
            RootType = rootType;
            Root = root;
            Options = options;
            ByPath = options.ToDictionary(o => o.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var o in options)
            {
                o.Catalog = this;
                if (o.RequiresPath != null && ByPath.TryGetValue(o.RequiresPath, out var required)) o.Requires = required;
            }
        }

        /// <summary>FormatProfile or QuillSettings.</summary>
        public Type RootType { get; }
        public bool IsFormatter => RootType == typeof(FormatProfile);
        public OptionGroup Root { get; }
        public IReadOnlyList<OptionGroup> Sections => Root.Groups;
        public IReadOnlyList<OptionDef> Options { get; }
        public IReadOnlyDictionary<string, OptionDef> ByPath { get; }

        public OptionDef Find(string path) => path != null && ByPath.TryGetValue(path, out var o) ? o : null;

        public OptionGroup FindSection(string key) =>
            Sections.FirstOrDefault(s => string.Equals(s.Path, key, StringComparison.OrdinalIgnoreCase));

        /// <summary>The formatter options (a profile file).</summary>
        public static OptionCatalog Build(IDocSource docs = null)
        {
            docs = docs ?? DocSource.Empty;
            var root = new OptionGroup(null, null, "");
            var all = new List<OptionDef>();
            var sections = Properties(typeof(FormatProfile)).Where(p => !RootSkip.Contains(p.Name))
                .Select((p, i) => (p, i))
                .OrderBy(x => Array.IndexOf(OptionText.SectionOrder, x.p.Name) is int k && k >= 0 ? k : OptionText.SectionOrder.Length + x.i)
                .Select(x => x.p);
            foreach (var p in sections)
            {
                if (!IsGroupType(p.PropertyType)) continue;
                var section = new OptionGroup(root, p, OptionText.GroupLabel(null, p));
                section.Description = OptionText.GroupDescription(p) ?? docs.Property(p);
                root.Groups.Add(section);
                Walk(section, new[] { p }, docs, all, formatter: true);
            }
            return new OptionCatalog(typeof(FormatProfile), root, all);
        }

        /// <summary>
        /// Everything in settings.json but the active profile (the formatter page picks that), one section per page
        /// of <see cref="SettingsText.Pages"/>. A section Quill.Core adds later gets a page of its own at the end.
        /// The pages in <paramref name="hidePages"/> (by key) are left out, with their options.
        /// </summary>
        public static OptionCatalog BuildSettings(IDocSource docs = null, params string[] hidePages)
        {
            docs = docs ?? DocSource.Empty;
            var root = new OptionGroup(null, null, "");
            var all = new List<OptionDef>();
            var props = Properties(typeof(QuillSettings)).ToList();
            var placed = new HashSet<string>();
            var pages = SettingsText.Pages.ToList();
            foreach (var p in props)
                if (!pages.Any(pg => pg.Properties.Contains(p.Name)))
                    pages.Add(new SettingsText.Page(JsonBinder.CamelCase(p.Name), SettingsText.Humanize(p.Name), null, p.Name));
            pages.RemoveAll(pg => hidePages.Contains(pg.Key));

            // Nested groups and options listed on another page ("Completion.Aliases", "Tabs.SmartNames") are left out
            // of their parent's page.
            var ownPage = new HashSet<string>(pages.SelectMany(pg => pg.Properties).Where(n => n.Contains('.')));
            foreach (var page in pages)
            {
                var members = page.Properties.Select(n => Chain(n)).Where(c => c != null && placed.Add(Path(c))).ToList();
                if (members.Count == 0) continue;
                var section = new OptionGroup(root, null, page.Label, page.Key) { Description = page.Description };
                root.Groups.Add(section);
                bool first = true;
                foreach (var chain in members)
                {
                    var p = chain[chain.Length - 1];
                    if (IsGroupType(p.PropertyType))
                    {
                        if (first)
                        {
                            // The page's main class: its options sit right under the page title.
                            section.Description = section.Description ?? docs.Property(p);
                            Walk(section, chain, docs, all, formatter: false, skip: ownPage);
                        }
                        else
                        {
                            var child = new OptionGroup(section, p, SettingsText.GroupLabel(p)) { Description = SettingsText.GroupDescription(p) ?? docs.Property(p) };
                            section.Groups.Add(child);
                            Walk(child, chain, docs, all, formatter: false, skip: ownPage);
                        }
                    }
                    else
                    {
                        AddOption(section, chain, docs, all, formatter: false);
                    }
                    first = false;
                }
            }
            return new OptionCatalog(typeof(QuillSettings), root, all);

            // "Completion.Aliases" -> [QuillSettings.Completion, CompletionSettings.Aliases]; null when a name is unknown.
            PropertyInfo[] Chain(string dotted)
            {
                var chain = new List<PropertyInfo>();
                var type = typeof(QuillSettings);
                foreach (var name in dotted.Split('.'))
                {
                    var p = Properties(type).FirstOrDefault(x => x.Name == name);
                    if (p == null) return null;
                    chain.Add(p);
                    type = p.PropertyType;
                }
                return chain.ToArray();
            }
        }

        private static string Path(PropertyInfo[] chain) => string.Join(".", chain.Select(p => p.Name));

        private static void Walk(OptionGroup group, PropertyInfo[] chain, IDocSource docs, List<OptionDef> all, bool formatter, ISet<string> skip = null)
        {
            var type = chain[chain.Length - 1].PropertyType;
            // Plain options first, then the nested groups, so a group's own settings sit under its header.
            var props = Properties(type).Where(p => formatter || !SettingsText.Hidden(p)).ToList();
            foreach (var p in props.Where(p => !IsGroupType(p.PropertyType)))
            {
                var option = chain.Concat(new[] { p }).ToArray();
                if (skip != null && skip.Contains(Path(option))) continue;
                AddOption(group, option, docs, all, formatter);
            }
            foreach (var p in props.Where(p => IsGroupType(p.PropertyType)))
            {
                if (skip != null && skip.Contains(Path(chain.Concat(new[] { p }).ToArray()))) continue;
                var child = formatter
                    ? new OptionGroup(group, p, OptionText.GroupLabel(group, p)) { Description = OptionText.GroupDescription(p) ?? docs.Property(p) }
                    : new OptionGroup(group, p, SettingsText.GroupLabel(p)) { Description = SettingsText.GroupDescription(p) ?? docs.Property(p) };
                group.Groups.Add(child);
                Walk(child, chain.Concat(new[] { p }).ToArray(), docs, all, formatter, skip);
            }
        }

        private static void AddOption(OptionGroup group, PropertyInfo[] chain, IDocSource docs, List<OptionDef> all, bool formatter)
        {
            var p = chain[chain.Length - 1];
            var kind = KindOf(p);
            if (kind == null) return;
            var def = new OptionDef(group, chain, kind.Value);
            if (kind == OptionKind.Table || kind == OptionKind.StringList) def.ElementType = p.PropertyType.GetGenericArguments()[0];
            if (formatter) OptionText.Describe(def, docs);
            else SettingsText.Describe(def, docs);
            if (kind == OptionKind.Table)
            {
                def.Columns = Properties(def.ElementType)
                    .Select(c => (c, k: KindOf(c)))
                    .Where(x => x.k != null && x.k != OptionKind.Table && x.k != OptionKind.StringList)
                    .Select(x =>
                    {
                        var col = new ColumnDef(x.c, x.k.Value);
                        SettingsText.Describe(col, docs);
                        return col;
                    })
                    .ToList();
            }
            group.Options.Add(def);
            all.Add(def);
        }

        private static OptionKind? KindOf(PropertyInfo p)
        {
            var t = p.PropertyType;
            if (t == typeof(bool)) return OptionKind.Bool;
            if (t == typeof(int)) return OptionKind.Int;
            if (t.IsEnum) return OptionKind.Enum;
            if (t == typeof(Indent)) return OptionKind.Indent;
            if (t == typeof(string))
            {
                if (p.Name == "Color") return OptionKind.Color;
                if (p.Name == "Template") return OptionKind.Code;
                return OptionKind.Text;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                var e = t.GetGenericArguments()[0];
                if (e == typeof(string)) return OptionKind.StringList;
                if (e.IsClass && e.GetConstructor(Type.EmptyTypes) != null) return OptionKind.Table;
            }
            return null;
        }

        private static bool IsGroupType(Type t) =>
            t.IsClass && t != typeof(string) && t != typeof(Indent) && !typeof(IEnumerable).IsAssignableFrom(t)
            && t.Namespace == typeof(FormatProfile).Namespace;

        /// <summary>
        /// The properties the file holds, in declaration order. Base class members come first: the line breaks and
        /// indents every clause has, then what a derived clause adds (its list layout, its JOINs).
        /// </summary>
        internal static IEnumerable<PropertyInfo> Properties(Type t) =>
            t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
             .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                         && p.GetCustomAttribute<JsonIgnoreAttribute>() == null && p.GetCustomAttribute<HiddenSettingAttribute>() == null)
             .OrderBy(p => InheritanceDepth(p.DeclaringType))
             .ThenBy(p => p.MetadataToken);

        private static int InheritanceDepth(Type declaring)
        {
            int d = 0;
            for (var x = declaring; x != null && x != typeof(object); x = x.BaseType) d++;
            return d;
        }
    }
}
