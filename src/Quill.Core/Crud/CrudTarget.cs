using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Completion;
using Quill.Core.Parsing;

namespace Quill.Core.Crud
{
    /// <summary>A one- to three-part object name as written (unquoted parts; empty when left out).</summary>
    public sealed class CrudTableName
    {
        public string Database { get; set; } = "";
        public string Schema { get; set; } = "";
        public string Name { get; set; } = "";

        public override string ToString() =>
            string.Join(".", new[] { Database, Schema, Name }.SkipWhile(string.IsNullOrEmpty));
    }

    /// <summary>
    /// Finds which table Generate CRUD Procedures is about: the name under the caret, the selected text or a typed
    /// name, then the table it means in the window's metadata.
    /// </summary>
    public static class CrudTarget
    {
        /// <summary>
        /// The table name a command should use: the selection when it is a whole name, otherwise the multi-part
        /// name under (or right before) the caret. A selection inside a word (vim's one-character visual
        /// selection) counts as the caret. Null when there is no name there.
        /// </summary>
        public static CrudTableName At(string text, int caret, int selectionStart = 0, int selectionLength = 0, int sqlVersion = 170)
        {
            text = text ?? "";
            int selectionEnd = selectionStart + selectionLength;
            if (selectionLength > 0 && selectionStart >= 0 && selectionEnd <= text.Length &&
                (selectionStart == 0 || !IsWordChar(text[selectionStart - 1])) && (selectionEnd == text.Length || !IsWordChar(text[selectionEnd])))
            {
                var selected = Parse(text.Substring(selectionStart, selectionLength), sqlVersion);
                if (selected != null) return selected;
            }

            caret = Math.Max(0, Math.Min(caret, text.Length));
            var tokens = SqlScript.Lex(text, sqlVersion);
            return NameAround(tokens, TokenAt(tokens, caret, inside: false), out _, out _);
        }

        /// <summary>
        /// The multi-part name <paramref name="position"/> is in (not one just before it), and where that name starts
        /// and how long it is: what the mouse rests on. Null when the position is not in a name.
        /// </summary>
        public static CrudTableName NameAt(string text, int position, out int start, out int length, int sqlVersion = 170)
        {
            start = length = 0;
            text = text ?? "";
            if (position < 0 || position >= text.Length) return null;
            var tokens = SqlScript.Lex(text, sqlVersion);
            return NameAround(tokens, TokenAt(tokens, position, inside: true), out start, out length);
        }

