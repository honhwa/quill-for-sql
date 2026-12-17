using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Quill.Core.Search
{
    /// <summary>What to search for, and where.</summary>
    public sealed class SearchOptions
    {
        public string Text { get; set; } = "";
        /// <summary>Only whole words: "Total" finds "o.Total" and "@Total", not "SubTotal".</summary>
        public bool WholeWord { get; set; }
        /// <summary>* (any characters on a line), ? (one character), [abc], [a-z] and [^0-9]; [*] for a literal *.</summary>
        public bool Wildcards { get; set; }
        public bool MatchCase { get; set; }
        public SearchKinds Kinds { get; set; } = SearchKinds.All;
        public SearchMatch MatchOn { get; set; } = SearchMatch.All;
    }

    /// <summary>
    /// The search text as a .NET pattern, for exact matches and highlighting, and as a LIKE pattern, which the server
    /// uses to narrow the candidates down (always case-insensitive and never stricter than the .NET pattern).
    /// </summary>
    public sealed class SearchPattern
    {
        /// <summary>The longest LIKE pattern the server takes (nvarchar(4000)).</summary>
        public const int MaxLikeLength = 4000;

        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
        private const string WordChar = @"[\p{L}\p{Nd}_]";

        private SearchPattern(string text, Regex regex, string like, string error, bool literal)
        {
            Text = text;
            Regex = regex;
            Like = like;
            Error = error;
            IsLiteral = literal;
        }

        /// <summary>The search text, trimmed.</summary>
        public string Text { get; }

        /// <summary>Null when <see cref="Error"/> is set.</summary>
        public Regex Regex { get; }

        /// <summary>The LIKE pattern, with % at both ends.</summary>
        public string Like { get; }

        /// <summary>Why the text cannot be searched for ("Type something to find."), or null.</summary>
        public string Error { get; }

        public bool IsValid => Error == null;

        /// <summary>No wildcards in it: a name equal to <see cref="Text"/> is an exact match.</summary>
        public bool IsLiteral { get; }

        public static SearchPattern Create(SearchOptions options)
        {
            string text = (options?.Text ?? "").Trim();
            if (text.Length == 0) return new SearchPattern(text, null, null, "Type something to find.", true);

            var re = new StringBuilder();
            var like = new StringBuilder("%");
            bool literal = true;
            if (!options.Wildcards)
            {
                re.Append(Regex.Escape(text));
                like.Append(EscapeLike(text));
            }
            else
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '*')
                    {
                        re.Append(@"[^\r\n]*?");
                        like.Append('%');
                        literal = false;
                    }
                    else if (c == '?')
                    {
                        re.Append(@"[^\r\n]");
                        like.Append('_');
                        literal = false;
                    }
                    else if (c == '[' && i + 2 < text.Length && text.IndexOf(']', i + 2) is int close && close > i + 1)
                    {
                        string inside = text.Substring(i + 1, close - i - 1);
                        i = close;
                        if (inside.Length == 1)
                        {
                            // [*]: the character itself.
                            re.Append(Regex.Escape(inside));
                            like.Append(EscapeLike(inside));
                            continue;
                        }
                        bool negate = inside[0] == '^';
                        string set = negate ? inside.Substring(1) : inside;
                        re.Append('[').Append(negate ? @"^\r\n" : "").Append(EscapeSet(set)).Append(']');
                        like.Append('[').Append(negate ? "^" : "").Append(set.Replace("[", "")).Append(']');
                        literal = false;
                    }
                    else
                    {
                        re.Append(Regex.Escape(c.ToString()));
                        like.Append(EscapeLike(c.ToString()));
                    }
                }
            }
            like.Append('%');
            if (like.Length > MaxLikeLength) return new SearchPattern(text, null, null, "That is too long to search for.", literal);

            string pattern = re.ToString();
            if (options.WholeWord) pattern = "(?<!" + WordChar + ")(?:" + pattern + ")(?!" + WordChar + ")";
            var flags = RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
            try
            {
                return new SearchPattern(text, new Regex(pattern, flags, Timeout), like.ToString(), null, literal);
            }
            catch (ArgumentException)
            {
                return new SearchPattern(text, null, null, "That pattern is not valid: check the [ ] brackets.", literal);
            }
        }

        /// <summary>Where it matches in <paramref name="text"/>: (start, length) pairs, at most <paramref name="max"/>.</summary>
        public List<KeyValuePair<int, int>> Matches(string text, int max = 10000)
        {
            var found = new List<KeyValuePair<int, int>>();
            if (Regex == null || string.IsNullOrEmpty(text)) return found;
            try
            {
                for (var m = Regex.Match(text); m.Success && found.Count < max; m = m.NextMatch())
                {
                    if (m.Length == 0)
                    {
                        // "*" alone or "b*": the empty match says nothing; skip ahead.
                        if (m.Index >= text.Length) break;
                        continue;
                    }
                    found.Add(new KeyValuePair<int, int>(m.Index, m.Length));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // A pathological pattern: what was found so far.
            }
            return found;
        }

        public bool IsMatch(string text)
        {
            if (Regex == null || string.IsNullOrEmpty(text)) return false;
            try
            {
                for (var m = Regex.Match(text); m.Success; m = m.NextMatch())
                    if (m.Length > 0) return true;
            }
            catch (RegexMatchTimeoutException)
            {
            }
            return false;
        }

        /// <summary>Literal text for LIKE: [, % and _ bracketed.</summary>
        internal static string EscapeLike(string s) =>
            s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

        /// <summary>A [set] from the search text as a .NET character class: ranges kept, the rest literal.</summary>
        private static string EscapeSet(string set)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < set.Length; i++)
            {
                char c = set[i];
                bool range = c == '-' && i > 0 && i < set.Length - 1;
                if (range) sb.Append('-');
                else if (c == '\\' || c == ']' || c == '[' || c == '^' || c == '-') sb.Append('\\').Append(c);
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
