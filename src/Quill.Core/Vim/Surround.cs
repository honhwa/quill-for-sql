using System;
using System.Collections.Generic;
using System.Linq;

namespace Quill.Core.Vim
{
    /// <summary>One replacement, in the coordinates of the text before any of them.</summary>
    public sealed class SurroundEdit
    {
        public SurroundEdit(int start, int length, string text)
        {
            Start = start;
            Length = length;
            Text = text ?? "";
        }

        public int Start { get; }
        public int Length { get; }
        public string Text { get; }
        public override string ToString() => $"{Start}+{Length} -> \"{Text}\"";
    }

    /// <summary>What a surround command does: its edits (one undo step) and where the caret goes after them.</summary>
    public sealed class SurroundPlan
    {
        public SurroundPlan(IReadOnlyList<SurroundEdit> edits, int caret)
        {
            Edits = edits;
            Caret = caret;
        }

        /// <summary>Non-overlapping, in order, against the original text.</summary>
        public IReadOnlyList<SurroundEdit> Edits { get; }
        /// <summary>The caret offset in the text after the edits.</summary>
        public int Caret { get; }

        /// <summary>The text after the edits (tests and hosts without a buffer).</summary>
        public string Apply(string text)
        {
            var sb = new System.Text.StringBuilder(text);
            foreach (var e in Edits.OrderByDescending(x => x.Start))
                sb.Remove(e.Start, e.Length).Insert(e.Start, e.Text);
            return sb.ToString();
        }
    }

