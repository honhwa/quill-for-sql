using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Quill.Core.Parsing
{
    internal enum SegmentKind { Batch, Separator }

    /// <summary>A piece of a document: a T-SQL batch, or a separator line (GO, or a SQLCMD command such as :setvar).</summary>
    internal sealed class Segment
    {
        public Segment(SegmentKind kind, int start, int length)
        {
            Kind = kind;
            Start = start;
            Length = length;
        }

        public SegmentKind Kind { get; }
        public int Start { get; }
        public int Length { get; }
        public int End => Start + Length;
        public override string ToString() => $"{Kind} [{Start}..{End})";
    }

    /// <summary>A batch parsed on its own, so one bad batch does not stop the others from formatting.</summary>
    internal sealed class ParsedBatch
    {
        public Segment Segment { get; set; }
        public string Text { get; set; }
        public TSqlScript Script { get; set; }
        public IList<TSqlParserToken> Tokens { get; set; }
        public List<SqlDiagnostic> Errors { get; } = new List<SqlDiagnostic>();
        public bool Ok => Script != null && Errors.Count == 0;

        /// <summary>Top-level statements of the batch (a batch text has no GO, so one TSqlBatch at most).</summary>
        public IList<TSqlStatement> Statements
        {
            get
            {
                if (Script == null || Script.Batches.Count == 0) return Array.Empty<TSqlStatement>();
                if (Script.Batches.Count == 1) return Script.Batches[0].Statements;
                var all = new List<TSqlStatement>();
                foreach (var b in Script.Batches) all.AddRange(b.Statements);
                return all;
            }
        }
    }

    internal static class SqlScript
    {
        public static TSqlParser CreateParser(int version)
        {
            switch (version)
            {
                case 80: return new TSql80Parser(true);
                case 90: return new TSql90Parser(true);
                case 100: return new TSql100Parser(true);
                case 110: return new TSql110Parser(true);
                case 120: return new TSql120Parser(true);
                case 130: return new TSql130Parser(true);
                case 140: return new TSql140Parser(true);
                case 150: return new TSql150Parser(true);
                case 160: return new TSql160Parser(true);
                case 180: return new TSql180Parser(true);
                default: return new TSql170Parser(true);
            }
        }

        public static IList<TSqlParserToken> Lex(string text, int version)
        {
            var parser = CreateParser(version);
            using (var reader = new StringReader(text))
                return parser.GetTokenStream(reader, out _);
        }

        /// <summary>
        /// Splits a document into batches and separator lines. GO and SQLCMD lines are found with the
        /// lexer, so a "GO" inside a string or comment is not a separator.
        /// </summary>
        public static List<Segment> Split(string text, int version)
        {
            var segments = new List<Segment>();
            var tokens = Lex(text, version);
            int batchStart = 0;
            bool atLineStart = true;

            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.TokenType == TSqlTokenType.EndOfFile) break;
                if (t.TokenType == TSqlTokenType.WhiteSpace)
                {
                    if (t.Text.IndexOf('\n') >= 0) atLineStart = true;
                    continue;
                }

                if (atLineStart && IsSeparatorStart(tokens, i))
                {
                    int lineStart = LineStart(text, t.Offset);
                    int lineEnd = LineEnd(text, t.Offset);
                    if (lineStart > batchStart) segments.Add(new Segment(SegmentKind.Batch, batchStart, lineStart - batchStart));
                    else if (lineStart < batchStart) lineStart = batchStart;
                    segments.Add(new Segment(SegmentKind.Separator, lineStart, lineEnd - lineStart));
                    batchStart = lineEnd;
                    // Skip the tokens on the separator line.
                    while (i + 1 < tokens.Count && tokens[i + 1].Offset < lineEnd && tokens[i + 1].TokenType != TSqlTokenType.EndOfFile) i++;
                    atLineStart = false;
                    continue;
                }

                atLineStart = false;
                if ((t.TokenType == TSqlTokenType.SingleLineComment) || (t.TokenType == TSqlTokenType.MultilineComment && t.Text.IndexOf('\n') >= 0 && t.Text.EndsWith("\n")))
                    atLineStart = true;
            }

            if (batchStart < text.Length || segments.Count == 0)
                segments.Add(new Segment(SegmentKind.Batch, batchStart, text.Length - batchStart));
            return segments;
        }

        private static bool IsSeparatorStart(IList<TSqlParserToken> tokens, int i)
        {
            var t = tokens[i];
            if (t.TokenType == TSqlTokenType.Go) return true;
            // SQLCMD commands: ":setvar x 1", ":r file.sql", ":connect server", "!! cmd"
            if (t.TokenType == TSqlTokenType.Colon && i + 1 < tokens.Count)
            {
                var n = tokens[i + 1];
                return n.Offset == t.Offset + 1 && n.Text.Length > 0 && char.IsLetter(n.Text[0]);
            }
            if (t.TokenType == TSqlTokenType.Bang && i + 1 < tokens.Count)
                return tokens[i + 1].TokenType == TSqlTokenType.Bang && tokens[i + 1].Offset == t.Offset + 1;
            return false;
        }

        public static int LineStart(string text, int offset)
        {
            int i = Math.Min(offset, text.Length);
            while (i > 0 && text[i - 1] != '\n') i--;
            return i;
        }

        public static int LineEnd(string text, int offset)
        {
            int i = offset;
            while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
            return i;
        }

        /// <summary>Parses one batch. Token offsets stay relative to the batch text; errors are mapped to document positions.</summary>
        public static ParsedBatch Parse(string document, Segment segment, int version, LineIndex lines)
        {
            var text = document.Substring(segment.Start, segment.Length);
            var batch = new ParsedBatch { Segment = segment, Text = text };
            var parser = CreateParser(version);
            IList<ParseError> errors;
            using (var reader = new StringReader(text))
                batch.Script = parser.Parse(reader, out errors) as TSqlScript;
            batch.Tokens = batch.Script?.ScriptTokenStream ?? Lex(text, version);
            foreach (var e in errors)
            {
                int docOffset = segment.Start + Math.Max(0, Math.Min(e.Offset, text.Length));
                var (line, col) = lines.Position(docOffset);
                batch.Errors.Add(new SqlDiagnostic(docOffset, line, col, e.Message));
            }
            return batch;
        }
    }

    /// <summary>Offset to 1-based line/column lookup.</summary>
    internal sealed class LineIndex
    {
        private readonly List<int> _starts = new List<int> { 0 };

        public LineIndex(string text)
        {
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') _starts.Add(i + 1);
        }

        public (int line, int column) Position(int offset)
        {
            int lo = 0, hi = _starts.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (_starts[mid] <= offset) lo = mid; else hi = mid - 1;
            }
            return (lo + 1, offset - _starts[lo] + 1);
        }
    }

    /// <summary>Regions between marker comments such as "-- noformat" ... "-- endnoformat".</summary>
    internal static class TagRegions
    {
        public static List<(int startToken, int endToken)> Find(IList<TSqlParserToken> tokens, string startTag, string endTag)
        {
            var result = new List<(int, int)>();
            int open = -1;
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.TokenType != TSqlTokenType.SingleLineComment && t.TokenType != TSqlTokenType.MultilineComment) continue;
                var body = CommentBody(t.Text);
                if (open < 0 && string.Equals(body, startTag, StringComparison.OrdinalIgnoreCase)) open = i;
                else if (open >= 0 && string.Equals(body, endTag, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add((open, i));
                    open = -1;
                }
            }
            if (open >= 0) result.Add((open, tokens.Count - 1));
            return result;
        }

        public static string CommentBody(string comment)
        {
            var s = comment.Trim();
            if (s.StartsWith("--")) s = s.Substring(2);
            else if (s.StartsWith("/*")) s = s.Substring(2, Math.Max(0, s.Length - (s.EndsWith("*/") ? 4 : 2)));
            return s.Trim();
        }

        public static bool Inside(List<(int startToken, int endToken)> regions, int tokenIndex)
        {
            foreach (var r in regions)
                if (tokenIndex >= r.startToken && tokenIndex <= r.endToken) return true;
            return false;
        }
    }
}
