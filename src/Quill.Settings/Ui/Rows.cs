using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Quill.Core.Settings;
using Quill.Settings.Model;

namespace Quill.Settings.Ui
{
    internal abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    /// <summary>A row of the options list: a heading or an option, on one page of the window.</summary>
    internal abstract class Row : Observable
    {
        private bool _visible = true;

        /// <summary>The page the row is on ("formatting", "completion" ...).</summary>
        public string Page { get; set; }

        public bool IsVisible
        {
            get => _visible;
            set
            {
                if (_visible == value) return;
                _visible = value;
                Raise();
                Raise(nameof(Visibility));
            }
        }

        public Visibility Visibility => _visible ? Visibility.Visible : Visibility.Collapsed;

        private bool _inResults;

        /// <summary>Shown among search results, where clicking its name goes to it.</summary>
        public bool InResults
        {
            get => _inResults;
            set
            {
                if (_inResults == value) return;
                _inResults = value;
                Raise();
            }
        }
    }

    /// <summary>A section title ("SELECT"), a group heading inside it ("FROM > JOINs"), or a page title shown while searching.</summary>
    internal sealed class HeaderRow : Row
    {
        public HeaderRow(OptionGroup group, string page)
        {
            Group = group;
            Page = page;
            IsSection = group.Depth == 0;
            var parts = new List<string>();
            for (var g = group; g != null && g.Depth >= 1; g = g.Parent) parts.Insert(0, g.Label);
            Title = IsSection ? group.Label : string.Join("  ›  ", parts);
            Description = group.Description;
        }

        /// <summary>A page's title, shown above its matches while searching (the formatter page has no section of its own).</summary>
        public HeaderRow(string title, string page)
        {
            Page = page;
            IsSection = true;
            IsPageTitle = true;
            Title = title;
        }

        public OptionGroup Group { get; }
        public bool IsSection { get; }
        public bool IsPageTitle { get; }
        public string Title { get; set; }
        public string Description { get; }
        public Visibility DescriptionVisibility => string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A line with a link, shown while searching (snippets that match, on their own page).</summary>
    internal sealed class LinkRow : Row
    {
        private string _text;

        public LinkRow(string page, string action)
        {
            Page = page;
            Action = action;
        }

        public string Action { get; }

        public string Text
        {
            get => _text;
            set
            {
                _text = value;
                Raise();
            }
        }
    }

    internal sealed class IndentChoice
    {
        public IndentChoice(string label, bool enabled, int size)
        {
            Label = label;
            Enabled = enabled;
            Size = size;
        }

        public string Label { get; }
        public bool Enabled { get; }
        public int Size { get; }
        public override string ToString() => Label;
    }

    /// <summary>One option: its value from the file being edited, and whether it is changed or customized.</summary>
    internal sealed class OptionRow : Row
    {
        private readonly Func<OptionSession> _session;
        private bool _selected;
        private string _intText;
        private string _listText;
        private List<IndentChoice> _indentChoices;

        public OptionRow(OptionDef def, Func<OptionSession> session, string page)
        {
            Def = def;
            _session = session;
            Page = page;
            SearchText = (def.Label + " " + HelpText.Plain(def.Description) + " " + def.Path + " " + def.Breadcrumb + " "
                + string.Join(" ", def.Choices.Select(c => c.Label)) + " "
                + string.Join(" ", def.Columns.Select(c => c.Label + " " + c.Description))).ToLowerInvariant();
            SearchLabel = (def.Label ?? "").ToLowerInvariant();
            SearchDescription = HelpText.Plain(def.Description ?? "").ToLowerInvariant();
        }

        public OptionDef Def { get; }
        public string Label => Def.Label;
        public string Description => Def.Description;
        public Visibility DescriptionVisibility => string.IsNullOrEmpty(Def.Description) ? Visibility.Collapsed : Visibility.Visible;
        public string SearchText { get; }
        /// <summary>The name and the description, lowercase, for ranking search results.</summary>
        public string SearchLabel { get; }
        public string SearchDescription { get; }
        public OptionKind Kind => Def.Kind;
        public string Tooltip => (Def.Catalog != null && Def.Catalog.IsFormatter ? "Profile: " : "settings.json: ") + Def.Path;
        public bool IsFormatter => Def.Catalog != null && Def.Catalog.IsFormatter;

        public OptionSession Session => _session();

