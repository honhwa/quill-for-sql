using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Formatting;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Parameter info: finds the call around the caret (a function call's parentheses, or the arguments of an
    /// EXEC) and the argument the caret is in. Works on lexer tokens, so unfinished calls are fine; a caret in a
    /// string argument still counts, one in a comment does not.
    /// </summary>
    internal static class SignatureHelpAnalyzer
    {
        /// <summary>Words before "(" that start a definition or a column list, not a call.</summary>
        private static readonly HashSet<string> DefinitionWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FUNCTION", "PROCEDURE", "PROC", "TABLE", "VIEW", "TYPE", "INTO", "INDEX", "TRIGGER", "REFERENCES",
        };

        public static SignatureHelpResult Analyze(string text, int caret, ICompletionMetadata md, int version)
        {
            text = text ?? "";
            var (ws, we) = BatchWindow.Around(text, caret);
            var c = SqlContext.TokensOnly(text, caret, md, version, ws, we);
            var t = c.T;
            if (t.Count == 0) return null;
            if (c.Suppressed && !InsideString(t, c.Caret)) return null;
            caret = c.Caret;

            // Enclosing parentheses, innermost last.
            var opens = new List<int>();
            for (int i = 0; i < t.Count && t[i].Start < caret; i++)
                if (t[i].Kind == TokKind.LParen && Encloses(t, i, caret)) opens.Add(i);
            for (int n = opens.Count - 1; n >= 0; n--)
            {
                int open = opens[n];
                // A subquery: whatever call is outside it does not own this position.
                if (StartsQuery(t, open)) return null;
                var r = Call(c, open, caret, out bool stop);
                if (r != null || stop) return r;
            }
            return Exec(c, caret);
        }

        // ---------------------------------------------------------------- function calls

        private static SignatureHelpResult Call(SqlContext c, int open, int caret, out bool stop)
        {
            stop = false;
            var t = c.T;
            var p = open > 0 ? t[open - 1] : null;
            // "(" after an operator, comma, keyword such as IN or VALUES, ...: a grouping parenthesis, look further out.
            if (p == null || !p.IsName) return null;

            var parts = new List<string> { p.Name };
            int first = open - 1;
            int k = open - 2;
            while (k >= 1 && t[k].Kind == TokKind.Dot && parts.Count < 4)
            {
                if (t[k - 1].IsName)
                {
                    parts.Insert(0, t[k - 1].Name);
                    first = k - 1;
                    k -= 2;
                }
                else if (t[k - 1].Kind == TokKind.Dot)
                {
                    parts.Insert(0, "");
                    k -= 1;
                }
                else break;
            }
            var before = first > 0 ? t[first - 1] : null;
            if (before != null && before.Kind == TokKind.Word && DefinitionWords.Contains(before.Upper))
            {
                stop = true;
                return null;
            }

            // A type with a length: cast(x as char(10)), convert(varchar(20), ...), @v char(1), column char(2).
            if (parts.Count == 1 && p.Kind == TokKind.Word && Keywords.IsBuiltinType(p.Name) && before != null &&
                (before.Is("AS") || before.Kind == TokKind.Variable || (before.IsName && !before.Reserved) ||
                 (before.Kind == TokKind.LParen && first >= 2 && (t[first - 2].Is("CONVERT") || t[first - 2].Is("TRY_CONVERT")))))
                return null;

            SignatureInfo sig = null;
            if (parts.Count == 1 && p.Kind == TokKind.Word) sig = BuiltinSignatures.Function(p.Name);
            if (sig == null)
            {
                string name = parts[parts.Count - 1];
                string schema = parts.Count >= 2 ? NullIfEmpty(parts[parts.Count - 2]) : null;
                string db = parts.Count >= 3 ? NullIfEmpty(parts[parts.Count - 3]) : null;
                var o = c.ResolveObject(db, schema, name);
                if (o != null && (o.Kind == DbObjectKind.ScalarFunction || o.Kind == DbObjectKind.TableFunction))
                {
                    sig = DescribeFunction(o);
                }
                else if (o == null && parts.Count == 1 && p.Kind == TokKind.Word && (p.Reserved || Keywords.IsBuiltinType(p.Name) || Keywords.IsNonReserved(p.Name)))
                {
                    // decimal(18, 2), over (...), cube (...): not a call of its own.
                    return null;
                }
                else
                {
                    // A table's column list, an unknown function, a CTE column list: not ours to describe.
                    stop = true;
                    return null;
                }
            }

            int close = t[open].Match;
            int end = close >= 0 ? close : t.Count;
            int arg = 0;
            bool asSeen = false, fromBefore = false, fromAfter = false;
            for (int i = open + 1; i < end; i = Skip(t, i, end))
            {
                var tok = t[i];
                bool beforeCaret = tok.Start < caret;
                if (tok.Kind == TokKind.Comma && beforeCaret) arg++;
                else if (tok.Is("AS") && beforeCaret) asSeen = true;
                else if (tok.Is("FROM"))
                {
                    if (beforeCaret) fromBefore = true;
                    else fromAfter = true;
                }
            }

            int active;
            switch (sig.Kind == SignatureKind.BuiltinFunction ? BuiltinSignatures.FormOf(sig.Name) : BuiltinSignatures.ArgumentForm.Commas)
            {
                case BuiltinSignatures.ArgumentForm.AsType:
                    arg = asSeen ? 1 : 0;
                    active = arg;
                    break;
                case BuiltinSignatures.ArgumentForm.Trim:
                    // TRIM([characters FROM] string): without FROM the only argument is the string.
                    arg = fromBefore ? 1 : fromAfter ? 0 : 1;
                    active = arg;
                    break;
                default:
                    active = MapPosition(sig, arg);
                    break;
            }

            int start = t[first].Start;
            int stop2 = close >= 0 ? t[close].End : Math.Max(caret, t[open].End);
            return new SignatureHelpResult
            {
                Signature = sig,
                ActiveParameter = active,
                ArgumentIndex = arg,
                ApplicableStart = start,
                ApplicableLength = stop2 - start,
                OpenParen = t[open].Start,
            };
        }

        // ---------------------------------------------------------------- EXEC

        private static SignatureHelpResult Exec(SqlContext c, int caret)
        {
            var t = c.T;
            int s = -1, e = -1;
            foreach (var (a, b) in c.SplitStatements(0, t.Count))
            {
                if (a < t.Count && t[a].Start < caret)
                {
                    s = a;
                    e = b;
                }
            }
            if (s < 0 || e <= s) return null;
            if (t[e - 1].Kind == TokKind.Semicolon && t[e - 1].End <= caret) return null;

            // The EXEC of this statement (also INSERT ... EXEC), not EXECUTE AS or EXEC ('dynamic sql').
            int ex = -1;
            for (int i = s; i < e && t[i].Start < caret; i = Skip(t, i, e))
            {
                if (!(t[i].Is("EXEC") || t[i].Is("EXECUTE"))) continue;
                var next = i + 1 < e ? t[i + 1] : null;
                if (next == null || next.Is("AS") || next.Kind == TokKind.LParen) continue;
                if (i > s && t[i - 1].Is("WITH")) continue;
                ex = i;
            }
            if (ex < 0) return null;

            int k = ex + 1;
            // exec @rc = dbo.proc
            if (k + 1 < e && t[k].Kind == TokKind.Variable && t[k + 1].Kind == TokKind.Equals) k += 2;
            int nameFirst = k;
            var parts = new List<string>();
            while (k < e && t[k].IsName)
            {
                parts.Add(t[k].Name);
                k++;
                if (k < e && t[k].Kind == TokKind.Dot)
                {
                    k++;
                    while (k < e && t[k].Kind == TokKind.Dot)
                    {
                        parts.Add("");
                        k++;
                    }
                    continue;
                }
                break;
            }
            if (parts.Count == 0 || t[k - 1].Kind == TokKind.Dot) return null;
            // Still typing the name: that is completion's job.
            if (caret <= t[k - 1].End) return null;
            // EXEC has no closing parenthesis: a new line after a finished argument ends the call.
            int lastBefore = k - 1;
            for (int i = k; i < e && t[i].End <= caret; i++) lastBefore = i;
            var lb = t[lastBefore];
            if (lastBefore >= k && lb.Kind != TokKind.Comma && lb.Kind != TokKind.Equals && c.Text.IndexOf('\n', lb.End, caret - lb.End) >= 0) return null;

            string name = parts[parts.Count - 1];
            string schema = parts.Count >= 2 ? NullIfEmpty(parts[parts.Count - 2]) : null;
            string db = parts.Count >= 3 ? NullIfEmpty(parts[parts.Count - 3]) : null;
            SignatureInfo sig = null;
            var o = c.ResolveObject(db, schema, name);
            if (o != null && o.Kind == DbObjectKind.Procedure) sig = DescribeProcedure(o);
            else if (o == null && (schema == null || schema.Equals("sys", StringComparison.OrdinalIgnoreCase) || schema.Equals("dbo", StringComparison.OrdinalIgnoreCase)))
                sig = BuiltinSignatures.Procedure(name);
            if (sig == null) return null;

            // Arguments: top-level commas up to the caret; "@name = value" binds by name.
            var namedBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int positional = -1;
            int arg = 0;
            int argStart = k;
            for (int i = k; i < e && t[i].Start < caret; i = Skip(t, i, e))
            {
                if (t[i].Kind != TokKind.Comma) continue;
                if (IsNamed(t, argStart, e)) namedBefore.Add(t[argStart].Name);
                else if (namedBefore.Count == 0) positional = arg;
                arg++;
                argStart = i + 1;
            }

            var ps = sig.Parameters;
            string named = null;
            int active;
            var cur = argStart < e ? t[argStart] : null;
            if (cur != null && IsNamed(t, argStart, e))
            {
                named = cur.Name;
                active = IndexOf(ps, named);
                if (active < 0 && ps.Count > 0 && ps[ps.Count - 1].IsVariadic) active = ps.Count - 1;
            }
            else if (cur != null && cur.Kind == TokKind.Variable && cur.Start < caret && caret <= cur.End && (active = PrefixMatch(ps, cur.Text.Substring(0, caret - cur.Start), namedBefore)) >= 0)
            {
                // Typing a parameter name: the one it starts.
            }
            else if (namedBefore.Count > 0)
            {
                // After named arguments: the first parameter not given yet.
                active = -1;
                for (int i = positional + 1; i < ps.Count; i++)
                {
                    if (namedBefore.Contains(ps[i].Name)) continue;
                    active = i;
                    break;
                }
            }
            else
            {
                active = MapPosition(sig, arg);
            }

            int last = e - 1;
            if (t[last].Kind == TokKind.Semicolon && last > nameFirst) last--;
            int start = t[nameFirst].Start;
            int end = Math.Max(caret, t[last].End);
            return new SignatureHelpResult
            {
                Signature = sig,
                ActiveParameter = active,
                ArgumentIndex = arg,
                NamedArgument = named,
                ApplicableStart = start,
                ApplicableLength = end - start,
                OpenParen = -1,
            };
        }

        // ---------------------------------------------------------------- user objects

        internal static SignatureInfo DescribeFunction(DbObject o)
        {
            var ps = o.Parameters.Select(ToParameter).ToList();
            bool table = o.Kind == DbObjectKind.TableFunction;
            return BuiltinSignatures.Compose(o.Schema + "." + o.Name, SignatureKind.Function, ps, table ? "table" : o.ReturnType,
                table ? "Table-valued function" : "Scalar function", BuiltinSignatures.ArgumentForm.Commas, null);
        }

        internal static SignatureInfo DescribeProcedure(DbObject o) =>
            BuiltinSignatures.ComposeProcedure(o.Schema + "." + o.Name, SignatureKind.Procedure, o.Parameters.Select(ToParameter).ToList(), "Stored procedure");

        private static SignatureParameter ToParameter(DbParameter p) => new SignatureParameter
        {
            Name = p.Name,
            DataType = p.DataType,
            IsOptional = p.HasDefault,
            IsOutput = p.IsOutput,
        };

        // ---------------------------------------------------------------- helpers

        /// <summary>Parameter index for the argument at a position; a repeating parameter takes every later one.</summary>
        private static int MapPosition(SignatureInfo sig, int arg)
        {
            var ps = sig.Parameters;
            for (int i = 0; i < ps.Count; i++)
            {
                if (ps[i].IsVariadic && arg >= i) return i;
                if (i == arg) return i;
            }
            return -1;
        }

        private static int IndexOf(IReadOnlyList<SignatureParameter> ps, string name)
        {
            for (int i = 0; i < ps.Count; i++)
                if (string.Equals(ps[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static int PrefixMatch(IReadOnlyList<SignatureParameter> ps, string prefix, HashSet<string> used)
        {
            if (prefix.Length < 2) return -1;
            for (int i = 0; i < ps.Count; i++)
                if (!used.Contains(ps[i].Name) && ps[i].Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static bool IsNamed(List<Tok> t, int i, int end) =>
            i + 1 < end && t[i].Kind == TokKind.Variable && t[i + 1].Kind == TokKind.Equals;

        private static bool Encloses(List<Tok> t, int open, int caret) =>
            t[open].End <= caret && (t[open].Match < 0 || t[t[open].Match].Start >= caret);

        private static bool StartsQuery(List<Tok> t, int open) =>
            open + 1 < t.Count && (t[open + 1].Is("SELECT") || t[open + 1].Is("WITH"));

        private static int Skip(List<Tok> t, int i, int end) =>
            t[i].Kind == TokKind.LParen ? (t[i].Match >= 0 ? Math.Min(t[i].Match + 1, Math.Max(end, i + 1)) : end) : i + 1;

        /// <summary>The caret is inside a string literal (or after an unterminated one).</summary>
        private static bool InsideString(List<Tok> t, int caret)
        {
            foreach (var tok in t)
            {
                if (tok.Start >= caret) break;
                if (tok.Kind != TokKind.String) continue;
                bool closed = tok.Text.Length >= 2 && tok.Text[tok.Text.Length - 1] == '\'' && !(tok.Text.Length == 2 && tok.Text[0] != '\'');
                if (caret < tok.End || (caret == tok.End && !closed)) return true;
            }
            return false;
        }

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;
    }
}
