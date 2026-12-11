using System;
using System.Collections.Generic;
using System.Linq;

namespace Quill.Core
{
    /// <summary>A single replacement in the original text.</summary>
    public readonly struct TextEdit
    {
        public TextEdit(int start, int length, string newText)
        {
            Start = start;
            Length = length;
            NewText = newText ?? "";
        }

        public int Start { get; }
        public int Length { get; }
        public int End => Start + Length;
        public string NewText { get; }

        public string ApplyTo(string text) => text.Substring(0, Start) + NewText + text.Substring(End);

        public override string ToString() => $"[{Start}+{Length}] -> {NewText.Length} chars";

        /// <summary>Shrinks a whole-span replacement to the part that actually differs.</summary>
        public static TextEdit? Minimal(string original, int start, int length, string replacement)
        {
            int prefix = 0;
            int max = Math.Min(length, replacement.Length);
            while (prefix < max && original[start + prefix] == replacement[prefix]) prefix++;
            int suffix = 0;
            while (suffix < max - prefix && original[start + length - 1 - suffix] == replacement[replacement.Length - 1 - suffix]) suffix++;
            if (prefix == length && prefix == replacement.Length) return null;
            return new TextEdit(start + prefix, length - prefix - suffix, replacement.Substring(prefix, replacement.Length - prefix - suffix));
        }
    }

    public sealed class SqlDiagnostic
    {
        public SqlDiagnostic(int offset, int line, int column, string message)
        {
            Offset = offset;
            Line = line;
            Column = column;
            Message = message;
        }

        /// <summary>Offset in the document text.</summary>
        public int Offset { get; }
        /// <summary>1-based line.</summary>
        public int Line { get; }
        /// <summary>1-based column.</summary>
        public int Column { get; }
        public string Message { get; }

        public override string ToString() => $"Line {Line}, column {Column}: {Message}";
    }

    public sealed class FormatResult
    {
        private readonly Func<int, int> _map;

        internal FormatResult(bool success, TextEdit? edit, IReadOnlyList<SqlDiagnostic> diagnostics, string message, Func<int, int> map = null)
        {
            Success = success;
            Edit = edit;
            Diagnostics = diagnostics ?? Array.Empty<SqlDiagnostic>();
            Message = message;
            _map = map;
        }

        /// <summary>False when nothing could be formatted (syntax error, nothing at the position).</summary>
        public bool Success { get; }

        /// <summary>The replacement to apply, or null when the text is already formatted.</summary>
        public TextEdit? Edit { get; }

        public bool Changed => Edit.HasValue;

        /// <summary>Syntax errors in the parts that were left untouched.</summary>
        public IReadOnlyList<SqlDiagnostic> Diagnostics { get; }

        /// <summary>Short, human-readable status for a status bar ("Formatted 3 statements", "Syntax error ...").</summary>
        public string Message { get; }

        public string ApplyTo(string text) => Edit.HasValue ? Edit.Value.ApplyTo(text) : text;

        /// <summary>
        /// Maps an offset in the original text to the equivalent offset after the edit, keeping a caret
        /// on the same token. Offsets outside the edit shift with it.
        /// </summary>
        public int MapOffset(int originalOffset)
        {
            if (!Edit.HasValue) return originalOffset;
            var e = Edit.Value;
            if (originalOffset < e.Start) return originalOffset;
            if (originalOffset >= e.End) return originalOffset + e.NewText.Length - e.Length;
            if (_map != null) return _map(originalOffset);
            return e.Start + Math.Min(originalOffset - e.Start, e.NewText.Length);
        }

        internal static FormatResult Unchanged(string message, IReadOnlyList<SqlDiagnostic> diagnostics = null) =>
            new FormatResult(true, null, diagnostics, message);

        internal static FormatResult Failed(string message, IReadOnlyList<SqlDiagnostic> diagnostics = null) =>
            new FormatResult(false, null, diagnostics, message);

        internal static string Describe(IReadOnlyList<SqlDiagnostic> diagnostics)
        {
            if (diagnostics == null || diagnostics.Count == 0) return null;
            var first = diagnostics[0];
            var more = diagnostics.Count > 1 ? $" (+{diagnostics.Count - 1} more)" : "";
            var prefix = first.Message.StartsWith("Formatter self-check") ? "" : "Syntax error ";
            return $"{prefix}at line {first.Line}, column {first.Column}: {first.Message}{more}";
        }
    }

    public readonly struct TextSpan
    {
        public TextSpan(int start, int length) { Start = start; Length = length; }
        public int Start { get; }
        public int Length { get; }
        public int End => Start + Length;
        public bool Contains(int offset) => offset >= Start && offset < End;
        public bool IntersectsWith(int start, int end) => start < End && end > Start || (start == end && start >= Start && start <= End);
        public override string ToString() => $"[{Start}..{End})";
    }
}
