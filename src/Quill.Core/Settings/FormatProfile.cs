using System.Collections.Generic;
using Quill.Core.Json;

namespace Quill.Core.Settings
{
    // The formatting profile. Groups follow the option tree of the old SQL Complete profile editor so
    // that an imported profile (see DevartProfileImporter) maps one to one, but names and JSON shape
    // are Quill's own. Defaults are the common T-SQL style: upper-case keywords, functions and types,
    // trailing commas, spaces, clause keywords flush left with their contents indented one level.
    // LowerCaseLeadingCommas() is the earlier default: lower case, leading commas, tabs.

    public sealed class FormatProfile
    {
        public string Name { get; set; } = "Default";
        public string Description { get; set; } = "";
        public TextOptions Text { get; set; } = new TextOptions();
        public QueryOptions Select { get; set; } = QueryOptions.TopLevelDefaults();
        public SubqueryOptions Subquery { get; set; } = new SubqueryOptions();
        public InsertOptions Insert { get; set; } = new InsertOptions();
        public UpdateOptions Update { get; set; } = new UpdateOptions();
        public DeleteOptions Delete { get; set; } = new DeleteOptions();
        public MergeOptions Merge { get; set; } = new MergeOptions();
        public ExecuteOptions Execute { get; set; } = new ExecuteOptions();
        public DeclareOptions Declare { get; set; } = new DeclareOptions();
        public CaseOptions Case { get; set; } = new CaseOptions();
        public CodeOptions Code { get; set; } = new CodeOptions();
        public RoutineOptions Routine { get; set; } = new RoutineOptions();
        public TriggerOptions Trigger { get; set; } = new TriggerOptions();
        public ViewOptions View { get; set; } = new ViewOptions();
        public CreateTableOptions CreateTable { get; set; } = new CreateTableOptions();
        public UnionOptions Union { get; set; } = new UnionOptions();
        public LabelOptions Labels { get; set; } = new LabelOptions();
        public SpacingOptions Spacing { get; set; } = new SpacingOptions();
        public ListOptions Lists { get; set; } = new ListOptions();
        public TextCaseOptions TextCase { get; set; } = new TextCaseOptions();
        public MiscOptions Misc { get; set; } = new MiscOptions();

        public FormatProfile Clone() => JsonBinder.Read<FormatProfile>(JsonBinder.Write(this));

        /// <summary>
        /// Lower-case keywords, functions and data types, leading commas (",col"), tabs and an 80-column margin;
        /// everything else as the defaults. Quill's built-in style before the defaults moved to the common one
        /// (upper case, trailing commas, spaces).
        /// </summary>
        public static FormatProfile LowerCaseLeadingCommas()
        {
            var p = new FormatProfile();
            p.Text.UseTabs = true;
            p.Text.RightMargin = 80;
            p.Lists.CommaBeforeItem = true;
            p.Lists.NoSpaceAfterLeadingComma = true;
            p.TextCase.Keyword = CaseStyle.Lower;
            p.TextCase.BuiltinFunction = CaseStyle.Lower;
            p.TextCase.DataType = CaseStyle.Lower;
            return p;
        }
    }

    // ---------------------------------------------------------------- shared building blocks

    /// <summary>"Indent by N columns". JSON accepts a bare bool or { enabled, size }.</summary>
    public sealed class Indent : IJsonConvertible
    {
        public Indent() { }
        public Indent(bool enabled, int size = 0) { Enabled = enabled; Size = size; }

        public bool Enabled { get; set; }
        /// <summary>Columns to indent; 0 means the profile's indent size.</summary>
        public int Size { get; set; }

        public static Indent On => new Indent(true);
        public static Indent Off => new Indent(false);

        public int Columns(TextOptions t) => !Enabled ? 0 : Size > 0 ? Size : t.IndentSize;

        public void ReadJson(JsonNode node)
        {
            if (node is JsonBool b) { Enabled = b.Value; Size = 0; return; }
            if (node is JsonNumber n) { Enabled = n.Value > 0; Size = (int)n.Value; return; }
            if (node is JsonObject o)
            {
                if (o["enabled"] is JsonBool e) Enabled = e.Value;
                if (o["size"] is JsonNumber s) Size = (int)s.Value;
            }
        }

