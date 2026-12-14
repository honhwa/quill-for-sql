using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Renaming a table alias: its declaration ("from Customer c", "join Orders as [o]", "(select ...) d",
    /// "merge Target as t", "using Source s") and every reference that binds to it in its statement: qualifiers
    /// (c.Col, [c].Col, c.*) in any clause, correlated subqueries and APPLY bodies that do not declare the same
    /// name, and UPDATE / DELETE targets that name the alias ("update c set ... from Customer c"). An inner query
    /// that declares its own alias with the same name keeps it; each member of a UNION is a scope of its own.
    ///
    /// Found with <see cref="QuillEngine.AliasAt"/> or <see cref="QuillEngine.AliasDeclarationAt"/> on the text
    /// before the rename; <see cref="RenameTo"/> then checks a new name and gives the edits.
    /// </summary>
    public sealed class AliasRename
    {
        private readonly string _text;
        private readonly int _version;
        private readonly List<(TextSpan span, bool quoted)> _references;

        private AliasRename(string text, int version, Occurrences.AliasTokens tokens)
        {
            _text = text;
            _version = version;
            OldName = tokens.Name;
            Declaration = tokens.Declaration;
            DeclarationQuoted = tokens.DeclarationQuoted;
            _references = tokens.References;
            References = tokens.References.Select(r => r.span).ToList();
        }

        /// <summary>The alias as declared, without brackets.</summary>
        public string OldName { get; }

        /// <summary>The alias token where it is declared (brackets included).</summary>
        public TextSpan Declaration { get; }

        /// <summary>The declaration is written in brackets or double quotes.</summary>
        public bool DeclarationQuoted { get; }

        /// <summary>Every other token naming the alias, in text order (brackets included).</summary>
        public IReadOnlyList<TextSpan> References { get; }

        internal static AliasRename Find(string text, int offset, int version, bool declarationOnly)
        {
            text = text ?? "";
            var tokens = Occurrences.AliasAt(text, offset, version, declarationOnly);
            return tokens == null ? null : new AliasRename(text, version, tokens);
        }

        /// <summary>
        /// The edits that rename the alias to <paramref name="newName"/>, written as the declaration should read:
        /// "cu", "[order]" or "\"x\"". References written in brackets keep them; a quoted new name is quoted
        /// everywhere. Refused when the name is empty or not a valid alias (a reserved word needs brackets), or
        /// when it would change what any name in the statement refers to: another alias or table in the same scope
        /// already has it, an inner query declares it where a reference to this alias sits, or a reference to an
        /// outer alias with that name would be captured.
        /// </summary>
        public AliasRenameResult RenameTo(string newName)
        {
            string written = (newName ?? "").Trim();
            if (written.Length == 0) return AliasRenameResult.Invalid("Type a name for the alias.");

            string bare;
            char open = '\0';
            if (written[0] == '[' || written[0] == '"')
            {
                open = written[0];
                char close = open == '[' ? ']' : '"';
                if (written.Length < 3 || written[written.Length - 1] != close)
                    return AliasRenameResult.Invalid($"{written} is not a complete name.");
                bare = written.Substring(1, written.Length - 2);
                string doubled = new string(close, 2);
                // Inside the quotes the closing character must come doubled.
                if (bare.Replace(doubled, "").IndexOf(close) >= 0) return AliasRenameResult.Invalid($"{written} is not a valid name.");
                bare = bare.Replace(doubled, close.ToString());
                if (bare.Trim().Length == 0) return AliasRenameResult.Invalid("Type a name for the alias.");
            }
            else
            {
                if (!Identifiers.IsRegular(written) || written[0] == '@' || written[0] == '#')
                    return AliasRenameResult.Invalid($"{written} is not a valid alias; write [{written}].");
                if (Identifiers.IsReserved(written))
                    return AliasRenameResult.Invalid($"{written} is a reserved word; write [{written}].");
                bare = written;
            }

            var edits = new List<ExpansionEdit>
            {
                new ExpansionEdit { Start = Declaration.Start, Length = Declaration.Length, NewText = written },
            };
            foreach (var (span, quoted) in _references)
            {
                string text = open == '[' || open == '"' ? written : quoted ? Identifiers.Quote(bare) : bare;
                edits.Add(new ExpansionEdit { Start = span.Start, Length = span.Length, NewText = text });
            }
            edits.Sort((a, b) => a.Start.CompareTo(b.Start));

            // Rename, then look again: the new declaration must have exactly the old references, moved.
            var sb = new StringBuilder(_text.Length + edits.Count * 8);
            int at = 0, delta = 0, newDeclaration = -1;
            var moved = new HashSet<int>();
            foreach (var e in edits)
            {
                sb.Append(_text, at, e.Start - at).Append(e.NewText);
                at = e.Start + e.Length;
                int start = e.Start + delta;
                if (e.Start == Declaration.Start) newDeclaration = start;
                else moved.Add(start);
                delta += e.NewText.Length - e.Length;
                e.Caret = start + e.NewText.Length;
            }
            sb.Append(_text, at, _text.Length - at);

            var after = Occurrences.AliasAt(sb.ToString(), newDeclaration, _version, declarationOnly: true);
            if (after == null) return AliasRenameResult.Invalid($"{written} can't be an alias here.");
            var found = new HashSet<int>(after.References.Select(r => r.span.Start));
            if (!found.SetEquals(moved)) return AliasRenameResult.Clash($"{bare} is already used in this query.");

            var declarationEdit = edits.First(e => e.Start == Declaration.Start);
            return new AliasRenameResult(true, false, null, bare, declarationEdit, edits.Where(e => !ReferenceEquals(e, declarationEdit)).ToList());
        }
    }

    /// <summary>What <see cref="AliasRename.RenameTo"/> decided.</summary>
    public sealed class AliasRenameResult
    {
        internal AliasRenameResult(bool success, bool taken, string error, string newName, ExpansionEdit declaration, IReadOnlyList<ExpansionEdit> references)
        {
            Success = success;
            Taken = taken;
            Error = error;
            NewName = newName;
            DeclarationEdit = declaration;
            ReferenceEdits = references ?? Array.Empty<ExpansionEdit>();
        }

        public bool Success { get; }

        /// <summary>Refused because the name already means something else in the query (not because it is malformed).</summary>
        public bool Taken { get; }

        /// <summary>Why it was refused, for a message.</summary>
        public string Error { get; }

        /// <summary>The new name without brackets.</summary>
        public string NewName { get; }

        /// <summary>The declaration's edit (offsets in the text before the rename).</summary>
        public ExpansionEdit DeclarationEdit { get; }

        /// <summary>The references' edits in text order (offsets in the text before the rename).</summary>
        public IReadOnlyList<ExpansionEdit> ReferenceEdits { get; }

        /// <summary>Every edit, declaration included, in text order.</summary>
        public IReadOnlyList<ExpansionEdit> Edits =>
            DeclarationEdit == null ? ReferenceEdits : new[] { DeclarationEdit }.Concat(ReferenceEdits).OrderBy(e => e.Start).ToList();

        internal static AliasRenameResult Invalid(string error) => new AliasRenameResult(false, false, error, null, null, null);

        internal static AliasRenameResult Clash(string error) => new AliasRenameResult(false, true, error, null, null, null);
    }
}
