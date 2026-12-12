using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    // INSERT, UPDATE, DELETE, MERGE and their OUTPUT clauses.
    internal sealed partial class Emitter
    {
        private void CtesThenBreak(WithCtesAndXmlNamespaces w)
        {
            if (w == null) return;
            Ctes(w);
            Soft();
        }

        // ------------------------------------------------------------------ INSERT

        private void InsertLayout(InsertStatement s)
        {
            CtesThenBreak(s.WithCtesAndXmlNamespaces);
            var spec = s.InsertSpecification;
            var o = P.Insert;
            EmitWith(spec, () =>
            {
                if (spec.Target != null)
                {
                    int into = FindWord(_cursor, spec.Target.FirstTokenIndex, "into");
                    if (into >= 0)
                    {
                        EmitTo(into);
                        using (Ind(o.IndentIntoKeyword))
                        {
                            if (o.BreakBeforeInto) Soft();
                            EmitTo(into + 1);
                        }
                    }
                    EmitTo(spec.Target.FirstTokenIndex);
                    using (Ind(o.IndentTable))
                    {
                        if (o.BreakBeforeTable) Soft();
                        Emit(spec.Target);
                    }
                }
                if (spec.Columns.Count > 0)
                {
                    int open = Find(_cursor, spec.Columns[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis);
                    if (open >= 0) BraceList(open, S.MatchingParen(open), spec.Columns, o.Columns);
                }
                Output(spec.OutputClause, spec.OutputIntoClause, o.Output);
                InsertSourceLayout(spec.InsertSource, o);
            });
            OptionHints(s.OptimizerHints, P.Select.Option);
        }

        private void InsertSourceLayout(InsertSource source, InsertOptions o)
        {
            switch (source)
            {
                case null:
                    return;
                case ValuesInsertSource v when !v.IsDefaultValues && v.RowValues.Count > 0:
                    EmitWith(v, () => Values(v, o.Values));
                    return;
                case SelectInsertSource sel:
                    EmitWith(sel, () =>
                    {
                        using (Ind(o.Subquery.IndentSubquery))
                        {
                            if (o.Subquery.BreakBefore) Soft();
                            using (Group(o.Subquery.SingleLine)) QueryExpr(sel.Select, P.Select, null);
                        }
                    });
                    return;
                default:
                    EmitTo(source.FirstTokenIndex);
                    Soft();
                    Emit(source);
                    return;
            }
        }

        private void Values(ValuesInsertSource v, ValuesOptions o)
        {
            int kw = FindWord(_cursor, v.RowValues[0].FirstTokenIndex, "values");
            if (kw < 0) return;
            EmitTo(kw);
            using (Ind(o.IndentKeyword))
            {
                if (o.BreakBefore) Soft();
                EmitTo(kw + 1);
                using (Ind(o.IndentBraces))
                {
                    if (o.BreakAfter) Soft();
                    else ForceSpace();
                    var rows = v.RowValues;
                    for (int k = 0; k < rows.Count; k++)
                    {
                        if (k > 0)
                        {
                            if (o.StackRows) ListSeparator(rows[k - 1], rows[k]);
                            else
                            {
                                EmitTo(rows[k].FirstTokenIndex);
                                ForceSpace();
                            }
                        }
                        var row = rows[k];
                        EmitWith(row, () => Row(row, o));
                    }
                }
            }
        }

        private void Row(RowValue row, ValuesOptions o)
        {
            int open = Find(row.FirstTokenIndex, row.LastTokenIndex + 1, TSqlTokenType.LeftParenthesis);
            int close = open >= 0 ? S.MatchingParen(open) : -1;
            if (open < 0 || close < 0 || row.ColumnValues.Count == 0) return;
            EmitTo(open + 1);
            using (Ind(o.IndentList))
            {
                EmitTo(row.ColumnValues[0].FirstTokenIndex);
                if (o.BreakAfterOpenBrace) Soft();
                else if (o.SpacesWithinBraces) ForceSpace();
                EmitList(row.ColumnValues, o.Stack);
                EmitTo(close);
            }
            if (o.BreakBeforeCloseBrace) Soft();
            else if (o.SpacesWithinBraces) ForceSpace();
            EmitTo(close + 1);
        }

        // ------------------------------------------------------------------ OUTPUT

        private void Output(OutputClause output, OutputIntoClause outputInto, OutputOptions o)
        {
            // OUTPUT INTO comes first in the text when both are present.
            if (outputInto != null) EmitWith(outputInto, () => OutputBody(outputInto.FirstTokenIndex, outputInto.SelectColumns, outputInto.IntoTable, o));
            if (output != null) EmitWith(output, () => OutputBody(output.FirstTokenIndex, output.SelectColumns, null, o));
        }

        private void OutputBody(int keyword, IList<SelectElement> columns, TableReference into, OutputOptions o)
        {
            if (columns.Count == 0) return;
            Clause(o, keyword, columns[0].FirstTokenIndex, () => EmitList(columns, o.Stack, SelectElementCells));
            if (into != null)
            {
                int kw = FindWord(_cursor, into.FirstTokenIndex, "into");
                if (kw >= 0)
                {
                    EmitTo(kw);
                    using (Ind(o.IndentKeyword)) { if (o.BreakBefore) Soft(); }
                }
            }
        }

        // ------------------------------------------------------------------ UPDATE

        private void UpdateLayout(UpdateStatement s)
        {
            CtesThenBreak(s.WithCtesAndXmlNamespaces);
            var spec = s.UpdateSpecification;
            var o = P.Update;
            EmitWith(spec, () =>
            {
                if (spec.Target != null)
                {
                    EmitTo(spec.Target.FirstTokenIndex);
                    using (Ind(o.IndentTable))
                    {
                        if (o.BreakBeforeTable) Soft();
                        Emit(spec.Target);
                    }
                }
                if (spec.SetClauses.Count > 0)
                {
                    int set = FindWord(_cursor, spec.SetClauses[0].FirstTokenIndex, "set");
                    if (set >= 0) Clause(o.Set, set, spec.SetClauses[0].FirstTokenIndex, () => EmitList(spec.SetClauses, o.Set.Stack, SetClauseCells));
                }
                Output(spec.OutputClause, spec.OutputIntoClause, o.Output);
                if (spec.FromClause != null) FromClause(spec.FromClause, o.From.UseSameAsSelect ? P.Select.From : o.From.From);
                if (spec.WhereClause != null) ConditionClause(o.Where, spec.WhereClause, spec.WhereClause.SearchCondition);
            });
            OptionHints(s.OptimizerHints, o.Option);
        }

        private IEnumerable<int> SetClauseCells(SetClause c)
        {
            if (c is AssignmentSetClause a && a.NewValue != null)
            {
                int start = a.Column?.LastTokenIndex ?? a.Variable?.LastTokenIndex ?? -1;
                if (start >= 0)
                {
                    int op = Next(start);
                    if (op > 0 && op < a.NewValue.FirstTokenIndex) yield return op;
                }
            }
        }

        // ------------------------------------------------------------------ DELETE

        private void DeleteLayout(DeleteStatement s)
        {
            CtesThenBreak(s.WithCtesAndXmlNamespaces);
            var spec = s.DeleteSpecification;
            var o = P.Delete;
            EmitWith(spec, () =>
            {
                if (spec.Target != null)
                {
                    int from = FindWord(_cursor, spec.Target.FirstTokenIndex, "from");
                    if (from >= 0)
                    {
                        EmitTo(from);
                        using (Ind(o.IndentFromKeyword))
                        {
                            if (o.BreakBeforeFrom) Soft();
                            EmitTo(from + 1);
                        }
                    }
                    EmitTo(spec.Target.FirstTokenIndex);
                    using (Ind(o.IndentTable))
                    {
                        if (o.BreakBeforeTable) Soft();
                        Emit(spec.Target);
                    }
                }
                Output(spec.OutputClause, spec.OutputIntoClause, o.Output);
                if (spec.FromClause != null) FromClause(spec.FromClause, o.From.UseSameAsSelect ? P.Select.From : o.From.From);
                if (spec.WhereClause != null) ConditionClause(o.Where, spec.WhereClause, spec.WhereClause.SearchCondition);
            });
            OptionHints(s.OptimizerHints, o.Option);
        }

        // ------------------------------------------------------------------ MERGE

        private void MergeLayout(MergeStatement s)
        {
            CtesThenBreak(s.WithCtesAndXmlNamespaces);
            var spec = s.MergeSpecification;
            var o = P.Merge;
            EmitWith(spec, () =>
            {
                if (spec.TopRowFilter != null) MergeTop(spec.TopRowFilter, o.Top);
                if (spec.Target != null)
                {
                    int into = FindWord(_cursor, spec.Target.FirstTokenIndex, "into");
                    // The table (and its hints) indent relative to INTO.
                    using (Ind(into >= 0 ? o.IndentIntoKeyword : Indent.Off))
                    {
                        if (into >= 0)
                        {
                            EmitTo(into);
                            if (o.BreakBeforeInto) Soft();
                            EmitTo(into + 1);
                        }
                        EmitTo(spec.Target.FirstTokenIndex);
                        using (Ind(o.IndentTable))
                        {
                            if (o.BreakBeforeTable) Soft();
                            if (spec.Target is NamedTableReference n && n.TableHints.Count > 0 && n.SchemaObject != null)
                                EmitWith(n, () => TableHints(n, o.Hints));
                            else
                                Emit(spec.Target);
                        }
                    }
                }
                if (spec.TableReference != null)
                {
                    int usingKw = FindWord(_cursor, spec.TableReference.FirstTokenIndex, "using");
                    if (usingKw >= 0) Clause(o.Using, usingKw, spec.TableReference.FirstTokenIndex, () => Emit(spec.TableReference));
                }
                if (spec.SearchCondition != null)
                {
                    int on = FindWord(_cursor, spec.SearchCondition.FirstTokenIndex, "on");
                    if (on >= 0) Clause(o.On, on, spec.SearchCondition.FirstTokenIndex, () => EmitCondition(spec.SearchCondition, o.On.Wrap));
                }
                foreach (var a in spec.ActionClauses)
                    EmitWith(a, () => MergeAction(a, o));
                Output(spec.OutputClause, spec.OutputIntoClause, o.Output);
            });
            OptionHints(s.OptimizerHints, o.Option);
        }

        /// <summary>TOP ( expression ) [PERCENT] of a MERGE.</summary>
        private void MergeTop(TopRowFilter top, MergeTopOptions t)
        {
            int kw = top.FirstTokenIndex;
            if (kw < _cursor) return;
            EmitWith(top, () =>
            {
                using (Ind(t.IndentTop))
                {
                    if (t.BreakBeforeTop) Soft();
                    EmitTo(kw + 1);
                    int open = Find(kw + 1, top.LastTokenIndex + 1, TSqlTokenType.LeftParenthesis);
                    int close = open >= 0 ? S.MatchingParen(open) : -1;
                    if (open >= 0 && close > open && close <= top.LastTokenIndex)
                    {
                        EmitTo(open);
                        if (t.BreakBeforeOpenBrace) Soft();
                        else if (t.SpaceAfterTop) ForceSpace();
                        else NoSpace();
                        EmitTo(open + 1);
                        using (Ind(I))
                        {
                            if (t.BreakAfterOpenBrace) Soft();
                            else if (t.SpacesWithinBraces) ForceSpace();
                            else NoSpace();
                            EmitTo(close);
                        }
                        if (t.BreakBeforeCloseBrace) Soft();
                        else if (t.SpacesWithinBraces) ForceSpace();
                        else NoSpace();
                        EmitTo(close + 1);
                    }
                    int percent = top.Percent ? FindWord(_cursor, top.LastTokenIndex + 1, "percent") : -1;
                    if (percent >= 0)
                    {
                        EmitTo(percent);
                        using (Ind(t.IndentPercent))
                        {
                            if (t.BreakBeforePercent) Soft();
                            EmitTo(percent + 1);
                        }
                    }
                }
            });
        }

        /// <summary>A table name followed by WITH ( hint, ... ); the hints are emitted with normal spacing.</summary>
        private void TableHints(NamedTableReference n, TableHintOptions h)
        {
            var hints = n.TableHints;
            int with = FindWord(n.SchemaObject.LastTokenIndex + 1, hints[0].FirstTokenIndex, "with");
            int open = with >= 0 ? Find(with + 1, hints[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis) : -1;
            int close = open >= 0 ? S.MatchingParen(open) : -1;
            if (close < hints[hints.Count - 1].LastTokenIndex) return;
            EmitTo(with);
            using (Ind(h.IndentWith))
            {
                if (h.BreakBeforeWith) Soft();
                EmitTo(with + 1);
                using (Ind(h.IndentBraces))
                {
                    EmitTo(open);
                    if (h.BreakBeforeOpenBrace) Soft();
                    else if (h.SpaceBeforeHints) ForceSpace();
                    else NoSpace();
                    EmitTo(open + 1);
                    using (Ind(h.IndentHints))
                    {
                        EmitTo(hints[0].FirstTokenIndex);
                        if (h.BreakAfterOpenBrace) Soft();
                        else if (h.SpacesWithinBraces) ForceSpace();
                        else NoSpace();
                        EmitTo(close);
                    }
                    if (h.BreakBeforeCloseBrace) Soft();
                    else if (h.SpacesWithinBraces) ForceSpace();
                    else NoSpace();
                    EmitTo(close + 1);
                }
            }
        }

        private void MergeAction(MergeActionClause a, MergeOptions o)
        {
            var w = o.When;
            using (Ind(w.IndentKeyword))
            {
                if (w.BreakBefore) Soft();
                if (a.SearchCondition != null)
                {
                    EmitTo(a.SearchCondition.FirstTokenIndex);
                    using (Ind(w.IndentBody)) EmitCondition(a.SearchCondition, w.Wrap);
                }
            }
            if (a.Action == null) return;
            int then = FindWord(_cursor, a.Action.FirstTokenIndex, "then");
            if (then < 0) return;
            EmitTo(then);
            var t = o.Then;
            using (Ind(t.IndentKeyword))
            {
                if (t.BreakBefore) Soft();
                EmitTo(then + 1);
                using (Ind(t.IndentBody))
                {
                    if (t.BreakAfter) Soft();
                    EmitWith(a.Action, () => MergeActionBody(a.Action, o));
                }
            }
        }

        private void MergeActionBody(MergeAction action, MergeOptions o)
        {
            if (!o.UseUpdateAndInsertFormatting) return;
            switch (action)
            {
                case UpdateMergeAction u when u.SetClauses.Count > 0:
                    {
                        int set = FindWord(_cursor, u.SetClauses[0].FirstTokenIndex, "set");
                        if (set >= 0) Clause(P.Update.Set, set, u.SetClauses[0].FirstTokenIndex, () => EmitList(u.SetClauses, P.Update.Set.Stack, SetClauseCells));
                        break;
                    }
                case InsertMergeAction ins:
                    {
                        if (ins.Columns.Count > 0)
                        {
                            int open = Find(_cursor, ins.Columns[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis);
                            if (open >= 0) BraceList(open, S.MatchingParen(open), ins.Columns, P.Insert.Columns);
                        }
                        if (ins.Source != null && !ins.Source.IsDefaultValues && ins.Source.RowValues.Count > 0)
                            EmitWith(ins.Source, () => Values(ins.Source, P.Insert.Values));
                        break;
                    }
            }
        }
    }
}