        /// <summary>
        /// The name part token at the caret: the one it is in, or (unless <paramref name="inside"/>) the one it is right
        /// after. -1 when there is none.
        /// </summary>
        private static int TokenAt(IList<TSqlParserToken> tokens, int caret, bool inside)
        {
            int at = -1;
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.TokenType == TSqlTokenType.EndOfFile) break;
                int end = t.Offset + (t.Text?.Length ?? 0);
                if (t.Offset > caret) break;
                // A keyword is a name part only next to a dot (dbo.Set), not on its own (from).
                if (!IsPart(t) && !(IsWord(t) && (IsDot(tokens, i - 1) || IsDot(tokens, i + 1)))) continue;
                if (caret < end) return i;
                if (caret == end && !inside) at = i; // caret right after the word (a later token may still contain it)
            }
            return at;
        }

        /// <summary>The whole dotted name around token <paramref name="at"/>, and its span in the text.</summary>
        private static CrudTableName NameAround(IList<TSqlParserToken> tokens, int at, out int start, out int length)
        {
            start = length = 0;
            if (at < 0) return null;
            int first = at, last = at;
            while (first - 1 >= 0 && (IsWord(tokens[first - 1]) || IsDot(tokens, first - 1))) first--;
            while (last + 1 < tokens.Count && (IsWord(tokens[last + 1]) || IsDot(tokens, last + 1))) last++;
            start = tokens[first].Offset;
            length = tokens[last].Offset + (tokens[last].Text?.Length ?? 0) - start;
            return FromTokens(tokens.Skip(first).Take(last - first + 1).ToList());
        }

        /// <summary>Parses "schema.table", "[db].[schema].[table]", "table" (an optional ; is ignored). Null otherwise.</summary>
        public static CrudTableName Parse(string text, int sqlVersion = 170)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var tokens = SqlScript.Lex(text.Trim().TrimEnd(';').Trim(), sqlVersion)
                .Where(t => t.TokenType != TSqlTokenType.EndOfFile)
                .ToList();
            if (tokens.Count == 0 || tokens.Any(t => !IsWord(t) && t.TokenType != TSqlTokenType.Dot)) return null;
            return FromTokens(tokens);
        }

        /// <summary>
        /// The table a name means in the window's metadata (synonyms followed). Null with <paramref name="error"/> set
        /// when it cannot be found; <paramref name="pending"/> is true when the database is still loading.
        /// </summary>
        public static DbObject Resolve(ICompletionMetadata metadata, CrudTableName name, out string error, out bool pending)
        {
            error = null;
            pending = false;
            if (name == null || string.IsNullOrEmpty(name.Name))
            {
                error = "No table name.";
                return null;
            }
            if (metadata == null)
            {
                error = "No database connection.";
                return null;
            }
            var db = string.IsNullOrEmpty(name.Database) ? metadata.Current : metadata.GetDatabase(name.Database);
            if (db == null)
            {
                pending = true;
                error = "Database objects are still loading.";
                return null;
            }
            var o = db.Find(NullIfEmpty(name.Schema), name.Name);
            if (o != null && o.Kind == DbObjectKind.Synonym && !string.IsNullOrEmpty(o.BaseObjectName))
            {
                var target = Parse(o.BaseObjectName);
                if (target != null)
                {
                    var targetDb = string.IsNullOrEmpty(target.Database) || string.Equals(target.Database, db.Name, StringComparison.OrdinalIgnoreCase)
                        ? db
                        : metadata.GetDatabase(target.Database);
                    if (targetDb == null)
                    {
                        pending = true;
                        error = "Database objects are still loading.";
                        return null;
                    }
                    o = targetDb.Find(NullIfEmpty(target.Schema), target.Name) ?? o;
                }
            }
            if (o == null)
            {
                error = $"{name} was not found in {db.Name}.";
                return null;
            }
            if (o.Kind != DbObjectKind.Table)
            {
                error = $"{o.FullName} is not a table.";
                return null;
            }
            return o;
        }

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        private static readonly System.Text.RegularExpressions.Regex Word =
            new System.Text.RegularExpressions.Regex(@"^[A-Za-z_\p{L}][A-Za-z0-9_@#$\p{L}\p{Nd}]*$");

        /// <summary>An identifier or a quoted identifier.</summary>
        private static bool IsPart(TSqlParserToken t) =>
            t.TokenType == TSqlTokenType.Identifier || t.TokenType == TSqlTokenType.QuotedIdentifier;

        /// <summary>A name part, or a keyword spelled like one (a table may be called [Set], written dbo.Set).</summary>
        private static bool IsWord(TSqlParserToken t) => IsPart(t) || (t.Text != null && Word.IsMatch(t.Text));

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == ']' || c == '[';

        private static bool IsDot(IList<TSqlParserToken> tokens, int i) =>
            i >= 0 && i < tokens.Count && tokens[i].TokenType == TSqlTokenType.Dot;

        /// <summary>Tokens alternating name parts and dots ("db..table" leaves the schema empty); the last three parts count.</summary>
        private static CrudTableName FromTokens(List<TSqlParserToken> tokens)
        {
            var parts = new List<string> { "" };
            foreach (var t in tokens)
            {
                if (t.TokenType == TSqlTokenType.Dot) parts.Add("");
                else if (parts[parts.Count - 1].Length == 0) parts[parts.Count - 1] = Identifiers.Unquote(t.Text);
                else return null; // two names in a row
            }
            if (parts.Count > 4 || parts[parts.Count - 1].Length == 0) return null;
            string Part(int fromEnd) => parts.Count >= fromEnd ? parts[parts.Count - fromEnd] : "";
            return new CrudTableName { Name = Part(1), Schema = Part(2), Database = Part(3) };
        }
    }
}
