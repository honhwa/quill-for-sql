using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    // Statement lists, blocks, control flow, DECLARE, EXEC and CREATE PROCEDURE / FUNCTION / TRIGGER / VIEW / TABLE.
    internal sealed partial class Emitter
    {
        // ------------------------------------------------------------------ statement lists

        /// <summary>
        /// A semicolon written right before a statement, on its line and not ending the previous statement
        /// (";with x as (...)", the guard for WITH, THROW and MERGE).
        /// </summary>
        private bool LeadingSemicolon(TSqlStatement prev, TSqlStatement s)
        {
            if (_last < 0 || T[_last].TokenType != TSqlTokenType.Semicolon) return false;
            if (prev != null && _last <= prev.LastTokenIndex) return false;
            for (int k = _last + 1; k < s.FirstTokenIndex; k++)
                if (T[k].TokenType != TSqlTokenType.WhiteSpace || T[k].Text.IndexOf('\n') >= 0) return false;
            return true;
        }

        private void EmitStatementList(IList<TSqlStatement> statements)
        {
            if (statements == null || statements.Count == 0) return;
            var tran = new Stack<DocBuilder.Scope>();
            TSqlStatement prev = null;
            foreach (var s in statements)
            {
                if (s.FirstTokenIndex < 0 || s.LastTokenIndex < _cursor) continue;
                if (tran.Count > 0 && EndsTransaction(s)) tran.Pop().Dispose();

                // "Line break after label" off: the statement stays on the label's line.
                bool afterLabel = prev is LabelStatement && !P.Labels.BreakAfterLabel;
                if (prev != null && ((BlankAround(prev) && !afterLabel) || BlankAround(s))) Blank();
                _allowBlank = true;
                EmitTo(s.FirstTokenIndex);
                _allowBlank = false;
                if (_last >= 0)
                {
                    if (afterLabel) ForceSpace(); // a comment in between still forces its line break
                    else if (LeadingSemicolon(prev, s)) NoSpace(); // ";WITH", ";THROW": the guard stays on the statement
                    else
                    {
                        Hard();
                        if (P.Misc.MaxBlankLinesBetweenStatements > 0 && NewlinesBefore(s.FirstTokenIndex) >= 2) Blank();
                    }
                }
                if (s is LabelStatement)
                {
                    using (LabelScope()) Emit(s);
                }
                else
                {
                    Emit(s);
                }
                if (P.Code.IndentTransactionBody && s is BeginTransactionStatement) tran.Push(Ind(I));
                prev = s;
            }
            while (tran.Count > 0) tran.Pop().Dispose();
        }

        /// <summary>The indentation of a GOTO label line, per the Labels options.</summary>
        private DocBuilder.Scope LabelScope()
        {
            switch (P.Labels.IndentStyle)
            {
                case Settings.LabelIndent.OneLevelLess: return Ind(-I);
                case Settings.LabelIndent.LeftmostColumn: return B.Column(0);
                default: return default;
            }
        }

        private static bool EndsTransaction(TSqlStatement s) =>
            s is CommitTransactionStatement || s is RollbackTransactionStatement;

        private bool BlankAround(TSqlStatement s)
        {
            switch (s)
            {
                case IfStatement _: return P.Code.If.BlankLinesAround;
                case WhileStatement _: return P.Code.While.BlankLinesAround;
                case BeginEndBlockStatement _:
                case TryCatchStatement _: return P.Code.Blocks.BlankLinesAround;
                case CreateTableStatement _: return P.CreateTable.BlankLinesAround;
                case LabelStatement _: return P.Labels.BlankLinesAround;
                default: return false;
            }
        }

        private int LastOfType(TSqlFragment f, TSqlTokenType type)
        {
            for (int k = f.LastTokenIndex; k >= f.FirstTokenIndex; k--)
                if (T[k].TokenType == type) return k;
            return -1;
        }

        // ------------------------------------------------------------------ blocks

        private void BlockLayout(BeginEndBlockStatement b)
        {
            int end = LastOfType(b, TSqlTokenType.End);
            if (end < 0) return;
            EmitTo(b.FirstTokenIndex + 1); // begin
            using (Ind(P.Code.Blocks.IndentCode))
            {
                Hard();
                EmitStatementList(b.StatementList?.Statements);
                EmitTo(end);
            }
            Hard();
            EmitTo(b.LastTokenIndex + 1);
        }

        private void TryCatchLayout(TryCatchStatement s)
        {
            var o = P.Code.Blocks;
            var tryStmts = s.TryStatements?.Statements;
            var catchStmts = s.CatchStatements?.Statements;
            int tryKw = Next(s.FirstTokenIndex);
            int from = tryStmts != null && tryStmts.Count > 0 ? tryStmts[tryStmts.Count - 1].LastTokenIndex + 1 : tryKw + 1;
            int endTry = EndFollowedBy(from, s.LastTokenIndex, "try");
            int beginCatch = endTry >= 0 ? FindWord(endTry + 1, s.LastTokenIndex + 1, "begin") : -1;
            int endCatch = LastOfType(s, TSqlTokenType.End);
            if (tryKw < 0 || endTry < 0 || beginCatch < 0 || endCatch < beginCatch) return;

            EmitTo(tryKw + 1);
            using (Ind(o.IndentCode))
            {
                Hard();
                EmitStatementList(tryStmts);
                EmitTo(endTry);
            }
            Hard();
            EmitTo(beginCatch);
            if (o.BreakBeforeBeginCatch) Hard();
            EmitTo(Next(beginCatch) + 1);
            using (Ind(o.IndentCode))
            {
                Hard();
                EmitStatementList(catchStmts);
                EmitTo(endCatch);
            }
            Hard();
            EmitTo(s.LastTokenIndex + 1);
        }

        private int EndFollowedBy(int from, int to, string word)
        {
            for (int k = from; k <= to && k < T.Count; k++)
            {
                if (T[k].TokenType != TSqlTokenType.End) continue;
                int n = Next(k);
                if (n >= 0 && string.Equals(T[n].Text, word, System.StringComparison.OrdinalIgnoreCase)) return k;
            }
            return -1;
        }

        // ------------------------------------------------------------------ IF / WHILE

        private void IfLayout(IfStatement s)
        {
            var o = P.Code.If;
            EmitTo(s.Predicate.FirstTokenIndex); // if
            using (Ind(I)) EmitCondition(s.Predicate, o.Wrap);
            Body(s.ThenStatement, o.BreakAfterCondition, o.IndentBeginEnd, o.IndentCode);
            if (s.ElseStatement == null) return;
            int elseKw = FindWord(s.ThenStatement.LastTokenIndex + 1, s.ElseStatement.FirstTokenIndex, "else");
            if (elseKw < 0) return;
            EmitTo(elseKw);
            if (o.BreakBeforeElse) Hard();
            EmitTo(elseKw + 1);
            if (o.KeepElseIfTogether && s.ElseStatement is IfStatement)
            {
                Emit(s.ElseStatement);
                return;
            }
            Body(s.ElseStatement, o.BreakAfterElse, o.IndentBeginEnd, o.IndentCode);
        }

        private void WhileLayout(WhileStatement s)
        {
            var o = P.Code.While;
            EmitTo(s.Predicate.FirstTokenIndex);
            using (Ind(I)) EmitCondition(s.Predicate, o.Wrap);
            Body(s.Statement, o.BreakAfterCondition, o.IndentBeginEnd, o.IndentCode);
        }

        private void Body(TSqlStatement body, bool breakBefore, Indent indentBlock, Indent indentCode)
        {
            if (body == null) return;
            bool block = body is BeginEndBlockStatement || body is TryCatchStatement;
            using (Ind(block ? indentBlock : indentCode))
            {
                if (breakBefore) Hard();
                Emit(body);
            }
        }

        // ------------------------------------------------------------------ DECLARE

        private void DeclareLayout(DeclareVariableStatement s)
        {
            var o = P.Declare;
            var d = s.Declarations;
            if (d.Count == 0) return;
            EmitTo(d[0].FirstTokenIndex);
            if (o.KeepFirstOnDeclareLine)
            {
                // declare @a int = 1
                //         ,@b int = 2      (the list lines up under the first variable)
                using (B.Indent(T[s.FirstTokenIndex].Text.Length + 1, align: true))
                    EmitList(d, o.Stack, DeclareCells);
                return;
            }
            using (Ind(o.IndentDeclarations))
            {
                if (o.BreakAfterDeclare) Soft();
                EmitList(d, o.Stack, DeclareCells);
            }
        }

        private IEnumerable<int> DeclareCells(DeclareVariableElement e)
        {
            if (e.DataType != null) yield return e.DataType.FirstTokenIndex;
            if (e.Value != null)
            {
                int eq = Prev(e.Value.FirstTokenIndex);
                if (eq >= 0 && T[eq].TokenType == TSqlTokenType.EqualsSign) yield return eq;
            }
        }

        private void DeclareTableLayout(DeclareTableVariableStatement s)
        {
            var o = P.Declare;
            var body = s.Body;
            if (body?.VariableName == null) return;
            EmitTo(body.VariableName.FirstTokenIndex);
            using (o.KeepFirstOnDeclareLine ? default : Ind(o.IndentDeclarations))
            {
                if (o.BreakAfterDeclare && !o.KeepFirstOnDeclareLine) Soft();
                Emit(body.VariableName);
                TableVariableBody(body, o.BreakBeforeTableKeyword);
            }
        }

        private void TableVariableBody(DeclareTableVariableBody body, bool breakBeforeTable)
        {
            int limit = body.Definition != null ? body.Definition.FirstTokenIndex + 1 : body.LastTokenIndex + 1;
            int tableKw = Find(_cursor, limit, TSqlTokenType.Table);
            if (tableKw >= 0)
            {
                EmitTo(tableKw);
                if (breakBeforeTable) Soft();
                EmitTo(tableKw + 1);
            }
            if (body.Definition != null) TableDefinitionLayout(body.Definition, P.CreateTable.Columns);
        }

        private void TableDefinitionLayout(TableDefinition def, BraceListOptions o)
        {
            var items = new List<TSqlFragment>();
            items.AddRange(def.ColumnDefinitions);
            items.AddRange(def.TableConstraints);
            items.AddRange(def.Indexes);
            if (def.SystemTimePeriod != null) items.Add(def.SystemTimePeriod);
            items = items.Where(i => i.FirstTokenIndex >= 0).OrderBy(i => i.FirstTokenIndex).ToList();
            if (items.Count == 0) return;
            int open = Find(_cursor, items[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis);
            if (open < 0) return;
            BraceList(open, S.MatchingParen(open), items, o, ColumnCells);
        }

        private IEnumerable<int> ColumnCells(TSqlFragment f)
        {
            if (f is ColumnDefinition c && c.DataType != null)
            {
                yield return c.DataType.FirstTokenIndex;
                int rest = Next(c.DataType.LastTokenIndex);
                if (rest > 0 && rest <= c.LastTokenIndex) yield return rest;
            }
        }

        private void DeclareCursorLayout(DeclareCursorStatement s)
        {
            var o = P.Declare.Cursor;
            var def = s.CursorDefinition;
            if (def?.Select == null || s.Name == null) return;
            using (Group(o.SingleLine))
            {
                EmitTo(s.Name.LastTokenIndex + 1);
                int cursorKw = FindWord(_cursor, def.Select.FirstTokenIndex, "cursor");
                if (cursorKw >= 0)
                {
                    EmitTo(cursorKw);
                    if (o.BreakBeforeCursor) Soft();
                }
                int forKw = FindWord(Math.Max(_cursor, cursorKw), def.Select.FirstTokenIndex, "for");
                if (forKw >= 0)
                {
                    EmitTo(forKw);
                    if (o.BreakBeforeFor) Soft();
                    EmitTo(forKw + 1);
                }
                using (Ind(o.IndentSelect))
                {
                    if (o.BreakBeforeSelect) Soft();
                    Emit(def.Select);
                }
            }
        }

        // ------------------------------------------------------------------ EXEC

        private void ExecuteLayout(ExecuteStatement s)
        {
            var o = P.Execute;
            if (!(s.ExecuteSpecification?.ExecutableEntity is ExecutableProcedureReference proc)) return;
            var ps = proc.Parameters;
            if (ps.Count == 0) return;
            EmitTo(ps[0].FirstTokenIndex);
            using (Ind(o.IndentParameters))
            {
                if (o.BreakBeforeParameters) Soft();
                EmitList(ps, o.Stack, ExecParamCells);
            }
        }

        private IEnumerable<int> ExecParamCells(ExecuteParameter p)
        {
            if (p.Variable != null && p.ParameterValue != null)
            {
                int eq = Prev(p.ParameterValue.FirstTokenIndex);
                if (eq >= 0 && T[eq].TokenType == TSqlTokenType.EqualsSign) yield return eq;
            }
        }

        // ------------------------------------------------------------------ routines

        private void ProcedureLayout(ProcedureStatementBody s)
        {
            var r = P.Routine;
            EmitTo((s.ProcedureReference?.LastTokenIndex ?? s.FirstTokenIndex) + 1);
            var ps = s.Parameters;
            if (ps.Count > 0)
            {
                int open = Find(_cursor, ps[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis);
                if (open >= 0) BraceList(open, S.MatchingParen(open), ps, r.Parameters, ParamCells);
                else
                {
                    EmitTo(ps[0].FirstTokenIndex);
                    using (Ind(r.Parameters.IndentList))
                    {
                        if (r.Parameters.BreakBeforeOpenBrace || r.Parameters.BreakAfterOpenBrace) Soft();
                        EmitList(ps, r.Parameters.Stack, ParamCells);
                    }
                }
            }
            RoutineOptions(s.Options, r.With);
            RoutineBody(s.StatementList, r.Body);
        }

        private IEnumerable<int> ParamCells(ProcedureParameter p)
        {
            if (p.DataType == null) yield break;
            yield return p.DataType.FirstTokenIndex;
            int rest = Next(p.DataType.LastTokenIndex);
            if (rest > 0 && rest <= p.LastTokenIndex) yield return rest;
        }

        private void RoutineOptions<TOption>(IList<TOption> options, ListClauseOptions o) where TOption : TSqlFragment
        {
            if (options == null || options.Count == 0) return;
            int with = FindWord(_cursor, options[0].FirstTokenIndex, "with");
            if (with < 0) return;
            EmitTo(with);
            using (Ind(o.IndentKeyword))
            {
                if (o.BreakBefore) Soft();
                EmitTo(options[0].FirstTokenIndex);
                using (Ind(o.IndentBody))
                {
                    if (o.BreakAfter) Soft();
                    EmitList(options, o.Stack);
                }
            }
        }

        private void RoutineBody(StatementList list, RoutineBodyOptions o)
        {
            var stmts = list?.Statements;
            if (stmts == null || stmts.Count == 0) return;
            int first = stmts[0].FirstTokenIndex;
            int asKw = -1;
            for (int k = first - 1; k >= _cursor; k--)
            {
                if (T[k].TokenType == TSqlTokenType.As) { asKw = k; break; }
                if (!Spacing.IsTrivia(T[k].TokenType)) break;
            }
            if (asKw >= 0)
            {
                EmitTo(asKw);
                using (Ind(o.IndentAs))
                {
                    if (o.BreakBeforeAs) Hard();
                    EmitTo(asKw + 1);
                }
            }
            bool single = stmts.Count == 1 && stmts[0] is BeginEndBlockStatement;
            using (Ind(single ? o.IndentBeginEnd : o.IndentCode))
            {
                if (asKw < 0 || o.BreakAfterAs) Hard();
                EmitStatementList(stmts);
            }
        }

        private void FunctionLayout(FunctionStatementBody s)
        {
            var r = P.Routine;
            EmitTo((s.Name?.LastTokenIndex ?? s.FirstTokenIndex) + 1);
            int limit = s.ReturnType != null ? s.ReturnType.FirstTokenIndex : s.LastTokenIndex + 1;
            int open = Find(_cursor, limit, TSqlTokenType.LeftParenthesis);
            if (open >= 0)
            {
                int close = S.MatchingParen(open);
                if (s.Parameters.Count > 0) BraceList(open, close, s.Parameters, r.Parameters, ParamCells);
                else
                {
                    EmitTo(open);
                    NoSpace();
                    EmitTo(close + 1);
                }
            }
            if (s.ReturnType == null)
            {
                RoutineBody(s.StatementList, r.Body);
                return;
            }
            int returns = FindWord(_cursor, s.ReturnType.FirstTokenIndex + 1, "returns");
            if (returns >= 0)
            {
                EmitTo(returns);
                if (r.BreakBeforeReturns) Hard();
                EmitTo(returns + 1);
            }
            switch (s.ReturnType)
            {
                case SelectFunctionReturnType sel:
                    InlineFunctionBody(s, sel, r);
                    return;
                case TableValuedFunctionReturnType tv when tv.DeclareTableVariableBody != null:
                    {
                        var body = tv.DeclareTableVariableBody;
                        if (body.VariableName != null) Emit(body.VariableName);
                        TableVariableBody(body, r.BreakBeforeReturnsTable);
                        break;
                    }
            }
            EmitTo(s.ReturnType.LastTokenIndex + 1);
            RoutineOptions(s.Options, r.With);
            RoutineBody(s.StatementList, r.Body);
        }

        private void InlineFunctionBody(FunctionStatementBody s, SelectFunctionReturnType sel, RoutineOptions r)
        {
            var select = sel.SelectStatement;
            if (select == null) return;
            RoutineOptions(s.Options, r.With);
            var o = r.Body;
            int asKw = FindWord(_cursor, select.FirstTokenIndex, "as");
            if (asKw >= 0)
            {
                EmitTo(asKw);
                using (Ind(o.IndentAs))
                {
                    if (o.BreakBeforeAs) Hard();
                    EmitTo(asKw + 1);
                }
            }
            int ret = FindWord(_cursor, select.FirstTokenIndex, "return");
            using (Ind(o.IndentCode))
            {
                if (ret >= 0)
                {
                    EmitTo(ret);
                    if (o.BreakAfterAs) Hard();
                    EmitTo(ret + 1);
                }
                int open = Find(_cursor, select.FirstTokenIndex, TSqlTokenType.LeftParenthesis);
                int close = open >= 0 ? S.MatchingParen(open) : -1;
                if (open >= 0 && close > select.LastTokenIndex)
                {
                    EmitTo(open + 1);
                    using (Ind(I))
                    {
                        Soft();
                        Emit(select);
                        EmitTo(close);
                    }
                    Soft();
                    EmitTo(close + 1);
                }
                else
                {
                    Emit(select);
                }
            }
        }

        private void TriggerLayout(TriggerStatementBody s)
        {
            var o = P.Trigger;
            EmitTo((s.Name?.LastTokenIndex ?? s.FirstTokenIndex) + 1);
            if (s.TriggerObject != null)
            {
                int on = FindWord(_cursor, s.TriggerObject.FirstTokenIndex + 1, "on");
                if (on >= 0)
                {
                    int bodyStart = s.TriggerObject.FirstTokenIndex > on ? s.TriggerObject.FirstTokenIndex : Next(on);
                    Clause(o.On, on, bodyStart, () => EmitTo(s.TriggerObject.LastTokenIndex + 1));
                }
            }
            RoutineOptions(s.Options, o.With);
            int type = -1;
            for (int k = _cursor; k <= s.LastTokenIndex && k < T.Count; k++)
            {
                var t = T[k];
                if (Spacing.IsTrivia(t.TokenType)) continue;
                if (t.TokenType == TSqlTokenType.For || t.TokenType == TSqlTokenType.As) { type = t.TokenType == TSqlTokenType.For ? k : -1; break; }
                if (string.Equals(t.Text, "after", System.StringComparison.OrdinalIgnoreCase) || string.Equals(t.Text, "instead", System.StringComparison.OrdinalIgnoreCase)) { type = k; break; }
            }
            if (type >= 0)
            {
                EmitTo(type);
                using (Ind(o.IndentType))
                {
                    if (o.BreakBeforeType) Soft();
                    var events = s.TriggerActions;
                    if (events.Count > 0 && events[0].FirstTokenIndex > type)
                    {
                        EmitTo(events[0].FirstTokenIndex); // for / after / instead of
                        using (Ind(o.IndentEvents))
                        {
                            if (o.BreakBeforeFirstEvent) Soft();
                            EmitList(events, o.StackEvents);
                        }
                    }
                }
            }
            RoutineBody(s.StatementList, o.Body);
        }

        private void ViewLayout(ViewStatementBody s)
        {
            var o = P.View;
            if (s.SchemaObjectName != null) EmitTo(s.SchemaObjectName.LastTokenIndex + 1);
            if (s.Columns.Count > 0)
            {
                int open = Find(_cursor, s.Columns[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis);
                if (open >= 0) BraceList(open, S.MatchingParen(open), s.Columns, o.Columns);
            }
            RoutineOptions(s.ViewOptions, P.Routine.With);
            if (s.SelectStatement == null) return;
            int asKw = FindWord(_cursor, s.SelectStatement.FirstTokenIndex, "as");
            if (asKw >= 0)
            {
                EmitTo(asKw);
                using (Ind(o.IndentAs))
                {
                    if (o.BreakBeforeAs) Hard();
                    EmitTo(asKw + 1);
                }
            }
            using (Ind(o.IndentQuery))
            {
                if (o.BreakAfterAs) Hard();
                using (Group(o.SingleLine)) Emit(s.SelectStatement);
            }
            if (s.WithCheckOption)
            {
                int w = FindWord(s.SelectStatement.LastTokenIndex + 1, s.LastTokenIndex + 1, "with");
                if (w >= 0)
                {
                    EmitTo(w);
                    Soft();
                }
            }
        }

        private void CreateTableLayout(CreateTableStatement s)
        {
            if (s.SchemaObjectName != null) EmitTo(s.SchemaObjectName.LastTokenIndex + 1);
            if (s.Definition != null) TableDefinitionLayout(s.Definition, P.CreateTable.Columns);
            StorageOptionsLayout(s);
        }

        /// <summary>ON filegroup, TEXTIMAGE_ON, FILESTREAM_ON and WITH (...) after the column list.</summary>
        private void StorageOptionsLayout(CreateTableStatement s)
        {
            var ranges = new List<(int start, int end)>();
            void Keyed(TSqlFragment value)
            {
                if (value == null || value.FirstTokenIndex < _cursor) return;
                int kw = Prev(value.FirstTokenIndex); // on / textimage_on / filestream_on
                if (kw >= _cursor) ranges.Add((kw, value.LastTokenIndex));
            }
            Keyed(s.OnFileGroupOrPartitionScheme);
            Keyed(s.TextImageOn);
            Keyed(s.FileStreamOn);
            if (s.Options.Count > 0 && s.Options[0].FirstTokenIndex >= _cursor)
            {
                int with = FindWord(_cursor, s.Options[0].FirstTokenIndex, "with");
                int open = with >= 0 ? Find(with + 1, s.Options[0].FirstTokenIndex, TSqlTokenType.LeftParenthesis) : -1;
                int close = open >= 0 ? S.MatchingParen(open) : -1;
                if (close > 0) ranges.Add((with, close));
            }
            if (ranges.Count == 0) return;
            ranges.Sort((a, b) => a.start.CompareTo(b.start));
            for (int k = 1; k < ranges.Count; k++)
                if (ranges[k].start <= ranges[k - 1].end) return; // unexpected shape: keep default spacing

            var o = P.CreateTable.Storage;
            EmitTo(ranges[0].start);
            using (Ind(o.IndentOptions))
            {
                if (o.BreakBefore) Soft();
                if (o.Stack == StackMode.Simple || o.Stack == StackMode.Table)
                {
                    for (int k = 0; k < ranges.Count; k++)
                    {
                        EmitTo(ranges[k].start);
                        if (k > 0) Soft();
                        EmitTo(ranges[k].end + 1);
                    }
                }
                else
                {
                    EmitFillRanges(ranges);
                }
            }
        }
    }
}
