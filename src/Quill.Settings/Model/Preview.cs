using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    public sealed class PreviewResult
    {
        public bool Success;
        public string Text;
        public string Message;
    }

    /// <summary>Formats preview text with a profile, and finds what a single option changes.</summary>
    public static class Preview
    {
        private static readonly IReadOnlyList<Snippet> NoSnippets = new List<Snippet>();

        public static PreviewResult Format(FormatProfile profile, QuillSettings settings, string sql)
        {
            sql = sql ?? "";
            try
            {
                var engine = new QuillEngine(settings ?? new QuillSettings(), profile, NoSnippets);
                var r = engine.FormatDocument(sql);
                if (!r.Success) return new PreviewResult { Success = false, Text = sql, Message = r.Message };
                return new PreviewResult { Success = true, Text = r.ApplyTo(sql), Message = r.Diagnostics.Count > 0 ? r.Message : null };
            }
            catch (Exception ex)
            {
                return new PreviewResult { Success = false, Text = sql, Message = ex.Message };
            }
        }

        /// <summary>Other values to try, to see what an option does: the opposite, the other choices, a bigger or smaller number.</summary>
        public static IEnumerable<object> Alternatives(OptionDef d, object current)
        {
            switch (d.Kind)
            {
                case OptionKind.Bool:
                    yield return !(bool)current;
                    break;
                case OptionKind.Enum:
                    foreach (var c in d.Choices)
                        if (!Equals(c.Value, current)) yield return c.Value;
                    break;
                case OptionKind.Int:
                    int v = (int)current;
                    var seen = new HashSet<int> { v };
                    foreach (var x in new[] { v == 0 ? 1 : 0, v + 100, v * 2, v / 2, d.Max, v + 1 })
                    {
                        int clamped = Math.Max(d.Min, Math.Min(d.Max, x));
                        if (seen.Add(clamped)) yield return clamped;
                    }
                    break;
                case OptionKind.Indent:
                    var i = (Indent)current;
                    if (i.Enabled)
                    {
                        yield return Indent.Off;
                        yield return new Indent(true, (i.Size > 0 ? i.Size : 4) + 4);
                    }
                    else
                    {
                        yield return Indent.On;
                    }
                    break;
            }
        }

        /// <summary>
        /// Lines of <paramref name="formatted"/> (the sample formatted with <paramref name="profile"/>) that some other
        /// value of the option would change. Empty when the option makes no difference to this SQL.
        /// </summary>
        public static HashSet<int> AffectedLines(OptionDef d, FormatProfile profile, QuillSettings settings, string sql, string formatted)
        {
            var current = d.GetValue(profile);
            foreach (var alt in Alternatives(d, current))
            {
                var copy = profile.Clone();
                d.SetValue(copy, alt);
                var other = Format(copy, settings, sql);
                if (!other.Success || other.Text == formatted) continue;
                var changed = LineDiff.ChangedLines(other.Text, formatted);
                if (changed.Count > 0) return changed;
            }
            return new HashSet<int>();
        }

        /// <summary>
        /// The built-in sample that shows an option best: the first one written for its section that the option
        /// changes, else any sample it changes, else the first one written for it.
        /// </summary>
        public static Sample SampleFor(OptionDef d, FormatProfile profile, QuillSettings settings)
        {
            var preferred = Samples.For(d.Path).ToList();
            foreach (var s in preferred.Concat(Samples.All.Except(preferred)))
            {
                var formatted = Format(profile, settings, s.Sql);
                if (formatted.Success && AffectedLines(d, profile, settings, s.Sql, formatted.Text).Count > 0) return s;
            }
            return preferred.FirstOrDefault() ?? Samples.All[0];
        }
    }
}
