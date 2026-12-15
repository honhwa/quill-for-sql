using System.Collections.Generic;

namespace Quill.Core.Formatting.Layout
{
    // A small pretty-printing IR. The statement emitters build a tree of these and the Renderer lays
    // it out against the right margin. Line breaks are "soft" by default: they are newlines when the
    // enclosing group is broken and spaces (or nothing) when the group is kept on one line, which is
    // how the profile's "single line when shorter than N" rules are implemented.

    internal abstract class Doc { }

    /// <summary>Literal text. TokenIndex links it to the source token (-1 for synthetic text).</summary>
    internal sealed class TextDoc : Doc
    {
        public TextDoc(string text, int tokenIndex = -1, bool endsLine = false, bool lead = false)
        {
            Text = text;
            TokenIndex = tokenIndex;
            EndsLine = endsLine;
            Lead = lead;
        }

        public string Text { get; }
        public int TokenIndex { get; }
        /// <summary>
        /// Spaces written even at the start of a line, where other made-up spaces are dropped: the pad that lines
        /// a list's first item up with the items after its leading commas.
        /// </summary>
        public bool Lead { get; }
        /// <summary>True for line comments: nothing may follow on the same line.</summary>
        public bool EndsLine { get; }
        public override string ToString() => Text;
    }

    internal enum BreakLevel
    {
        None = 0,
        /// <summary>Newline when the group is broken; nothing or a space when flat.</summary>
        Soft = 1,
        /// <summary>Always a newline. Forces enclosing groups to break.</summary>
        Hard = 2,
        /// <summary>A newline plus one empty line.</summary>
        Blank = 3,
    }

    internal sealed class LineDoc : Doc
    {
        public static readonly LineDoc Soft = new LineDoc(BreakLevel.Soft, true);
        public static readonly LineDoc SoftNoSpace = new LineDoc(BreakLevel.Soft, false);
        public static readonly LineDoc Hard = new LineDoc(BreakLevel.Hard, true);
        public static readonly LineDoc Blank = new LineDoc(BreakLevel.Blank, true);

        public LineDoc(BreakLevel level, bool spaceWhenFlat)
        {
            Level = level;
            SpaceWhenFlat = spaceWhenFlat;
        }

        public BreakLevel Level { get; }
        public bool SpaceWhenFlat { get; }
        public override string ToString() => Level == BreakLevel.Soft ? (SpaceWhenFlat ? "<soft>" : "<softns>") : "<" + Level + ">";
    }

    internal sealed class ConcatDoc : Doc
    {
        public List<Doc> Parts { get; } = new List<Doc>();
    }

    /// <summary>
    /// Content whose line breaks are indented by Columns more than the surrounding text. An aligning
    /// indent (Align = true) is always written as spaces after the tab indentation, so text lined up
    /// under a column stays lined up whatever the reader's tab width. An absolute indent puts the line
    /// breaks at column Columns whatever the surrounding indentation (labels in the first column).
    /// </summary>
    internal sealed class IndentDoc : Doc
    {
        public IndentDoc(int columns, bool align = false, bool absolute = false)
        {
            Columns = columns;
            Align = align;
            Absolute = absolute;
        }

        public int Columns { get; }
        public bool Align { get; }
        public bool Absolute { get; }
        public ConcatDoc Content { get; } = new ConcatDoc();
    }

    internal sealed class FlatPolicy
    {
        public static readonly FlatPolicy Never = new FlatPolicy();
        public static readonly FlatPolicy Fits = new FlatPolicy { WhenFits = true };
        public static readonly FlatPolicy Always = new FlatPolicy { AlwaysFlat = true };

        public bool AlwaysFlat { get; set; }
        public bool WhenFits { get; set; }
        public int ShorterThan { get; set; }
        public int FewerWordsThan { get; set; }

        public bool IsNever => !AlwaysFlat && !WhenFits && ShorterThan <= 0 && FewerWordsThan <= 0;

        public static FlatPolicy From(Settings.SingleLineRule rule)
        {
            if (rule == null || rule.IsOff) return Never;
            return new FlatPolicy { AlwaysFlat = rule.Always, WhenFits = rule.WhenFitsMargin, ShorterThan = rule.ShorterThan, FewerWordsThan = rule.FewerWordsThan };
        }
    }

    /// <summary>Kept on one line when its policy allows (and it contains no hard breaks), otherwise broken.</summary>
    internal sealed class GroupDoc : Doc
    {
        public GroupDoc(FlatPolicy policy) { Policy = policy; }
        public FlatPolicy Policy { get; }
        public ConcatDoc Content { get; } = new ConcatDoc();
    }

    /// <summary>Different content depending on whether the enclosing group is broken.</summary>
    internal sealed class IfBreakDoc : Doc
    {
        public IfBreakDoc(Doc broken, Doc flat)
        {
            Broken = broken;
            Flat = flat;
        }

        public Doc Broken { get; }
        public Doc Flat { get; }
    }

    /// <summary>
    /// Items laid out left to right, breaking before an item only when it would pass the right
    /// margin. Separators[i] sits between Items[i] and Items[i+1] and should contain a soft line.
    /// </summary>
    internal sealed class FillDoc : Doc
    {
        public List<Doc> Items { get; } = new List<Doc>();
        public List<Doc> Separators { get; } = new List<Doc>();
    }

    /// <summary>
    /// Rows of cells with each column padded to the same width ("table view" stacking).
    /// Separators[i] sits before row i+1. Falls back to unpadded rows if a cell cannot be put on one line.
    /// </summary>
    internal sealed class TableDoc : Doc
    {
        public List<List<Doc>> Rows { get; } = new List<List<Doc>>();
        public List<Doc> Separators { get; } = new List<Doc>();
        /// <summary>Spaces in front of the first row when the table is broken over lines (ListOptions.AlignFirstItem).</summary>
        public string FirstRowPad { get; set; } = "";
    }
}
