using System;
using System.Collections.Generic;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    /// <summary>Decides whether two adjacent tokens on the same line need a space between them.</summary>
    internal sealed class Spacing
    {
        private readonly IList<TSqlParserToken> _t;
        private readonly SpacingOptions _o;
        private readonly BatchAnalysis _a;
        private readonly Dictionary<int, int> _matchingParen = new Dictionary<int, int>();

        public Spacing(IList<TSqlParserToken> tokens, SpacingOptions options, BatchAnalysis analysis)
        {
            _t = tokens;
            _o = options;
            _a = analysis;
            var stack = new Stack<int>();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].TokenType == TSqlTokenType.LeftParenthesis) stack.Push(i);
                else if (tokens[i].TokenType == TSqlTokenType.RightParenthesis && stack.Count > 0)
                {
                    int open = stack.Pop();
                    _matchingParen[open] = i;
                    _matchingParen[i] = open;
                }
            }
        }

        public int MatchingParen(int index) => _matchingParen.TryGetValue(index, out var m) ? m : -1;

        private bool IsCallParen(int openParen) => openParen > 0 && _a.CalleeTokens.Contains(PrevSignificant(openParen));

        public bool NeedsSpace(int prev, int next)
        {
            if (prev < 0) return false;
            var p = _t[prev];
            var n = _t[next];
            var pt = p.TokenType;
            var nt = n.TokenType;

            if (pt == TSqlTokenType.SingleLineComment || pt == TSqlTokenType.MultilineComment) return true;
            if (nt == TSqlTokenType.SingleLineComment || nt == TSqlTokenType.MultilineComment) return true;

            if (nt == TSqlTokenType.Comma) return _o.SpaceBeforeComma;
            if (pt == TSqlTokenType.Comma) return _o.SpaceAfterComma;
            if (nt == TSqlTokenType.Semicolon) return false;

            if (pt == TSqlTokenType.LeftParenthesis)
            {
                if (nt == TSqlTokenType.RightParenthesis) return IsCallParen(prev) && _o.SpaceWithinEmptyArgumentBraces;
                return IsCallParen(prev) && _o.SpacesWithinArgumentBraces;
            }
            if (nt == TSqlTokenType.RightParenthesis)
            {
                int open = MatchingParen(next);
                return open >= 0 && IsCallParen(open) && _o.SpacesWithinArgumentBraces;
            }

            if (nt == TSqlTokenType.Dot) return _o.SpaceBeforeDot && pt != TSqlTokenType.Dot;
            if (pt == TSqlTokenType.Dot) return _o.SpaceAfterDot && nt != TSqlTokenType.Dot;
            if (nt == TSqlTokenType.DoubleColon || pt == TSqlTokenType.DoubleColon) return _o.SpaceAroundScopeOperator;

            if (nt == TSqlTokenType.LeftParenthesis)
            {
                if (_a.CalleeTokens.Contains(prev)) return _o.SpaceBeforeArgumentList;
                if (IsUnaryOperator(prev)) return false;
                return true;
            }

            // Multi-character operators are separate tokens (<>, <=, !=): keep them glued.
            if (IsOperatorChar(pt) && IsOperatorChar(nt) && p.Offset + p.Text.Length == n.Offset) return false;

            if (nt == TSqlTokenType.Colon) return false; // labels and ::
            if (IsUnaryOperator(prev)) return false;

            bool prevOp = IsBinaryOperator(prev);
            bool nextOp = IsBinaryOperator(next);
            if (prevOp || nextOp)
            {
                int op = prevOp ? prev : next;
                switch (_o.BinaryOperators)
                {
                    case OperatorSpacing.Ignore:
                        return p.Offset + p.Text.Length != n.Offset;
                    case OperatorSpacing.Trim:
                        return !IsArithmetic(_t[op].TokenType);
                    default:
                        return true;
                }
            }

            return true;
        }

        private static bool IsOperatorChar(TSqlTokenType t) =>
            t == TSqlTokenType.LessThan || t == TSqlTokenType.GreaterThan || t == TSqlTokenType.EqualsSign || t == TSqlTokenType.Bang;

        private static bool IsArithmetic(TSqlTokenType t) =>
            t == TSqlTokenType.Plus || t == TSqlTokenType.Minus || t == TSqlTokenType.Star || t == TSqlTokenType.Divide
            || t == TSqlTokenType.PercentSign || t == TSqlTokenType.Ampersand || t == TSqlTokenType.VerticalLine
            || t == TSqlTokenType.Circumflex || t == TSqlTokenType.Concat || t == TSqlTokenType.LeftShift || t == TSqlTokenType.RightShift;

        public static bool IsOperatorToken(TSqlTokenType t)
        {
            switch (t)
            {
                case TSqlTokenType.EqualsSign:
                case TSqlTokenType.LessThan:
                case TSqlTokenType.GreaterThan:
                case TSqlTokenType.Bang:
                case TSqlTokenType.Plus:
                case TSqlTokenType.Minus:
                case TSqlTokenType.Star:
                case TSqlTokenType.Divide:
                case TSqlTokenType.PercentSign:
                case TSqlTokenType.Ampersand:
                case TSqlTokenType.VerticalLine:
                case TSqlTokenType.Circumflex:
                case TSqlTokenType.Tilde:
                case TSqlTokenType.AddEquals:
                case TSqlTokenType.SubtractEquals:
                case TSqlTokenType.MultiplyEquals:
                case TSqlTokenType.DivideEquals:
                case TSqlTokenType.ModEquals:
                case TSqlTokenType.BitwiseAndEquals:
                case TSqlTokenType.BitwiseOrEquals:
                case TSqlTokenType.BitwiseXorEquals:
                case TSqlTokenType.Concat:
                case TSqlTokenType.ConcatEquals:
                case TSqlTokenType.LeftShift:
                case TSqlTokenType.RightShift:
                    return true;
                default:
                    return false;
            }
        }

        private bool IsBinaryOperator(int i)
        {
            var t = _t[i].TokenType;
            if (!IsOperatorToken(t) || t == TSqlTokenType.Tilde || t == TSqlTokenType.Bang) return false;
            if (IsUnaryOperator(i)) return false;
            if (t == TSqlTokenType.Star)
            {
                // select *, count(*), t.* are not multiplication.
                int p = PrevSignificant(i);
                int n = NextSignificant(i);
                return p >= 0 && IsOperand(p) && n >= 0 && (IsOperand(n) || _t[n].TokenType == TSqlTokenType.LeftParenthesis);
            }
            return true;
        }

        public bool IsUnaryOperator(int i)
        {
            var t = _t[i].TokenType;
            if (t == TSqlTokenType.Tilde) return true;
            if (t != TSqlTokenType.Minus && t != TSqlTokenType.Plus) return false;
            int p = PrevSignificant(i);
            if (p < 0) return true;
            return !IsOperand(p);
        }

        /// <summary>True if the token can end an operand (so a following - or + is binary).</summary>
        private bool IsOperand(int i)
        {
            var tok = _t[i];
            switch (tok.TokenType)
            {
                case TSqlTokenType.Identifier:
                case TSqlTokenType.QuotedIdentifier:
                case TSqlTokenType.Variable:
                case TSqlTokenType.Integer:
                case TSqlTokenType.Numeric:
                case TSqlTokenType.Real:
                case TSqlTokenType.Money:
                case TSqlTokenType.HexLiteral:
                case TSqlTokenType.AsciiStringLiteral:
                case TSqlTokenType.UnicodeStringLiteral:
                case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                case TSqlTokenType.RightParenthesis:
                case TSqlTokenType.PseudoColumn:
                case TSqlTokenType.Null:
                case TSqlTokenType.End:
                case TSqlTokenType.CurrentTimestamp:
                case TSqlTokenType.CurrentUser:
                case TSqlTokenType.CurrentDate:
                case TSqlTokenType.CurrentTime:
                case TSqlTokenType.SessionUser:
                case TSqlTokenType.SystemUser:
                case TSqlTokenType.User:
                    return true;
                default:
                    return false;
            }
        }

        public int PrevSignificant(int i)
        {
            for (int k = i - 1; k >= 0; k--)
                if (!IsTrivia(_t[k].TokenType)) return k;
            return -1;
        }

        public int NextSignificant(int i)
        {
            for (int k = i + 1; k < _t.Count; k++)
                if (!IsTrivia(_t[k].TokenType) && _t[k].TokenType != TSqlTokenType.EndOfFile) return k;
            return -1;
        }

        public static bool IsTrivia(TSqlTokenType t) =>
            t == TSqlTokenType.WhiteSpace || t == TSqlTokenType.SingleLineComment || t == TSqlTokenType.MultilineComment;
    }
}
