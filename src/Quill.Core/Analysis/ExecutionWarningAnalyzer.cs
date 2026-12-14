using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;
using Quill.Core.Settings;

namespace Quill.Core.Analysis
{
    public enum DestructiveKind { Delete, Update, Truncate, Drop }

    public sealed class ExecutionWarning
    {
        public DestructiveKind Kind { get; set; }
        /// <summary>Offset of the statement in the analysed text.</summary>
        public int Offset { get; set; }
        public int Length { get; set; }
        /// <summary>1-based line of the statement.</summary>
        public int Line { get; set; }
        /// <summary>Object the statement acts on, as written ("dbo.Account").</summary>
        public string Target { get; set; } = "";
        /// <summary>Human summary, e.g. "UPDATE without WHERE on dbo.Account (line 12)".</summary>
        public string Description { get; set; } = "";
        public override string ToString() => Description;
    }

    /// <summary>
    /// Finds statements that are dangerous to run by accident: UPDATE or DELETE without WHERE,
    /// TRUNCATE, and DROP. Temp tables and table variables are ignored, as are statements inside
    /// CREATE PROCEDURE/FUNCTION/TRIGGER bodies (creating a procedure does not run it) and anything
    /// between "-- nowarn" and "-- endnowarn".
    /// </summary>
    public sealed class ExecutionWarningAnalyzer
    {
        private readonly ExecutionWarningSettings _settings;
        private readonly int _version;

        public ExecutionWarningAnalyzer(ExecutionWarningSettings settings, int sqlVersion)
        {
            _settings = settings ?? new ExecutionWarningSettings();
            _version = sqlVersion;
        }

        public IReadOnlyList<ExecutionWarning> Analyze(string sql) => Analyze(sql, 0);

        private IReadOnlyList<ExecutionWarning> Analyze(string sql, int depth)
        {
            var warnings = new List<ExecutionWarning>();
            var lines = new LineIndex(sql);
            foreach (var seg in SqlScript.Split(sql, _version))
            {
                if (seg.Kind != SegmentKind.Batch) continue;
                var batch = SqlScript.Parse(sql, seg, _version, lines);
                if (batch.Script == null) continue;
                var nowarn = TagRegions.Find(batch.Tokens, _settings.NoWarnStartTag, _settings.NoWarnEndTag);
                var visitor = new Visitor();
                batch.Script.Accept(visitor);
                foreach (var (kind, node, target) in visitor.Found)
                {
                    if (TagRegions.Inside(nowarn, node.FirstTokenIndex)) continue;
                    int start = seg.Start + batch.Tokens[node.FirstTokenIndex].Offset;
                    var last = batch.Tokens[node.LastTokenIndex];
                    int end = seg.Start + last.Offset + last.Text.Length;
                    int line = lines.Position(start).line;
                    warnings.Add(new ExecutionWarning
                    {
                        Kind = kind,
                        Offset = start,
                        Length = end - start,
                        Line = line,
                        Target = target,
                        Description = Describe(kind, target, line),
                    });
                }
                // EXEC ('...') and sp_executesql N'...' with SQL written out as literals: what the string runs.
                if (depth < 2)
                {
                    foreach (var (node, inner) in visitor.Dynamic)
                    {
                        if (TagRegions.Inside(nowarn, node.FirstTokenIndex)) continue;
                        int start = seg.Start + batch.Tokens[node.FirstTokenIndex].Offset;
                        var last = batch.Tokens[node.LastTokenIndex];
                        int end = seg.Start + last.Offset + last.Text.Length;
                        int line = lines.Position(start).line;
                        foreach (var w in Analyze(inner, depth + 1))
                        {
                            warnings.Add(new ExecutionWarning
                            {
                                Kind = w.Kind,
                                Offset = start,
                                Length = end - start,
                                Line = line,
                                Target = w.Target,
                                Description = Describe(w.Kind, w.Target, line).Replace(" (line ", " in dynamic SQL (line "),
                            });
                        }
                    }
                }
            }
            return warnings;
        }

        private static string Describe(DestructiveKind kind, string target, int line)
        {
            var on = string.IsNullOrEmpty(target) ? "" : " " + target;
            switch (kind)
            {
                case DestructiveKind.Delete: return $"DELETE without WHERE on{on} (line {line})";
                case DestructiveKind.Update: return $"UPDATE without WHERE on{on} (line {line})";
                case DestructiveKind.Truncate: return $"TRUNCATE TABLE{on} (line {line})";
                default: return $"DROP{on} (line {line})";
            }
        }

