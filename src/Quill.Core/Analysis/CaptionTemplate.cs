using System;
using System.Text;

namespace Quill.Core.Analysis
{
    /// <summary>
    /// SQL Complete's caption templates, used for the SSMS main window title and the query tab names:
    /// <code>[$Project$ - ]$File$[ - $Server$.$Database$ ($User$)]</code>
    /// - <c>$Name$</c> is a variable (see <see cref="CaptionValues"/>; names are case-insensitive). An unknown
    ///   name, or a $ without a closing $, is kept as literal text.
    /// - <c>[...]</c> is an optional group: when it contains variables and every one of them is empty, the whole
    ///   group, literal text included, drops out. Groups nest; a group without variables is always kept.
    ///   An unmatched <c>]</c> or an unclosed <c>[</c> is literal text.
    /// - <c>\[</c>, <c>\]</c>, <c>\$</c> and <c>\\</c> are literal characters; <c>$$</c> is a literal $.
    /// The result is trimmed.
    /// </summary>
    public static class CaptionTemplate
    {
        public static string Render(string template, CaptionValues values) =>
            Render(template, (values ?? new CaptionValues()).Get);

        /// <summary>
        /// Renders a template with a variable lookup that returns the value ("" for empty) or null for an
        /// unknown name.
        /// </summary>
        public static string Render(string template, Func<string, string> lookup)
        {
            if (string.IsNullOrEmpty(template)) return "";
            int i = 0;
            var group = Parse(template, ref i, nested: false, lookup ?? (_ => null));
            return group.Text.Trim();
        }

        private struct Group
        {
            public string Text;
            public bool HasVariables;
            public bool HasValue;
            public bool Closed;
        }

        private static Group Parse(string s, ref int i, bool nested, Func<string, string> lookup)
        {
            var sb = new StringBuilder();
            bool hasVariables = false, hasValue = false;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length && (s[i + 1] == '[' || s[i + 1] == ']' || s[i + 1] == '$' || s[i + 1] == '\\'))
                {
                    sb.Append(s[i + 1]);
                    i += 2;
                    continue;
                }
                if (c == '[')
                {
                    i++;
                    var inner = Parse(s, ref i, nested: true, lookup);
                    hasVariables |= inner.HasVariables;
                    hasValue |= inner.HasValue;
                    if (!inner.Closed) sb.Append('[').Append(inner.Text);
                    else if (!inner.HasVariables || inner.HasValue) sb.Append(inner.Text);
                    continue;
                }
                if (c == ']' && nested)
                {
                    i++;
                    return new Group { Text = sb.ToString(), HasVariables = hasVariables, HasValue = hasValue, Closed = true };
                }
                if (c == '$')
                {
                    if (i + 1 < s.Length && s[i + 1] == '$')
                    {
                        sb.Append('$');
                        i += 2;
                        continue;
                    }
                    int end = VariableEnd(s, i);
                    string value = end > i ? lookup(s.Substring(i + 1, end - i - 1)) : null;
                    if (value != null)
                    {
                        sb.Append(value);
                        hasVariables = true;
                        hasValue |= value.Length > 0;
                        i = end + 1;
                        continue;
                    }
                }
                sb.Append(c);
                i++;
            }
            return new Group { Text = sb.ToString(), HasVariables = hasVariables, HasValue = hasValue, Closed = false };
        }

        /// <summary>Index of the $ closing a variable name that starts at <paramref name="start"/>, or -1.</summary>
        private static int VariableEnd(string s, int start)
        {
            int j = start + 1;
            while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_')) j++;
            return j > start + 1 && j < s.Length && s[j] == '$' ? j : -1;
        }
    }
}