        public JsonNode WriteJson()
        {
            if (Size == 0) return JsonBool.Of(Enabled);
            var o = new JsonObject { ["enabled"] = JsonBool.Of(Enabled), ["size"] = new JsonNumber(Size) };
            return o;
        }
    }

    public enum StackMode
    {
        /// <summary>Not stacked: items flow on one line and wrap at the right margin.</summary>
        None,
        /// <summary>One item per line.</summary>
        Simple,
        /// <summary>One item per line, parts aligned into columns.</summary>
        Table,
        /// <summary>All items on one line (wrapped only when the margin is exceeded).</summary>
        SingleLine,
    }

    public enum WrapPlacement { None, BeforeOperator, AfterOperator }

    public enum WrapScope { AnyOperator, TopLevelOnly }

    /// <summary>How AND / OR chains in a condition are broken across lines.</summary>
    public sealed class WrapCondition
    {
        public WrapPlacement Placement { get; set; } = WrapPlacement.BeforeOperator;
        public WrapScope Scope { get; set; } = WrapScope.AnyOperator;
        /// <summary>Only break when the condition would pass the right margin.</summary>
        public bool OnlyWhenExceedsMargin { get; set; }
        /// <summary>Indent conditions inside parentheses one more level.</summary>
        public Indent IndentNested { get; set; } = Indent.Off;

        public static WrapCondition Before(bool nested) => new WrapCondition { Placement = WrapPlacement.BeforeOperator, IndentNested = new Indent(nested) };
        public static WrapCondition NoWrap => new WrapCondition { Placement = WrapPlacement.None };
    }

    /// <summary>When a whole statement or subquery is kept on one line. Any true condition wins.</summary>
    public sealed class SingleLineRule
    {
        public bool Always { get; set; }
        public bool WhenFitsMargin { get; set; }
        /// <summary>Keep on one line when shorter than this many characters (0 = off).</summary>
        public int ShorterThan { get; set; }
        /// <summary>Keep on one line when it has fewer than this many words (0 = off).</summary>
        public int FewerWordsThan { get; set; }

        [JsonIgnore] public bool IsOff => !Always && !WhenFitsMargin && ShorterThan <= 0 && FewerWordsThan <= 0;
    }

    /// <summary>A keyword-led clause: FROM, WHERE, OUTPUT, OPTION, INTO ...</summary>
    public class ClauseOptions
    {
        public bool BreakBefore { get; set; } = true;
        public bool BreakAfter { get; set; }
        public Indent IndentKeyword { get; set; } = Indent.Off;
        public Indent IndentBody { get; set; } = Indent.Off;
    }

    public class ListClauseOptions : ClauseOptions
    {
        public StackMode Stack { get; set; } = StackMode.Simple;
    }

    public class ConditionClauseOptions : ClauseOptions
    {
        public WrapCondition Wrap { get; set; } = WrapCondition.Before(true);
    }

    /// <summary>A parenthesised list such as INSERT columns or procedure parameters.</summary>
    public class BraceListOptions
    {
        public bool BreakBeforeOpenBrace { get; set; }
        public bool BreakAfterOpenBrace { get; set; } = true;
        public bool BreakBeforeCloseBrace { get; set; } = true;
        public Indent IndentBraces { get; set; } = Indent.Off;
        public Indent IndentList { get; set; } = Indent.On;
        public bool SpaceBeforeList { get; set; }
        public bool SpacesWithinBraces { get; set; }
        public StackMode Stack { get; set; } = StackMode.Simple;
    }

    // ---------------------------------------------------------------- text

    public sealed class TextOptions
    {
        public int TabSize { get; set; } = 4;
        public int IndentSize { get; set; } = 4;
        /// <summary>Indent with tab characters ("Keep tabs") instead of spaces.</summary>
        public bool UseTabs { get; set; }
        public int RightMargin { get; set; } = 120;
    }

    // ---------------------------------------------------------------- SELECT

