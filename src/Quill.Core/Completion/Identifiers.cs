using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Formatting;
using Quill.Core.Parsing;
using Quill.Core.Settings;
using IdentifierBracketing = Quill.Core.Settings.IdentifierBracketing;

namespace Quill.Core.Completion
{
    /// <summary>Quoting rules for inserted names.</summary>
    public static class Identifiers
    {
        private static readonly Regex Regular = new Regex(@"^[A-Za-z_@#\p{L}][A-Za-z0-9_@#$\p{L}\p{Nd}]*$", RegexOptions.Compiled);

        /// <summary>[name], with ] doubled.</summary>
        public static string Quote(string name) => "[" + (name ?? "").Replace("]", "]]") + "]";

        /// <summary>True when ScriptDom lexes the word as a reserved keyword rather than an identifier.</summary>
        public static bool IsReserved(string word)
        {
            if (string.IsNullOrEmpty(word) || !Regular.IsMatch(word)) return false;
            var tokens = SqlScript.Lex(word, 170);
            var t = tokens.FirstOrDefault(x => x.TokenType != TSqlTokenType.EndOfFile);
            return t != null && t.TokenType != TSqlTokenType.Identifier && t.TokenType != TSqlTokenType.Variable;
        }

        /// <summary>Applies the bracketing setting to one name part.</summary>
        public static string Format(string name, IdentifierBracketing mode)
        {
            if (string.IsNullOrEmpty(name)) return name;
            switch (mode)
            {
                case IdentifierBracketing.Always:
                    return Quote(name);
                case IdentifierBracketing.IfKeyword:
                    return !Regular.IsMatch(name) || IsReserved(name) || Keywords.IsKeywordLike(name) ? Quote(name) : name;
                default:
                    return !Regular.IsMatch(name) || IsReserved(name) ? Quote(name) : name;
            }
        }

        /// <summary>Removes [] or "" quoting.</summary>
        public static string Unquote(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (text.Length >= 2 && text[0] == '[' && text[text.Length - 1] == ']') return text.Substring(1, text.Length - 2).Replace("]]", "]");
            if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"') return text.Substring(1, text.Length - 2).Replace("\"\"", "\"");
            if (text[0] == '[') return text.Substring(1);
            return text;
        }
    }

    /// <summary>Table aliases on commit: first letter of each word, ignoring prefixes such as tbl or vw.</summary>
    public static class AliasGenerator
    {
        public static string Generate(string objectName, AliasSettings settings, ICollection<string> taken)
        {
            settings = settings ?? new AliasSettings();
            string ruled = FromRules(objectName, settings.Rules);
            string alias = ruled ?? Initials(StripPrefix(objectName, settings.IgnoredPrefixes));
            if (string.IsNullOrEmpty(alias)) alias = "t";
            alias = settings.UpperCase ? alias.ToUpperInvariant() : alias.ToLowerInvariant();

            // Initials that spell a reserved word (Order_Notes -> on) take a number, as a taken alias does;
            // an alias from the user's own rules is kept (and bracketed if it must be).
            string candidate = alias;
            for (int n = 1; (taken != null && taken.Contains(candidate, StringComparer.OrdinalIgnoreCase)) || (ruled == null && Identifiers.IsReserved(candidate)); n++)
                candidate = alias + n;
            return Identifiers.IsReserved(candidate) ? Identifiers.Quote(candidate) : candidate;
        }

        private static string FromRules(string name, List<AliasRule> rules)
        {
            if (rules == null) return null;
            foreach (var r in rules)
            {
                if (string.IsNullOrWhiteSpace(r.Mask) || string.IsNullOrWhiteSpace(r.Alias)) continue;
                var mask = r.Mask.Trim().TrimStart('<').TrimEnd('>').Replace("\\", "");
                var re = "^" + Regex.Escape(mask).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
                if (Regex.IsMatch(name ?? "", re, RegexOptions.IgnoreCase)) return r.Alias.Trim();
            }
            return null;
        }

        /// <summary>tblCustomer -> Customer, vSalesOrder -> SalesOrder; "Vendor" keeps its V (no word break after it).</summary>
        public static string StripPrefix(string name, IEnumerable<string> prefixes)
        {
            if (string.IsNullOrEmpty(name) || prefixes == null) return name;
            foreach (var p in prefixes.Where(x => !string.IsNullOrEmpty(x)).OrderByDescending(x => x.Length))
            {
                if (name.Length <= p.Length || !name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) continue;
                char next = name[p.Length];
                if (char.IsUpper(next) || next == '_' || next == '-') return name.Substring(p.Length).TrimStart('_', '-');
            }
            return name;
        }

        /// <summary>First letter of each word; words split on _ - space and case changes (SalesOrderHeader -> soh).</summary>
        public static string Initials(string name)
        {
            var words = Words(name);
            var sb = new StringBuilder();
            foreach (var w in words) sb.Append(w[0]);
            return sb.ToString();
        }

        public static List<string> Words(string name)
        {
            var words = new List<string>();
            if (string.IsNullOrEmpty(name)) return words;
            var cur = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '_' || c == '-' || c == ' ' || c == '.')
                {
                    Flush();
                    continue;
                }
                if (cur.Length > 0)
                {
                    char prev = name[i - 1];
                    bool lowerToUpper = char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev));
                    bool acronymEnd = char.IsUpper(c) && char.IsUpper(prev) && i + 1 < name.Length && char.IsLower(name[i + 1]);
                    bool letterToDigit = char.IsDigit(c) != char.IsDigit(prev);
                    if (lowerToUpper || acronymEnd || letterToDigit) Flush();
                }
                cur.Append(c);
            }
            Flush();
            return words;

            void Flush()
            {
                if (cur.Length > 0) words.Add(cur.ToString());
                cur.Clear();
            }
        }
    }
}
