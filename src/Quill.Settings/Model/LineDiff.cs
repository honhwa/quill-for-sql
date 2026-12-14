using System;
using System.Collections.Generic;

namespace Quill.Settings.Model
{
    /// <summary>Which lines of a new text are not in the old one (a longest-common-subsequence line diff).</summary>
    public static class LineDiff
    {
        public static string[] Lines(string text) => (text ?? "").Replace("\r\n", "\n").Split('\n');

        /// <summary>
        /// 0-based lines of <paramref name="newText"/> that were added or changed. Where lines were only removed,
        /// the line after the gap is marked so the change can still be seen.
        /// </summary>
        public static HashSet<int> ChangedLines(string oldText, string newText)
        {
            var a = Lines(oldText);
            var b = Lines(newText);
            var result = new HashSet<int>();

            // Common prefix and suffix first: most edits touch a few lines in the middle.
            int start = 0;
            while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
            int endA = a.Length, endB = b.Length;
            while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }

            int n = endA - start, m = endB - start;
            if (n == 0 && m == 0) return result;
            if (n == 0 || m == 0 || (long)n * m > 4_000_000)
            {
                for (int j = start; j < endB; j++) result.Add(j);
                if (m == 0) result.Add(Math.Min(start, b.Length - 1));
                return result;
            }

            var lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

            int x = 0, y = 0;
            bool pendingRemoval = false;
            while (x < n && y < m)
            {
                if (a[start + x] == b[start + y])
                {
                    if (pendingRemoval) { result.Add(start + y); pendingRemoval = false; }
                    x++;
                    y++;
                }
                else if (lcs[x + 1, y] >= lcs[x, y + 1])
                {
                    x++;
                    pendingRemoval = true;
                }
                else
                {
                    result.Add(start + y);
                    pendingRemoval = false;
                    y++;
                }
            }
            // Lines left over in the new text are additions: a removal next to them needs no extra mark.
            bool tailAdditions = y < m;
            for (; y < m; y++) result.Add(start + y);
            if (!tailAdditions && (x < n || pendingRemoval) && b.Length > 0) result.Add(Math.Min(start + y, b.Length - 1));
            return result;
        }
    }
}