        private sealed class Visitor : TSqlFragmentVisitor
        {
            public readonly List<(DestructiveKind, TSqlFragment, string)> Found = new List<(DestructiveKind, TSqlFragment, string)>();
            /// <summary>EXEC statements whose SQL is all string literals, with that SQL.</summary>
            public readonly List<(TSqlFragment, string)> Dynamic = new List<(TSqlFragment, string)>();

            public override void ExplicitVisit(ExecuteStatement node)
            {
                var entity = node.ExecuteSpecification?.ExecutableEntity;
                string sql = null;
                if (entity is ExecutableStringList list && list.Strings.Count > 0 && list.Strings.All(x => x is StringLiteral))
                {
                    sql = string.Concat(list.Strings.Cast<StringLiteral>().Select(x => x.Value));
                }
                else if (entity is ExecutableProcedureReference proc
                    && string.Equals(proc.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value, "sp_executesql", StringComparison.OrdinalIgnoreCase)
                    && proc.Parameters.Count > 0)
                {
                    var stmt = proc.Parameters.FirstOrDefault(x => string.Equals(x.Variable?.Name, "@stmt", StringComparison.OrdinalIgnoreCase)) ?? proc.Parameters[0];
                    if (stmt.ParameterValue is StringLiteral literal) sql = literal.Value;
                }
                if (!string.IsNullOrWhiteSpace(sql)) Dynamic.Add((node, sql));
                base.ExplicitVisit(node);
            }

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

            public override void ExplicitVisit(DeleteStatement node)
            {
                var spec = node.DeleteSpecification;
                if (spec != null && spec.WhereClause == null && !IsScratch(spec.Target))
                    Found.Add((DestructiveKind.Delete, node, Name(spec.Target)));
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(UpdateStatement node)
            {
                var spec = node.UpdateSpecification;
                if (spec != null && spec.WhereClause == null && !IsScratch(spec.Target))
                    Found.Add((DestructiveKind.Update, node, Name(spec.Target)));
                base.ExplicitVisit(node);
            }

            public override void ExplicitVisit(TruncateTableStatement node)
            {
                if (!IsScratchName(node.TableName))
                    Found.Add((DestructiveKind.Truncate, node, Text(node.TableName)));
                base.ExplicitVisit(node);
            }

            public override void Visit(TSqlStatement node)
            {
                var typeName = node.GetType().Name;
                if (typeName.StartsWith("Drop", StringComparison.Ordinal) && typeName.EndsWith("Statement", StringComparison.Ordinal))
                {
                    if (node is DropObjectsStatement dos)
                    {
                        var names = dos.Objects.Where(o => !IsScratchName(o)).Select(Text).ToList();
                        if (names.Count > 0) Found.Add((DestructiveKind.Drop, node, string.Join(", ", names)));
                    }
                    else
                    {
                        Found.Add((DestructiveKind.Drop, node, DescribeDrop(node)));
                    }
                }
                base.Visit(node);
            }

            private static string DescribeDrop(TSqlStatement node)
            {
                var name = node.GetType().Name;
                name = name.Substring(4, name.Length - 4 - "Statement".Length);
                return name.ToUpperInvariant();
            }

            private static bool IsScratch(TableReference target)
            {
                switch (target)
                {
                    case VariableTableReference _: return true;
                    case NamedTableReference n: return IsScratchName(n.SchemaObject);
                    default: return false;
                }
            }

            private static bool IsScratchName(SchemaObjectName n)
            {
                var b = n?.BaseIdentifier?.Value;
                return b != null && b.StartsWith("#", StringComparison.Ordinal);
            }

            private static string Name(TableReference t) =>
                t is NamedTableReference n ? Text(n.SchemaObject) : t is VariableTableReference v ? v.Variable?.Name ?? "" : "";

            private static string Text(TSqlFragment f)
            {
                if (f == null || f.ScriptTokenStream == null || f.FirstTokenIndex < 0) return "";
                var sb = new System.Text.StringBuilder();
                for (int i = f.FirstTokenIndex; i <= f.LastTokenIndex; i++)
                {
                    var t = f.ScriptTokenStream[i];
                    if (t.TokenType == TSqlTokenType.WhiteSpace || t.TokenType == TSqlTokenType.SingleLineComment || t.TokenType == TSqlTokenType.MultilineComment) continue;
                    sb.Append(t.Text);
                }
                return sb.ToString();
            }
        }
    }
}
