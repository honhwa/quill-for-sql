using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Json;
using Quill.Core.Parsing;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    /// <summary>
    /// "Match my style": finds the profile settings that reproduce SQL the user pasted, formatted the way they like.
    ///
    /// The formatter only changes white space and the case of words, never the words themselves, so the sample and
    /// any formatting of it have the same tokens in the same order. Comparing the two token by token (is there a line
    /// break before this word, at what indent, a space or not, and in what case) gives a score: the number of places
    /// where Quill's layout differs from the sample. The learner then searches for the profile with the lowest score:
    ///
    ///  1. Tabs or spaces and the indent size are read straight from the sample's indentation.
    ///  2. Every other setting is tried with each of its values, keeping the best (coordinate descent, a few passes).
    ///     A setting whose values all give the same output has no evidence in the sample and keeps its value; on a tie
    ///     the current value stays, so nothing changes without evidence.
    ///  3. Settings of the same clause are tried in pairs (break after FROM only helps with its contents indented).
    ///  4. "Same as SELECT" switches: the SELECT settings are copied in first, so turning one off changes nothing
    ///     until the copy is tuned; it stays off only when that tuning wins.
    ///
    /// Values that keep the sample as written ("do not change" case, "ignore" operator spacing) always reproduce it
    /// and would hide an inconsistent sample's majority, so they win only when no real value comes close.
    /// </summary>
    public sealed class StyleLearner
    {
        private const int TokenChanged = 1000;
        private const int Failed = 100000;
        private readonly FormatProfile _start;
        private readonly FormattingSettings _settings;

        public StyleLearner(FormatProfile start, FormattingSettings settings = null)
        {
            _start = (start ?? new FormatProfile()).Clone();
            _settings = settings ?? new FormattingSettings();
        }

        // ------------------------------------------------------------------ entry point

        /// <summary>Learns from the samples (each pasted text). Throws OperationCanceledException when cancelled.</summary>
        public StyleResult Learn(IList<string> samples, CancellationToken cancel = default(CancellationToken), IProgress<double> progress = null)
        {
            var result = new StyleResult();
            var batches = Parse(samples ?? new List<string>(), result);
            var areas = new AreaVisitor();
            foreach (var b in batches) b.Parsed.Script.Accept(areas);
            result.NotCovered = StyleAreas.All.Where(a => !areas.Seen.Contains(a)).ToList();
            result.Statements = batches.Sum(b => b.StatementCount);

            var p = _start.Clone();
            var direct = InferIndentation(batches, p);
            foreach (var b in batches) Measure(b, p.Text.TabSize);
            if (batches.Count == 0)
            {
                result.Profile = p;
                result.Changes = Changes(p, direct, null);
                return result;
            }

            var search = new Search(this, batches, cancel, progress);
            var leaves = Leaves(p);
            var switches = leaves.Where(l => SwitchTargets.ContainsKey(l.Path)).ToList();
            var normal = leaves.Where(l => !SwitchTargets.ContainsKey(l.Path)).ToList();
            search.Expect(normal.Sum(l => l.Values.Length - 1) * 2 + switches.Count * 200);

            var current = search.Run(p);
            var relevant = new HashSet<Leaf>();
            search.Descend(p, normal, ref current, relevant, passes: 3);
            search.Pairs(p, normal.Where(relevant.Contains).ToList(), ref current);
            search.Descend(p, normal.Where(relevant.Contains).ToList(), ref current, relevant, passes: 1);
            foreach (var sw in switches) p = search.TrySwitch(p, sw, normal, ref current);

            result.Profile = p;
            result.Changes = Changes(p, direct, search);
            result.Differences = Differences(batches, search.Layouts(p), p.Text.TabSize);
            progress?.Report(1);
            return result;
        }

        // ------------------------------------------------------------------ samples

        private sealed class Batch
        {
            public int Sample;
            public int Start;
            public ParsedBatch Parsed;
            public int[] Code;
            public string[] Texts;
            public Gap[] Gaps;
            public int[] Statement;
            public int StatementCount;
        }

        private struct Gap
        {
            public int Lines;
            public int Column;
            public int Spaces;
            public bool Comment;
        }

        private List<Batch> Parse(IList<string> samples, StyleResult result)
        {
            var batches = new List<Batch>();
            for (int i = 0; i < samples.Count; i++)
            {
                string text = (samples[i] ?? "").Replace("\r\n", "\n");
                if (string.IsNullOrWhiteSpace(text)) continue;
                var lines = new LineIndex(text);
                foreach (var seg in SqlScript.Split(text, _settings.SqlVersion))
                {
                    if (seg.Kind != SegmentKind.Batch || string.IsNullOrWhiteSpace(text.Substring(seg.Start, seg.Length))) continue;
                    var parsed = SqlScript.Parse(text, seg, _settings.SqlVersion, lines);
                    if (!parsed.Ok)
                    {
                        var e = parsed.Errors.FirstOrDefault();
                        result.Problems.Add(new StyleProblem { Sample = i, Offset = e?.Offset ?? seg.Start, Message = e != null ? $"line {e.Line}: {e.Message}" : "does not parse" });
                        continue;
                    }
                    var b = new Batch { Sample = i, Start = seg.Start, Parsed = parsed };
                    var code = new List<int>();
                    for (int t = 0; t < parsed.Tokens.Count; t++)
                        if (IsCode(parsed.Tokens[t])) code.Add(t);
                    if (code.Count == 0) continue;
                    b.Code = code.ToArray();
                    b.Texts = b.Code.Select(t => parsed.Tokens[t].Text).ToArray();
                    b.Statement = new int[b.Code.Length];
                    var statements = parsed.Statements ?? new List<TSqlStatement>();
                    b.StatementCount = statements.Count;
                    for (int k = 0, s = 0; k < b.Code.Length; k++)
                    {
                        while (s < statements.Count - 1 && b.Code[k] > statements[s].LastTokenIndex) s++;
                        b.Statement[k] = statements.Count == 0 ? 0 : s;
                    }
                    batches.Add(b);
                }
            }
            return batches;
        }

        private static bool IsCode(TSqlParserToken t) =>
            t.TokenType != TSqlTokenType.WhiteSpace && t.TokenType != TSqlTokenType.EndOfFile
            && t.TokenType != TSqlTokenType.SingleLineComment && t.TokenType != TSqlTokenType.MultilineComment
            && !string.IsNullOrEmpty(t.Text);

        /// <summary>The sample's own gaps, with indents measured from its least indented line.</summary>
        private static void Measure(Batch b, int tabSize)
        {
            var toks = b.Parsed.Tokens;
            string text = b.Parsed.Text;
            b.Gaps = new Gap[b.Code.Length];
            int baseline = Column(text, toks[b.Code[0]].Offset, tabSize);
            for (int k = 1; k < b.Code.Length; k++)
            {
                var a = toks[b.Code[k - 1]];
                b.Gaps[k] = GapOf(text, a.Offset + a.Text.Length, toks[b.Code[k]].Offset, tabSize, HasComment(toks, b.Code[k - 1], b.Code[k]));
                if (b.Gaps[k].Lines > 0) baseline = Math.Min(baseline, b.Gaps[k].Column);
            }
            for (int k = 1; k < b.Code.Length; k++)
                if (b.Gaps[k].Lines > 0) b.Gaps[k].Column -= baseline;
        }

        private static bool HasComment(IList<TSqlParserToken> toks, int from, int to)
        {
            for (int t = from + 1; t < to; t++)
                if (toks[t].TokenType == TSqlTokenType.SingleLineComment || toks[t].TokenType == TSqlTokenType.MultilineComment) return true;
            return false;
        }

        private static Gap GapOf(string text, int from, int to, int tabSize, bool comment)
        {
            var g = new Gap { Comment = comment };
            if (to < from) return g;
            for (int i = from; i < to; i++)
                if (text[i] == '\n') g.Lines++;
            if (g.Lines > 0) g.Column = Column(text, to, tabSize);
            else g.Spaces = to - from;
            return g;
        }

        private static int Column(string text, int offset, int tabSize)
        {
            int start = offset;
            while (start > 0 && text[start - 1] != '\n') start--;
            int col = 0;
            for (int i = start; i < offset; i++) col = text[i] == '\t' ? (col / tabSize + 1) * tabSize : col + 1;
            return col;
        }

        // ------------------------------------------------------------------ indentation, read directly

        private sealed class Direct
        {
            public bool? UseTabs;
            public int TabLines;
            public int SpaceLines;
            public int? IndentSize;
            public int IndentSteps;
        }

        private static Direct InferIndentation(List<Batch> batches, FormatProfile p)
        {
            var d = new Direct();
            var steps = new Dictionary<int, int>();
            foreach (var b in batches)
            {
                string text = b.Parsed.Text;
                int previous = -1;
                foreach (var t in b.Code.Select(i => b.Parsed.Tokens[i]))
                {
                    int lineStart = t.Offset;
                    while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;
                    string lead = text.Substring(lineStart, t.Offset - lineStart);
                    if (lead.Trim().Length > 0) continue; // not the first word on its line
                    if (lead.IndexOf('\t') >= 0) d.TabLines++;
                    else if (lead.Length > 0) d.SpaceLines++;
                    if (lead.IndexOf('\t') < 0)
                    {
                        if (previous >= 0 && lead.Length > previous)
                        {
                            int step = lead.Length - previous;
                            steps[step] = steps.TryGetValue(step, out int n) ? n + 1 : 1;
                        }
                        previous = lead.Length;
                    }
                    else previous = -1;
                }
            }
            if (d.TabLines + d.SpaceLines >= 2)
            {
                d.UseTabs = d.TabLines > d.SpaceLines;
                p.Text.UseTabs = d.UseTabs.Value;
            }
            if (d.UseTabs == false && steps.Count > 0)
            {
                // The usual step between an indented line and the line above it: 2, 3, 4 or 8 columns.
                var best = steps.Where(kv => kv.Key >= 2 && kv.Key <= 8).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).FirstOrDefault();
                if (best.Value > 0)
                {
                    d.IndentSize = best.Key;
                    d.IndentSteps = best.Value;
                    p.Text.IndentSize = best.Key;
                    p.Text.TabSize = best.Key;
                }
            }
            return d;
        }

        // ------------------------------------------------------------------ scoring

        private sealed class Eval
        {
            public int Total;
            public string[] Outputs;
            public int[][] PerStatement;
        }

        private sealed class Search
        {
            private readonly StyleLearner _l;
            private readonly List<Batch> _batches;
            private readonly CancellationToken _cancel;
            private readonly IProgress<double> _progress;
            private double _expected = 1;
            private int _done;

            public Search(StyleLearner l, List<Batch> batches, CancellationToken cancel, IProgress<double> progress)
            {
                _l = l;
                _batches = batches;
                _cancel = cancel;
                _progress = progress;
            }

            public void Expect(int trials) => _expected = Math.Max(1, trials);

            public Eval Run(FormatProfile p)
            {
                _cancel.ThrowIfCancellationRequested();
                if (++_done % 20 == 0) _progress?.Report(Math.Min(0.99, _done / _expected));
                var f = new SqlFormatter(p, _l._settings);
                var e = new Eval { Outputs = new string[_batches.Count], PerStatement = new int[_batches.Count][] };
                for (int i = 0; i < _batches.Count; i++)
                {
                    var b = _batches[i];
                    var per = new int[Math.Max(1, b.StatementCount)];
                    try
                    {
                        var o = f.Layout(b.Parsed);
                        e.Outputs[i] = o.Text;
                        Score(b, o, p.Text.TabSize, per, null);
                    }
                    catch (Exception)
                    {
                        e.Outputs[i] = null;
                        per[0] += Failed;
                    }
                    e.PerStatement[i] = per;
                    e.Total += per.Sum();
                }
                return e;
            }

            public List<SqlFormatter.BatchOutput> Layouts(FormatProfile p)
            {
                var f = new SqlFormatter(p, _l._settings);
                return _batches.Select(b =>
                {
                    try { return f.Layout(b.Parsed); }
                    catch (Exception) { return null; }
                }).ToList();
            }

            // -------------------------------------------------------------- coordinate descent

            /// <summary>Tries each leaf's values in turn and keeps the best; repeats until nothing changes.</summary>
            public void Descend(FormatProfile p, List<Leaf> leaves, ref Eval current, HashSet<Leaf> relevant, int passes)
            {
                for (int pass = 0; pass < passes; pass++)
                {
                    bool changed = false;
                    foreach (var leaf in leaves)
                    {
                        if (pass > 0 && relevant != null && !relevant.Contains(leaf)) continue;
                        object was = leaf.Get(p);
                        var scored = new List<(object Value, Eval Eval)> { (was, current) };
                        foreach (var v in leaf.Values)
                        {
                            if (Equals(v, was)) continue;
                            leaf.Set(p, v);
                            var e = Run(p);
                            if (relevant != null && !SameOutputs(e, current)) relevant.Add(leaf);
                            scored.Add((v, e));
                        }
                        var pick = Choose(leaf, was, scored);
                        leaf.Set(p, pick.Value);
                        if (!Equals(pick.Value, was))
                        {
                            current = pick.Eval;
                            changed = true;
                        }
                    }
                    if (!changed) break;
                }
            }

            /// <summary>Two settings of the same clause changed together, for layouts that need both.</summary>
            public void Pairs(FormatProfile p, List<Leaf> relevant, ref Eval current)
            {
                foreach (var group in relevant.GroupBy(l => l.Group).Where(g => g.Count() >= 2 && g.Count() <= 10))
                {
                    var list = group.ToList();
                    for (int i = 0; i < list.Count; i++)
                    {
                        for (int j = i + 1; j < list.Count; j++)
                        {
                            Leaf a = list[i], b = list[j];
                            object wasA = a.Get(p), wasB = b.Get(p);
                            object bestA = wasA, bestB = wasB;
                            var best = current;
                            foreach (var va in a.Values.Where(v => !Equals(v, wasA) && !Equals(v, a.Preserve)))
                            {
                                foreach (var vb in b.Values.Where(v => !Equals(v, wasB) && !Equals(v, b.Preserve)))
                                {
                                    a.Set(p, va);
                                    b.Set(p, vb);
                                    var e = Run(p);
                                    if (e.Total < best.Total)
                                    {
                                        best = e;
                                        bestA = va;
                                        bestB = vb;
                                    }
                                }
                            }
                            a.Set(p, bestA);
                            b.Set(p, bestB);
                            current = best;
                        }
                    }
                }
            }

            /// <summary>
            /// A "same as SELECT" switch that is on: turned off with the SELECT settings copied in, the copy tuned on
            /// its own, and kept only when that reproduces the sample better.
            /// </summary>
            public FormatProfile TrySwitch(FormatProfile p, Leaf sw, List<Leaf> all, ref Eval current)
            {
                if (!(sw.Get(p) is bool on) || !on) return p;
                var (source, target) = SwitchTargets[sw.Path];
                var trial = p.Clone();
                sw.Set(trial, false);
                SetPath(trial, target, DeepCopy(GetPath(trial, source)));
                var leaves = all.Where(l => l.Path.StartsWith(target + ".", StringComparison.Ordinal)).ToList();
                var e = Run(trial);
                var relevant = new HashSet<Leaf>();
                Descend(trial, leaves, ref e, relevant, passes: 2);
                if (e.Total < current.Total)
                {
                    current = e;
                    return trial;
                }
                return p;
            }

            // -------------------------------------------------------------- per-setting evidence

            /// <summary>For a changed setting: statements that prefer the chosen value, and statements that prefer the runner-up.</summary>
            public (int For, int Against) Evidence(FormatProfile p, Leaf leaf)
            {
                object chosen = leaf.Get(p);
                var current = Run(p);
                Eval runnerUp = null;
                foreach (var v in leaf.Values.Where(v => !Equals(v, chosen) && !Equals(v, leaf.Preserve)))
                {
                    leaf.Set(p, v);
                    var e = Run(p);
                    if (runnerUp == null || e.Total < runnerUp.Total) runnerUp = e;
                }
                leaf.Set(p, chosen);
                if (runnerUp == null) return (0, 0);
                int pro = 0, con = 0;
                for (int i = 0; i < current.PerStatement.Length; i++)
                    for (int s = 0; s < current.PerStatement[i].Length; s++)
                    {
                        int d = runnerUp.PerStatement[i][s] - current.PerStatement[i][s];
                        if (d > 0) pro++;
                        else if (d < 0) con++;
                    }
                return (pro, con);
            }

            private static bool SameOutputs(Eval a, Eval b)
            {
                for (int i = 0; i < a.Outputs.Length; i++)
                    if (!string.Equals(a.Outputs[i], b.Outputs[i], StringComparison.Ordinal)) return false;
                return true;
            }
        }

        /// <summary>
        /// The value to keep: the lowest score among real values, the current value on a tie. A value that keeps the
        /// sample as written wins only when it is the current value and nothing beats it, or when no real value
        /// comes within a tenth of the worst one (the sample really is mixed, as identifiers in CamelCase are).
        /// </summary>
        private static (object Value, Eval Eval) Choose(Leaf leaf, object was, List<(object Value, Eval Eval)> scored)
        {
            var concrete = scored.Where(x => leaf.Preserve == null || !Equals(x.Value, leaf.Preserve)).ToList();
            if (concrete.Count == 0) return scored[0];
            int best = concrete.Min(x => x.Eval.Total);
            int worst = concrete.Max(x => x.Eval.Total);
            if (leaf.Preserve != null)
            {
                var keep = scored.FirstOrDefault(x => Equals(x.Value, leaf.Preserve));
                if (keep.Eval != null)
                {
                    if (Equals(was, leaf.Preserve) && keep.Eval.Total <= best) return keep;
                    bool clear = best == 0 || best * 10 <= worst;
                    if (keep.Eval.Total < best && !clear) return keep;
                }
            }
            var top = concrete.Where(x => x.Eval.Total == best).ToList();
            return top.FirstOrDefault(x => Equals(x.Value, was)).Eval != null ? top.First(x => Equals(x.Value, was)) : top[0];
        }

        /// <summary>Adds the places where <paramref name="o"/> differs from the sample to the scores per statement.</summary>
        private static void Score(Batch b, SqlFormatter.BatchOutput o, int tabSize, int[] perStatement, List<StyleDifference> where)
        {
            var toks = b.Parsed.Tokens;
            string text = o.Text;
            int prevEnd = -1;
            for (int k = 0; k < b.Code.Length; k++)
            {
                int s = Math.Min(b.Statement[k], perStatement.Length - 1);
                if (!o.Offsets.TryGetValue(b.Code[k], out int at) || at + b.Texts[k].Length > text.Length)
                {
                    prevEnd = -1;
                    continue;
                }
                string written = text.Substring(at, b.Texts[k].Length);
                if (!string.Equals(written, b.Texts[k], StringComparison.Ordinal))
                {
                    if (string.Equals(written, b.Texts[k], StringComparison.OrdinalIgnoreCase))
                    {
                        perStatement[s]++;
                        where?.Add(Difference(b, k, "case", b.Texts[k], written));
                    }
                    else perStatement[s] += TokenChanged;
                }
                if (k > 0 && prevEnd >= 0)
                {
                    var mine = GapOf(text, prevEnd, at, tabSize, b.Gaps[k].Comment);
                    int cost = GapCost(b.Gaps[k], mine, out string kind);
                    if (cost > 0)
                    {
                        perStatement[s] += cost;
                        where?.Add(Difference(b, k, kind, Describe(b.Gaps[k], kind), Describe(mine, kind)));
                    }
                }
                prevEnd = at + b.Texts[k].Length;
            }
        }

        private static int GapCost(Gap sample, Gap mine, out string kind)
        {
            kind = null;
            bool a = sample.Lines > 0, b = mine.Lines > 0;
            if (a != b)
            {
                kind = "line break";
                return 2;
            }
            if (a)
            {
                int cost = 0;
                if ((sample.Lines > 1) != (mine.Lines > 1))
                {
                    kind = "blank line";
                    cost++;
                }
                if (sample.Column != mine.Column)
                {
                    kind = kind ?? "indent";
                    cost++;
                }
                return cost;
            }
            if (sample.Comment || mine.Comment) return 0;
            if (SpaceClass(sample.Spaces) == SpaceClass(mine.Spaces)) return 0;
            kind = "space";
            return 1;
        }

        private static int SpaceClass(int spaces) => spaces == 0 ? 0 : spaces == 1 ? 1 : 2;

        private static string Describe(Gap g, string kind)
        {
            switch (kind)
            {
                case "line break": return g.Lines > 0 ? "a line break" : "no line break";
                case "blank line": return g.Lines > 1 ? "a blank line" : "no blank line";
                case "indent": return $"indented {g.Column}";
                default: return g.Spaces == 0 ? "no space" : g.Spaces == 1 ? "a space" : $"{g.Spaces} spaces";
            }
        }

        private static StyleDifference Difference(Batch b, int k, string kind, string sample, string quill)
        {
            var t = b.Parsed.Tokens[b.Code[k]];
            return new StyleDifference { Sample = b.Sample, Offset = b.Start + t.Offset, Length = t.Text.Length, Kind = kind, InSample = sample, FromQuill = quill };
        }

        private static List<StyleDifference> Differences(List<Batch> batches, List<SqlFormatter.BatchOutput> outputs, int tabSize)
        {
            var list = new List<StyleDifference>();
            for (int i = 0; i < batches.Count; i++)
            {
                if (outputs[i] == null) continue;
                Score(batches[i], outputs[i], tabSize, new int[Math.Max(1, batches[i].StatementCount)], list);
            }
            return list;
        }

        // ------------------------------------------------------------------ settings as leaves

        internal sealed class Leaf
        {
            public string Path;
            public string Group;
            public PropertyInfo[] Chain;
            public bool IsIndent;
            public object[] Values;
            /// <summary>The value that keeps the sample as written, or null.</summary>
            public object Preserve;

            public object Get(FormatProfile p)
            {
                object o = Parent(p);
                var v = o == null ? null : Chain[Chain.Length - 1].GetValue(o, null);
                return IsIndent ? (object)(v is Indent i && i.Enabled) : v;
            }

            public void Set(FormatProfile p, object value)
            {
                object o = Parent(p);
                if (o == null) return;
                var prop = Chain[Chain.Length - 1];
                if (IsIndent)
                {
                    var i = prop.GetValue(o, null) as Indent;
                    if (i == null) prop.SetValue(o, new Indent((bool)value), null);
                    else i.Enabled = (bool)value;
                }
                else prop.SetValue(o, value, null);
            }

            private object Parent(FormatProfile p)
            {
                object o = p;
                for (int i = 0; i < Chain.Length - 1 && o != null; i++) o = Chain[i].GetValue(o, null);
                return o;
            }
        }

        /// <summary>"Same as SELECT" switches: the switch, the settings it borrows, and the settings it stands for.</summary>
        private static readonly Dictionary<string, (string Source, string Target)> SwitchTargets = new Dictionary<string, (string, string)>
        {
            ["Subquery.UseSameAsSelect"] = ("Select", "Subquery.Query"),
            ["Update.From.UseSameAsSelect"] = ("Select.From", "Update.From.From"),
            ["Delete.From.UseSameAsSelect"] = ("Select.From", "Delete.From.From"),
        };

        /// <summary>Set from the sample directly, or not layout at all.</summary>
        private static readonly HashSet<string> NotSearched = new HashSet<string>
        {
            "Name", "Description", "Text.TabSize", "Text.IndentSize", "Text.UseTabs", "Misc.BlankLineAfterGo",
        };

        internal static List<Leaf> Leaves(FormatProfile p)
        {
            var leaves = new List<Leaf>();
            Walk(p, new List<PropertyInfo>(), leaves);
            // Settings that reach every statement first: they decide most of the score.
            string[] first = { "TextCase.", "Lists.", "Spacing.", "Text." };
            int Rank(Leaf l)
            {
                int i = Array.FindIndex(first, f => l.Path.StartsWith(f, StringComparison.Ordinal));
                return i >= 0 ? i : first.Length;
            }
            // "Keep on one line" rules from the narrowest to the broadest, so the first that fits is the gentlest.
            int Breadth(Leaf l) => l.Path.EndsWith(".WhenFitsMargin", StringComparison.Ordinal) ? 1 : l.Path.EndsWith(".Always", StringComparison.Ordinal) ? 2 : 0;
            return leaves.OrderBy(Rank).ThenBy(Breadth).ToList();
        }

        private static void Walk(object o, List<PropertyInfo> chain, List<Leaf> leaves)
        {
            foreach (var prop in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0) continue;
                if (prop.GetCustomAttributes(typeof(JsonIgnoreAttribute), true).Length > 0) continue;
                var path = string.Join(".", chain.Select(c => c.Name).Concat(new[] { prop.Name }));
                if (NotSearched.Contains(path)) continue;
                var c2 = new List<PropertyInfo>(chain) { prop };
                var type = prop.PropertyType;
                var leaf = new Leaf { Path = path, Group = string.Join(".", chain.Select(c => c.Name)), Chain = c2.ToArray() };
                object current = prop.GetValue(o, null);
                if (type == typeof(bool)) leaf.Values = new object[] { false, true };
                else if (type == typeof(Indent))
                {
                    leaf.IsIndent = true;
                    leaf.Values = new object[] { false, true };
                }
                else if (type.IsEnum)
                {
                    var values = Enum.GetValues(type).Cast<object>().ToList();
                    // As declared: as in the database for identifiers (needs a connection), and nothing for keywords,
                    // functions and types; only aliases and variables have a declaration in the sample to follow.
                    if (type == typeof(CaseStyle) && path != "TextCase.Alias" && path != "TextCase.Variable") values.Remove(CaseStyle.AsDeclared);
                    leaf.Values = values.ToArray();
                    if (type == typeof(CaseStyle)) leaf.Preserve = CaseStyle.DoNotChange;
                    if (type == typeof(OperatorSpacing)) leaf.Preserve = OperatorSpacing.Ignore;
                }
                else if (type == typeof(int))
                {
                    var values = IntValues(prop.Name);
                    if (values == null) continue;
                    if (current is int now && !values.Contains(now)) values.Add(now);
                    leaf.Values = values.Cast<object>().ToArray();
                }
                else if (type == typeof(string)) continue;
                else if (type.IsClass && current != null)
                {
                    Walk(current, c2, leaves);
                    continue;
                }
                else continue;
                leaves.Add(leaf);
            }
        }

        private static List<int> IntValues(string name)
        {
            switch (name)
            {
                case "RightMargin": return new List<int> { 80, 100, 120, 150, 200 };
                case "MaxBlankLinesBetweenStatements": return new List<int> { 0, 1, 2 };
                case "ShorterThan": return new List<int> { 0, 40, 60, 80, 100 };
                case "FewerWordsThan": return new List<int> { 0, 4, 6, 8, 12 };
                default: return null;
            }
        }

        private static object GetPath(object root, string path)
        {
            object o = root;
            foreach (var name in path.Split('.')) o = o?.GetType().GetProperty(name)?.GetValue(o, null);
            return o;
        }

        private static void SetPath(object root, string path, object value)
        {
            int dot = path.LastIndexOf('.');
            object parent = dot < 0 ? root : GetPath(root, path.Substring(0, dot));
            parent?.GetType().GetProperty(path.Substring(dot + 1))?.SetValue(parent, value, null);
        }

        private static object DeepCopy(object o) =>
            o == null ? null : JsonBinder.Bind(JsonNode.Parse(JsonBinder.Write(o)), o.GetType(), Activator.CreateInstance(o.GetType()));

        // ------------------------------------------------------------------ result

        private List<StyleChange> Changes(FormatProfile p, Direct direct, Search search)
        {
            var changes = new List<StyleChange>();
            void Add(string path, object from, object to, int pro, int con)
            {
                if (!Equals(from, to)) changes.Add(new StyleChange { Path = path, From = from, To = to, For = pro, Against = con });
            }
            Add("Text.UseTabs", _start.Text.UseTabs, p.Text.UseTabs,
                p.Text.UseTabs ? direct.TabLines : direct.SpaceLines, p.Text.UseTabs ? direct.SpaceLines : direct.TabLines);
            Add("Text.IndentSize", _start.Text.IndentSize, p.Text.IndentSize, direct.IndentSteps, 0);
            Add("Text.TabSize", _start.Text.TabSize, p.Text.TabSize, direct.IndentSteps, 0);
            if (search == null) return changes;
            foreach (var leaf in Leaves(p))
            {
                object from = leaf.Get(_start), to = leaf.Get(p);
                if (Equals(from, to)) continue;
                var (pro, con) = SwitchTargets.ContainsKey(leaf.Path) ? (0, 0) : search.Evidence(p, leaf);
                Add(leaf.Path, from, to, pro, con);
            }
            return changes;
        }

        // ------------------------------------------------------------------ what the samples cover

        private sealed class AreaVisitor : TSqlFragmentVisitor
        {
            public readonly HashSet<StyleArea> Seen = new HashSet<StyleArea>();

            public override void Visit(QuerySpecification node) => Seen.Add(StyleArea.Select);
            public override void Visit(QualifiedJoin node) => Seen.Add(StyleArea.Joins);
            public override void Visit(UnqualifiedJoin node) => Seen.Add(StyleArea.Joins);
            public override void Visit(ScalarSubquery node) => Seen.Add(StyleArea.Subqueries);
            public override void Visit(QueryDerivedTable node) => Seen.Add(StyleArea.Subqueries);
            public override void Visit(ExistsPredicate node) => Seen.Add(StyleArea.Subqueries);
            public override void Visit(CommonTableExpression node) => Seen.Add(StyleArea.Ctes);
            public override void Visit(BinaryQueryExpression node) => Seen.Add(StyleArea.Union);
            public override void Visit(SearchedCaseExpression node) => Seen.Add(StyleArea.Case);
            public override void Visit(SimpleCaseExpression node) => Seen.Add(StyleArea.Case);
            public override void Visit(InsertStatement node) => Seen.Add(StyleArea.Insert);
            public override void Visit(UpdateStatement node) => Seen.Add(StyleArea.Update);
            public override void Visit(DeleteStatement node) => Seen.Add(StyleArea.Delete);
            public override void Visit(MergeStatement node) => Seen.Add(StyleArea.Merge);
            public override void Visit(ExecuteStatement node) => Seen.Add(StyleArea.Execute);
            public override void Visit(DeclareVariableStatement node) => Seen.Add(StyleArea.Declare);
            public override void Visit(DeclareTableVariableStatement node) => Seen.Add(StyleArea.Declare);
            public override void Visit(IfStatement node) => Seen.Add(StyleArea.IfWhile);
            public override void Visit(WhileStatement node) => Seen.Add(StyleArea.IfWhile);
            public override void Visit(BeginEndBlockStatement node) => Seen.Add(StyleArea.Blocks);
            public override void Visit(TryCatchStatement node) => Seen.Add(StyleArea.Blocks);
            public override void Visit(ProcedureStatementBody node) => Seen.Add(StyleArea.Routines);
            public override void Visit(FunctionStatementBody node) => Seen.Add(StyleArea.Routines);
            public override void Visit(TriggerStatementBody node) => Seen.Add(StyleArea.Triggers);
            public override void Visit(ViewStatementBody node) => Seen.Add(StyleArea.Views);
            public override void Visit(CreateTableStatement node) => Seen.Add(StyleArea.CreateTable);
        }
    }

    /// <summary>Kinds of statement a sample can show, for "not in your sample".</summary>
    public enum StyleArea
    {
        Select, Joins, Subqueries, Ctes, Union, Case, Insert, Update, Delete, Merge, Execute, Declare, IfWhile, Blocks,
        Routines, Triggers, Views, CreateTable,
    }

    public static class StyleAreas
    {
        public static IReadOnlyList<StyleArea> All { get; } = (StyleArea[])Enum.GetValues(typeof(StyleArea));

        public static string Describe(StyleArea a)
        {
            switch (a)
            {
                case StyleArea.Select: return "SELECT";
                case StyleArea.Joins: return "JOINs";
                case StyleArea.Subqueries: return "subqueries";
                case StyleArea.Ctes: return "WITH (CTEs)";
                case StyleArea.Union: return "UNION";
                case StyleArea.Case: return "CASE";
                case StyleArea.Insert: return "INSERT";
                case StyleArea.Update: return "UPDATE";
                case StyleArea.Delete: return "DELETE";
                case StyleArea.Merge: return "MERGE";
                case StyleArea.Execute: return "EXEC";
                case StyleArea.Declare: return "DECLARE";
                case StyleArea.IfWhile: return "IF and WHILE";
                case StyleArea.Blocks: return "BEGIN/END and TRY/CATCH";
                case StyleArea.Routines: return "procedures and functions";
                case StyleArea.Triggers: return "triggers";
                case StyleArea.Views: return "views";
                default: return "CREATE TABLE";
            }
        }
    }

    public sealed class StyleResult
    {
        /// <summary>The starting profile with the learned settings.</summary>
        public FormatProfile Profile { get; set; }
        /// <summary>Settings that differ from the starting profile, by path ("Select.From.BreakAfter").</summary>
        public List<StyleChange> Changes { get; set; } = new List<StyleChange>();
        /// <summary>Kinds of statement no sample had: their settings kept their values.</summary>
        public List<StyleArea> NotCovered { get; set; } = new List<StyleArea>();
        /// <summary>Where the learned profile still lays the sample out differently (style Quill cannot express).</summary>
        public List<StyleDifference> Differences { get; set; } = new List<StyleDifference>();
        /// <summary>Batches that do not parse, left out.</summary>
        public List<StyleProblem> Problems { get; set; } = new List<StyleProblem>();
        public int Statements { get; set; }
    }

    public sealed class StyleChange
    {
        public string Path { get; set; }
        /// <summary>bool, int or enum value (an Indent setting is its on/off bool).</summary>
        public object From { get; set; }
        public object To { get; set; }
        /// <summary>Statements laid out better with the new value than with the runner-up value.</summary>
        public int For { get; set; }
        /// <summary>Statements laid out better with the runner-up value: the sample is mixed here.</summary>
        public int Against { get; set; }
        public bool Mixed => Against > 0;
        public override string ToString() => $"{Path}: {From} -> {To} ({For}/{Against})";
    }

    public sealed class StyleDifference
    {
        public int Sample { get; set; }
        /// <summary>Offset of the word in the sample (line ends as "\n").</summary>
        public int Offset { get; set; }
        public int Length { get; set; }
        /// <summary>"line break", "blank line", "indent", "space" or "case".</summary>
        public string Kind { get; set; }
        public string InSample { get; set; }
        public string FromQuill { get; set; }
        public override string ToString() => $"{Kind} at {Sample}:{Offset}: sample has {InSample}, Quill {FromQuill}";
    }

    public sealed class StyleProblem
    {
        public int Sample { get; set; }
        public int Offset { get; set; }
        public string Message { get; set; }
    }
}
