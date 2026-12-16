using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Settings;

namespace Quill.Core.Completion
{
    /// <summary>Filters and ranks a completion list against what has been typed so far.</summary>
    public static class CompletionMatcher
    {
        public const int NoMatch = -1;

        /// <summary>The score of a fuzzy match: the typed letters are in the name in order, with gaps.</summary>
        public const int Fuzzy = 6;

        /// <summary>Typed letters before word humps may start at a later word, and before fuzzy matches count.</summary>
        private const int LooseMinLength = 3;

        /// <summary>
        /// How well <paramref name="typed"/> matches <paramref name="candidate"/>: 0 exact, 1 prefix,
        /// 2 camel humps ("soh" for SalesOrderHeader), 3 word start inside (also humps from a later word once
        /// three letters are typed: "filelog" for efile_data_file_log), 4 contains, 6 fuzzy (the letters in
        /// order, three or more: "flelog"); -1 no match. 5 is the score of every item when nothing is typed.
        /// </summary>
        public static int Score(string candidate, string typed, bool camelCase = true, bool contains = true, bool fuzzy = true)
        {
            if (string.IsNullOrEmpty(typed)) return 5;
            if (string.IsNullOrEmpty(candidate)) return NoMatch;
            if (string.Equals(candidate, typed, StringComparison.OrdinalIgnoreCase)) return 0;
            if (candidate.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 1;
            // #temp, ##global and @variable: the name starts after the sign, so "moo" is a prefix of #moo.
            string bare = candidate.TrimStart('#', '@');
            if (bare.Length > 0 && bare.Length < candidate.Length && typed[0] != '#' && typed[0] != '@')
            {
                if (bare.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 1;
                if (camelCase && typed.Length >= 2 && HumpRank(AliasGenerator.Words(bare), 0, typed, 0) >= 0) return 2;
            }
            if (camelCase && typed.Length >= 2 && HumpRank(AliasGenerator.Words(candidate), 0, typed, 0) >= 0) return 2;
            // Any occurrence that starts a word counts ("fi" in efile_data_file starts file).
            int at = candidate.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
            for (int i = at; i > 0; i = candidate.IndexOf(typed, i + 1, StringComparison.OrdinalIgnoreCase))
            {
                char before = candidate[i - 1];
                bool wordStart = before == '_' || before == '.' || before == ' ' || (char.IsUpper(candidate[i]) && char.IsLower(before));
                if (wordStart) return 3;
            }
            if (camelCase && typed.Length >= LooseMinLength && LaterHumpCost(candidate, typed) >= 0) return 3;
            if (at > 0 && contains) return 4;
            if (fuzzy && typed.Length >= LooseMinLength && FuzzyCost(candidate, typed) >= 0) return Fuzzy;
            return NoMatch;
        }

        /// <summary>
        /// Like <see cref="HumpCost(string, string)"/>, but the first typed letter may start any word after the
        /// first: "filelog" is file + log in efile_data_file_log. -1 when no later word fits.
        /// </summary>
        public static int LaterHumpCost(string candidate, string typed)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(typed)) return -1;
            var words = AliasGenerator.Words(candidate);
            int best = -1;
            for (int w = 1; w < words.Count; w++)
            {
                int rank = HumpRank(words, w, typed, 0);
                int cost = rank < 0 ? -1 : rank / PieceWeight;
                if (cost >= 0 && (best < 0 || cost < best)) best = cost;
                if (best == 0) break;
            }
            return best;
        }

        /// <summary>
        /// The typed letters in order anywhere in the name, case ignored: the fewest separate runs they fall into,
        /// less one (0 when they are together), so tighter matches rank higher. -1 when they are not all there.
        /// </summary>
        public static int FuzzyCost(string candidate, string typed)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(typed) || candidate.Length < typed.Length) return -1;
            int n = candidate.Length, m = typed.Length, j = 0;
            for (int i = 0; i < n && j < m; i++)
                if (Same(candidate[i], typed[j])) j++;
            if (j < m) return -1;

