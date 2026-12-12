using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Formatting.Layout;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    // SELECT, query expressions, FROM and joins, subqueries, CTEs, UNION and CASE.
    internal sealed partial class Emitter
    {
        public static bool HasLayout(TSqlFragment f)
        {
            switch (f)
            {
                case SelectStatement _:
                case QuerySpecification _:
                case BinaryQueryExpression _:
                case QueryParenthesisExpression _:
                case ScalarSubquery _:
                case QueryDerivedTable _:
                case QualifiedJoin _:
                case UnqualifiedJoin _:
                case SearchedCaseExpression _:
                case SimpleCaseExpression _:
                case InsertStatement _:
                case UpdateStatement _:
                case DeleteStatement _:
                case MergeStatement _:
                case DeclareVariableStatement _:
                case DeclareTableVariableStatement _:
                case DeclareCursorStatement _:
                case ExecuteStatement _:
                case IfStatement _:
                case WhileStatement _:
                case BeginEndBlockStatement _:
                case TryCatchStatement _:
                case ProcedureStatementBody _:
                case FunctionStatementBody _:
                case TriggerStatementBody _:
                case ViewStatementBody _:
                case CreateTableStatement _:
                    return true;
                default:
                    return false;
            }
        }

        private void Layout(TSqlFragment f)
        {
            switch (f)
            {
                case SelectStatement s: SelectStatementLayout(s); break;
                case QueryExpression q: QueryExpr(q, P.Select, null); break;
                case ScalarSubquery sq: Subquery(sq, sq.QueryExpression, A.KindOf(sq)); break;
                case QueryDerivedTable dt: Subquery(dt, dt.QueryExpression, SubqueryKind.FromList); break;
                case JoinTableReference j: JoinChain(j); break;
                case SearchedCaseExpression c: CaseLayout(c, null, c.WhenClauses.Cast<WhenClause>().ToList(), c.ElseExpression); break;
                case SimpleCaseExpression c: CaseLayout(c, c.InputExpression, c.WhenClauses.Cast<WhenClause>().ToList(), c.ElseExpression); break;
                case InsertStatement s: InsertLayout(s); break;
                case UpdateStatement s: UpdateLayout(s); break;
                case DeleteStatement s: DeleteLayout(s); break;
                case MergeStatement s: MergeLayout(s); break;
                case DeclareVariableStatement s: DeclareLayout(s); break;
                case DeclareTableVariableStatement s: DeclareTableLayout(s); break;
                case DeclareCursorStatement s: DeclareCursorLayout(s); break;
                case ExecuteStatement s: ExecuteLayout(s); break;
                case IfStatement s: IfLayout(s); break;
                case WhileStatement s: WhileLayout(s); break;
                case BeginEndBlockStatement s: BlockLayout(s); break;
                case TryCatchStatement s: TryCatchLayout(s); break;
                case ProcedureStatementBody s: ProcedureLayout(s); break;
                case FunctionStatementBody s: FunctionLayout(s); break;
                case TriggerStatementBody s: TriggerLayout(s); break;
                case ViewStatementBody s: ViewLayout(s); break;
                case CreateTableStatement s: CreateTableLayout(s); break;
            }
        }

        private QueryOptions SubqueryQueryOptions => P.Subquery.UseSameAsSelect ? P.Select : P.Subquery.Query;

        // ------------------------------------------------------------------ SELECT

        private void SelectStatementLayout(SelectStatement s)
        {
            if (s.WithCtesAndXmlNamespaces != null)
            {
                Ctes(s.WithCtesAndXmlNamespaces);
                Soft();
            }
            using (Group(P.Select.SingleLine))
            {
                QueryExpr(s.QueryExpression, P.Select, s.Into);
                Compute(s.ComputeClauses, P.Select.Compute);
                OptionHints(s.OptimizerHints, P.Select.Option);
            }
        }

        /// <summary>COMPUTE sum(a), max(b) [BY a]: one clause each, the body with normal spacing.</summary>
        private void Compute(IList<ComputeClause> clauses, ClauseOptions o)
        {
            if (clauses == null) return;
            foreach (var c in clauses)
            {
                if (c.FirstTokenIndex < _cursor) continue;
                EmitWith(c, () => Clause(o, c.FirstTokenIndex, Next(c.FirstTokenIndex), () =>
                {
                    // sum(b): the function keyword is not a FunctionCall here, so keep its '(' attached.
                    foreach (var f in c.ComputeFunctions)
                    {
                        int open = Find(_cursor, f.LastTokenIndex + 1, TSqlTokenType.LeftParenthesis);
                        if (open < 0) continue;
                        EmitTo(open);
                        NoSpace();
                        EmitTo(f.LastTokenIndex + 1);
                    }
                    EmitTo(c.LastTokenIndex + 1);
                }));
            }
        }

        private void OptionHints(IList<OptimizerHint> hints, ClauseOptions o)
        {
            if (hints == null || hints.Count == 0) return;
            int kw = FindWord(_cursor, hints[0].FirstTokenIndex, "option");
            if (kw < 0) return;
            int open = Find(kw + 1, hints[0].FirstTokenIndex + 1, TSqlTokenType.LeftParenthesis);
            int close = open >= 0 ? S.MatchingParen(open) : hints[hints.Count - 1].LastTokenIndex;
            SimpleClause(o, kw, open, close);
        }

        private void QueryExpr(QueryExpression qe, QueryOptions o, SchemaObjectName into)
        {
            switch (qe)
            {
                case QuerySpecification q:
                    EmitWith(q, () => QuerySpec(q, o, into));
                    break;
                case BinaryQueryExpression b:
                    EmitWith(b, () =>
                    {
                        QueryExpr(b.FirstQueryExpression, o, into);
                        var u = P.Union;
                        EmitTo(b.FirstQueryExpression.LastTokenIndex + 1);
                        using (Ind(u.IndentKeyword))
                        {
                            if (u.BreakBefore) Soft();
                            EmitTo(b.SecondQueryExpression.FirstTokenIndex);
                        }
                        using (Ind(u.IndentQuery))
                        {
                            if (u.BreakAfter) Soft();
                            QueryExpr(b.SecondQueryExpression, o, null);
                        }
                        TailClauses(b, o);
                    });
                    break;
                case QueryParenthesisExpression p:
                    EmitWith(p, () =>
                    {
                        int close = S.MatchingParen(p.FirstTokenIndex);
                        EmitTo(p.QueryExpression.FirstTokenIndex);
                        using (Ind(I))
                        {
                            Soft();
                            QueryExpr(p.QueryExpression, o, into);
                        }
                        if (close > 0)
                        {
                            EmitTo(close);
                            Soft();
                            EmitTo(close + 1);
                        }
                        TailClauses(p, o);
                    });
                    break;
                default:
                    Emit(qe);
                    break;
            }
        }

        private void QuerySpec(QuerySpecification q, QueryOptions o, SchemaObjectName into)
        {
            if (q.SelectElements.Count > 0)
            {
                EmitTo(q.SelectElements[0].FirstTokenIndex); // select [distinct] [top (n)]
                using (Ind(o.SelectList.IndentList))
                {
                    if (o.SelectList.BreakBeforeFirstColumn) Soft();
                    EmitList(q.SelectElements, o.SelectList.Stack, SelectElementCells);
                }
            }
            if (into != null && into.FirstTokenIndex >= _cursor)
            {
                int kw = FindWord(_cursor, into.FirstTokenIndex, "into");
                if (kw >= 0) Clause(o.Into, kw, into.FirstTokenIndex, () => Emit(into));
            }
            if (q.FromClause != null) FromClause(q.FromClause, o.From);
            if (q.WhereClause != null) ConditionClause(o.Where, q.WhereClause, q.WhereClause.SearchCondition);
            if (q.GroupByClause != null) ListClause(o.GroupBy, q.GroupByClause, q.GroupByClause.GroupingSpecifications);
            if (q.HavingClause != null) ConditionClause(o.Having, q.HavingClause, q.HavingClause.SearchCondition);
            if (q.WindowClause != null)
            {
                EmitTo(q.WindowClause.FirstTokenIndex);
                Soft();
                Emit(q.WindowClause);
            }
            TailClauses(q, o);
        }

        private void TailClauses(QueryExpression q, QueryOptions o)
        {
            if (q.OrderByClause != null) ListClause(o.OrderBy, q.OrderByClause, q.OrderByClause.OrderByElements);
            if (q.OffsetClause != null)
            {
                EmitTo(q.OffsetClause.FirstTokenIndex);
                Soft();
                Emit(q.OffsetClause);
            }
            if (q.ForClause != null)
            {
                int kw = FindWord(_cursor, q.ForClause.LastTokenIndex + 1, "for");
                if (kw >= 0) SimpleClause(o.For, kw, Next(kw), q.ForClause.LastTokenIndex);
            }
        }

        private IEnumerable<int> SelectElementCells(SelectElement e)
        {
            if (e is SelectScalarExpression s && s.ColumnName != null && s.Expression != null
                && s.ColumnName.FirstTokenIndex > s.Expression.LastTokenIndex)
            {
                int asKw = FindWord(s.Expression.LastTokenIndex + 1, s.ColumnName.FirstTokenIndex, "as");
                yield return asKw >= 0 ? asKw : s.ColumnName.FirstTokenIndex;
            }
        }

        // ------------------------------------------------------------------ FROM and joins

        private void FromClause(FromClause f, FromOptions o)
        {
            if (f.TableReferences.Count == 0)
            {
                Emit(f);
                return;
            }
            var saved = _from;
            _from = o;
            EmitWith(f, () => Clause(o, f.FirstTokenIndex, f.TableReferences[0].FirstTokenIndex,
                () => EmitList(f.TableReferences, o.Stack)));
            _from = saved;
        }

        private void JoinChain(JoinTableReference top)
        {
            var chain = new List<JoinTableReference>();
            TableReference cur = top;
            while (cur is QualifiedJoin || cur is UnqualifiedJoin)
            {
                var j = (JoinTableReference)cur;
                chain.Add(j);
                cur = j.FirstTableReference;
            }
            chain.Reverse();
            foreach (var j in chain) _active.Add(j);
            try
            {
                var o = (_from ?? P.Select.From).Joins;
                Emit(cur);
                var cascade = new Stack<DocBuilder.Scope>();
                foreach (var j in chain)
                {
                    var second = j.SecondTableReference;
                    DocBuilder.Scope style = default;
                    if (o.JoinIndent == JoinIndentStyle.Indent) style = Ind(I);
                    else if (o.JoinIndent == JoinIndentStyle.OneLess) style = Ind(-I);
                    else if (o.JoinIndent == JoinIndentStyle.Cascade) cascade.Push(Ind(I));
                    using (style)
                    {
                        EmitTo(Next(j.FirstTableReference.LastTokenIndex));
                        if (o.BreakBeforeJoin) Soft();
                        EmitTo(second.FirstTokenIndex); // join keywords
                        using (Ind(o.IndentTableAfterJoin))
                        {
                            if (o.BreakAfterJoin) Soft();
                            Emit(second);
                        }
                        if (j is QualifiedJoin qj && qj.SearchCondition != null)
                        {
                            int on = FindWord(_cursor, qj.SearchCondition.FirstTokenIndex, "on");
                            if (on >= 0) EmitTo(on);
                            using (Ind(o.IndentOnKeyword))
                            {
                                if (o.BreakBeforeOn) Soft();
                                EmitTo(qj.SearchCondition.FirstTokenIndex);
                                using (Ind(o.IndentOnCondition))
                                {
                                    if (o.BreakAfterOn) Soft();
                                    EmitCondition(qj.SearchCondition, o.Wrap);
                                }
                            }
                        }
                        EmitTo(j.LastTokenIndex + 1);
                    }
                }
                while (cascade.Count > 0) cascade.Pop().Dispose();
            }
            finally
            {
                foreach (var j in chain) if (j != top) _active.Remove(j);
            }
        }

        // ------------------------------------------------------------------ subqueries

        private void Subquery(TSqlFragment node, QueryExpression query, SubqueryKind kind)
        {
            int open = Find(node.FirstTokenIndex, query.FirstTokenIndex, TSqlTokenType.LeftParenthesis);
            int close = open >= 0 ? S.MatchingParen(open) : -1;
            if (open < 0 || close < 0) return;
            var so = P.Subquery;
            EmitTo(open);
            using (Group(so.SingleLineFor(kind)))
            {
                if (so.BreakBeforeOpenBrace && BreaksBeforeSubqueryBrace(open)) Soft();
                EmitTo(open + 1);
                var saved = _from;
                _from = null;
                using (Ind(so.IndentSubquery))
                {
                    EmitTo(query.FirstTokenIndex);
                    if (so.BreakAfterOpenBrace) Soft();
                    QueryExpr(query, SubqueryQueryOptions, null);
                    EmitTo(close);
                }
                _from = saved;
                if (so.BreakBeforeCloseBrace) Soft();
                EmitTo(close + 1);
            }
        }

        /// <summary>The "line break before opening brace" rule applies after IN, EXISTS, ANY/SOME/ALL and operators, not at the start of a list item.</summary>
        private bool BreaksBeforeSubqueryBrace(int open)
        {
            int p = Prev(open);
            if (p < 0) return false;
            var t = T[p].TokenType;
            return t == TSqlTokenType.In || t == TSqlTokenType.Exists || t == TSqlTokenType.Any || t == TSqlTokenType.Some
                || t == TSqlTokenType.All || Spacing.IsOperatorToken(t);
        }

        // ------------------------------------------------------------------ CTEs

        private void Ctes(WithCtesAndXmlNamespaces w)
        {
            var ctes = w.CommonTableExpressions;
            if (ctes.Count == 0)
            {
                Emit(w);
                return;
            }
            var c = P.Select.Cte;
            EmitWith(w, () =>
            {
                EmitTo(ctes[0].FirstTokenIndex); // with [xmlnamespaces (...),]
                using (Ind(c.IndentCte))
                {
                    if (c.BreakAfterWith) Soft();
                    for (int k = 0; k < ctes.Count; k++)
                    {
                        if (k > 0) ListSeparator(ctes[k - 1], ctes[k]);
                        EmitWith(ctes[k], () => Cte(ctes[k], c));
                    }
                }
            });
        }

        private void Cte(CommonTableExpression e, CteOptions c)
        {
            EmitTo(e.ExpressionName.LastTokenIndex + 1);
            if (e.Columns.Count > 0)
            {
                int open = Find(_cursor, e.Columns[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis);
                if (open >= 0) BraceList(open, S.MatchingParen(open), e.Columns, c.ColumnList);
            }
            int asKw = FindWord(_cursor, e.QueryExpression.FirstTokenIndex, "as");
            if (asKw < 0) return;
            EmitTo(asKw);
            if (c.BreakBeforeAs) Soft();
            EmitTo(asKw + 1);
            int open2 = Find(asKw + 1, e.QueryExpression.FirstTokenIndex + 1, TSqlTokenType.LeftParenthesis);
            int close2 = open2 >= 0 ? S.MatchingParen(open2) : -1;
            if (open2 < 0 || close2 < 0) return;
            var so = P.Subquery;
            using (Ind(c.IndentSubqueryBraces))
            {
                EmitTo(open2);
                using (Group(so.SingleLineCte))
                {
                    if (c.BreakAfterAs) Soft();
                    EmitTo(open2 + 1);
                    using (Ind(so.IndentSubquery))
                    {
                        EmitTo(e.QueryExpression.FirstTokenIndex);
                        if (so.BreakAfterOpenBrace) Soft();
                        QueryExpr(e.QueryExpression, SubqueryQueryOptions, null);
                        EmitTo(close2);
                    }
                    if (so.BreakBeforeCloseBrace) Soft();
                    EmitTo(close2 + 1);
                }
            }
        }

        // ------------------------------------------------------------------ CASE

        private void CaseLayout(CaseExpression c, ScalarExpression input, IList<WhenClause> whens, ScalarExpression elseExpr)
        {
            var o = P.Case;
            int prev = Prev(c.FirstTokenIndex);
            bool rightOperand = prev >= 0 && o.BreakBeforeCaseInRightOperand && Spacing.IsOperatorToken(T[prev].TokenType)
                && !S.IsUnaryOperator(prev);
            using (rightOperand ? Ind(o.IndentCase) : default)
            {
                if (rightOperand) Soft();
                EmitTo(c.FirstTokenIndex + 1); // case
                if (input != null)
                {
                    using (Ind(o.IndentWhen))
                    {
                        if (o.BreakBeforeInput) Soft();
                        Emit(input);
                    }
                }
                using (Ind(o.IndentWhen))
                {
                    foreach (var w in whens)
                    {
                        EmitTo(w.FirstTokenIndex);
                        if (o.BreakBeforeWhen) Soft();
                        EmitWith(w, () =>
                        {
                            ScalarExpression then = w.ThenExpression;
                            TSqlFragment cond = w is SearchedWhenClause sw ? (TSqlFragment)sw.WhenExpression : ((SimpleWhenClause)w).WhenExpression;
                            EmitTo(cond.FirstTokenIndex); // when
                            using (Ind(I))
                            {
                                if (cond is BooleanExpression be) EmitCondition(be, o.Wrap);
                                else Emit(cond);
                            }
                            int thenKw = FindWord(cond.LastTokenIndex + 1, then.FirstTokenIndex, "then");
                            if (thenKw >= 0)
                            {
                                EmitTo(thenKw);
                                using (Ind(o.IndentThen))
                                {
                                    if (o.BreakBeforeThen) Soft();
                                    EmitTo(thenKw + 1);
                                }
                            }
                            using (Ind(o.IndentResult))
                            {
                                if (o.BreakAfterThen) Soft();
                                Emit(then);
                            }
                        });
                    }
                    if (elseExpr != null)
                    {
                        int elseKw = FindWord(_cursor, elseExpr.FirstTokenIndex, "else");
                        if (elseKw >= 0)
                        {
                            EmitTo(elseKw);
                            if (o.BreakBeforeWhen) Soft();
                            EmitTo(elseKw + 1);
                        }
                        using (Ind(o.IndentResult))
                        {
                            if (o.BreakAfterThen) Soft();
                            Emit(elseExpr);
                        }
                    }
                }
                EmitTo(c.LastTokenIndex);
                if (o.BreakBeforeEnd) Soft();
                EmitTo(c.LastTokenIndex + 1); // end
            }
        }
    }
}