    /// <summary>
    /// vim-surround's edits, as plain text logic (the editor host feeds keys to <see cref="SurroundKeys"/> and
    /// applies the plan). Quotes pair on the caret's line, as in vim, with SQL's doubled-quote escape ('it''s');
    /// brackets pair across lines and skip the ones inside SQL strings and comments.
    /// </summary>
    public static class Surround
    {
        /// <summary>A character ys, cs, ds and S take: quotes, brackets (and b B r a), or other punctuation.</summary>
        public static bool IsSurroundCharacter(char c)
        {
            if (c == 'b' || c == 'B' || c == 'r' || c == 'a') return true;
            if (char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            return true;
        }

        /// <summary>
        /// The opening and closing text for a character. Opening brackets ( [ { &lt; put a space inside, closing
        /// ones and b B r a do not; anything else surrounds with itself.
        /// </summary>
        public static void Delimiters(char c, out char open, out char close, out bool spaced)
        {
            spaced = false;
            switch (c)
            {
                case '(': open = '('; close = ')'; spaced = true; return;
                case ')': case 'b': open = '('; close = ')'; return;
                case '[': open = '['; close = ']'; spaced = true; return;
                case ']': case 'r': open = '['; close = ']'; return;
                case '{': open = '{'; close = '}'; spaced = true; return;
                case '}': case 'B': open = '{'; close = '}'; return;
                case '<': open = '<'; close = '>'; spaced = true; return;
                case '>': case 'a': open = '<'; close = '>'; return;
                default: open = c; close = c; return;
            }
        }

        /// <summary>
        /// The edits for a complete command, or null when there is nothing to do (no such pair around the caret,
        /// an empty range). <paramref name="selectionStart"/> and <paramref name="selectionEnd"/> are the visual
        /// selection (end exclusive) for <see cref="SurroundKind.Visual"/>; <paramref name="indentUnit"/> indents
        /// the lines of a linewise surround.
        /// </summary>
        public static SurroundPlan Plan(string text, int caret, SurroundKeys keys, int selectionStart = 0, int selectionEnd = 0, string indentUnit = "\t")
        {
            if (text == null || keys == null) return null;
            caret = Math.Max(0, Math.Min(caret, text.Length));
            switch (keys.Kind)
            {
                case SurroundKind.Add:
                {
                    var range = Range(text, caret, keys.Scope, keys.Motion);
                    if (range == null) return null;
                    int s = range.Value.Start, e = range.Value.End;
                    // As vim-surround: trailing whitespace a motion took stays outside (ysw" -> "word" next).
                    while (e > s && IsBlankOrNewline(text[e - 1])) e--;
                    return e > s ? AddAround(s, e, keys.Replacement) : null;
                }
                case SurroundKind.Visual:
                {
                    int s = Math.Max(0, Math.Min(selectionStart, text.Length)), e = Math.Max(s, Math.Min(selectionEnd, text.Length));
                    if (keys.Linewise) return AddAroundLines(text, s, e, keys.Replacement, indentUnit ?? "\t");
                    return e > s ? AddAround(s, e, keys.Replacement) : null;
                }
                case SurroundKind.Delete:
                case SurroundKind.Change:
                {
                    var pair = FindPair(text, caret, keys.Target);
                    if (pair == null) return null;
                    Delimiters(keys.Target, out _, out _, out bool trim);
                    int open = pair.Value.Start, close = pair.Value.End; // close is the closing character's index
                    int lead = 0, trail = 0;
                    if (trim)
                    {
                        // An opening character as the target also takes the space inside: ds( on ( a ) leaves a.
                        while (open + 1 + lead < close && IsBlank(text[open + 1 + lead])) lead++;
                        while (close - 1 - trail > open + lead && IsBlank(text[close - 1 - trail])) trail++;
                    }
                    string newOpen = "", newClose = "";
                    if (keys.Kind == SurroundKind.Change)
                    {
                        Delimiters(keys.Replacement, out char o, out char c, out bool spaced);
                        newOpen = spaced ? o + " " : o.ToString();
                        newClose = spaced ? " " + c : c.ToString();
                    }
                    var edits = new List<SurroundEdit>
                    {
                        new SurroundEdit(open, 1 + lead, newOpen),
                        new SurroundEdit(close - trail, trail + 1, newClose),
                    };
                    return new SurroundPlan(edits, MapCaret(edits, caret));
                }
            }
            return null;
        }

        private static SurroundPlan AddAround(int s, int e, char with)
        {
            Delimiters(with, out char o, out char c, out bool spaced);
            var edits = new List<SurroundEdit>
            {
                new SurroundEdit(s, 0, spaced ? o + " " : o.ToString()),
                new SurroundEdit(e, 0, spaced ? " " + c : c.ToString()),
            };
            // vim-surround leaves the caret on the opening character.
            return new SurroundPlan(edits, s);
        }

        /// <summary>Visual line mode: the opening and closing characters on lines of their own, the lines indented one more.</summary>
        private static SurroundPlan AddAroundLines(string text, int s, int e, char with, string indentUnit)
        {
            int first = LineStart(text, s);
            // A linewise selection ends at the start of the line after its last one.
            int lastPoint = e;
            if (e > s && text[e - 1] == '\n')
            {
                lastPoint = e - 1;
                if (lastPoint > s && text[lastPoint - 1] == '\r') lastPoint--;
            }
            int lastEnd = LineContentEnd(text, Math.Max(first, Math.Min(lastPoint, text.Length)));
            if (lastEnd < first) return null;
            string nl = NewlineOf(text, first);
            int ind = first;
            while (ind < lastEnd && IsBlank(text[ind])) ind++;
            string indent = text.Substring(first, ind - first);

            Delimiters(with, out char o, out char c, out _);
            var body = text.Substring(first, lastEnd - first).Replace("\r\n", "\n").Split('\n');
            var sb = new System.Text.StringBuilder();
            sb.Append(indent).Append(o).Append(nl);
            foreach (var line in body)
            {
                if (line.Trim().Length > 0) sb.Append(indentUnit).Append(line);
                sb.Append(nl);
            }
            sb.Append(indent).Append(c);
            var edits = new List<SurroundEdit> { new SurroundEdit(first, lastEnd - first, sb.ToString()) };
            return new SurroundPlan(edits, first + indent.Length);
        }

        private static string NewlineOf(string text, int lineStart)
        {
            int n = text.IndexOf('\n', lineStart);
            if (n > 0 && text[n - 1] == '\r') return "\r\n";
            if (n >= 0) return "\n";
            return text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n";
        }

        /// <summary>The caret after the edits: shifted by the edits before it, or to the start of an edit it was inside.</summary>
        private static int MapCaret(IReadOnlyList<SurroundEdit> edits, int caret)
        {
            int delta = 0;
            foreach (var e in edits.OrderBy(x => x.Start))
            {
                if (e.Start + e.Length <= caret && !(e.Length == 0 && e.Start == caret)) delta += e.Text.Length - e.Length;
                else if (e.Start <= caret) return e.Start + delta + Math.Min(caret - e.Start, e.Text.Length);
                else break;
            }
            return caret + delta;
        }

        // ------------------------------------------------------------------ ranges (ys motions and text objects)

        /// <summary>The span a ys motion or text object covers (end exclusive), or null.</summary>
        public static (int Start, int End)? Range(string text, int caret, char scope, char motion)
        {
            if (text.Length == 0) return null;
            int ls = LineStart(text, caret), le = LineContentEnd(text, caret);
            if (scope == '\0')
            {
                switch (motion)
                {
                    case 's':
                    {
                        int s = ls, e = le;
                        while (s < e && IsBlank(text[s])) s++;
                        while (e > s && IsBlank(text[e - 1])) e--;
                        return e > s ? (s, e) : ((int, int)?)null;
                    }
                    case '$':
                        return le > caret ? (caret, le) : ((int, int)?)null;
                    case 'w':
                    case 'W':
                        return caret < le ? (caret, NextWordStart(text, caret, le, motion == 'W')) : ((int, int)?)null;
                    case 'e':
                    case 'E':
                    {
                        int end = WordEnd(text, caret, le, motion == 'E');
                        return end >= caret ? (caret, end + 1) : ((int, int)?)null;
                    }
                    default:
                        return null;
                }
            }

            bool inner = scope == 'i';
            if (motion == 'w' || motion == 'W') return WordObject(text, caret, ls, le, inner, motion == 'W');

            Delimiters(motion, out char open, out char close, out _);
            var pair = FindPair(text, caret, motion);
            if (pair == null) return null;
            int o = pair.Value.Start, c = pair.Value.End;
            if (!inner)
            {
                int end = c + 1;
                if (open == close)
                {
                    // a" takes the whitespace after the quotes (or before them, when none follows).
                    int after = end;
                    while (after < text.Length && IsBlank(text[after])) after++;
                    if (after > end) return (o, after);
                    int before = o;
                    while (before > LineStart(text, o) && IsBlank(text[before - 1])) before--;
                    return (before, end);
                }
                return (o, end);
            }
            int s2 = o + 1, e2 = c;
            if (open != close)
            {
                // i( on a block: not the line break after ( nor the indent before ).
                if (s2 < e2 && text[s2] == '\r') s2++;
                if (s2 < e2 && text[s2] == '\n') s2++;
                int back = e2;
                while (back > s2 && IsBlank(text[back - 1])) back--;
                if (back > s2 && text[back - 1] == '\n')
                {
                    back--;
                    if (back > s2 && text[back - 1] == '\r') back--;
                    e2 = back;
                }
            }
            return e2 >= s2 ? (s2, e2) : ((int, int)?)null;
        }

        private enum CharClass { Blank, Keyword, Other }

        private static CharClass Class(char c, bool bigWord)
        {
            if (IsBlank(c) || c == '\r' || c == '\n') return CharClass.Blank;
            if (bigWord) return CharClass.Keyword;
            return char.IsLetterOrDigit(c) || c == '_' || c >= 192 ? CharClass.Keyword : CharClass.Other;
        }

        private static (int, int)? WordObject(string text, int caret, int ls, int le, bool inner, bool bigWord)
        {
            if (caret >= le)
            {
                if (le == ls) return null;
                caret = le - 1;
            }
            var cls = Class(text[caret], bigWord);
            int s = caret, e = caret + 1;
            while (s > ls && Class(text[s - 1], bigWord) == cls) s--;
            while (e < le && Class(text[e], bigWord) == cls) e++;
            if (inner) return (s, e);
            if (cls == CharClass.Blank)
            {
                // aw on blanks: the blanks and the word after them.
                if (e < le)
                {
                    var next = Class(text[e], bigWord);
                    while (e < le && Class(text[e], bigWord) == next) e++;
                }
                return (s, e);
            }
            int after = e;
            while (after < le && IsBlank(text[after])) after++;
            if (after > e) return (s, after);
            int before = s;
            while (before > ls && IsBlank(text[before - 1])) before--;
            return (before, e);
        }

        private static int NextWordStart(string text, int caret, int le, bool bigWord)
        {
            int i = caret;
            var cls = Class(text[i], bigWord);
            if (cls != CharClass.Blank)
                while (i < le && Class(text[i], bigWord) == cls) i++;
            while (i < le && IsBlank(text[i])) i++;
            return i;
        }

        /// <summary>The index of the last character of the word e moves to, or -1.</summary>
        private static int WordEnd(string text, int caret, int le, bool bigWord)
        {
            int i = caret + 1;
            while (i < le && IsBlank(text[i])) i++;
            if (i >= le) return caret < le && Class(text[caret], bigWord) != CharClass.Blank ? caret : -1;
            var cls = Class(text[i], bigWord);
            while (i + 1 < le && Class(text[i + 1], bigWord) == cls) i++;
            return i;
        }

        // ------------------------------------------------------------------ pairs

        /// <summary>The surrounding pair for a target character around the caret: (opening index, closing index), or null.</summary>
        public static (int Start, int End)? FindPair(string text, int caret, char target)
        {
            Delimiters(target, out char open, out char close, out _);
            return open == close ? FindQuotePair(text, caret, open) : FindBracketPair(text, caret, open, close);
        }

        /// <summary>
        /// Quotes on the caret's line, paired from the start of the line; '' and "" inside a quoted part are
        /// SQL escapes, not ends. The pair the caret is in (or on), else the next one after it on the line.
        /// </summary>
        private static (int, int)? FindQuotePair(string text, int caret, char q)
        {
            int ls = LineStart(text, caret), le = LineContentEnd(text, caret);
            bool sqlEscape = q == '\'' || q == '"';
            (int, int)? next = null;
            int i = ls;
            while (i < le)
            {
                if (text[i] != q)
                {
                    i++;
                    continue;
                }
                int start = i, j = i + 1, closeAt = -1;
                while (j < le)
                {
                    if (text[j] == q)
                    {
                        if (sqlEscape && j + 1 < le && text[j + 1] == q)
                        {
                            j += 2;
                            continue;
                        }
                        closeAt = j;
                        break;
                    }
                    j++;
                }
                if (closeAt < 0) break;
                if (caret >= start && caret <= closeAt) return (start, closeAt);
                if (start > caret && next == null) next = (start, closeAt);
                i = closeAt + 1;
            }
            return next;
        }

        private static (int, int)? FindBracketPair(string text, int caret, char open, char close)
        {
            var skip = SqlNoise(text, caret);
            bool Skipped(int i) => skip != null && skip[i];
            int o = -1;
            if (caret < text.Length && text[caret] == open && !Skipped(caret)) o = caret;
            else if (caret < text.Length && text[caret] == close && !Skipped(caret))
            {
                int depth = 0;
                for (int i = caret - 1; i >= 0; i--)
                {
                    if (Skipped(i)) continue;
                    if (text[i] == close) depth++;
                    else if (text[i] == open)
                    {
                        if (depth == 0) return (i, caret);
                        depth--;
                    }
                }
                return null;
            }
            else
            {
                int depth = 0;
                for (int i = Math.Min(caret, text.Length) - 1; i >= 0; i--)
                {
                    if (Skipped(i)) continue;
                    if (text[i] == close) depth++;
                    else if (text[i] == open)
                    {
                        if (depth == 0)
                        {
                            o = i;
                            break;
                        }
                        depth--;
                    }
                }
            }
            if (o < 0) return null;
            int d = 0;
            for (int i = o + 1; i < text.Length; i++)
            {
                if (Skipped(i)) continue;
                if (text[i] == open) d++;
                else if (text[i] == close)
                {
                    if (d == 0) return (o, i);
                    d--;
                }
            }
            return null;
        }

        /// <summary>
        /// Characters inside SQL strings ('...') and comments (-- and /* */), which bracket matching skips, except
        /// in the string or comment the caret itself is in. Null when there are none.
        /// </summary>
        private static bool[] SqlNoise(string text, int caret)
        {
            bool[] mask = null;
            int i = 0;
            while (i < text.Length)
            {
                int start = i, end;
                char c = text[i];
                if (c == '\'')
                {
                    end = i + 1;
                    while (end < text.Length)
                    {
                        if (text[end] == '\'')
                        {
                            if (end + 1 < text.Length && text[end + 1] == '\'')
                            {
                                end += 2;
                                continue;
                            }
                            end++;
                            break;
                        }
                        end++;
                    }
                }
                else if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    end = i + 2;
                    while (end < text.Length && text[end] != '\n') end++;
                }
                else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    int depth = 1;
                    end = i + 2;
                    while (end < text.Length && depth > 0)
                    {
                        if (text[end] == '/' && end + 1 < text.Length && text[end + 1] == '*') { depth++; end += 2; }
                        else if (text[end] == '*' && end + 1 < text.Length && text[end + 1] == '/') { depth--; end += 2; }
                        else end++;
                    }
                }
                else
                {
                    i++;
                    continue;
                }
                end = Math.Min(end, text.Length);
                bool caretInside = caret > start && caret < end;
                if (!caretInside)
                {
                    mask = mask ?? new bool[text.Length];
                    for (int k = start; k < end; k++) mask[k] = true;
                }
                i = Math.Max(end, i + 1);
            }
            return mask;
        }

        // ------------------------------------------------------------------ text helpers

        private static bool IsBlank(char c) => c == ' ' || c == '\t';
        private static bool IsBlankOrNewline(char c) => c == ' ' || c == '\t' || c == '\r' || c == '\n';

        private static int LineStart(string text, int pos)
        {
            pos = Math.Max(0, Math.Min(pos, text.Length));
            int n = pos > 0 ? text.LastIndexOf('\n', pos - 1) : -1;
            return n + 1;
        }

        /// <summary>Where the line's text ends, before its line break.</summary>
        private static int LineContentEnd(string text, int pos)
        {
            pos = Math.Max(0, Math.Min(pos, text.Length));
            int i = pos;
            while (i < text.Length && text[i] != '\r' && text[i] != '\n') i++;
            return i;
        }
    }
}
