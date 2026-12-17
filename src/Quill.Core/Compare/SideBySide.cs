using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Quill.Core.Compare
{
    /// <summary>
    /// Two scripts lined up for side-by-side view: the same lines on the same rows, a blank row on one side where
    /// the other has lines it does not, the lines that differ marked. Tabs become spaces (4 columns) and marked
    /// lines are padded to the width of the widest, so a mark is a band across the view rather than behind the
    /// text only.
    /// </summary>
    public sealed class SideBySide
    {
        /// <summary>Above this many cells (lines on one side by lines on the other) a change is not narrowed down.</summary>
        private const long MaxCells = 4000000;

        public string Left { get; private set; } = "";
        public string Right { get; private set; } = "";

        /// <summary>(offset, length) of each marked line in <see cref="Left"/>.</summary>
        public List<KeyValuePair<int, int>> LeftMarks { get; } = new List<KeyValuePair<int, int>>();

        /// <summary>(offset, length) of each marked line in <see cref="Right"/>.</summary>
        public List<KeyValuePair<int, int>> RightMarks { get; } = new List<KeyValuePair<int, int>>();

        /// <summary>The row each change starts at (0-based), for going from one to the next.</summary>
        public List<int> Changes { get; } = new List<int>();

        /// <summary>(first row, rows) of each run of marked lines in <see cref="Left"/>: where a scroll bar marks them.</summary>
        public List<KeyValuePair<int, int>> LeftRuns { get; } = new List<KeyValuePair<int, int>>();

        /// <summary>(first row, rows) of each run of marked lines in <see cref="Right"/>.</summary>
        public List<KeyValuePair<int, int>> RightRuns { get; } = new List<KeyValuePair<int, int>>();

        public int Rows { get; private set; }

        /// <summary>
        /// Lines up <paramref name="left"/> and <paramref name="right"/> (either may be null: nothing on that side).
        /// <paramref name="loose"/>: lines that differ only in white space or letter case are the same.
        /// </summary>
        public static SideBySide Of(string left, string right, bool loose = false)
        {
            var a = Lines(left);
            var b = Lines(right);
            var rows = Align(a, b, loose ? a.Select(Cosmetic.LineKey).ToList() : a, loose ? b.Select(Cosmetic.LineKey).ToList() : b);
            int width = 0;
            foreach (var r in rows)
                width = Math.Max(width, Math.Max(r.Left?.Length ?? 0, r.Right?.Length ?? 0));
            width = Math.Max(width + 2, 40);

            var result = new SideBySide { Rows = rows.Count };
            var l = new StringBuilder();
            var rt = new StringBuilder();
            bool inChange = false;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (i > 0)
                {
                    l.Append('\n');
                    rt.Append('\n');
                }
                Put(l, row.Left, row.Changed && row.Left != null, width, result.LeftMarks);
                Put(rt, row.Right, row.Changed && row.Right != null, width, result.RightMarks);
                Run(result.LeftRuns, i, row.Changed && row.Left != null);
                Run(result.RightRuns, i, row.Changed && row.Right != null);
                if (row.Changed && !inChange) result.Changes.Add(i);
                inChange = row.Changed;
            }
            result.Left = l.ToString();
            result.Right = rt.ToString();
            return result;
        }

        private static void Run(List<KeyValuePair<int, int>> runs, int row, bool marked)
        {
            if (!marked) return;
            int last = runs.Count - 1;
            if (last >= 0 && runs[last].Key + runs[last].Value == row) runs[last] = new KeyValuePair<int, int>(runs[last].Key, runs[last].Value + 1);
            else runs.Add(new KeyValuePair<int, int>(row, 1));
        }

        private static void Put(StringBuilder sb, string line, bool mark, int width, List<KeyValuePair<int, int>> marks)
        {
            if (line == null) return;
            if (mark)
            {
                marks.Add(new KeyValuePair<int, int>(sb.Length, width));
                sb.Append(line.PadRight(width));
            }
            else sb.Append(line);
        }

        private sealed class Row
        {
            public string Left;
            public string Right;
            public bool Changed;
        }

        private static List<string> Lines(string text)
        {
            if (string.IsNullOrEmpty(text)) return new List<string>();
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(Expand).ToList();
            while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        private static string Expand(string line)
        {
            if (line.IndexOf('\t') < 0) return line.TrimEnd();
            var sb = new StringBuilder();
            foreach (char ch in line)
            {
                if (ch == '\t') sb.Append(' ', 4 - sb.Length % 4);
                else sb.Append(ch);
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>The rows: <paramref name="ka"/> and <paramref name="kb"/> are the lines as they compare.</summary>
        private static List<Row> Align(List<string> a, List<string> b, List<string> ka, List<string> kb)
        {
            var rows = new List<Row>();
            int start = 0;
            while (start < a.Count && start < b.Count && ka[start] == kb[start]) start++;
            int endA = a.Count, endB = b.Count;
            while (endA > start && endB > start && ka[endA - 1] == kb[endB - 1])
            {
                endA--;
                endB--;
            }
            for (int i = 0; i < start; i++) rows.Add(new Row { Left = a[i], Right = b[i] });

            int n = endA - start, m = endB - start;
            if (n > 0 || m > 0)
            {
                if ((long)n * m > MaxCells) Hunk(rows, a.GetRange(start, n), b.GetRange(start, m));
                else Middle(rows, a.GetRange(start, n), b.GetRange(start, m), ka.GetRange(start, n), kb.GetRange(start, m));
            }

            for (int i = 0; i < a.Count - endA; i++) rows.Add(new Row { Left = a[endA + i], Right = b[endB + i] });
            return rows;
        }

        /// <summary>The longest common lines kept on the same rows, what is between them a change.</summary>
        private static void Middle(List<Row> rows, List<string> a, List<string> b, List<string> ka, List<string> kb)
        {
            int n = a.Count, m = b.Count;
            var lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = ka[i] == kb[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            int x = 0, y = 0;
            var left = new List<string>();
            var right = new List<string>();
            while (x < n || y < m)
            {
                if (x < n && y < m && ka[x] == kb[y])
                {
                    Hunk(rows, left, right);
                    left.Clear();
                    right.Clear();
                    rows.Add(new Row { Left = a[x], Right = b[y] });
                    x++;
                    y++;
                }
                else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y])) right.Add(b[y++]);
                else left.Add(a[x++]);
            }
            Hunk(rows, left, right);
        }

        /// <summary>Lines that differ, side by side: the shorter side gets blank rows.</summary>
        private static void Hunk(List<Row> rows, List<string> left, List<string> right)
        {
            int count = Math.Max(left.Count, right.Count);
            for (int i = 0; i < count; i++)
                rows.Add(new Row { Left = i < left.Count ? left[i] : null, Right = i < right.Count ? right[i] : null, Changed = true });
        }
    }
}