    public sealed class QueryOptions
    {
        public SingleLineRule SingleLine { get; set; } = new SingleLineRule();
        public SelectListOptions SelectList { get; set; } = new SelectListOptions();
        public ClauseOptions Into { get; set; } = new ClauseOptions { BreakBefore = true, BreakAfter = true, IndentBody = Indent.On };
        public FromOptions From { get; set; } = new FromOptions();
        public ConditionClauseOptions Where { get; set; } = new ConditionClauseOptions { BreakAfter = true, IndentBody = Indent.On, Wrap = WrapCondition.Before(true) };
        public ListClauseOptions GroupBy { get; set; } = new ListClauseOptions { BreakAfter = true, IndentBody = Indent.On };
        public ConditionClauseOptions Having { get; set; } = new ConditionClauseOptions { BreakAfter = true, IndentBody = Indent.On, Wrap = WrapCondition.Before(false) };
        public ListClauseOptions OrderBy { get; set; } = new ListClauseOptions { BreakAfter = true, IndentBody = Indent.On };
        /// <summary>COMPUTE ... BY (SQL Server 2008 and older; only parsed when formatting.sqlVersion is 100 or lower).</summary>
        public ClauseOptions Compute { get; set; } = new ClauseOptions();
        public ClauseOptions For { get; set; } = new ClauseOptions();
        public ClauseOptions Option { get; set; } = new ClauseOptions();
        public CteOptions Cte { get; set; } = new CteOptions();

        public static QueryOptions TopLevelDefaults() => new QueryOptions();

        /// <summary>The subquery copy: keywords break, contents stay on the keyword line.</summary>
        public static QueryOptions SubqueryDefaults()
        {
            var q = new QueryOptions();
            q.From = new FromOptions { BreakAfter = false, IndentBody = Indent.Off };
            q.From.Joins.BreakBeforeOn = true;
            q.From.Joins.IndentOnKeyword = Indent.On;
            q.From.Joins.Wrap = WrapCondition.Before(false);
            q.Where = new ConditionClauseOptions { BreakAfter = false, Wrap = WrapCondition.Before(false) };
            q.GroupBy = new ListClauseOptions { BreakAfter = false };
            q.Having = new ConditionClauseOptions { BreakAfter = false, Wrap = WrapCondition.Before(false) };
            q.OrderBy = new ListClauseOptions { BreakAfter = false, Stack = StackMode.None };
            q.Cte.BreakBeforeAs = false;
            q.Cte.BreakAfterAs = false;
            return q;
        }
    }

    public sealed class SelectListOptions
    {
        public bool BreakBeforeFirstColumn { get; set; } = true;
        public Indent IndentList { get; set; } = Indent.On;
        public StackMode Stack { get; set; } = StackMode.Simple;
    }

    public sealed class FromOptions : ListClauseOptions
    {
        public FromOptions()
        {
            BreakBefore = true;
            BreakAfter = true;
            IndentBody = Indent.On;
            Stack = StackMode.Simple;
        }

        public JoinOptions Joins { get; set; } = new JoinOptions();
    }

    public enum JoinIndentStyle
    {
        /// <summary>JOIN lines up with the table it joins.</summary>
        None,
        /// <summary>JOIN is indented one level under the previous table.</summary>
        Indent,
        /// <summary>JOIN is outdented one level.</summary>
        OneLess,
        /// <summary>Each successive JOIN steps one level deeper.</summary>
        Cascade,
    }

    public sealed class JoinOptions
    {
        public bool BreakBeforeJoin { get; set; } = true;
        public bool BreakAfterJoin { get; set; }
        public bool BreakBeforeOn { get; set; }
        public bool BreakAfterOn { get; set; }
        public JoinIndentStyle JoinIndent { get; set; } = JoinIndentStyle.None;
        public Indent IndentTableAfterJoin { get; set; } = Indent.Off;
        public Indent IndentOnKeyword { get; set; } = Indent.Off;
        public Indent IndentOnCondition { get; set; } = Indent.Off;
        public WrapCondition Wrap { get; set; } = WrapCondition.NoWrap;
    }

