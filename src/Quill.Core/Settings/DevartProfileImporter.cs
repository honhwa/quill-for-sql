using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace Quill.Core.Settings
{
    public sealed class DevartImportResult
    {
        public FormatProfile Profile { get; set; }
        /// <summary>Options that were missing, unknown or had values Quill had to guess at.</summary>
        public List<string> Notes { get; } = new List<string>();
    }

    /// <summary>
    /// Converts a dbForge SQL Complete formatting profile (%APPDATA%\Devart\dbForge SQL Complete\*.xml)
    /// into a Quill profile. Unknown options are ignored; missing ones keep Quill's defaults.
    /// The editor's tab and margin settings are not stored in the profile, so Text keeps its defaults.
    /// </summary>
    public static class DevartProfileImporter
    {
        public static DevartImportResult Import(string xml, string name)
        {
            var doc = XDocument.Parse(xml);
            var r = new Reader(doc);
            var result = new DevartImportResult();
            var p = new FormatProfile { Name = name ?? "Imported", Description = "Imported from a dbForge SQL Complete profile" };

            p.Select = r.Query("Select_", QueryOptions.TopLevelDefaults());
            p.Select.SingleLine = new SingleLineRule
            {
                WhenFitsMargin = r.Bool("Select_SingleLine_WhenRightMarginIsNotExceeded", false),
                ShorterThan = r.Checked("Select_SingleLine_WhenQueryIsShorterThanXCharacters"),
                FewerWordsThan = r.Checked("Select_SingleLine_WhenQueryContainsLessThanXWords"),
            };

            var sq = p.Subquery;
            sq.UseSameAsSelect = r.Bool("Subquery_UseSameFormattingAsInSelect", sq.UseSameAsSelect);
            sq.BreakBeforeOpenBrace = r.Bool("Subquery_LineBreakBeforeOpenBrace", sq.BreakBeforeOpenBrace);
            sq.BreakAfterOpenBrace = r.Bool("Subquery_LineBreakAfterOpenBrace", sq.BreakAfterOpenBrace);
            sq.BreakBeforeCloseBrace = r.Bool("Subquery_LineBreakBeforeClosingBrace", sq.BreakBeforeCloseBrace);
            sq.BreakAfterCloseBrace = r.Bool("Subquery_LineBreakAfterClosingBrace", sq.BreakAfterCloseBrace);
            sq.IndentSubquery = r.Indent("Subquery_IndentSubquery", sq.IndentSubquery);
            sq.SingleLineExistsAllAnySome = r.SubquerySingleLine("Subquery_SingleLine_AllAnySomeExists_");
            sq.SingleLineIn = r.SubquerySingleLine("Subquery_SingleLine_InOperator_");
            sq.SingleLineCte = r.SubquerySingleLine("Subquery_SingleLine_CteQueries_");
            sq.SingleLineFromList = r.SubquerySingleLine("Subquery_SingleLine_FromListSubqueries_");
            sq.SingleLineOther = r.SubquerySingleLine("Subquery_SingleLine_OtherSubqueries_");
            sq.Query = r.Query("Subquery_", QueryOptions.SubqueryDefaults());

            // INSERT
            var ins = p.Insert;
            ins.BreakBeforeInto = r.Bool("Insert_Into_LineBreakBeforeInto", ins.BreakBeforeInto);
            ins.BreakBeforeTable = r.Bool("Insert_Into_LineBreakBeforeTable", ins.BreakBeforeTable);
            ins.IndentIntoKeyword = r.Indent("Insert_Into_IndentIntoKeyword", ins.IndentIntoKeyword);
            ins.IndentTable = r.Indent("Insert_Into_IndentTable", ins.IndentTable);
            ins.Columns = r.ColumnList("Insert_ColumnList_", ins.Columns, "StackColumnsListMode");
            ins.Values = r.Values("Insert_Values_", ins.Values);
            ins.Subquery.SingleLine = r.SubquerySingleLine("Insert_Subquery_SingleLine_");
            ins.Subquery.BreakBefore = r.Bool("Insert_Subquery_LineBreakBeforeSubquery", ins.Subquery.BreakBefore);
            ins.Subquery.IndentSubquery = r.Indent("Insert_Subquery_IndentSubquery", ins.Subquery.IndentSubquery);
            ins.Output = r.Output("Insert_OutputClause_", "StackDmlColumnsList", "StackDmlColumnsListMode", ins.Output);

            // UPDATE
            var upd = p.Update;
            upd.BreakBeforeTable = r.Bool("Update_LineBreakBeforeTable", upd.BreakBeforeTable);
            upd.IndentTable = r.Indent("Update_IndentTable", upd.IndentTable);
            upd.Set = r.SetClause("Update_SetClause_", upd.Set);
            upd.From.UseSameAsSelect = r.Bool("Update_From_UseSameFormattingAsInSelect", upd.From.UseSameAsSelect);
            upd.From.From = r.From("Update_", upd.From.From);
            upd.Where = r.Condition("Update_Where_", "Where", upd.Where);
            upd.Output = r.Output("Update_OutputClause_", "StackDmlColumnsList", "StackDmlColumnsMode", upd.Output);
            upd.Option = r.OptionHints("Update_", upd.Option);

            // DELETE
            var del = p.Delete;
            del.BreakBeforeFrom = r.Bool("Delete_LineBreakBeforeFrom", del.BreakBeforeFrom);
            del.IndentFromKeyword = r.Indent("Delete_IndentFromKeyword", del.IndentFromKeyword);
            del.BreakBeforeTable = r.Bool("Delete_LineBreakBeforeMainTable", del.BreakBeforeTable);
            del.IndentTable = r.Indent("Delete_IndentTable", del.IndentTable);
            del.From.UseSameAsSelect = r.Bool("Delete_From_UseSameFormattingAsInSelect", del.From.UseSameAsSelect);
            del.From.From = r.From("Delete_", del.From.From);
            del.Where = r.Condition("Delete_Where_", "Where", del.Where);
            del.Output = r.Output("Delete_OutputClause_", "StackDmlColumnsList", "StackDmlColumnsListMode", del.Output);
            del.Option = r.OptionHints("Delete_", del.Option);

            // MERGE
            var m = p.Merge;
            var mt = m.Top;
            mt.BreakBeforeTop = r.Bool("Merge_TopClause_LineBreakBeforeTop", mt.BreakBeforeTop);
            mt.IndentTop = r.Indent("Merge_TopClause_IndentTopKeyword", mt.IndentTop);
            mt.BreakBeforeOpenBrace = r.Bool("Merge_TopClause_LineBreakBeforeOpeningBrace", mt.BreakBeforeOpenBrace);
            mt.BreakAfterOpenBrace = r.Bool("Merge_TopClause_LineBreakAfterOpeningBrace", mt.BreakAfterOpenBrace);
            mt.BreakBeforeCloseBrace = r.Bool("Merge_TopClause_LineBreakBeforeClosingBrace", mt.BreakBeforeCloseBrace);
            mt.SpaceAfterTop = r.Bool("Merge_TopClause_InsertSpaceAfterTop", mt.SpaceAfterTop);
            mt.SpacesWithinBraces = r.Bool("Merge_TopClause_InsertSpacesWithinExpressionBraces", mt.SpacesWithinBraces);
            mt.BreakBeforePercent = r.Bool("Merge_TopClause_LineBreakBeforePercent", mt.BreakBeforePercent);
            mt.IndentPercent = r.Indent("Merge_TopClause_IndentPercentKeyword", mt.IndentPercent);
            m.BreakBeforeInto = r.Bool("Merge_Into_LineBreakBeforeInto", m.BreakBeforeInto);
            m.IndentIntoKeyword = r.Indent("Merge_Into_IndentIntoKeyword", m.IndentIntoKeyword);
            m.BreakBeforeTable = r.Bool("Merge_Into_LineBreakBeforeTable", m.BreakBeforeTable);
            m.IndentTable = r.Indent("Merge_Into_IndentTable", m.IndentTable);
            var mh = m.Hints;
            mh.BreakBeforeWith = r.Bool("Merge_Into_With_LineBreakBeforeWith", mh.BreakBeforeWith);
            mh.IndentWith = r.Indent("Merge_Into_With_IndentWithKeyword", mh.IndentWith);
            mh.BreakBeforeOpenBrace = r.Bool("Merge_Into_With_LineBreakBeforeOpeningBrace", mh.BreakBeforeOpenBrace);
            mh.BreakAfterOpenBrace = r.Bool("Merge_Into_With_LineBreakAfterOpeningBrace", mh.BreakAfterOpenBrace);
            mh.BreakBeforeCloseBrace = r.Bool("Merge_Into_With_LineBreakBeforeClosingBrace", mh.BreakBeforeCloseBrace);
            mh.IndentBraces = r.Indent("Merge_Into_With_IndentMergeHintBraces", mh.IndentBraces);
            mh.IndentHints = r.Indent("Merge_Into_With_IndentMergeHint", mh.IndentHints);
            mh.SpaceBeforeHints = r.Bool("Merge_Into_With_InsertSpaceBeforeMergeHint", mh.SpaceBeforeHints);
            mh.SpacesWithinBraces = r.Bool("Merge_Into_With_InsertSpacesWithinMergeHintBraces", mh.SpacesWithinBraces);
            m.Using = new ClauseOptions
            {
                BreakBefore = r.Bool("Merge_Using_LineBreakBeforeUsing", m.Using.BreakBefore),
                BreakAfter = r.Bool("Merge_Using_LineBreakAfterUsing", m.Using.BreakAfter),
                IndentKeyword = r.Indent("Merge_Using_IndentUsingKeyword", m.Using.IndentKeyword),
            };
            m.On = new ConditionClauseOptions
            {
                BreakBefore = r.Bool("Merge_On_LineBreakBeforeOn", m.On.BreakBefore),
                BreakAfter = r.Bool("Merge_On_LineBreakAfterOn", m.On.BreakAfter),
                IndentKeyword = r.Indent("Merge_On_IndentOnKeyword", m.On.IndentKeyword),
                IndentBody = r.Indent("Merge_On_IndentOnConditions", m.On.IndentBody),
                Wrap = r.Wrap("Merge_On_", m.On.Wrap),
            };
            m.When = new ConditionClauseOptions
            {
                BreakBefore = r.Bool("Merge_When_LineBreakBeforeWhen", m.When.BreakBefore),
                BreakAfter = r.Bool("Merge_When_LineBreakAfterWhen", m.When.BreakAfter),
                IndentKeyword = r.Indent("Merge_When_IndentWhen", m.When.IndentKeyword),
                IndentBody = r.Indent("Merge_When_IndentWhenConditions", m.When.IndentBody),
                Wrap = r.Wrap("Merge_When_", m.When.Wrap),
            };
            m.Then = new ClauseOptions
            {
                BreakBefore = r.Bool("Merge_Then_LineBreakBeforeThen", m.Then.BreakBefore),
                BreakAfter = r.Bool("Merge_Then_LineBreakAfterThen", m.Then.BreakAfter),
                IndentKeyword = r.Indent("Merge_Then_IndentThen", m.Then.IndentKeyword),
                IndentBody = r.Indent("Merge_Then_IndentThenActions", m.Then.IndentBody),
            };
            m.UseUpdateAndInsertFormatting = r.Bool("Merge_Then_Update_UseSameFormattingAsInUpdate", m.UseUpdateAndInsertFormatting);
            m.Output = r.Output("Merge_Output_", "StackColumns", "StackColumnsMode", m.Output);
            m.Option = r.OptionHints("Merge_", m.Option);

            // EXEC, lists, UNION
            p.Execute.BreakBeforeParameters = r.Bool("Execute_LineBreakBeforeParametersList", p.Execute.BreakBeforeParameters);
            p.Execute.IndentParameters = r.Indent("Execute_IndentParameters", p.Execute.IndentParameters);
            p.Execute.Stack = r.Stack("Execute_StackParametersList", "Execute_StackParametersListMode", p.Execute.Stack);
            p.Lists.CommaBeforeItem = r.Bool("StackedList_PlaceCommaBeforeItemInStackedList", p.Lists.CommaBeforeItem);
            p.Lists.NoSpaceAfterLeadingComma = r.Bool("StackedList_NoSpaceBetweenCommaAndListItemInStack", p.Lists.NoSpaceAfterLeadingComma);
            p.Union.BreakBefore = r.Bool("UnionExceptIntersect_LineBreakBeforeUnion", p.Union.BreakBefore);
            p.Union.BreakAfter = r.Bool("UnionExceptIntersect_LineBreakAfterUnion", p.Union.BreakAfter);
            p.Union.IndentKeyword = r.Indent("UnionExceptIntersect_IndentKeyword", p.Union.IndentKeyword);
            p.Union.IndentQuery = r.Indent("UnionExceptIntersect_IndentSubquery", p.Union.IndentQuery);

            // Procedures and functions
            var rt = p.Routine;
            var pp = rt.Parameters;
            pp.BreakBeforeOpenBrace = r.Bool("ProcedureFunction_Parameters_LineBreakBeforeOpenBrace", pp.BreakBeforeOpenBrace);
            pp.BreakAfterOpenBrace = r.Bool("ProcedureFunction_Parameters_LineBreakBeforeFirstParameter", pp.BreakAfterOpenBrace);
            pp.BreakBeforeCloseBrace = r.Bool("ProcedureFunction_Parameters_LineBreakBeforeClosingBrace", pp.BreakBeforeCloseBrace);
            pp.IndentBraces = r.Indent("ProcedureFunction_Parameters_IndentParametersListBraces", pp.IndentBraces);
            pp.IndentList = r.Indent("ProcedureFunction_Parameters_IndentParameters", pp.IndentList);
            pp.SpaceBeforeList = r.Bool("ProcedureFunction_Parameters_InsertSpaceBeforeOpenBrace", pp.SpaceBeforeList);
            pp.SpacesWithinBraces = r.Bool("ProcedureFunction_Parameters_InsertSpacesWithinParametersListBraces", pp.SpacesWithinBraces);
            pp.SpaceWithinEmptyBraces = r.Bool("ProcedureFunction_Parameters_InsertSpaceWithinEmptyParametersListBraces", pp.SpaceWithinEmptyBraces);
            pp.Stack = r.Stack("ProcedureFunction_Parameters_StackParametersList", "ProcedureFunction_Parameters_StackParametersListStyle", pp.Stack);
            rt.With = r.WithOptions("ProcedureFunction_With_", rt.With);
            rt.BreakBeforeReturns = r.Bool("ProcedureFunction_Returns_LineBreakBeforeReturns", rt.BreakBeforeReturns);
            rt.BreakBeforeReturnsTable = r.Bool("ProcedureFunction_Returns_LineBreakBeforeTableDefinition", rt.BreakBeforeReturnsTable);
            rt.Body = r.Body("ProcedureFunction_Body_", "LineBreakBeforeRoutineBody", rt.Body);

            // Triggers
            var tr = p.Trigger;
            tr.On = new ClauseOptions
            {
                BreakBefore = r.Bool("Trigger_OnClause_LineBreakBeforeOn", tr.On.BreakBefore),
                BreakAfter = r.Bool("Trigger_OnClause_LineBreakAfterOn", tr.On.BreakAfter),
                IndentKeyword = r.Indent("Trigger_OnClause_IndentOnKeyword", tr.On.IndentKeyword),
                IndentBody = r.Indent("Trigger_OnClause_IndentTargetObject", tr.On.IndentBody),
            };
            tr.With = r.WithOptions("Trigger_With_", tr.With);
            tr.BreakBeforeType = r.Bool("Trigger_Events_LineBreakBeforeForAfterInsteadOf", tr.BreakBeforeType);
            tr.IndentType = r.Indent("Trigger_Events_IndentForAfterInsteadOfKeywords", tr.IndentType);
            tr.BreakBeforeFirstEvent = r.Bool("Trigger_Events_LineBreakBeforeFirstEvent", tr.BreakBeforeFirstEvent);
            tr.IndentEvents = r.Indent("Trigger_Events_IndentEvents", tr.IndentEvents);
            tr.StackEvents = r.Stack("Trigger_Events_StackEventsList", "Trigger_Events_StackEventsListMode", tr.StackEvents);
            tr.Body = r.Body("Trigger_Body_", "LineBreakAfterAs", tr.Body);

            // Views and tables
            var v = p.View;
            v.Columns = r.ColumnList("View_ColumnList_", v.Columns, "StackColumnsListStyle");
            v.SingleLine = r.QuerySingleLine("View_Subquery_SingleLine_");
            v.BreakBeforeAs = r.Bool("View_Subquery_LineBreakBeforeAs", v.BreakBeforeAs);
            v.BreakAfterAs = r.Bool("View_Subquery_LineBreakAfterAs", v.BreakAfterAs);
            v.IndentAs = r.Indent("View_Subquery_IndentAsKeyword", v.IndentAs);
            v.IndentQuery = r.Indent("View_Subquery_IndentSubquery", v.IndentQuery);
            p.CreateTable.BlankLinesAround = r.Bool("CreateTable_AddEmptyLinesAroundStatement", p.CreateTable.BlankLinesAround);
            p.CreateTable.Columns = r.ColumnList("CreateTable_", p.CreateTable.Columns, "StackColumnsListStyle");
            var st = p.CreateTable.Storage;
            st.BreakBefore = r.Bool("CreateTable_LineBreakBeforeStorageOptions", st.BreakBefore);
            st.IndentOptions = r.Indent("CreateTable_IndentStorageOptions", st.IndentOptions);
            st.Stack = r.Stack("CreateTable_StackStorageOptions", "CreateTable_StackStorageOptionsMode", st.Stack);

            // DECLARE
            var d = p.Declare;
            d.BreakAfterDeclare = r.Bool("Declare_Variables_LineBreakAfterDeclare", d.BreakAfterDeclare);
            d.IndentDeclarations = r.Indent("Declare_Variables_IndentDeclarations", d.IndentDeclarations);
            d.BreakBeforeTableKeyword = r.Bool("Declare_Variables_LineBreakBeforeTableKeyword", d.BreakBeforeTableKeyword);
            d.Stack = r.Stack("Declare_Variables_StackVariablesList", "Declare_Variables_StackVariablesListStyle", d.Stack);
            d.Cursor.SingleLine = r.QuerySingleLine("Declare_Cursors_SingleLine_");
            d.Cursor.BreakBeforeCursor = r.Bool("Declare_Cursors_LineBreakBeforeCursor", d.Cursor.BreakBeforeCursor);
            d.Cursor.BreakBeforeFor = r.Bool("Declare_Cursors_LineBreakBeforeFor", d.Cursor.BreakBeforeFor);
            d.Cursor.BreakBeforeSelect = r.Bool("Declare_Cursors_LineBreakBeforeSubquery", d.Cursor.BreakBeforeSelect);
            d.Cursor.IndentSelect = r.Indent("Declare_Cursors_IndentSubquery", d.Cursor.IndentSelect);

            p.Labels.BlankLinesAround = r.Bool("Labels_AddEmptyLinesAroundLabeledBlock", p.Labels.BlankLinesAround);
            p.Labels.BreakAfterLabel = r.Bool("Labels_LineBreakAfterLabel", p.Labels.BreakAfterLabel);
            p.Labels.IndentStyle = r.LabelIndent("Labels_IndentLabel", p.Labels.IndentStyle);

            // CASE
            var c = p.Case;
            c.BreakBeforeCaseInRightOperand = r.Bool("Case_LineBreakBeforeCase", c.BreakBeforeCaseInRightOperand);
            c.IndentCase = r.Indent("Case_IndentCaseOperation", c.IndentCase);
            c.BreakBeforeInput = r.Bool("Case_LineBreakBeforeInputExpression", c.BreakBeforeInput);
            c.BreakBeforeWhen = r.Bool("Case_LineBreakBeforeWhenElse", c.BreakBeforeWhen);
            c.IndentWhen = r.Indent("Case_IndentWhenKeyword", c.IndentWhen);
            c.Wrap = r.Wrap("Case_", c.Wrap);
            c.BreakBeforeThen = r.Bool("Case_LineBreakBeforeThen", c.BreakBeforeThen);
            c.IndentThen = r.Indent("Case_IndentThenKeyword", c.IndentThen);
            c.BreakAfterThen = r.Bool("Case_LineBreakAfterThenElse", c.BreakAfterThen);
            c.BreakBeforeEnd = r.Bool("Case_LineBreakBeforeEnd", c.BreakBeforeEnd);
            c.IndentResult = r.Indent("Case_IndentCode", c.IndentResult);

            // Procedural code
            var code = p.Code;
            code.IndentTransactionBody = r.Indent("Code_Transaction_IndentTranBody", new Indent(code.IndentTransactionBody)).Enabled;
            code.Blocks.BlankLinesAround = r.Bool("Code_AnonymousBlocks_AddEmptyLinesAround", code.Blocks.BlankLinesAround);
            code.Blocks.BreakBeforeBeginCatch = r.Bool("Code_AnonymousBlocks_LineBreakBeforeBeginCatch", code.Blocks.BreakBeforeBeginCatch);
            code.Blocks.IndentCode = r.Indent("Code_AnonymousBlocks_IndentCode", code.Blocks.IndentCode);
            var iff = code.If;
            iff.BlankLinesAround = r.Bool("Code_If_AddEmptyLinesAroundIfStatement", iff.BlankLinesAround);
            iff.BreakAfterCondition = r.Bool("Code_If_LineBreakAfterCondition", iff.BreakAfterCondition);
            iff.BreakBeforeElse = r.Bool("Code_If_LineBreakBeforeElse", iff.BreakBeforeElse);
            iff.BreakAfterElse = r.Bool("Code_If_LineBreakAfterElse", iff.BreakAfterElse);
            iff.IndentBeginEnd = r.Indent("Code_If_IndentBeginEndKeywords", iff.IndentBeginEnd);
            iff.IndentCode = r.Indent("Code_If_IndentCode", iff.IndentCode);
            iff.Wrap = r.Wrap("Code_If_", iff.Wrap);
            var wh = code.While;
            wh.BlankLinesAround = r.Bool("Code_While_AddEmptyLinesAround", wh.BlankLinesAround);
            wh.BreakAfterCondition = r.Bool("Code_While_LineBreakAfterCondition", wh.BreakAfterCondition);
            wh.IndentBeginEnd = r.Indent("Code_While_IndentBeginEndKeywords", wh.IndentBeginEnd);
            wh.IndentCode = r.Indent("Code_While_IndentCode", wh.IndentCode);
            wh.Wrap = r.Wrap("Code_While_", wh.Wrap);

            // Spacing
            var sp = p.Spacing;
            sp.SpaceBeforeComma = r.Bool("Spacing_Delimiters_InsertSpaceBeforeComma", sp.SpaceBeforeComma);
            sp.SpaceAfterComma = r.Bool("Spacing_Delimiters_InsertSpaceAfterComma", sp.SpaceAfterComma);
            sp.SpaceBeforeDot = r.Bool("Spacing_Delimiters_InsertSpaceBeforeDot", sp.SpaceBeforeDot);
            sp.SpaceAfterDot = r.Bool("Spacing_Delimiters_InsertSpaceAfterDot", sp.SpaceAfterDot);
            sp.SpaceAroundScopeOperator = r.Bool("Spacing_Delimiters_InsertSpaceBeforeScopeResolutionOperator", sp.SpaceAroundScopeOperator)
                || r.Bool("Spacing_Delimiters_InsertSpaceAfterScopeResolutionOperator", false);
            int ops = r.Int("Spacing_ArithmeticalOperators_SpacesAroundBinaryOperators", 0);
            sp.BinaryOperators = ops == 1 ? OperatorSpacing.Ignore : ops == 2 ? OperatorSpacing.Trim : OperatorSpacing.Insert;
            if (ops > 2) r.Notes.Add($"Spacing_ArithmeticalOperators_SpacesAroundBinaryOperators={ops} is unknown; using Insert");
            sp.SpaceBeforeArgumentList = r.Bool("Spacing_FunctionCalls_InsertSpaceBeforeArgumentsList", sp.SpaceBeforeArgumentList);
            sp.SpacesWithinArgumentBraces = r.Bool("Spacing_FunctionCalls_InsertSpacesWithinArgumentsListBraces", sp.SpacesWithinArgumentBraces);
            sp.SpaceWithinEmptyArgumentBraces = r.Bool("Spacing_FunctionCalls_InsertSpaceWithinEmptyArgumentsListBraces", sp.SpaceWithinEmptyArgumentBraces);

            // Text case
            var tc = p.TextCase;
            tc.BuiltinFunction = r.Case("TextCase_Builtin", tc.BuiltinFunction);
            tc.DataType = r.Case("TextCase_DataType", tc.DataType);
            tc.Identifier = r.Case("TextCase_Identifier", tc.Identifier);
            tc.Keyword = r.Case("TextCase_Keyword", tc.Keyword);
            tc.Variable = r.Case("TextCase_Variable", tc.Variable);
            tc.Alias = r.Case("TextCase_Alias", tc.Alias);
            tc.ApplyToQuotedIdentifiers = r.Bool("TextCase_FormatQuotedIdentifier", tc.ApplyToQuotedIdentifiers);

            p.Misc.BlankLineAfterGo = r.Bool("Misc_AddEmptyLineAfterPackageDelimiter", p.Misc.BlankLineAfterGo);

            if (r.Count == 0) r.Notes.Add("No formatting options were found; is this a dbForge SQL Complete profile?");
            r.Notes.Add("declare.keepFirstOnDeclareLine is on (Quill's default: 'declare @a int' stays on one line, more variables line up under the first). SQL Complete always broke after DECLARE; turn it off to match.");
            r.Notes.Add("Tab size, indent size, tabs vs spaces and the right margin are editor settings, not profile options; they keep Quill's defaults (tabs, 4, 80).");
            result.Profile = p;
            result.Notes.AddRange(r.Notes);
            return result;
        }

        private sealed class Reader
        {
            private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, Dictionary<string, string>> _subs = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            public List<string> Notes { get; } = new List<string>();
            public int Count => _values.Count + _subs.Count;

            public Reader(XDocument doc)
            {
                var root = doc.Root?.Element("FormatOptions") ?? doc.Root;
                if (root == null) return;
                foreach (var e in root.Elements())
                {
                    var name = (string)e.Attribute("Name");
                    if (name == null) continue;
                    if (e.Name.LocalName == "PropertyValue") _values[name] = e.Value.Trim();
                    else if (e.Name.LocalName == "SubOptions")
                    {
                        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var pv in e.Elements("PropertyValue"))
                        {
                            var n = (string)pv.Attribute("Name");
                            if (n != null) d[n] = pv.Value.Trim();
                        }
                        _subs[name] = d;
                    }
                }
            }

            public bool Bool(string name, bool fallback) =>
                _values.TryGetValue(name, out var v) && bool.TryParse(v, out var b) ? b : fallback;

            public int Int(string name, int fallback) =>
                _values.TryGetValue(name, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;

            public Indent Indent(string name, Indent fallback)
            {
                if (!_subs.TryGetValue(name, out var d)) return fallback ?? Settings.Indent.Off;
                bool on = d.TryGetValue("Indent", out var s) && bool.TryParse(s, out var b) && b;
                int size = d.TryGetValue("Size", out var z) && int.TryParse(z, out var n) ? n : 0;
                return new Indent(on, size);
            }

            /// <summary>
            /// The label indent option: { Indent, Size, Style } where Style is SQL Complete's indent style
            /// (1 normally, 2 one indent less than current, 5 by leftmost column).
            /// </summary>
            public LabelIndent LabelIndent(string name, LabelIndent fallback)
            {
                if (!_subs.TryGetValue(name, out var d)) return fallback;
                bool on = d.TryGetValue("Indent", out var s) && bool.TryParse(s, out var b) && b;
                if (!on) return Settings.LabelIndent.AsCode;
                int style = d.TryGetValue("Style", out var z) && int.TryParse(z, out var n) ? n : 1;
                switch (style)
                {
                    case 1: return Settings.LabelIndent.AsCode;
                    case 2: return Settings.LabelIndent.OneLevelLess;
                    case 5: return Settings.LabelIndent.LeftmostColumn;
                    default:
                        Notes.Add($"{name} style {style} is unknown; keeping {fallback}");
                        return fallback;
                }
            }

            /// <summary>A "when shorter than X" style option: the value if checked, else 0.</summary>
            public int Checked(string name)
            {
                if (!_subs.TryGetValue(name, out var d)) return 0;
                bool on = d.TryGetValue("Checked", out var s) && bool.TryParse(s, out var b) && b;
                return on && d.TryGetValue("Value", out var v) && int.TryParse(v, out var n) ? n : 0;
            }

            public StackMode Stack(string flag, string mode, StackMode fallback)
            {
                if (!_values.ContainsKey(flag)) return fallback;
                if (!Bool(flag, false)) return StackMode.None;
                int m = Int(mode, 1);
                switch (m)
                {
                    case 1: return StackMode.Simple;
                    case 2: return StackMode.Table;
                    case 8: return StackMode.SingleLine;
                    default:
                        Notes.Add($"{mode}={m} is unknown; using one item per line");
                        return StackMode.Simple;
                }
            }

            public CaseStyle Case(string name, CaseStyle fallback)
            {
                if (!_values.ContainsKey(name)) return fallback;
                int v = Int(name, -1);
                switch (v)
                {
                    case 0: return CaseStyle.Upper;
                    case 1: return CaseStyle.Lower;
                    case 2: return CaseStyle.InitialCaps;
                    case 3: return CaseStyle.AsDeclared;
                    case 4: return CaseStyle.InitialCapsEachWord;
                    case 5: return CaseStyle.DoNotChange;
                    default:
                        Notes.Add($"{name}={v} is unknown; keeping {fallback}");
                        return fallback;
                }
            }

            public WrapCondition Wrap(string prefix, WrapCondition fallback)
            {
                if (!_values.ContainsKey(prefix + "WrapConditionMode")) return fallback;
                int mode = Int(prefix + "WrapConditionMode", 0);
                var w = new WrapCondition { IndentNested = Indent(prefix + "IndentWrapConditionNestedOperations", Settings.Indent.Off) };
                switch (mode)
                {
                    case 0: w.Placement = WrapPlacement.None; break;
                    case 1: w.Placement = WrapPlacement.BeforeOperator; break;
                    case 2: w.Placement = WrapPlacement.AfterOperator; break;
                    default:
                        Notes.Add($"{prefix}WrapConditionMode={mode} is unknown; wrapping before operators");
                        w.Placement = WrapPlacement.BeforeOperator;
                        break;
                }
                int scope = Int(prefix + (w.Placement == WrapPlacement.AfterOperator ? "WrapAfterOperatorMode" : "WrapBeforeOperatorMode"), 1);
                w.Scope = scope == 2 ? WrapScope.TopLevelOnly : WrapScope.AnyOperator;
                return w;
            }

            public SingleLineRule SubquerySingleLine(string prefix) => new SingleLineRule
            {
                Always = Bool(prefix + "AnySubquery", false),
                WhenFitsMargin = Bool(prefix + "WhenRightMarginIsNotExceeded", false),
                ShorterThan = Checked(prefix + "WhenSubqueryIsShorterThanXCharacters"),
                FewerWordsThan = Checked(prefix + "WhenSubqueryContainsLessThanXWords"),
            };

            public SingleLineRule QuerySingleLine(string prefix) => new SingleLineRule
            {
                Always = Bool(prefix + "AnyQuery", false),
                WhenFitsMargin = Bool(prefix + "WhenRightMarginIsNotExceeded", false),
                ShorterThan = Checked(prefix + "WhenQueryIsShorterThanXCharacters"),
                FewerWordsThan = Checked(prefix + "WhenQueryContainsLessThanXWords"),
            };

            public QueryOptions Query(string p, QueryOptions q)
            {
                var sl = q.SelectList;
                sl.BreakBeforeFirstColumn = Bool(p + "SelectList_LineBreakBeforeFirstColumn", sl.BreakBeforeFirstColumn);
                sl.IndentList = Indent(p + "SelectList_IndentColumnList", sl.IndentList);
                sl.Stack = Stack(p + "SelectList_StackColumns", p + "SelectList_StackColumnsMode", sl.Stack);

                q.Into = new ClauseOptions
                {
                    BreakBefore = Bool(p + "Into_LineBreakBeforeInto", q.Into.BreakBefore),
                    BreakAfter = Bool(p + "Into_LineBreakAfterInto", q.Into.BreakAfter),
                    IndentKeyword = Indent(p + "Into_IndentIntoKeyword", q.Into.IndentKeyword),
                    IndentBody = Indent(p + "Into_IndentTable", q.Into.IndentBody),
                };
                q.From = From(p, q.From);
                q.Where = Condition(p + "Where_", "Where", q.Where);
                q.GroupBy = new ListClauseOptions
                {
                    BreakBefore = Bool(p + "GroupBy_LineBreakBeforeGroup", q.GroupBy.BreakBefore),
                    BreakAfter = Bool(p + "GroupBy_LineBreakBeforeGroupByExpression", q.GroupBy.BreakAfter),
                    IndentKeyword = Indent(p + "GroupBy_IndentGroupByPhrase", q.GroupBy.IndentKeyword),
                    IndentBody = Indent(p + "GroupBy_IndentColumnList", q.GroupBy.IndentBody),
                    Stack = Stack(p + "GroupBy_StackColumnsList", p + "GroupBy_StackColumnsListMode", q.GroupBy.Stack),
                };
                q.Having = Condition(p + "Having_", "Having", q.Having);
                q.OrderBy = new ListClauseOptions
                {
                    BreakBefore = Bool(p + "OrderBy_LineBreakBeforeOrder", q.OrderBy.BreakBefore),
                    BreakAfter = Bool(p + "OrderBy_LineBreakAfterBy", q.OrderBy.BreakAfter),
                    IndentKeyword = Indent(p + "OrderBy_IndentOrderByPhrase", q.OrderBy.IndentKeyword),
                    IndentBody = Indent(p + "OrderBy_IndentColumnList", q.OrderBy.IndentBody),
                    Stack = Stack(p + "OrderBy_StackColumnsList", p + "OrderBy_StackColumnsListMode", q.OrderBy.Stack),
                };
                q.Compute = new ClauseOptions
                {
                    BreakBefore = Bool(p + "Compute_LineBreakBeforeCompute", q.Compute.BreakBefore),
                    BreakAfter = Bool(p + "Compute_LineBreakAfterCompute", q.Compute.BreakAfter),
                    IndentKeyword = Indent(p + "Compute_IndentComputeKeyword", q.Compute.IndentKeyword),
                    IndentBody = Indent(p + "Compute_IndentComputeExpression", q.Compute.IndentBody),
                };
                q.For = new ClauseOptions
                {
                    BreakBefore = Bool(p + "ForClause_LineBreakBeforeFor", q.For.BreakBefore),
                    BreakAfter = Bool(p + "ForClause_LineBreakAfterForXml", q.For.BreakAfter),
                    IndentKeyword = Indent(p + "ForClause_IndentForKeyword", q.For.IndentKeyword),
                    IndentBody = Indent(p + "ForClause_IndentForXmlSpecification", q.For.IndentBody),
                };
                q.Option = OptionHints(p, q.Option);

                var c = q.Cte;
                c.BreakAfterWith = Bool(p + "Cte_LineBreakAfterWith", c.BreakAfterWith);
                c.IndentCte = Indent(p + "Cte_IndentCommonTableExpression", c.IndentCte);
                c.BreakBeforeAs = Bool(p + "Cte_LineBreakBeforeAs", c.BreakBeforeAs);
                c.BreakAfterAs = Bool(p + "Cte_LineBreakAfterAs", c.BreakAfterAs);
                c.IndentSubqueryBraces = Indent(p + "Cte_IndentSubqueryBraces", c.IndentSubqueryBraces);
                var cl = c.ColumnList;
                cl.BreakBeforeOpenBrace = Bool(p + "Cte_ColumnList_LineBreakBeforeColumnListOpenBrace", cl.BreakBeforeOpenBrace);
                cl.BreakAfterOpenBrace = Bool(p + "Cte_ColumnList_LineBreakAfterColumnListOpenBrace", cl.BreakAfterOpenBrace);
                cl.BreakBeforeCloseBrace = Bool(p + "Cte_ColumnList_LineBreakBeforeColumnListClosingBrace", cl.BreakBeforeCloseBrace);
                cl.IndentBraces = Indent(p + "Cte_ColumnList_IndentColumnListBraces", cl.IndentBraces);
                cl.IndentList = Indent(p + "Cte_ColumnList_IndentColumnList", cl.IndentList);
                cl.Stack = Stack(p + "Cte_ColumnList_StackColumnList", p + "Cte_ColumnList_StackColumnListMode", cl.Stack);
                return q;
            }

            public FromOptions From(string p, FromOptions f)
            {
                var r = new FromOptions
                {
                    BreakBefore = Bool(p + "From_LineBreakBeforeFrom", f.BreakBefore),
                    BreakAfter = Bool(p + "From_LineBreakAfterFrom", f.BreakAfter),
                    IndentKeyword = Indent(p + "From_IndentFromKeyword", f.IndentKeyword),
                    IndentBody = Indent(p + "From_IndentFromList", f.IndentBody),
                    Stack = Stack(p + "From_StackFromList", p + "From_StackFromListMode", f.Stack),
                };
                var j = f.Joins;
                var jp = p + "From_Join_";
                r.Joins = new JoinOptions
                {
                    BreakBeforeJoin = Bool(jp + "LineBreakBeforeJoin", j.BreakBeforeJoin),
                    BreakAfterJoin = Bool(jp + "LineBreakAfterJoin", j.BreakAfterJoin),
                    BreakBeforeOn = Bool(jp + "LineBreakBeforeOn", j.BreakBeforeOn),
                    BreakAfterOn = Bool(jp + "LineBreakAfterOn", j.BreakAfterOn),
                    JoinIndent = Indent(jp + "IndentJoinKeyword", null)?.Enabled == true ? JoinIndentStyle.Indent : j.JoinIndent,
                    IndentTableAfterJoin = Indent(jp + "IndentTableAfterJoin", j.IndentTableAfterJoin),
                    IndentOnKeyword = Indent(jp + "IndentOnKeyword", j.IndentOnKeyword),
                    IndentOnCondition = Indent(jp + "IndentOnCondition", j.IndentOnCondition),
                    Wrap = Wrap(jp, j.Wrap),
                };
                return r;
            }

            public ConditionClauseOptions Condition(string p, string keyword, ConditionClauseOptions c) => new ConditionClauseOptions
            {
                BreakBefore = Bool(p + "LineBreakBefore" + keyword, c.BreakBefore),
                BreakAfter = Bool(p + "LineBreakAfter" + keyword, c.BreakAfter),
                IndentKeyword = Indent(p + "Indent" + keyword + "Keyword", c.IndentKeyword),
                IndentBody = Indent(p + "Indent" + keyword + "Condition", c.IndentBody),
                Wrap = Wrap(p, c.Wrap),
            };

            public ClauseOptions OptionHints(string p, ClauseOptions o) => new ClauseOptions
            {
                BreakBefore = Bool(p + "OptionHints_LineBreakBeforeOption", o.BreakBefore),
                BreakAfter = Bool(p + "OptionHints_LineBreakAfterOption", o.BreakAfter),
                IndentKeyword = Indent(p + "OptionHints_IndentOptionKeyword", o.IndentKeyword),
                IndentBody = Indent(p + "OptionHints_IndentOptionHints", o.IndentBody),
            };

            public OutputOptions Output(string p, string stackFlag, string stackMode, OutputOptions o) => new OutputOptions
            {
                BreakBefore = Bool(p + "LineBreakBeforeOutput", o.BreakBefore),
                BreakAfter = Bool(p + "LineBreakAfterOutput", o.BreakAfter),
                IndentKeyword = Indent(p + "IndentOutputKeyword", o.IndentKeyword),
                IndentBody = Indent(p + "IndentOutputParameters", o.IndentBody),
                Stack = Stack(p + stackFlag, p + stackMode, o.Stack),
            };

            public ListClauseOptions SetClause(string p, ListClauseOptions o) => new ListClauseOptions
            {
                BreakBefore = Bool(p + "LineBreakBeforeSet", o.BreakBefore),
                BreakAfter = Bool(p + "LineBreakAfterSet", o.BreakAfter),
                IndentKeyword = Indent(p + "IndentSetKeyword", o.IndentKeyword),
                IndentBody = Indent(p + "IndentColumnAssignmentsList", o.IndentBody),
                Stack = Stack(p + "StackColumnAssignmentsList", p + "StackColumnAssignmentsListMode", o.Stack),
            };

            public ListClauseOptions WithOptions(string p, ListClauseOptions o) => new ListClauseOptions
            {
                BreakBefore = Bool(p + "LineBreakBeforeWith", o.BreakBefore),
                BreakAfter = Bool(p + "LineBreakAfterWith", o.BreakAfter),
                IndentKeyword = Indent(p + "IndentWith", o.IndentKeyword),
                IndentBody = Indent(p + "IndentWithOptions", o.IndentBody),
                Stack = Stack(p + "StackWithOptions", p + "StackWithOptionsMode", o.Stack),
            };

            public RoutineBodyOptions Body(string p, string breakAfterAs, RoutineBodyOptions o) => new RoutineBodyOptions
            {
                BreakBeforeAs = Bool(p + "LineBreakBeforeAs", o.BreakBeforeAs),
                BreakAfterAs = Bool(p + breakAfterAs, o.BreakAfterAs),
                IndentAs = Indent(p + "IndentAsKeyword", o.IndentAs),
                IndentBeginEnd = Indent(p + "IndentBeginEndKeywords", o.IndentBeginEnd),
                IndentCode = Indent(p + "IndentCode", o.IndentCode),
            };

            /// <summary>Column lists of INSERT, VIEW and CREATE TABLE share option names under different prefixes.</summary>
            public BraceListOptions ColumnList(string p, BraceListOptions o, string stackModeName) => new BraceListOptions
            {
                BreakBeforeOpenBrace = Bool(p + "LineBreakBeforeOpenBrace", o.BreakBeforeOpenBrace),
                BreakAfterOpenBrace = Bool(p + "LineBreakAfterOpenBrace", o.BreakAfterOpenBrace),
                BreakBeforeCloseBrace = Bool(p + "LineBreakBeforeClosingBrace", o.BreakBeforeCloseBrace),
                IndentBraces = Indent(p + "IndentColumnListBraces", o.IndentBraces),
                IndentList = Indent(p + "IndentColumnList", o.IndentList),
                SpaceBeforeList = Bool(p + "InsertSpaceBeforeColumnsList", o.SpaceBeforeList),
                SpacesWithinBraces = Bool(p + "InsertSpacesWithinColumnsListBraces", o.SpacesWithinBraces),
                Stack = Stack(p + "StackColumnsList", p + stackModeName, o.Stack),
            };

            public ValuesOptions Values(string p, ValuesOptions o) => new ValuesOptions
            {
                BreakBefore = Bool(p + "LineBreakBeforeValues", o.BreakBefore),
                BreakAfter = Bool(p + "LineBreakAfterValues", o.BreakAfter),
                BreakAfterOpenBrace = Bool(p + "LineBreakAfterOpenBrace", o.BreakAfterOpenBrace),
                BreakBeforeCloseBrace = Bool(p + "LineBreakBeforeClosingBrace", o.BreakBeforeCloseBrace),
                IndentKeyword = Indent(p + "IndentValuesKeyword", o.IndentKeyword),
                IndentBraces = Indent(p + "IndentValuesExpressionsListBraces", o.IndentBraces),
                IndentList = Indent(p + "IndentValuesExpressionsList", o.IndentList),
                SpaceAfterValues = Bool(p + "InsertSpaceAfterValuesKeyword", o.SpaceAfterValues),
                SpacesWithinBraces = Bool(p + "InsertSpacesWithinValuesExpressionsListBraces", o.SpacesWithinBraces),
                Stack = Stack(p + "StackValuesExpressionsList", p + "StackValuesExpressionsListMode", o.Stack),
                StackRows = Bool(p + "StackValuesExpressionsRowsList", o.StackRows),
            };
        }
    }
}
