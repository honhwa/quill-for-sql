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

        /// <summary>
        /// How well <paramref name="typed"/> matches <paramref name="candidate"/>: 0 exact, 1 prefix,
        /// 2 camel humps ("soh" for SalesOrderHeader), 3 word start inside, 4 contains; -1 no match.
        /// </summary>
        public static int Score(string candidate, string typed, bool camelCase = true, bool contains = true)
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
                if (camelCase && typed.Length >= 2 && HumpCost(AliasGenerator.Words(bare), 0, typed, 0) >= 0) return 2;
            }
            if (camelCase && typed.Length >= 2 && HumpCost(AliasGenerator.Words(candidate), 0, typed, 0) >= 0) return 2;
            int at = candidate.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
            if (at > 0)
            {
                char before = candidate[at - 1];
                bool wordStart = before == '_' || before == '.' || before == ' ' || (char.IsUpper(candidate[at]) && char.IsLower(before));
                if (wordStart) return 3;
                if (contains) return 4;
            }
            return NoMatch;
        }

        /// <summary>
        /// How closely a camel-hump match fits, among matches of the same score (2): the number of typed letters
        /// that continue a word instead of starting one. "ORN" is 0 for Order_ReferenceNumber (O, R, N) and 1 for
        /// Order_Notes (Or, N), so the first ranks higher. -1 when it is not a camel-hump match.
        /// </summary>
        public static int HumpCost(string candidate, string typed)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(typed) || typed.Length < 2) return -1;
            int cost = HumpCost(AliasGenerator.Words(candidate), 0, typed, 0);
            string bare = candidate.TrimStart('#', '@');
            if (cost < 0 && bare.Length > 0 && bare.Length < candidate.Length) cost = HumpCost(AliasGenerator.Words(bare), 0, typed, 0);
            return cost;
        }

        /// <summary>
        /// Each typed run must be a prefix of successive words (words may be skipped). The fewest typed letters
        /// that continue a word rather than start one, over every way to split the typed text; -1 when none fits.
        /// </summary>
        private static int HumpCost(List<string> words, int w, string typed, int t)
        {
            if (t == typed.Length) return 0;
            if (w >= words.Count) return -1;
            if (t == 0 && !words[0].StartsWith(typed.Substring(0, 1), StringComparison.OrdinalIgnoreCase)) return -1;
            var word = words[w];
            int best = -1;
            // Take 1..n characters of the typed text from this word, then continue with a later word.
            for (int n = 1; n <= word.Length && t + n <= typed.Length; n++)
            {
                if (char.ToUpperInvariant(word[n - 1]) != char.ToUpperInvariant(typed[t + n - 1])) break;
                for (int next = w + 1; next <= words.Count; next++)
                {
                    int rest = HumpCost(words, next, typed, t + n);
                    if (rest >= 0 && (best < 0 || rest + n - 1 < best)) best = rest + n - 1;
                    if (best == 0) return 0;
                }
            }
            return best;
        }

        /// <summary>Best score of an item against the typed text (label and filter text both count).</summary>
        public static int Score(CompletionItem item, string typed, CompletionSettings settings)
        {
            bool camel = settings?.CamelCaseFiltering ?? true;
            int a = Score(item.Match, typed, camel);
            if (item.FilterText != null && item.Label != item.FilterText)
            {
                int b = Score(item.Label, typed, camel);
                if (b >= 0 && (a < 0 || b < a)) a = b;
            }
            return a;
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
                int humps = 0;
                if (s == 2)
                {
                    int a = HumpCost(i.Match, typed), b = i.FilterText != null ? HumpCost(i.Label, typed) : -1;
                    humps = a < 0 ? Math.Max(b, 0) : b < 0 ? a : Math.Min(a, b);
                }
                scored.Add((i, s, humps));
            }
            IEnumerable<(CompletionItem item, int score, int humps)> ordered = relevance
                ? scored.OrderBy(x => x.score == 5 ? 1 : x.score > 1 ? 2 : x.score).ThenBy(x => x.item.Group).ThenBy(x => x.score).ThenBy(x => x.humps).ThenBy(x => x.item.Order).ThenBy(x => string.IsNullOrEmpty(typed) ? 0 : x.item.Match.Length).ThenBy(x => x.item.Match, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.item.Label, StringComparer.OrdinalIgnoreCase)
                : scored.OrderBy(x => x.item.Label, StringComparer.OrdinalIgnoreCase);
            return ordered.Select(x => x.item).ToList();
        }

        /// <summary>The item to select: the best match, or null when nothing really matches (then keep the list unselected).</summary>
        public static CompletionItem Best(IReadOnlyList<CompletionItem> sorted, string typed, CompletionSettings settings)
        {
            if (sorted.Count == 0) return null;
            if (string.IsNullOrEmpty(typed)) return sorted[0];
            return Score(sorted[0], typed, settings) >= 0 ? sorted[0] : null;
        }
    }
}