    public sealed class CteOptions
    {
        public bool BreakAfterWith { get; set; }
        public Indent IndentCte { get; set; } = Indent.Off;
        public bool BreakBeforeAs { get; set; } = true;
        public bool BreakAfterAs { get; set; } = true;
        public Indent IndentSubqueryBraces { get; set; } = Indent.Off;
        public BraceListOptions ColumnList { get; set; } = new BraceListOptions
        {
            BreakAfterOpenBrace = false, BreakBeforeCloseBrace = false, IndentList = Indent.Off,
            SpaceBeforeList = true, Stack = StackMode.None,
        };
    }

    public enum SubqueryKind { ExistsAllAnySome, In, Cte, FromList, Other }

    public sealed class SubqueryOptions
    {
        public bool UseSameAsSelect { get; set; } = true;
        public bool BreakBeforeOpenBrace { get; set; } = true;
        public bool BreakAfterOpenBrace { get; set; } = true;
        public bool BreakBeforeCloseBrace { get; set; } = true;
        public bool BreakAfterCloseBrace { get; set; } = true;
        public Indent IndentSubquery { get; set; } = Indent.On;
        public SingleLineRule SingleLineExistsAllAnySome { get; set; } = new SingleLineRule();
        public SingleLineRule SingleLineIn { get; set; } = new SingleLineRule();
        public SingleLineRule SingleLineCte { get; set; } = new SingleLineRule();
        public SingleLineRule SingleLineFromList { get; set; } = new SingleLineRule();
        public SingleLineRule SingleLineOther { get; set; } = new SingleLineRule();
        /// <summary>Layout used inside subqueries when UseSameAsSelect is off.</summary>
        public QueryOptions Query { get; set; } = QueryOptions.SubqueryDefaults();

        public SingleLineRule SingleLineFor(SubqueryKind kind)
        {
            switch (kind)
            {
                case SubqueryKind.ExistsAllAnySome: return SingleLineExistsAllAnySome;
                case SubqueryKind.In: return SingleLineIn;
                case SubqueryKind.Cte: return SingleLineCte;
                case SubqueryKind.FromList: return SingleLineFromList;
                default: return SingleLineOther;
            }
        }
    }

    // ---------------------------------------------------------------- DML

    public sealed class OutputOptions : ListClauseOptions
    {
        public OutputOptions() { Stack = StackMode.None; }
    }

    public sealed class ValuesOptions
    {
        public bool BreakBefore { get; set; } = true;
        public bool BreakAfter { get; set; } = true;
        public bool BreakAfterOpenBrace { get; set; } = true;
        public bool BreakBeforeCloseBrace { get; set; } = true;
        public Indent IndentKeyword { get; set; } = Indent.Off;
        public Indent IndentBraces { get; set; } = Indent.On;
        public Indent IndentList { get; set; } = Indent.On;
        public bool SpaceAfterValues { get; set; }
        public bool SpacesWithinBraces { get; set; }
        /// <summary>How the expressions inside one row are laid out.</summary>
        public StackMode Stack { get; set; } = StackMode.Simple;
        /// <summary>Put each row on its own line.</summary>
        public bool StackRows { get; set; }
    }

    public sealed class InsertSubqueryOptions
    {
        public SingleLineRule SingleLine { get; set; } = new SingleLineRule();
        public bool BreakBefore { get; set; } = true;
        public Indent IndentSubquery { get; set; } = Indent.On;
    }

    public sealed class InsertOptions
    {
        public bool BreakBeforeInto { get; set; }
        public bool BreakBeforeTable { get; set; }
        public Indent IndentIntoKeyword { get; set; } = Indent.Off;
        public Indent IndentTable { get; set; } = Indent.Off;
        public BraceListOptions Columns { get; set; } = new BraceListOptions { BreakBeforeOpenBrace = true };
        public ValuesOptions Values { get; set; } = new ValuesOptions();
        public InsertSubqueryOptions Subquery { get; set; } = new InsertSubqueryOptions();
        public OutputOptions Output { get; set; } = new OutputOptions { BreakAfter = true, IndentBody = Indent.On };
    }

    public sealed class DmlFromOptions
    {
        public bool UseSameAsSelect { get; set; } = true;
        /// <summary>Used when UseSameAsSelect is off.</summary>
        public FromOptions From { get; set; } = Compact();

