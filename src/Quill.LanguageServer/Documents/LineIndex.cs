using System;
using System.Collections.Generic;
using Quill.LanguageServer.Protocol;
using Range = Quill.LanguageServer.Protocol.Range;

namespace Quill.LanguageServer.Documents
{
    /// <summary>
    /// Converts between string offsets and LSP positions. LSP positions count UTF-16 code units, which
    /// is exactly what .NET string offsets are, so only the line starts need indexing. Line breaks are
    /// \n, \r\n and \r, as the LSP specification defines them.
    /// </summary>
    internal sealed class LineIndex
    {
        private readonly string _text;
        private readonly int[] _lineStarts;

        public LineIndex(string text)
        {
            _text = text ?? "";
            var starts = new List<int> { 0 };
            for (int i = 0; i < _text.Length; i++)
            {
                char c = _text[i];
                if (c == '\r')
                {
                    if (i + 1 < _text.Length && _text[i + 1] == '\n') i++;
                    starts.Add(i + 1);
                }
                else if (c == '\n')
                {
                    starts.Add(i + 1);
                }
            }
            _lineStarts = starts.ToArray();
        }

        public int LineCount => _lineStarts.Length;

        /// <summary>
        /// Offset of a position. A line past the end maps to the end of the text; a character past the
        /// end of its line maps to the end of that line (before the line break), as the spec requires.
        /// </summary>
        public int ToOffset(Position position)
        {
            if (position == null || position.Line < 0) return 0;
            if (position.Line >= _lineStarts.Length) return _text.Length;
            int start = _lineStarts[position.Line];
            int end = LineContentEnd(position.Line);
            return start + Math.Max(0, Math.Min(position.Character, end - start));
        }

        public Position ToPosition(int offset)
        {
            offset = Math.Max(0, Math.Min(offset, _text.Length));
            int line = Array.BinarySearch(_lineStarts, offset);
            if (line < 0) line = ~line - 1;
            return new Position(line, offset - _lineStarts[line]);
        }

        public Range ToRange(int start, int end) => new Range(ToPosition(start), ToPosition(end));

        /// <summary>
        /// The LSP edit that replaces [start, end) with <paramref name="newText"/>. An offset between the
        /// \r and \n of a CRLF has no LSP position (clients clamp it to the end of the line), so such a
        /// boundary is moved outward and the split-off half of the line break added to the new text.
        /// </summary>
        public LspTextEdit ToEdit(int start, int end, string newText)
        {
            newText ??= "";
            if (SplitsLineBreak(start))
            {
                start--;
                newText = "\r" + newText;
            }
            if (SplitsLineBreak(end))
            {
                end++;
                newText += "\n";
            }
            return new LspTextEdit { Range = ToRange(start, end), NewText = newText };
        }

        private bool SplitsLineBreak(int offset) =>
            offset > 0 && offset < _text.Length && _text[offset - 1] == '\r' && _text[offset] == '\n';

        private int LineContentEnd(int line)
        {
            int start = _lineStarts[line];
            if (line + 1 >= _lineStarts.Length) return _text.Length;
            int end = _lineStarts[line + 1];
            if (end > start && _text[end - 1] == '\n') end--;
            if (end > start && _text[end - 1] == '\r') end--;
            return end;
        }
    }
}