        public object Value
        {
            get => Session.Get(Def);
            set => Session.Set(Def, value);
        }

        public bool BoolValue
        {
            get => Value is bool b && b;
            set => Value = value;
        }

        /// <summary>The option it depends on is on, or it depends on none. Off: shown greyed out, with what to turn on.</summary>
        public bool IsAvailable => Def.Requires == null || Session.Get(Def.Requires) is bool b && b;
        public string RequiresText => Def.Requires == null ? null : "Turn on \"" + Def.Requires.Label + "\" to use this.";
        public Visibility RequiresVisibility => IsAvailable ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>The values to pick from; a value the file holds that is not one of them is listed too, so it shows.</summary>
        public IReadOnlyList<EnumChoice> Choices
        {
            get
            {
                var v = Value;
                if (v == null || Def.Choices.Any(c => Equals(c.Value, v))) return Def.Choices;
                return Def.Choices.Concat(new[] { new EnumChoice(v, Display(v), "Set in the file") }).ToList();
            }
        }

        private static string Display(object v) => v is string s ? "\"" + s.Replace("\t", "\\t") + "\"" : Convert.ToString(v, CultureInfo.InvariantCulture);

        public EnumChoice SelectedChoice
        {
            get => Choices.FirstOrDefault(c => Equals(c.Value, Value));
            set
            {
                if (value != null) Value = value.Value;
            }
        }

        public string ChoiceTooltip => SelectedChoice?.Description;

        public List<IndentChoice> IndentChoices
        {
            get
            {
                if (_indentChoices != null) return _indentChoices;
                var list = new List<IndentChoice> { new IndentChoice("Off", false, 0), new IndentChoice("One indent", true, 0) };
                for (int n = 1; n <= 8; n++) list.Add(new IndentChoice(n == 1 ? "1 column" : n + " columns", true, n));
                if (Value is Indent i && i.Enabled && i.Size > 8) list.Add(new IndentChoice(i.Size + " columns", true, i.Size));
                return _indentChoices = list;
            }
        }

        public IndentChoice SelectedIndent
        {
            get
            {
                var i = Value as Indent ?? Indent.Off;
                if (!i.Enabled) return IndentChoices[0];
                var match = IndentChoices.FirstOrDefault(c => c.Enabled && c.Size == i.Size);
                if (match != null) return match;
                _indentChoices = null;
                return IndentChoices.FirstOrDefault(c => c.Enabled && c.Size == i.Size);
            }
            set
            {
                if (value != null) Value = new Indent(value.Enabled, value.Enabled ? value.Size : 0);
            }
        }

        public string IntText
        {
            get => _intText ?? Convert.ToString(Value, CultureInfo.InvariantCulture);
            set
            {
                _intText = value;
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= Def.Min && n <= Def.Max)
                {
                    _intText = null;
                    Value = n;
                }
                Raise(nameof(IntInvalid));
            }
        }

        public bool IntInvalid => _intText != null;

        public void Step(int delta)
        {
            if (!(Value is int v)) return;
            int n = Math.Max(Def.Min, Math.Min(Def.Max, v + delta));
            _intText = null;
            Value = n;
        }

        public string TextValue
        {
            get => Value as string ?? "";
            set => Value = value ?? "";
        }

        /// <summary>A list of strings as one line: "tbl, vw, usp".</summary>
        public string ListText
        {
            get => _listText ?? string.Join(", ", (Value as IEnumerable<string>) ?? Enumerable.Empty<string>());
            set
            {
                _listText = value;
                Value = (value ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            }
        }

        /// <summary>The built-in text a Code option starts from when empty (CRUD templates), or null.</summary>
        public string BuiltInText => Templates.BuiltIn(Def);
        public Visibility BuiltInVisibility => BuiltInText != null && TextValue.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        public bool IsSelected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                Raise();
            }
        }

        /// <summary>Changed since the last save.</summary>
        public bool IsDirty => Session.IsDirty(Def);

        /// <summary>Not Quill's default.</summary>
        public bool IsCustomized => Session.IsCustomized(Def);

        public Visibility DirtyVisibility => IsDirty ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ResetVisibility => IsCustomized && Def.CanReset ? Visibility.Visible : Visibility.Collapsed;

        public string DefaultText => Def.ValueText(Def.GetValue(Session.Defaults));

        public string ResetTooltip => "Back to Quill's default: " + DefaultText;