        /// <summary>DML FROM: keyword on its own line, list on the same line, ON on its own line.</summary>
        public static FromOptions Compact(bool indentKeyword = false)
        {
            var f = new FromOptions { BreakAfter = false, IndentBody = Indent.Off, Stack = StackMode.None, IndentKeyword = new Indent(indentKeyword) };
            f.Joins.BreakBeforeOn = true;
            f.Joins.IndentOnKeyword = Indent.On;
            f.Joins.Wrap = WrapCondition.Before(false);
            return f;
        }
    }

    public sealed class UpdateOptions
    {
        public bool BreakBeforeTable { get; set; }
        public Indent IndentTable { get; set; } = Indent.Off;
        public ListClauseOptions Set { get; set; } = new ListClauseOptions { BreakAfter = true, IndentBody = Indent.On };
        public DmlFromOptions From { get; set; } = new DmlFromOptions();
        public ConditionClauseOptions Where { get; set; } = new ConditionClauseOptions { BreakAfter = true, IndentBody = Indent.On, Wrap = WrapCondition.Before(false) };
        public OutputOptions Output { get; set; } = new OutputOptions();
        public ClauseOptions Option { get; set; } = new ClauseOptions();
    }

    public sealed class DeleteOptions
    {
        public bool BreakBeforeFrom { get; set; }
        public Indent IndentFromKeyword { get; set; } = Indent.Off;
        public bool BreakBeforeTable { get; set; }
        public Indent IndentTable { get; set; } = Indent.Off;
        public DmlFromOptions From { get; set; } = new DmlFromOptions { UseSameAsSelect = false, From = DmlFromOptions.Compact(indentKeyword: true) };
        public ConditionClauseOptions Where { get; set; } = new ConditionClauseOptions { BreakAfter = true, IndentBody = Indent.On, Wrap = WrapCondition.Before(false) };
        public OutputOptions Output { get; set; } = new OutputOptions();
        public ClauseOptions Option { get; set; } = new ClauseOptions();
    }

    public sealed class MergeOptions
    {
        public MergeTopOptions Top { get; set; } = new MergeTopOptions();
        public bool BreakBeforeInto { get; set; } = true;
        public Indent IndentIntoKeyword { get; set; } = Indent.Off;
        public bool BreakBeforeTable { get; set; }
        public Indent IndentTable { get; set; } = Indent.Off;
        /// <summary>The WITH (HOLDLOCK, ...) hints on the target table.</summary>
        public TableHintOptions Hints { get; set; } = new TableHintOptions();
        public ClauseOptions Using { get; set; } = new ClauseOptions { BreakBefore = false };
        public ConditionClauseOptions On { get; set; } = new ConditionClauseOptions { BreakBefore = true, Wrap = WrapCondition.Before(false), IndentBody = Indent.On };
        public ConditionClauseOptions When { get; set; } = new ConditionClauseOptions { BreakBefore = true, Wrap = WrapCondition.Before(false), IndentBody = Indent.On };
        public ClauseOptions Then { get; set; } = new ClauseOptions { BreakBefore = true, BreakAfter = false, IndentKeyword = Indent.On, IndentBody = Indent.On };
        /// <summary>Format UPDATE SET / INSERT inside WHEN branches with the UPDATE / INSERT groups.</summary>
        public bool UseUpdateAndInsertFormatting { get; set; } = true;
        public OutputOptions Output { get; set; } = new OutputOptions { Stack = StackMode.Simple };
        public ClauseOptions Option { get; set; } = new ClauseOptions();
    }

    /// <summary>MERGE TOP (n) [PERCENT].</summary>
    public sealed class MergeTopOptions
    {
        public bool BreakBeforeTop { get; set; }
        public Indent IndentTop { get; set; } = Indent.Off;
        public bool BreakBeforeOpenBrace { get; set; }
        public bool BreakAfterOpenBrace { get; set; }
        public bool BreakBeforeCloseBrace { get; set; }
        /// <summary>"top (10)" rather than "top(10)".</summary>
        public bool SpaceAfterTop { get; set; } = true;
        public bool SpacesWithinBraces { get; set; }
        public bool BreakBeforePercent { get; set; }
        public Indent IndentPercent { get; set; } = Indent.Off;
    }

