using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Formatting;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>A setting "Match my style" would change, worded for the results list.</summary>
    public sealed class MatchedSetting
    {
        public OptionDef Def { get; set; }
        public string From { get; set; }
        public string To { get; set; }
        /// <summary>Statements (or lines, for indentation) laid out better with the new value, and worse.</summary>
        public int For { get; set; }
        public int Against { get; set; }
        /// <summary>Counted in lines: tabs or spaces and the indent size are read from the lines directly.</summary>
        public bool InLines { get; set; }
        public bool Mixed => Against > 0;

        public string Evidence
        {
            get
            {
                string unit = InLines ? "line" : "statement";
                if (Mixed) return $"mixed: {Count(For, unit)} this way, {Against} the other";
                if (For == 0) return null;
                return (InLines ? "seen on " : "seen in ") + Count(For, unit);
            }
        }

        private static string Count(int n, string unit) => n + " " + unit + (n == 1 ? "" : "s");
    }

    /// <summary>What "Match my style" found in the pasted SQL, ready to show.</summary>
    public sealed class MatchOutcome
    {
        public StyleResult Result { get; set; }
        /// <summary>The pasted SQL with "\n" line ends, as the offsets count.</summary>
        public string Sample { get; set; }
        /// <summary>The pasted SQL formatted with the found settings.</summary>
        public string Formatted { get; set; }
        /// <summary>0-based lines that Quill still lays out differently: in the paste, and in Formatted.</summary>
        public HashSet<int> SampleLines { get; } = new HashSet<int>();
        public HashSet<int> FormattedLines { get; } = new HashSet<int>();
        public List<MatchedSetting> Settings { get; set; } = new List<MatchedSetting>();
        public FormatProfile Profile => Result.Profile;
    }

    public static class StyleMatch
    {
        private static readonly IReadOnlyList<Snippet> NoSnippets = new List<Snippet>();
        private static readonly HashSet<string> ReadFromLines = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Text.UseTabs", "Text.IndentSize", "Text.TabSize",
        };

        /// <summary>Learns from <paramref name="sql"/> starting at <paramref name="start"/>. Throws OperationCanceledException.</summary>
        public static MatchOutcome Run(OptionCatalog catalog, FormatProfile start, QuillSettings settings, string sql,
            CancellationToken cancel, IProgress<double> progress)
        {
            settings = settings ?? new QuillSettings();
            string sample = (sql ?? "").Replace("\r\n", "\n");
            var result = new StyleLearner(start, settings.Formatting).Learn(new[] { sample }, cancel, progress);
            var o = new MatchOutcome { Result = result, Sample = sample, Formatted = sample };
            o.Settings = Describe(catalog, start, result);

            FormatResult formatted = null;
            try
            {
                formatted = new QuillEngine(settings, result.Profile, NoSnippets).FormatDocument(sample);
                if (formatted.Success) o.Formatted = formatted.ApplyTo(sample);
                else formatted = null;
            }
            catch (Exception)
            {
                // The paste is shown as it is; the differences still mark it.
            }
            foreach (var d in result.Differences)
            {
                o.SampleLines.Add(LineOf(sample, d.Offset));
                if (formatted != null) o.FormattedLines.Add(LineOf(o.Formatted, formatted.MapOffset(d.Offset)));
            }
            return o;
        }

        /// <summary>The options whose value the learner changed, in the order the options list shows them.</summary>
        internal static List<MatchedSetting> Describe(OptionCatalog catalog, FormatProfile start, StyleResult result)
        {
            var list = new List<MatchedSetting>();
            foreach (var def in catalog.Options)
            {
                object was = def.GetValue(start), now = def.GetValue(result.Profile);
                if (def.SameValue(was, now)) continue;
                var change = result.Changes.FirstOrDefault(c => Covers(def, c.Path));
                list.Add(new MatchedSetting
                {
                    Def = def,
                    From = def.ValueText(was),
                    To = def.ValueText(now),
                    For = change?.For ?? 0,
                    Against = change?.Against ?? 0,
                    InLines = change != null && ReadFromLines.Contains(change.Path),
                });
            }
            return list;
        }

        /// <summary>The option is the learner's setting, or holds it (an indent's on/off, a rule's part).</summary>
        private static bool Covers(OptionDef def, string path) =>
            string.Equals(def.Path, path, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(def.Path + ".", StringComparison.OrdinalIgnoreCase);

        public static int LineOf(string text, int offset)
        {
            int line = 0;
            for (int i = 0; i < offset && i < text.Length; i++)
                if (text[i] == '\n') line++;
            return line;
        }
    }
}
