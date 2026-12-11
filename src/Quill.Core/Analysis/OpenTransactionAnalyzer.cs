using System;
using System.Collections.Generic;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;

namespace Quill.Core.Analysis
{
    /// <summary>What a script does to @@TRANCOUNT when it runs from start to end.</summary>
    public sealed class OpenTransactionInfo
    {
        public static readonly OpenTransactionInfo None = new OpenTransactionInfo();

        /// <summary>Transactions the script opens and does not commit or roll back (0 when balanced).</summary>
        public int Count { get; set; }

        /// <summary>1-based line of the outermost BEGIN TRAN still open at the end, or 0.</summary>
        public int Line { get; set; }
    }

    /// <summary>
    /// Finds BEGIN TRAN without a matching COMMIT or ROLLBACK, for the open transaction reminder. The script is
    /// replayed statement by statement in text order, the way SQL Server counts @@TRANCOUNT:
    /// BEGIN [DISTRIBUTED] TRAN adds one, COMMIT takes one off, ROLLBACK (or ROLLBACK to the outer transaction's
    /// name) resets to zero, ROLLBACK to a savepoint and SAVE TRAN change nothing.
    ///
    /// Built to avoid false positives rather than to be exact:
    /// - control flow is ignored, so "if ... commit else rollback" and TRY/CATCH with a ROLLBACK in the CATCH both
    ///   count as closing the transaction;
    /// - comments and strings (dynamic SQL) are never read, because the parser only sees real statements;
    /// - bodies of CREATE/ALTER PROCEDURE, FUNCTION and TRIGGER are skipped (creating a routine does not run it);
    /// - a batch that does not parse is skipped (SQL Server would not run it either);
    /// - ROLLBACK TRAN @variable is treated as a full rollback.
    /// </summary>
    public static class OpenTransactionAnalyzer
    {
        public static OpenTransactionInfo Analyze(string sql, int sqlVersion)
        {
            // Only BEGIN TRAN / BEGIN TRANSACTION opens one: a script without "tran" anywhere is not parsed at all.
            if (string.IsNullOrEmpty(sql) || sql.IndexOf("tran", StringComparison.OrdinalIgnoreCase) < 0) return OpenTransactionInfo.None;

            var lines = new LineIndex(sql);
            var opened = new Stack<int>();       // lines of the BEGIN TRANs still open, outermost at the bottom
            var savepoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var seg in SqlScript.Split(sql, sqlVersion))
            {
                if (seg.Kind != SegmentKind.Batch) continue;
                var batch = SqlScript.Parse(sql, seg, sqlVersion, lines);
                if (!batch.Ok) continue;

                var visitor = new Visitor();
                batch.Script.Accept(visitor);
                visitor.Found.Sort((a, b) => a.Offset.CompareTo(b.Offset));

                foreach (var (offset, statement) in visitor.Found)
                {
                    switch (statement)
                    {
                        case BeginTransactionStatement _:
                            opened.Push(lines.Position(seg.Start + offset).line);
                            break;

                        case CommitTransactionStatement _:
                            if (opened.Count > 0) opened.Pop();
                            if (opened.Count == 0) savepoints.Clear();
                            break;

                        case RollbackTransactionStatement rollback:
                            string name = Name(rollback.Name);
                            // ROLLBACK to a savepoint keeps the transaction (and @@TRANCOUNT) as it is.
                            if (name != null && savepoints.Contains(name)) break;
                            opened.Clear();
                            savepoints.Clear();
                            break;

                        case SaveTransactionStatement save:
                            string savepoint = Name(save.Name);
                            if (savepoint != null && opened.Count > 0) savepoints.Add(savepoint);
                            break;
                    }
                }
            }

            if (opened.Count == 0) return OpenTransactionInfo.None;
            int outermost = 0;
            foreach (int line in opened) outermost = line; // a Stack enumerates from the top: the last one is the bottom
            return new OpenTransactionInfo { Count = opened.Count, Line = outermost };
        }

        /// <summary>A literal transaction or savepoint name; null for none or a @variable.</summary>
        private static string Name(IdentifierOrValueExpression name)
        {
            if (name == null) return null;
            if (name.Identifier != null) return name.Identifier.Value;
            if (name.ValueExpression is StringLiteral s) return s.Value;
            return null;
        }

        private sealed class Visitor : TSqlFragmentVisitor
        {
            public readonly List<(int Offset, TSqlStatement Statement)> Found = new List<(int, TSqlStatement)>();

            // Bodies of routines are not executed when the CREATE/ALTER runs.
            public override void ExplicitVisit(CreateProcedureStatement node) { }
            public override void ExplicitVisit(AlterProcedureStatement node) { }
            public override void ExplicitVisit(CreateOrAlterProcedureStatement node) { }
            public override void ExplicitVisit(CreateFunctionStatement node) { }
            public override void ExplicitVisit(AlterFunctionStatement node) { }
            public override void ExplicitVisit(CreateOrAlterFunctionStatement node) { }
            public override void ExplicitVisit(CreateTriggerStatement node) { }
            public override void ExplicitVisit(AlterTriggerStatement node) { }
            public override void ExplicitVisit(CreateOrAlterTriggerStatement node) { }

            public override void Visit(BeginTransactionStatement node) => Add(node);
            public override void Visit(CommitTransactionStatement node) => Add(node);
            public override void Visit(RollbackTransactionStatement node) => Add(node);
            public override void Visit(SaveTransactionStatement node) => Add(node);

            private void Add(TSqlStatement node)
            {
                if (node.StartOffset >= 0) Found.Add((node.StartOffset, node));
            }
        }
    }
}