    /// <summary>A table hint list: WITH ( hint, ... ).</summary>
    public sealed class TableHintOptions
    {
        public bool BreakBeforeWith { get; set; }
        public Indent IndentWith { get; set; } = Indent.Off;
        public bool BreakBeforeOpenBrace { get; set; }
        public bool BreakAfterOpenBrace { get; set; }
        public bool BreakBeforeCloseBrace { get; set; }
        public Indent IndentBraces { get; set; } = Indent.Off;
        public Indent IndentHints { get; set; } = Indent.Off;
        /// <summary>"with (holdlock)" rather than "with(holdlock)".</summary>
        public bool SpaceBeforeHints { get; set; } = true;
        public bool SpacesWithinBraces { get; set; }
    }

    // ---------------------------------------------------------------- procedural code

    public sealed class ExecuteOptions
    {
        public bool BreakBeforeParameters { get; set; } = true;
        public Indent IndentParameters { get; set; } = Indent.On;
        public StackMode Stack { get; set; } = StackMode.Simple;
    }

    public sealed class CursorOptions
    {
        public SingleLineRule SingleLine { get; set; } = new SingleLineRule();
        public bool BreakBeforeCursor { get; set; }
        public bool BreakBeforeFor { get; set; }
        public bool BreakBeforeSelect { get; set; } = true;
        public Indent IndentSelect { get; set; } = Indent.Off;
    }

    public sealed class DeclareOptions
    {
        /// <summary>
        /// Keep the first declaration on the DECLARE line and line the rest up under it
        /// ("declare @a int" / "        ,@b int"). Overrides BreakAfterDeclare and IndentDeclarations.
        /// Quill's own option; SQL Complete always used BreakAfterDeclare.
        /// </summary>
        public bool KeepFirstOnDeclareLine { get; set; } = true;
        public bool BreakAfterDeclare { get; set; } = true;
        public Indent IndentDeclarations { get; set; } = Indent.On;
        public bool BreakBeforeTableKeyword { get; set; }
        public StackMode Stack { get; set; } = StackMode.Simple;
        public CursorOptions Cursor { get; set; } = new CursorOptions();
    }

    public sealed class CaseOptions
    {
        /// <summary>Put CASE on its own line when it is the right-hand side of = (SET @x = CASE ...).</summary>
        public bool BreakBeforeCaseInRightOperand { get; set; } = true;
        public Indent IndentCase { get; set; } = Indent.On;
        public bool BreakBeforeInput { get; set; }
        public bool BreakBeforeWhen { get; set; } = true;
        public Indent IndentWhen { get; set; } = Indent.On;
        public WrapCondition Wrap { get; set; } = WrapCondition.Before(true);
        public bool BreakBeforeThen { get; set; }
        public Indent IndentThen { get; set; } = Indent.Off;
        public bool BreakAfterThen { get; set; } = true;
        public Indent IndentResult { get; set; } = Indent.On;
        public bool BreakBeforeEnd { get; set; } = true;
    }

    public sealed class BlockOptions
    {
        public bool BlankLinesAround { get; set; }
        public bool BreakBeforeBeginCatch { get; set; } = true;
        public Indent IndentCode { get; set; } = Indent.On;
    }

    public sealed class IfOptions
    {
        public bool BlankLinesAround { get; set; } = true;
        public bool BreakAfterCondition { get; set; } = true;
        public bool BreakBeforeElse { get; set; } = true;
        public bool BreakAfterElse { get; set; } = true;
        /// <summary>Keep "else if" together on one line instead of nesting the IF under ELSE.</summary>
        public bool KeepElseIfTogether { get; set; } = true;
        public Indent IndentBeginEnd { get; set; } = Indent.Off;
        public Indent IndentCode { get; set; } = Indent.On;
        public WrapCondition Wrap { get; set; } = WrapCondition.Before(false);
    }