        /// <summary>The value changed (by this row, Reset, Revert or another profile): refresh everything shown.</summary>
        /// <summary>A table shows values from elsewhere (the environment names): rebuild it though its rows did not change.</summary>
        public void RefreshTable() => Raise("Table");

        public void Refresh()
        {
            _intText = null;
            _listText = null;
            _indentChoices = null;
            RaiseAll();
        }
    }

    /// <summary>An entry of the list on the left: a page, or a section of the formatter page under it.</summary>
    internal sealed class SectionItem : Observable
    {
        private int _customized;
        private bool _shown = true;

        public SectionItem(string page, string label, HeaderRow header, bool isSub)
        {
            Page = page;
            Label = label;
            Header = header;
            IsSub = isSub;
        }

        public string Page { get; }
        public string Label { get; }
        /// <summary>The heading to scroll to (formatter sections); null for a page.</summary>
        public HeaderRow Header { get; }
        public bool IsSub { get; }
        /// <summary>The entry it is listed under (Formatting or a group); null at the top level.</summary>
        public SectionItem Parent { get; set; }
        /// <summary>A group of pages: opens its first page (<see cref="Page"/>), which is also listed under it.</summary>
        public bool IsGroup { get; set; }
        /// <summary>Options counted for the badge.</summary>
        public List<OptionRow> Rows { get; } = new List<OptionRow>();
        public Thickness Indent => IsSub ? new Thickness(28, 0, 0, 0) : new Thickness(0);

        private static readonly Geometry Open = FrozenGeometry("M0,2 L4,6 L8,2");
        private static readonly Geometry Closed = FrozenGeometry("M2,0 L6,4 L2,8");
        private bool _expanded = true;
        private bool _childrenShown = true;

        /// <summary>Has sections under it in the list (Formatting): shows an arrow that folds them.</summary>
        public bool HasChildren { get; set; }

        /// <summary>Its sections are listed (while its page is open).</summary>
        public bool Expanded
        {
            get => _expanded;
            set
            {
                if (_expanded == value) return;
                _expanded = value;
                Raise();
            }
        }

        /// <summary>Its sections are on screen now (folded, or another page open: not). The arrow follows this.</summary>
        public bool ChildrenShown
        {
            get => _childrenShown;
            set
            {
                if (_childrenShown == value) return;
                _childrenShown = value;
                Raise();
                Raise(nameof(ChevronData));
                Raise(nameof(ChevronTooltip));
            }
        }

        /// <summary>Pages keep the arrow's room so their labels line up; sections have none.</summary>
        public Visibility ChevronVisibility => IsSub ? Visibility.Collapsed : HasChildren ? Visibility.Visible : Visibility.Hidden;
        public Geometry ChevronData => _childrenShown ? Open : Closed;
        public string ChevronTooltip => _childrenShown ? "Collapse" : "Expand";

        private static Geometry FrozenGeometry(string data)
        {
            var g = Geometry.Parse(data);
            g.Freeze();
            return g;
        }
        public double LabelSize => IsSub ? 12 : 12.5;

        /// <summary>Entries under Formatting or a group show while it is unfolded.</summary>
        public bool Shown
        {
            get => _shown;
            set
            {
                if (_shown == value) return;
                _shown = value;
                Raise();
                Raise(nameof(ShownVisibility));
            }
        }

        public Visibility ShownVisibility => _shown ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>How many options of the section differ from Quill's defaults.</summary>
        public int Customized
        {
            get => _customized;
            set
            {
                if (_customized == value) return;
                _customized = value;
                Raise();
                Raise(nameof(CustomizedText));
                Raise(nameof(CustomizedVisibility));
            }
        }

        public string CustomizedText => _customized.ToString(CultureInfo.InvariantCulture);
        public Visibility CustomizedVisibility => _customized > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string CustomizedTooltip => _customized == 1 ? "1 option here differs from Quill's default" : _customized + " options here differ from Quill's defaults";
    }

    /// <summary>An entry of the preview's SQL picker: your SQL or a built-in sample.</summary>
    internal sealed class SampleItem
    {
        public SampleItem(Sample sample)
        {
            Sample = sample;
        }

        public Sample Sample { get; }
        public bool IsUser => Sample == null;
        public string Title => Sample?.Title ?? "Your SQL";
        public override string ToString() => Title;
    }
}
