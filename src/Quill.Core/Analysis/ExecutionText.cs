using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Quill.Core.Analysis
{
    /// <summary>Small text helpers for execution warnings and notifications.</summary>
    public static class ExecutionText
    {
        /// <summary>
        /// A statement on one line for display: whitespace runs (line breaks included) become one space, and a
        /// text longer than <paramref name="maxLength"/> is cut at a word boundary with "...".
        /// </summary>
        public static string Excerpt(string sql, int offset, int length, int maxLength = 120)
        {
            if (string.IsNullOrEmpty(sql) || length <= 0 || offset < 0 || offset >= sql.Length) return "";
            length = Math.Min(length, sql.Length - offset);
            var sb = new StringBuilder(Math.Min(length, maxLength + 16));
            bool space = false;
            for (int i = offset; i < offset + length; i++)
            {
                char c = sql[i];
                if (char.IsWhiteSpace(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) sb.Append(' ');
                space = false;
                sb.Append(c);
                if (sb.Length > maxLength) break;
            }
            if (sb.Length <= maxLength) return sb.ToString();

            int cut = maxLength;
            int lastSpace = sb.ToString(0, maxLength).LastIndexOf(' ');
            if (lastSpace > maxLength / 2) cut = lastSpace;
            return sb.ToString(0, cut).TrimEnd() + "...";
        }

        /// <summary>A duration the way SSMS's status bar shows elapsed time, without a needless hour part: "0:42", "12:05", "1:02:09".</summary>
        public static string Duration(TimeSpan elapsed)
        {
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            int hours = (int)elapsed.TotalHours;
            return hours > 0
                ? $"{hours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
                : $"{elapsed.Minutes}:{elapsed.Seconds:00}";
        }

        // "Msg 208, Level 16, State 1, Line 3" with optional "Procedure p," / "Server s," parts and SSMS's
        // "[Batch Start Line 0]" suffix.
        private static readonly Regex MessageHeader = new Regex(
            @"^Msg (?<number>\d+), Level (?<level>\d+), State \d+(?:, (?:Server|Procedure) [^,]*)*(?:, Line (?<line>\d+))?",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// The first error (severity 11 or more) in SQL Server's message output, as printed by SSMS's Messages tab
        /// and sqlcmd: "Invalid object name 'dbo.Nope'. (Msg 208, line 3)". Null when there is none.
        /// </summary>
        public static string FirstError(string messages)
        {
            if (string.IsNullOrEmpty(messages)) return null;
            var lines = messages.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var m = MessageHeader.Match(lines[i].Trim());
                if (!m.Success || int.Parse(m.Groups["level"].Value) < 11) continue;

                string text = "";
                for (int j = i + 1; j < lines.Length; j++)
                {
                    var candidate = lines[j].Trim();
                    if (candidate.Length == 0) continue;
                    if (MessageHeader.IsMatch(candidate)) break;
                    text = candidate;
                    break;
                }
                string where = m.Groups["line"].Success ? ", line " + m.Groups["line"].Value : "";
                string code = "(Msg " + m.Groups["number"].Value + where + ")";
                return text.Length == 0 ? code.Substring(1, code.Length - 2) : text + " " + code;
            }
            return null;
        }
    }
}
