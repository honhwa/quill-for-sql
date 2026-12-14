using System.Collections.Generic;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>Starting points for a new profile.</summary>
    public static class ProfileTemplates
    {
        public sealed class Template
        {
            public Template(string title, string description, FormatProfile profile)
            {
                Title = title;
                Description = description;
                Profile = profile;
            }

            public string Title { get; }
            public string Description { get; }
            public FormatProfile Profile { get; }
        }

        public static IReadOnlyList<Template> All => new[]
        {
            new Template("Quill default", "Leading commas, lower-case keywords, clauses flush left with their contents indented.", new FormatProfile()),
            new Template("Upper case, trailing commas", "SELECT, FROM and built-in functions in upper case; commas at the end of each line; spaces instead of tabs.", UpperTrailing()),
            new Template("Compact", "Columns and conditions stay on the keyword's line and wrap at the right margin.", Compact()),
        };

        private static FormatProfile UpperTrailing()
        {
            var p = new FormatProfile();
            p.TextCase.Keyword = CaseStyle.Upper;
            p.TextCase.BuiltinFunction = CaseStyle.Upper;
            p.TextCase.DataType = CaseStyle.Upper;
            p.Lists.CommaBeforeItem = false;
            p.Text.UseTabs = false;
            return p;
        }

        private static FormatProfile Compact()
        {
            var p = new FormatProfile();
            p.Text.UseTabs = false;
            p.Text.RightMargin = 120;
            foreach (var q in new[] { p.Select, p.Subquery.Query })
            {
                q.SelectList.BreakBeforeFirstColumn = false;
                q.SelectList.Stack = StackMode.None;
                q.From.BreakAfter = false;
                q.From.IndentBody = Indent.Off;
                q.Where.BreakAfter = false;
                q.Where.IndentBody = Indent.Off;
                q.Where.Wrap = WrapCondition.Before(false);
                q.Where.Wrap.OnlyWhenExceedsMargin = true;
                q.GroupBy.BreakAfter = false;
                q.GroupBy.IndentBody = Indent.Off;
                q.GroupBy.Stack = StackMode.None;
                q.OrderBy.BreakAfter = false;
                q.OrderBy.IndentBody = Indent.Off;
                q.OrderBy.Stack = StackMode.None;
            }
            p.Code.If.BlankLinesAround = false;
            return p;
        }
    }
}