    public sealed class WhileOptions
    {
        public bool BlankLinesAround { get; set; }
        public bool BreakAfterCondition { get; set; } = true;
        public Indent IndentBeginEnd { get; set; } = Indent.Off;
        public Indent IndentCode { get; set; } = Indent.On;
        public WrapCondition Wrap { get; set; } = WrapCondition.Before(false);
    }

    public sealed class CodeOptions
    {
        /// <summary>Indent the statements between BEGIN TRAN and COMMIT / ROLLBACK.</summary>
        public bool IndentTransactionBody { get; set; } = true;
        public BlockOptions Blocks { get; set; } = new BlockOptions();
        public IfOptions If { get; set; } = new IfOptions();
        public WhileOptions While { get; set; } = new WhileOptions();
    }

    public sealed class RoutineParameterOptions : BraceListOptions
    {
        public RoutineParameterOptions()
        {
            BreakBeforeOpenBrace = true;
            BreakAfterOpenBrace = true;
            BreakBeforeCloseBrace = true;
            IndentList = Indent.On;
            Stack = StackMode.Simple;
        }

        public bool SpaceWithinEmptyBraces { get; set; }
    }

    public sealed class RoutineBodyOptions
    {
        public bool BreakBeforeAs { get; set; } = true;
        public bool BreakAfterAs { get; set; } = true;
        public Indent IndentAs { get; set; } = Indent.Off;
        public Indent IndentBeginEnd { get; set; } = Indent.Off;
        public Indent IndentCode { get; set; } = Indent.Off;
    }

    public sealed class RoutineOptions
    {
        public RoutineParameterOptions Parameters { get; set; } = new RoutineParameterOptions();
        public ListClauseOptions With { get; set; } = new ListClauseOptions { BreakBefore = false, Stack = StackMode.None };
        public bool BreakBeforeReturns { get; set; } = true;
        public bool BreakBeforeReturnsTable { get; set; }
        public RoutineBodyOptions Body { get; set; } = new RoutineBodyOptions();
    }

    public sealed class TriggerOptions
    {
        public ClauseOptions On { get; set; } = new ClauseOptions { BreakBefore = true };
        public ListClauseOptions With { get; set; } = new ListClauseOptions { BreakBefore = false, Stack = StackMode.None };
        /// <summary>Line break before FOR / AFTER / INSTEAD OF.</summary>
        public bool BreakBeforeType { get; set; } = true;
        public Indent IndentType { get; set; } = Indent.Off;
        /// <summary>Line break between FOR / AFTER / INSTEAD OF and the first event (INSERT, UPDATE, ...).</summary>
        public bool BreakBeforeFirstEvent { get; set; }
        public Indent IndentEvents { get; set; } = Indent.Off;
        public StackMode StackEvents { get; set; } = StackMode.None;
        public RoutineBodyOptions Body { get; set; } = new RoutineBodyOptions { IndentCode = Indent.On };
    }

    public sealed class ViewOptions
    {
        public BraceListOptions Columns { get; set; } = new BraceListOptions { SpaceBeforeList = true };
        public SingleLineRule SingleLine { get; set; } = new SingleLineRule();
        public bool BreakBeforeAs { get; set; } = true;
        public bool BreakAfterAs { get; set; } = true;
        public Indent IndentAs { get; set; } = Indent.Off;
        public Indent IndentQuery { get; set; } = Indent.Off;
    }

    public sealed class CreateTableOptions
    {
        public bool BlankLinesAround { get; set; } = true;
        public BraceListOptions Columns { get; set; } = new BraceListOptions { BreakBeforeOpenBrace = true };
        /// <summary>ON filegroup, TEXTIMAGE_ON, FILESTREAM_ON and WITH (...) after the column list.</summary>
        public StorageOptions Storage { get; set; } = new StorageOptions();
    }

    public sealed class StorageOptions
    {
        /// <summary>Line break between the column list's closing brace and the first storage option.</summary>
        public bool BreakBefore { get; set; }
        public Indent IndentOptions { get; set; } = Indent.Off;
        /// <summary>Simple: one option per line; None / SingleLine: on one line, wrapped at the right margin.</summary>
        public StackMode Stack { get; set; } = StackMode.None;
    }

