using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Parsing;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Parameter defaults read from a procedure's stored definition. sys.parameters does not keep them for T-SQL
    /// procedures (has_default_value is only set for CLR ones), so the CREATE statement is the only source.
    /// </summary>
    internal static class ProcedureDefaults
    {
        /// <summary>
        /// Each parameter's default as written ("0", "N'x'", "NULL"), or null for a parameter that has none. Null
        /// when there is no definition or it does not parse as a procedure.
        /// </summary>
        public static Dictionary<string, string> Parse(string definition, int version)
        {
            if (string.IsNullOrWhiteSpace(definition)) return null;
            string header = Header(definition, version);
            if (header == null) return null;
            TSqlFragment fragment;
            IList<ParseError> errors;
            using (var reader = new StringReader(header))
                fragment = SqlScript.CreateParser(version).Parse(reader, out errors);
            if (fragment == null || errors.Count > 0) return null;
            var finder = new Finder();
            fragment.Accept(finder);
            if (finder.Parameters == null) return null;
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in finder.Parameters)
            {
                if (p.VariableName == null) continue;
                result[p.VariableName.Value] = p.Value == null ? null : header.Substring(p.Value.StartOffset, p.Value.FragmentLength);
            }
            return result;
        }

        /// <summary>
        /// The definition up to the AS that starts the body, with an empty body: only the header is parsed, however
        /// long the procedure is. Null when no such AS is found.
        /// </summary>
        private static string Header(string definition, int version)
        {
            var tokens = SqlScript.Lex(definition, version);
            int depth = 0;
            bool sawProcedure = false;
            TSqlParserToken previous = null;
            foreach (var t in tokens)
            {
                var type = t.TokenType;
                if (type == TSqlTokenType.WhiteSpace || type == TSqlTokenType.SingleLineComment || type == TSqlTokenType.MultilineComment) continue;
                if (type == TSqlTokenType.LeftParenthesis) depth++;
                else if (type == TSqlTokenType.RightParenthesis) depth--;
                else if (type == TSqlTokenType.Proc || type == TSqlTokenType.Procedure) sawProcedure = true;
                else if (sawProcedure && depth == 0 && type == TSqlTokenType.As
                    && !(previous != null && (previous.TokenType == TSqlTokenType.Execute || string.Equals(previous.Text, "EXEC", StringComparison.OrdinalIgnoreCase))))
                    return definition.Substring(0, t.Offset) + "AS RETURN;";
                previous = t;
            }
            return null;
        }

        private sealed class Finder : TSqlFragmentVisitor
        {
            public IList<ProcedureParameter> Parameters;

            public override void Visit(ProcedureStatementBody node)
            {
                if (Parameters == null) Parameters = node.Parameters;
            }
        }
    }
}