            // runs[i]: the fewest runs that place typed[0..k] with typed[k] at candidate[i].
            const int None = int.MaxValue / 2;
            var prev = new int[n];
            var cur = new int[n];
            for (int i = 0; i < n; i++) prev[i] = Same(candidate[i], typed[0]) ? 1 : None;
            for (int k = 1; k < m; k++)
            {
                int before = None; // the fewest runs ending anywhere before i
                for (int i = 0; i < n; i++)
                {
                    int v = None;
                    if (Same(candidate[i], typed[k]))
                    {
                        if (i > 0 && prev[i - 1] < v) v = prev[i - 1]; // the run goes on
                        if (before + 1 < v) v = before + 1;           // a new run starts here
                    }
                    cur[i] = v;
                    if (prev[i] < before) before = prev[i];
                }
                var swap = prev;
                prev = cur;
                cur = swap;
            }
            int runs = None;
            foreach (int r in prev)
                if (r < runs) runs = r;
            return runs >= None ? -1 : runs - 1;
        }

        private static bool Same(char a, char b) => char.ToUpperInvariant(a) == char.ToUpperInvariant(b);

        /// <summary>
        /// How closely a camel-hump match fits, among matches of the same score (2): the number of typed letters
        /// that continue a word without spelling all of it. "ORN" is 0 for Order_ReferenceNumber (O, R, N) and 1
        /// for Order_Notes (Or, N), so the first ranks higher; whole words cost nothing ("shopline" is 0 for
        /// shop_order_line). -1 when it is not a camel-hump match.
        /// </summary>
        public static int HumpCost(string candidate, string typed)
        {
            int rank = HumpRank(candidate, typed);
            return rank < 0 ? -1 : rank / PieceWeight;
        }

        /// <summary>
        /// <see cref="HumpCost(string, string)"/> for sorting, the pieces the typed text was read as breaking ties:
        /// "shopline" as shop + line (2 pieces) beats s + h + o + p ... or shop + l + i + n + e from scattered words.
        /// </summary>
        private static int HumpRank(string candidate, string typed)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(typed) || typed.Length < 2) return -1;
            int rank = HumpRank(AliasGenerator.Words(candidate), 0, typed, 0);
            string bare = candidate.TrimStart('#', '@');
            if (rank < 0 && bare.Length > 0 && bare.Length < candidate.Length) rank = HumpRank(AliasGenerator.Words(bare), 0, typed, 0);
            return rank;
        }

        /// <summary>A part-word letter outweighs any number of pieces.</summary>
        private const int PieceWeight = 64;

        /// <summary>
        /// Each typed run must be a prefix of successive words (words may be skipped). Over every way to split the
        /// typed text, the lowest of: typed letters that continue a word without spelling all of it (an initial or
        /// a whole word costs nothing) times <see cref="PieceWeight"/>, plus the pieces. -1 when none fits.
        /// </summary>
        private static int HumpRank(List<string> words, int w, string typed, int t) =>
            HumpRank(words, w, typed, t, new int[words.Count + 1, typed.Length + 1]);

        /// <summary><paramref name="memo"/>: each (word, typed position)'s answer, plus 2 (0: not worked out yet).</summary>
        private static int HumpRank(List<string> words, int w, string typed, int t, int[,] memo)
        {
            if (t == typed.Length) return 0;
            if (w >= words.Count) return -1;
            if (memo[w, t] != 0) return memo[w, t] - 2;
            if (t == 0 && !words[w].StartsWith(typed.Substring(0, 1), StringComparison.OrdinalIgnoreCase))
            {
                memo[w, t] = 1;
                return -1;
            }
            var word = words[w];
            int best = -1;
            // Take 1..n characters of the typed text from this word, then continue with a later word.
            for (int n = 1; n <= word.Length && t + n <= typed.Length; n++)
            {
                if (char.ToUpperInvariant(word[n - 1]) != char.ToUpperInvariant(typed[t + n - 1])) break;
                int piece = (n == 1 || n == word.Length ? 0 : n - 1) * PieceWeight + 1;
                for (int next = w + 1; next <= words.Count; next++)
                {
                    int rest = HumpRank(words, next, typed, t + n, memo);
                    if (rest >= 0 && (best < 0 || rest + piece < best)) best = rest + piece;
                }
            }
            memo[w, t] = best + 2;
            return best;
        }

        /// <summary>Best score of an item against the typed text (label and filter text both count).</summary>
        public static int Score(CompletionItem item, string typed, CompletionSettings settings)
        {
            bool camel = settings?.CamelCaseFiltering ?? true;
            bool fuzzy = settings?.FuzzyFiltering ?? true;
            int a = Score(item.Match, typed, camel, fuzzy: fuzzy);
            string label = LabelName(item);
            if (label != null)
            {
                int b = Score(label, typed, camel, fuzzy: fuzzy);
                if (b >= 0 && (a < 0 || b < a)) a = b;
            }
            return a;
        }

        /// <summary>
        /// The part of an item's label that is matched as well as its filter text: the name it starts with
        /// (Sales.Customer), not the rest of a join suggestion ("as c on c.CustomerID = ..."), whose alias and
        /// condition would let scattered letters match. Null when there is nothing beyond the filter text.
        /// </summary>
        private static string LabelName(CompletionItem item)
        {
            if (item.FilterText == null || item.Label == null) return null;
            string label = item.Label;
            int space = label.IndexOf(' ');
            if (space > 0 && item.Kind == CompletionKind.Join) label = label.Substring(0, space);
            return label == item.FilterText ? null : label;
        }

        /// <summary>The items that match, best first.</summary>
        public static List<CompletionItem> FilterAndSort(IEnumerable<CompletionItem> items, string typed, CompletionSettings settings)
        {
            bool relevance = settings?.SortByRelevance ?? true;
            var scored = new List<(CompletionItem item, int score, int humps)>();
            foreach (var i in items)
            {
                int s = Score(i, typed, settings);
                if (s < 0) continue;
                // Among camel-hump matches, word initials first (ORN: Order_ReferenceNumber before Order_Notes).
                // Among fuzzy matches, the letters in fewer runs first.
                int humps = 0;
                if (s == 2 || s == Fuzzy)
                {
                    Func<string, string, int> cost = s == 2 ? (Func<string, string, int>)HumpRank : FuzzyCost;
                    string label = LabelName(i);
                    int a = cost(i.Match, typed), b = label != null ? cost(label, typed) : -1;
                    humps = a < 0 ? Math.Max(b, 0) : b < 0 ? a : Math.Min(a, b);
                }
                scored.Add((i, s, humps));
            }
            IEnumerable<(CompletionItem item, int score, int humps)> ordered = relevance
                ? scored.OrderBy(x => Tier(x.score)).ThenBy(x => x.item.Group).ThenBy(x => x.score).ThenBy(x => x.humps).ThenBy(x => x.item.Order).ThenBy(x => string.IsNullOrEmpty(typed) ? 0 : x.item.Match.Length).ThenBy(x => x.item.Match, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.item.Label, StringComparer.OrdinalIgnoreCase)
                : scored.OrderBy(x => x.item.Label, StringComparer.OrdinalIgnoreCase);
            return ordered.Select(x => x.item).ToList();
        }

        /// <summary>
        /// The first sort key, before the item's group: exact, then prefix (and everything when nothing is typed), then
        /// the typed text found in the name (humps, a word start, anywhere), then letters scattered over the name. So
        /// a database or keyword whose name holds what was typed comes before tables that only hold its letters.
        /// </summary>
        private static int Tier(int score) => score == 5 ? 1 : score == Fuzzy ? 3 : score > 1 ? 2 : score;

        /// <summary>The item to select: the best match, or null when nothing really matches (then keep the list unselected).</summary>
        public static CompletionItem Best(IReadOnlyList<CompletionItem> sorted, string typed, CompletionSettings settings)
        {
            if (sorted.Count == 0) return null;
            if (string.IsNullOrEmpty(typed)) return sorted[0];
            return Score(sorted[0], typed, settings) >= 0 ? sorted[0] : null;
        }
    }
}