    public sealed class UnionOptions
    {
        public bool BreakBefore { get; set; } = true;
        public bool BreakAfter { get; set; } = true;
        public Indent IndentKeyword { get; set; } = Indent.Off;
        public Indent IndentQuery { get; set; } = Indent.Off;
    }

    public enum LabelIndent
    {
        /// <summary>At the indentation of the code around it.</summary>
        AsCode,
        /// <summary>One indent level less than the code around it.</summary>
        OneLevelLess,
        /// <summary>In the first column.</summary>
        LeftmostColumn,
    }

    public sealed class LabelOptions
    {
        public bool BlankLinesAround { get; set; }
        /// <summary>Off: the statement after a label stays on the label's line.</summary>
        public bool BreakAfterLabel { get; set; } = true;
        /// <summary>Where a GOTO label (ErrorHandler:) goes relative to the code around it.</summary>
        public LabelIndent IndentStyle { get; set; } = LabelIndent.OneLevelLess;
    }

    // ---------------------------------------------------------------- spacing, lists, case

    public enum OperatorSpacing { Insert, Ignore, Trim }

    public sealed class SpacingOptions
    {
        public bool SpaceBeforeComma { get; set; }
        public bool SpaceAfterComma { get; set; } = true;
        public bool SpaceBeforeDot { get; set; }
        public bool SpaceAfterDot { get; set; }
        public bool SpaceAroundScopeOperator { get; set; }
        public OperatorSpacing BinaryOperators { get; set; } = OperatorSpacing.Insert;
        public bool SpaceBeforeArgumentList { get; set; }
        public bool SpacesWithinArgumentBraces { get; set; }
        public bool SpaceWithinEmptyArgumentBraces { get; set; }
    }

    public sealed class ListOptions
    {
        /// <summary>Leading-comma style for stacked lists.</summary>
        public bool CommaBeforeItem { get; set; }
        /// <summary>No space between a leading comma and its item (",col" rather than ", col").</summary>
        public bool NoSpaceAfterLeadingComma { get; set; }
        /// <summary>
        /// With <see cref="CommaBeforeItem"/>: when a list is stacked and its first item starts a line, put the
        /// width of the comma (and the space after it) in front of that item, so it lines up with the items after
        /// their commas.
        /// </summary>
        public bool AlignFirstItem { get; set; }

        /// <summary>The spaces in front of a stacked list's first item (<see cref="AlignFirstItem"/>), or "".</summary>
        public string FirstItemPad() => CommaBeforeItem && AlignFirstItem ? (NoSpaceAfterLeadingComma ? " " : "  ") : "";
    }

    public enum CaseStyle
    {
        DoNotChange,
        Upper,
        Lower,
        /// <summary>First letter upper, rest lower.</summary>
        InitialCaps,
        /// <summary>Each word capitalised (uses the dictionary to find word boundaries).</summary>
        InitialCapsEachWord,
        /// <summary>Identifiers: as stored in the database (needs metadata, otherwise unchanged).
        /// Aliases: as written where the alias is declared.</summary>
        AsDeclared,
    }

    public sealed class TextCaseOptions
    {
        public CaseStyle Keyword { get; set; } = CaseStyle.Upper;
        public CaseStyle BuiltinFunction { get; set; } = CaseStyle.Upper;
        public CaseStyle DataType { get; set; } = CaseStyle.Upper;
        public CaseStyle Identifier { get; set; } = CaseStyle.DoNotChange;
        public CaseStyle Variable { get; set; } = CaseStyle.DoNotChange;
        public CaseStyle Alias { get; set; } = CaseStyle.AsDeclared;
        /// <summary>Apply case rules to [bracketed] names too.</summary>
        public bool ApplyToQuotedIdentifiers { get; set; } = true;
    }

    public sealed class MiscOptions
    {
        public bool BlankLineAfterGo { get; set; } = true;
        /// <summary>Blank lines kept between statements (extra ones are removed).</summary>
        public int MaxBlankLinesBetweenStatements { get; set; } = 1;
        public string NoFormatStartTag { get; set; } = "noformat";
        public string NoFormatEndTag { get; set; } = "endnoformat";
    }
}
