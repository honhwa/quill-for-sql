using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>
    /// Labels and descriptions for the options. A label is made from the property name ("BreakBeforeOn" becomes
    /// "Line break before ON"), unless a better one is listed here; a description is the property's doc comment
    /// from Quill.Core, else a generic one for that kind of option.
    /// </summary>
    public static class OptionText
    {
        // ---------------------------------------------------------------- sections and groups

        /// <summary>Section order in the list: the everyday ones first.</summary>
        public static readonly string[] SectionOrder =
        {
            "Text", "TextCase", "Lists", "Spacing", "Select", "Subquery", "Insert", "Update", "Delete", "Merge",
            "Case", "Execute", "Declare", "Code", "Routine", "Trigger", "View", "CreateTable", "Union", "Labels", "Misc",
        };

        private static readonly Dictionary<string, string> Sections = new Dictionary<string, string>
        {
            ["Text"] = "Indentation and margins",
            ["Select"] = "SELECT",
            ["Subquery"] = "Subqueries",
            ["Insert"] = "INSERT",
            ["Update"] = "UPDATE",
            ["Delete"] = "DELETE",
            ["Merge"] = "MERGE",
            ["Execute"] = "EXEC",
            ["Declare"] = "DECLARE",
            ["Case"] = "CASE",
            ["Code"] = "Control flow",
            ["Routine"] = "Procedures and functions",
            ["Trigger"] = "Triggers",
            ["View"] = "Views",
            ["CreateTable"] = "CREATE TABLE",
            ["Union"] = "UNION, EXCEPT, INTERSECT",
            ["Labels"] = "GOTO labels",
            ["Spacing"] = "Spaces",
            ["Lists"] = "Commas",
            ["TextCase"] = "Letter case",
            ["Misc"] = "Other",
        };

        private static readonly Dictionary<string, string> SectionDescriptions = new Dictionary<string, string>
        {
            ["Text"] = "Tabs or spaces, the indent size and where long lines wrap.",
            ["Select"] = "Top-level queries. Subqueries use these too unless Subqueries says otherwise.",
            ["Subquery"] = "Queries in parentheses: EXISTS and IN, derived tables, CTE bodies.",
            ["Code"] = "BEGIN ... END, IF / ELSE, WHILE and transactions.",
            ["Routine"] = "CREATE / ALTER PROCEDURE and FUNCTION.",
            ["Union"] = "Queries combined with UNION, EXCEPT or INTERSECT.",
            ["Labels"] = "GOTO targets such as ErrorHandler:",
            ["Lists"] = "Where commas go in lists that are one item per line.",
            ["TextCase"] = "Upper or lower case for keywords, functions, types and names.",
        };

        private static readonly Dictionary<string, string> Groups = new Dictionary<string, string>
        {
            ["SingleLine"] = "Keep on one line",
            ["SelectList"] = "Column list",
            ["Into"] = "INTO",
            ["From"] = "FROM",
            ["Joins"] = "JOINs",
            ["Where"] = "WHERE",
            ["GroupBy"] = "GROUP BY",
            ["Having"] = "HAVING",
            ["OrderBy"] = "ORDER BY",
            ["Compute"] = "COMPUTE",
            ["For"] = "FOR XML / JSON",
            ["Option"] = "OPTION (query hints)",
            ["Cte"] = "WITH (common table expressions)",
            ["ColumnList"] = "Column list",
            ["Wrap"] = "AND / OR",
            ["Query"] = "Inside subqueries",
            ["SingleLineExistsAllAnySome"] = "Keep on one line: EXISTS, ALL, ANY, SOME",
            ["SingleLineIn"] = "Keep on one line: IN (...)",
            ["SingleLineCte"] = "Keep on one line: CTE bodies",
            ["SingleLineFromList"] = "Keep on one line: derived tables",
            ["SingleLineOther"] = "Keep on one line: other subqueries",
            ["Columns"] = "Column list",
            ["Values"] = "VALUES",
            ["Output"] = "OUTPUT",
            ["Set"] = "SET",
            ["Top"] = "TOP",
            ["Hints"] = "Table hints",
            ["Using"] = "USING",
            ["On"] = "ON",
            ["When"] = "WHEN",
            ["Then"] = "THEN",
            ["Cursor"] = "Cursors",
            ["Blocks"] = "BEGIN ... END",
            ["If"] = "IF / ELSE",
            ["While"] = "WHILE",
            ["Parameters"] = "Parameters",
            ["With"] = "WITH options",
            ["Body"] = "Body (AS, BEGIN ... END)",
            ["Storage"] = "Storage options",
        };

        public static string GroupLabel(OptionGroup parent, PropertyInfo p)
        {
            if (parent == null) return Sections.TryGetValue(p.Name, out var s) ? s : Humanize(p.Name);
            if (p.PropertyType == typeof(QueryOptions) && p.Name == "Query") return "Inside subqueries";
            if (p.PropertyType == typeof(InsertSubqueryOptions)) return "INSERT ... SELECT";
            if (p.PropertyType == typeof(FromOptions) && p.DeclaringType == typeof(DmlFromOptions)) return "FROM, when not the same as SELECT";
            if (p.PropertyType == typeof(CreateTableOptions)) return "CREATE TABLE";
            if (p.DeclaringType == typeof(CreateTableOptions) && p.Name == "Columns") return "Columns";
            return Groups.TryGetValue(p.Name, out var g) ? g : Humanize(p.Name);
        }

        public static string GroupDescription(PropertyInfo p)
        {
            if (p.DeclaringType == typeof(FormatProfile)) return SectionDescriptions.TryGetValue(p.Name, out var s) ? s : null;
            if (p.PropertyType == typeof(QueryOptions) && p.Name == "Query")
                return "Used inside subqueries when \"Lay out subqueries like SELECT\" is off.";
            if (p.PropertyType == typeof(SingleLineRule)) return "Any rule that is on keeps it on one line.";
            if (p.PropertyType == typeof(FromOptions) && p.DeclaringType == typeof(DmlFromOptions))
                return "Used when \"Same layout as SELECT\" is off.";
            return null;
        }

        // ---------------------------------------------------------------- options

        /// <summary>Labels by "Type.Property", for names that mean something else in that type.</summary>
        private static readonly Dictionary<string, string> TypedLabels = new Dictionary<string, string>
        {
            ["UnionOptions.BreakBefore"] = "Line break before UNION",
            ["UnionOptions.BreakAfter"] = "Line break after UNION",
            ["UnionOptions.IndentKeyword"] = "Indent UNION",
            ["UnionOptions.IndentQuery"] = "Indent the queries",
            ["InsertSubqueryOptions.BreakBefore"] = "Line break before the SELECT",
            ["InsertSubqueryOptions.IndentSubquery"] = "Indent the SELECT",
            ["StorageOptions.BreakBefore"] = "Line break before the storage options",
            ["StorageOptions.Stack"] = "Layout of the options",
            ["ValuesOptions.BreakBefore"] = "Line break before VALUES",
            ["ValuesOptions.BreakAfter"] = "Line break after VALUES",
            ["ValuesOptions.IndentKeyword"] = "Indent VALUES",
            ["ValuesOptions.IndentList"] = "Indent the values",
            ["ValuesOptions.Stack"] = "Layout inside a row",
            ["SelectListOptions.IndentList"] = "Indent the columns",
            ["SelectListOptions.Stack"] = "Layout of the columns",
            ["ExecuteOptions.Stack"] = "Layout of the parameters",
            ["DeclareOptions.Stack"] = "Layout of the variables",
            ["SubqueryOptions.UseSameAsSelect"] = "Lay out subqueries like SELECT",
            ["DmlFromOptions.UseSameAsSelect"] = "Same layout as SELECT",
            ["CreateTableOptions.BlankLinesAround"] = "Blank lines around CREATE TABLE",
            ["TextCaseOptions.Keyword"] = "Keywords",
            ["TextCaseOptions.BuiltinFunction"] = "Built-in functions",
            ["TextCaseOptions.DataType"] = "Data types",
            ["TextCaseOptions.Identifier"] = "Names (tables, columns ...)",
            ["TextCaseOptions.Variable"] = "Variables",
            ["TextCaseOptions.Alias"] = "Aliases",
        };

        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            ["TabSize"] = "Tab size",
            ["IndentSize"] = "Indent size",
            ["UseTabs"] = "Indent with tabs",
            ["RightMargin"] = "Right margin",
            ["Always"] = "Always",
            ["WhenFitsMargin"] = "When it fits in the right margin",
            ["ShorterThan"] = "When shorter than (characters)",
            ["FewerWordsThan"] = "When it has fewer words than",
            ["BreakBefore"] = "Line break before the keyword",
            ["BreakAfter"] = "Line break after the keyword",
            ["IndentKeyword"] = "Indent the keyword",
            ["IndentBody"] = "Indent the contents",
            ["Stack"] = "Layout of the list",
            ["Placement"] = "Line breaks at AND / OR",
            ["Scope"] = "Break at",
            ["OnlyWhenExceedsMargin"] = "Only past the right margin",
            ["IndentNested"] = "Indent conditions in parentheses",
            ["SpaceBeforeList"] = "Space before the list",
            ["SpacesWithinBraces"] = "Spaces inside the parentheses",
            ["SpaceWithinEmptyBraces"] = "Space inside empty parentheses",
            ["IndentBraces"] = "Indent the parentheses",
            ["IndentList"] = "Indent the list",
            ["BreakBeforeFirstColumn"] = "Line break before the first column",
            ["JoinIndent"] = "JOIN indentation",
            ["IndentTableAfterJoin"] = "Indent the table after JOIN",
            ["IndentOnCondition"] = "Indent the ON condition",
            ["IndentCte"] = "Indent each CTE",
            ["IndentSubqueryBraces"] = "Indent the parentheses",
            ["IndentSubquery"] = "Indent the subquery",
            ["SpaceAfterValues"] = "Space after VALUES",
            ["StackRows"] = "Each row on its own line",
            ["BreakBeforeTable"] = "Line break before the table name",
            ["IndentTable"] = "Indent the table name",
            ["UseUpdateAndInsertFormatting"] = "Format WHEN branches like UPDATE and INSERT",
            ["IndentHints"] = "Indent the hints",
            ["SpaceBeforeHints"] = "Space before the hint list",
            ["BreakBeforeParameters"] = "Line break before the parameters",
            ["IndentParameters"] = "Indent the parameters",
            ["IndentSelect"] = "Indent the SELECT",
            ["KeepFirstOnDeclareLine"] = "First variable on the DECLARE line",
            ["IndentDeclarations"] = "Indent the variables",
            ["BreakBeforeTableKeyword"] = "Line break before TABLE",
            ["BreakBeforeCaseInRightOperand"] = "Line break before CASE after =",
            ["BreakBeforeInput"] = "Line break before the input expression",
            ["IndentResult"] = "Indent the result",
            ["BlankLinesAround"] = "Blank lines around",
            ["IndentCode"] = "Indent the code",
            ["BreakAfterCondition"] = "Line break after the condition",
            ["KeepElseIfTogether"] = "Keep ELSE IF on one line",
            ["IndentBeginEnd"] = "Indent BEGIN / END",
            ["IndentTransactionBody"] = "Indent statements inside a transaction",
            ["BreakBeforeReturnsTable"] = "Line break before RETURNS TABLE",
            ["BreakBeforeType"] = "Line break before FOR / AFTER / INSTEAD OF",
            ["IndentType"] = "Indent FOR / AFTER / INSTEAD OF",
            ["BreakBeforeFirstEvent"] = "Line break before the first event",
            ["IndentEvents"] = "Indent the events",
            ["StackEvents"] = "Layout of the events",
            ["IndentQuery"] = "Indent the query",
            ["IndentOptions"] = "Indent the options",
            ["BreakAfterLabel"] = "Line break after a label",
            ["IndentStyle"] = "Label position",
            ["SpaceAroundScopeOperator"] = "Spaces around ::",
            ["BinaryOperators"] = "Spaces around operators",
            ["SpaceBeforeArgumentList"] = "Space before function arguments",
            ["SpacesWithinArgumentBraces"] = "Spaces inside function parentheses",
            ["SpaceWithinEmptyArgumentBraces"] = "Space inside empty function parentheses",
            ["CommaBeforeItem"] = "Leading commas",
            ["NoSpaceAfterLeadingComma"] = "No space after a leading comma",
            ["AlignFirstItem"] = "Line up the first item with the rest",
            ["ApplyToQuotedIdentifiers"] = "Also [bracketed] names",
            ["BlankLineAfterGo"] = "Blank line after GO",
            ["MaxBlankLinesBetweenStatements"] = "Blank lines kept between statements",
            ["NoFormatStartTag"] = "Start of a no-format region",
            ["NoFormatEndTag"] = "End of a no-format region",
        };

        /// <summary>Descriptions for options without a doc comment of their own.</summary>
        private static readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>
        {
            ["IndentSize"] = "Columns per indent level.",
            ["RightMargin"] = "Lists and conditions that are set to wrap break here.",
            ["BreakBefore"] = "Start the clause on its own line.",
            ["BreakAfter"] = "Put what follows the keyword on the next line.",
            ["IndentKeyword"] = "Indent the keyword relative to the statement.",
            ["IndentBody"] = "Indent what follows the keyword.",
            ["Placement"] = "Where AND / OR go when a condition is spread over lines.",
            ["Scope"] = "Break at every AND / OR, or only at those outside parentheses.",
            ["ShorterThan"] = "0 turns this rule off.",
            ["FewerWordsThan"] = "0 turns this rule off.",
            ["Always"] = "Never spread it over lines.",
            ["CommaBeforeItem"] = "Commas start each line (,Name) instead of ending the one before (Name,).",
            ["AlignFirstItem"] = "With leading commas, a list on several lines gets a space (two with a space after the comma) before its first item, so every item starts in the same column.",
            ["JoinIndent"] = "Where JOIN goes relative to the table before it.",
            ["Keyword"] = "SELECT, FROM, WHERE ...",
            ["BuiltinFunction"] = "GETDATE, ISNULL, COUNT ...",
            ["DataType"] = "INT, VARCHAR, DATETIME2 ...",
            ["NoFormatStartTag"] = "Text between comments with these tags (-- noformat ... -- endnoformat) is left as written.",
            ["NoFormatEndTag"] = "Text between comments with these tags (-- noformat ... -- endnoformat) is left as written.",
            ["SubqueryOptions.UseSameAsSelect"] = "On: subqueries follow the SELECT settings. Off: they follow \"Inside subqueries\" below.",
            ["DmlFromOptions.UseSameAsSelect"] = "On: this FROM follows the SELECT settings. Off: it follows the settings below.",
        };

        private static readonly Dictionary<Type, Dictionary<string, string>> EnumLabels = new Dictionary<Type, Dictionary<string, string>>
        {
            [typeof(StackMode)] = new Dictionary<string, string>
            {
                ["None"] = "Flow and wrap", ["Simple"] = "One per line", ["Table"] = "One per line, aligned", ["SingleLine"] = "All on one line",
            },
            [typeof(WrapPlacement)] = new Dictionary<string, string>
            {
                ["None"] = "No line breaks", ["BeforeOperator"] = "Before AND / OR", ["AfterOperator"] = "After AND / OR",
            },
            [typeof(WrapScope)] = new Dictionary<string, string>
            {
                ["AnyOperator"] = "Every AND / OR", ["TopLevelOnly"] = "Only outside parentheses",
            },
            [typeof(JoinIndentStyle)] = new Dictionary<string, string>
            {
                ["None"] = "Under the table", ["Indent"] = "Indented", ["OneLess"] = "One level out", ["Cascade"] = "Cascading",
            },
            [typeof(OperatorSpacing)] = new Dictionary<string, string>
            {
                ["Insert"] = "Add spaces", ["Ignore"] = "Leave as written", ["Trim"] = "Remove spaces",
            },
            [typeof(CaseStyle)] = new Dictionary<string, string>
            {
                ["DoNotChange"] = "As written", ["Upper"] = "UPPER", ["Lower"] = "lower", ["InitialCaps"] = "Initial caps",
                ["InitialCapsEachWord"] = "Each Word Capitalized", ["AsDeclared"] = "As declared",
            },
            [typeof(LabelIndent)] = new Dictionary<string, string>
            {
                ["AsCode"] = "With the code", ["OneLevelLess"] = "One level out", ["LeftmostColumn"] = "First column",
            },
        };

        private static readonly Dictionary<string, (int Min, int Max)> Ranges = new Dictionary<string, (int, int)>
        {
            ["TabSize"] = (1, 16),
            ["IndentSize"] = (1, 16),
            ["RightMargin"] = (20, 500),
            ["ShorterThan"] = (0, 2000),
            ["FewerWordsThan"] = (0, 200),
            ["MaxBlankLinesBetweenStatements"] = (0, 10),
        };

        internal static void Describe(OptionDef def, IDocSource docs)
        {
            var p = def.Property;
            string typed = p.DeclaringType.Name + "." + p.Name;
            string owner = OwnerTypeName(def) + "." + p.Name;
            def.Label = TypedLabels.TryGetValue(owner, out var l) ? l
                : TypedLabels.TryGetValue(typed, out l) ? l
                : Labels.TryGetValue(p.Name, out l) ? l
                : Humanize(p.Name);
            def.Description = docs.Property(p)
                ?? (Descriptions.TryGetValue(owner, out var d) ? d : null)
                ?? (Descriptions.TryGetValue(typed, out d) ? d : null)
                ?? (Descriptions.TryGetValue(p.Name, out d) ? d : null)
                ?? (def.Kind == OptionKind.Enum && p.Name.StartsWith("Stack", StringComparison.Ordinal) ? StackDescription : null);
            if (def.Kind == OptionKind.Int)
            {
                var r = Ranges.TryGetValue(p.Name, out var range) ? range : (0, 1000);
                def.Min = r.Item1;
                def.Max = r.Item2;
            }
            if (def.Kind == OptionKind.Indent)
            {
                def.Min = 0;
                def.Max = 16;
            }
            if (def.Kind == OptionKind.Enum) def.Choices = Choices(p.PropertyType, docs);
        }

        private const string StackDescription = "Flowing and wrapped at the right margin, one per line, one per line in aligned columns, or all on one line.";

        /// <summary>The type that holds the option as the profile nests it (FromOptions for an inherited ClauseOptions.BreakBefore).</summary>
        private static string OwnerTypeName(OptionDef def) =>
            def.Chain.Length >= 2 ? def.Chain[def.Chain.Length - 2].PropertyType.Name : nameof(FormatProfile);

        public static IReadOnlyList<EnumChoice> Choices(Type enumType, IDocSource docs)
        {
            EnumLabels.TryGetValue(enumType, out var labels);
            var list = new List<EnumChoice>();
            foreach (var name in Enum.GetNames(enumType))
            {
                string label = labels != null && labels.TryGetValue(name, out var l) ? l : Humanize(name);
                list.Add(new EnumChoice(Enum.Parse(enumType, name), label, docs?.EnumValue(enumType, name)));
            }
            return list;
        }

        // ---------------------------------------------------------------- names to words

        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "On", "As", "Join", "Into", "Top", "With", "Else", "If", "Values", "Case", "When", "Then", "End", "Returns",
            "Percent", "Using", "Set", "From", "Where", "Begin", "Catch", "Go", "Declare", "Cursor", "For", "Select",
            "Output", "Option", "Having", "Union", "Exists", "Exec", "Merge", "Insert", "Update", "Delete", "And", "Or",
        };

        /// <summary>"BreakBeforeOpenBrace" to "Line break before the opening parenthesis".</summary>
        public static string Humanize(string name)
        {
            var words = SplitWords(name);
            var text = string.Join(" ", words.Select(w => Keywords.Contains(w) ? w.ToUpperInvariant() : w.ToLowerInvariant()));
            text = " " + text + " ";
            text = text.Replace(" open brace ", " the opening parenthesis ")
                       .Replace(" close brace ", " the closing parenthesis ")
                       .Replace(" braces ", " parentheses ")
                       .Replace(" brace ", " parenthesis ")
                       .Replace(" spaces within ", " spaces inside ")
                       .Replace(" space within ", " space inside ")
                       .Replace(" BEGIN END ", " BEGIN / END ");
            if (text.StartsWith(" break ", StringComparison.Ordinal)) text = " line" + text;
            text = text.Trim();
            return text.Length == 0 ? name : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }

        private static List<string> SplitWords(string name)
        {
            var words = new List<string>();
            var sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool boundary = i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])));
                if (boundary && sb.Length > 0)
                {
                    words.Add(sb.ToString());
                    sb.Clear();
                }
                sb.Append(c);
            }
            if (sb.Length > 0) words.Add(sb.ToString());
            return words;
        }
    }
}
