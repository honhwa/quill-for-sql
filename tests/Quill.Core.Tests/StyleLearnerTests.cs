using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Quill.Core.Formatting;
using Quill.Core.Settings;
using Xunit;
using Xunit.Abstractions;

namespace Quill.Core.Tests
{
    public class StyleLearnerTests
    {
        private readonly ITestOutputHelper _out;

        public StyleLearnerTests(ITestOutputHelper output)
        {
            _out = output;
        }

        private const string Script = @"declare @from date = '2024-01-01', @to date = getdate();

with recent as (select o.CustomerID, count(*) as Orders, sum(o.Total) as Spent from dbo.Orders as o
where o.OrderDate >= @from and o.OrderDate < @to and o.Status in (1, 2) group by o.CustomerID having count(*) > 1)
select c.Name, r.Orders, r.Spent, case when r.Spent > 1000 then 'gold' when r.Spent > 100 then 'silver' else 'bronze' end as Tier
from dbo.Customer as c inner join recent as r on r.CustomerID = c.CustomerID
left join dbo.Region as g on g.RegionID = c.RegionID and g.Active = 1
where exists (select 1 from dbo.Flag as f where f.CustomerID = c.CustomerID) order by r.Spent desc, c.Name;

insert into dbo.Audit (Name, Spent) select c.Name, 1 from dbo.Customer as c where c.Active = 1;

update c set c.Active = 0, c.Note = 'old' from dbo.Customer as c inner join dbo.Orders as o on o.CustomerID = c.CustomerID where o.OrderDate < @from;

delete from dbo.Audit where Spent = 0;

if @to > @from
begin
exec dbo.Refresh @from = @from, @to = @to;
end
else
begin
print 'nothing';
end
go
create procedure dbo.Touch @id int, @name nvarchar(50) as begin set nocount on; update dbo.Customer set Name = @name where CustomerID = @id; end
";

        private static string Format(string sql, FormatProfile p)
        {
            var r = new QuillEngine(new QuillSettings(), p).FormatDocument(sql);
            return TestPaths.Lf(r.ApplyTo(sql));
        }

        private StyleResult Learn(FormatProfile start, params string[] samples)
        {
            var sw = Stopwatch.StartNew();
            var r = new StyleLearner(start).Learn(samples);
            _out.WriteLine($"learned in {sw.ElapsedMilliseconds} ms: {r.Changes.Count} changes, {r.Differences.Count} differences left");
            foreach (var c in r.Changes) _out.WriteLine("  " + c);
            foreach (var d in r.Differences.Take(20)) _out.WriteLine("  " + d);
            return r;
        }

        private static FormatProfile Compact()
        {
            var p = new FormatProfile();
            foreach (var q in new[] { p.Select, p.Subquery.Query })
            {
                q.SelectList.BreakBeforeFirstColumn = false;
                q.SelectList.Stack = StackMode.None;
                q.From.BreakAfter = false;
                q.From.IndentBody = Indent.Off;
                q.Where.BreakAfter = false;
                q.Where.IndentBody = Indent.Off;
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

        public static IEnumerable<object[]> Profiles => new[]
        {
            new object[] { "default from ian" },
            new object[] { "ian from default" },
            new object[] { "compact from ian" },
            new object[] { "two-space from default" },
        };

        private static (FormatProfile Target, FormatProfile Start) Case(string name)
        {
            switch (name)
            {
                case "default from ian": return (new FormatProfile(), TestProfiles.LowerCaseLeadingCommas());
                case "ian from default": return (TestProfiles.LowerCaseLeadingCommas(), new FormatProfile());
                case "compact from ian": return (Compact(), TestProfiles.LowerCaseLeadingCommas());
                default:
                    var p = new FormatProfile();
                    p.Text.IndentSize = 2;
                    p.Text.TabSize = 2;
                    p.TextCase.Keyword = CaseStyle.Lower;
                    p.Select.From.Joins.BreakBeforeOn = true;
                    return (p, new FormatProfile());
            }
        }

        [Theory]
        [MemberData(nameof(Profiles))]
        public void RoundTrip_LearnedProfileReproducesTheSample(string name)
        {
            var (target, start) = Case(name);
            string sample = Format(Script, target);
            var r = Learn(start, sample);
            Assert.Empty(r.Problems);
            string again = Format(sample, r.Profile);
            Assert.True(sample == again, "learned profile changes the sample:\n" + Diff(sample, again));
            Assert.Empty(r.Differences);
        }

        private static string Diff(string a, string b)
        {
            var x = a.Split('\n');
            var y = b.Split('\n');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                string l = i < x.Length ? x[i] : "<none>", m = i < y.Length ? y[i] : "<none>";
                if (l != m) return $"line {i + 1}:\n  sample: {l}\n  quill:  {m}\n\nsample:\n{a}\n\nquill:\n{b}";
            }
            return "";
        }

        [Fact]
        public void ReadsCaseCommasAndTabs()
        {
            string sample = "select\n\tc.Name\n\t,c.City\n\t,count(*) as n\nfrom\n\tdbo.Customer as c\ngroup by\n\tc.Name\n\t,c.City";
            var r = Learn(new FormatProfile(), sample);
            Assert.True(r.Profile.Text.UseTabs);
            Assert.True(r.Profile.Lists.CommaBeforeItem);
            Assert.True(r.Profile.Lists.NoSpaceAfterLeadingComma);
            Assert.Equal(CaseStyle.Lower, r.Profile.TextCase.Keyword);
            Assert.Equal(CaseStyle.Lower, r.Profile.TextCase.BuiltinFunction);
            Assert.Contains(r.Changes, c => c.Path == "Lists.CommaBeforeItem" && Equals(c.To, true));
        }

        [Fact]
        public void ReadsTheIndentSize()
        {
            string sample = "SELECT\n  a,\n  b\nFROM\n  dbo.T\nWHERE\n  a = 1";
            var r = Learn(new FormatProfile(), sample);
            Assert.False(r.Profile.Text.UseTabs);
            Assert.Equal(2, r.Profile.Text.IndentSize);
            Assert.Empty(r.Differences);
        }

        [Fact]
        public void MixedSample_MajorityWinsAndIsFlagged()
        {
            string leading = "SELECT\n    a\n    ,b\nFROM\n    dbo.T;\n\nSELECT\n    c\n    ,d\nFROM\n    dbo.U;\n\nSELECT\n    e\n    ,f\nFROM\n    dbo.V;";
            string trailing = "\n\nSELECT\n    g,\n    h\nFROM\n    dbo.W;";
            var r = Learn(new FormatProfile(), leading + trailing);
            Assert.True(r.Profile.Lists.CommaBeforeItem);
            var change = r.Changes.Single(c => c.Path == "Lists.CommaBeforeItem");
            Assert.True(change.Mixed);
            Assert.Equal(3, change.For);
            Assert.Equal(1, change.Against);
            Assert.NotEmpty(r.Differences); // the trailing-comma statement stays different
        }

        [Fact]
        public void AlreadyMatching_NothingChanges()
        {
            var r = Learn(TestProfiles.LowerCaseLeadingCommas(), Format(Script, TestProfiles.LowerCaseLeadingCommas()));
            Assert.Empty(r.Changes);
        }

        [Fact]
        public void OneLineStatement_GentlestRuleThatFits()
        {
            var r = Learn(TestProfiles.LowerCaseLeadingCommas(), "select 1;\n\nselect\n\ta\n\t,b\n\t,c\n\t,d\n\t,e\n\t,f\n\t,g\nfrom\n\tdbo.SomeTable;");
            Assert.False(r.Profile.Select.SingleLine.Always);
            Assert.Empty(r.Differences);
        }

        [Fact]
        public void NotCovered_ListsWhatTheSampleLacks()
        {
            var r = Learn(new FormatProfile(), "SELECT\n    a\nFROM\n    dbo.T\n    INNER JOIN dbo.U ON U.id = T.id");
            Assert.DoesNotContain(StyleArea.Select, r.NotCovered);
            Assert.DoesNotContain(StyleArea.Joins, r.NotCovered);
            Assert.Contains(StyleArea.Case, r.NotCovered);
            Assert.Contains(StyleArea.IfWhile, r.NotCovered);
            Assert.Contains(StyleArea.Routines, r.NotCovered);
        }

        [Fact]
        public void BatchesThatDoNotParse_AreReportedAndLeftOut()
        {
            var r = Learn(new FormatProfile(), "select from where\ngo\nselect\n\ta\n\t,b\nfrom\n\tdbo.T");
            var problem = Assert.Single(r.Problems);
            Assert.Equal(0, problem.Sample);
            Assert.True(r.Profile.Lists.CommaBeforeItem);
        }

        [Fact]
        public void SeveralSamplesAddUp()
        {
            var r = Learn(new FormatProfile(), "select\n\ta\n\t,b\nfrom\n\tdbo.T", "select\n\tc\n\t,d\nfrom\n\tdbo.U");
            Assert.True(r.Profile.Lists.CommaBeforeItem);
            Assert.Equal(2, r.Statements);
        }

        [Fact]
        public void Cancelled_Throws()
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => new StyleLearner(new FormatProfile()).Learn(new[] { Script }, cts.Token));
            }
        }

        [Fact]
        public void LeavesCoverEveryLayoutSetting()
        {
            var paths = StyleLearner.Leaves(new FormatProfile()).Select(l => l.Path).ToList();
            Assert.Contains("Select.From.BreakAfter", paths);
            Assert.Contains("Select.Where.Wrap.IndentNested", paths);
            Assert.Contains("TextCase.Keyword", paths);
            Assert.Contains("Text.RightMargin", paths);
            Assert.DoesNotContain("Text.UseTabs", paths);
            Assert.DoesNotContain("Name", paths);
            Assert.Equal(paths.Count, paths.Distinct().Count());
        }
    }
}
