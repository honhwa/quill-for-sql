using System;
using Quill.Core;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>COMPUTE, labels, CREATE TABLE storage options, trigger events and MERGE TOP / WITH hints.</summary>
    public class ProfileOptionTests
    {
        private static string Format(string sql, FormatProfile p = null, int version = 170)
        {
            var s = new QuillSettings();
            s.Formatting.SqlVersion = version;
            var r = new QuillEngine(s, p ?? TestProfiles.LowerCaseLeadingCommas()).FormatDocument(sql);
            Assert.True(r.Changed, r.Message);
            var once = r.ApplyTo(sql);
            Assert.False(new QuillEngine(s, p ?? TestProfiles.LowerCaseLeadingCommas()).FormatDocument(once).Changed, "not idempotent:\n" + once);
            return once;
        }

        // ------------------------------------------------------------------ first item lined up with leading commas

        private static FormatProfile Aligned(bool spaceAfterComma = false)
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Lists.AlignFirstItem = true;
            p.Lists.NoSpaceAfterLeadingComma = !spaceAfterComma;
            return p;
        }

        [Fact]
        public void AlignFirstItem_PadsTheFirstItem()
        {
            string once = Format("select o.OrderId, o.CustomerId, o.Total from Sales.Orders as o order by o.OrderId", Aligned()).Replace("\r\n", "\n");
            Assert.Contains("select\n\t o.OrderId\n\t,o.CustomerId\n\t,o.Total\nfrom", once);
            // One item has no commas to line up with.
            Assert.Contains("order by\n\to.OrderId", once);
        }

        [Fact]
        public void AlignFirstItem_WithASpaceAfterTheComma()
        {
            string once = Format("select o.OrderId, o.Total from Sales.Orders as o", Aligned(spaceAfterComma: true)).Replace("\r\n", "\n");
            Assert.Contains("select\n\t  o.OrderId\n\t, o.Total\nfrom", once);
        }

        [Fact]
        public void AlignFirstItem_OffByDefault()
        {
            string once = Format("select o.OrderId, o.Total from Sales.Orders as o").Replace("\r\n", "\n");
            Assert.Contains("select\n\to.OrderId\n\t,o.Total\nfrom", once);
        }

        [Fact]
        public void AlignFirstItem_AlignedColumnsStillLineUp()
        {
            var p = Aligned();
            p.Select.SelectList.Stack = StackMode.Table;
            string once = Format("select o.OrderId as Id, o.Total as Amount from Sales.Orders as o", p).Replace("\r\n", "\n");
            Assert.Contains("select\n\t o.OrderId as Id\n\t,o.Total   as Amount\nfrom", once);
        }

        // ------------------------------------------------------------------ leading semicolon (";WITH")

        [Theory]
        [InlineData(";with x as (select 1 as a) select * from x", ";with x")]
        [InlineData(";THROW 50000, 'x', 1", ";throw 50000")]
        public void LeadingSemicolon_StaysOnTheStatement(string sql, string start)
        {
            Assert.StartsWith(start, Format(sql));
        }

        [Fact]
        public void LeadingSemicolon_AfterAStatement()
        {
            string once = Format("select 1\n;with x as (select 1 as a) select * from x");
            Assert.DoesNotContain("\n;\n", once.Replace("\r\n", "\n"));
        }

        // ------------------------------------------------------------------ COMPUTE (SQL Server 2008 and older)

        [Fact]
        public void ComputeGoesOnItsOwnLine()
        {
            const string sql = "select a, b from t order by a compute sum(b), max(b) by a";
            Assert.Equal("select\n\ta\n\t,b\nfrom\n\tt\norder by\n\ta\ncompute sum(b), max(b) by a", Format(sql, version: 100));
        }

        [Fact]
        public void ComputeBreakAfterIndentsTheBody()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Select.Compute.BreakAfter = true;
            p.Select.Compute.IndentBody = Indent.On;
            const string sql = "select a from t order by a compute sum(a) compute count(a)";
            Assert.Equal("select\n\ta\nfrom\n\tt\norder by\n\ta\ncompute\n\tsum(a)\ncompute\n\tcount(a)", Format(sql, p, 100));
        }

        // ------------------------------------------------------------------ labels

        private const string LabelProc = "create procedure p as begin\n if 1 = 1 begin\n select 1\n Done:\n return\n end\nend";

        [Fact]
        public void LabelsGoOneIndentLessByDefault()
        {
            Assert.Equal(
                "create procedure p\nas\nbegin\n\tif 1 = 1\n\tbegin\n\t\tselect\n\t\t\t1\n\tDone:\n\t\treturn\n\tend\nend",
                Format(LabelProc));
        }

        [Fact]
        public void LabelsCanGoToTheFirstColumn()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Labels.IndentStyle = LabelIndent.LeftmostColumn;
            Assert.Equal(
                "create procedure p\nas\nbegin\n\tif 1 = 1\n\tbegin\n\t\tselect\n\t\t\t1\nDone:\n\t\treturn\n\tend\nend",
                Format(LabelProc, p));
        }

        [Fact]
        public void LabelsAsCodeWithoutBreakKeepTheNextStatementOnTheLabelLine()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Labels.IndentStyle = LabelIndent.AsCode;
            p.Labels.BreakAfterLabel = false;
            Assert.Equal(
                "create procedure p\nas\nbegin\n\tif 1 = 1\n\tbegin\n\t\tselect\n\t\t\t1\n\t\tDone: return\n\tend\nend",
                Format(LabelProc, p));
        }

        [Fact]
        public void TopLevelLabelStaysInTheFirstColumn()
        {
            Assert.Equal("select\n\t1\nDone:\nselect\n\t2", Format("select 1\n  Done:\nselect 2"));
        }

        // ------------------------------------------------------------------ CREATE TABLE storage options

        private const string Table = "create table dbo.T (a int not null, b varchar(max)) on [PRIMARY] textimage_on [PRIMARY] with (data_compression = page)";

        [Fact]
        public void StorageOptionsFollowTheClosingBraceByDefault()
        {
            Assert.Equal(
                "create table dbo.T\n(\n\ta int not null\n\t,b varchar(max)\n) on [PRIMARY] textimage_on [PRIMARY] with (data_compression = page)",
                Format(Table));
        }

        [Fact]
        public void StorageOptionsCanBeStacked()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.CreateTable.Storage.BreakBefore = true;
            p.CreateTable.Storage.IndentOptions = Indent.On;
            p.CreateTable.Storage.Stack = StackMode.Simple;
            Assert.Equal(
                "create table dbo.T\n(\n\ta int not null\n\t,b varchar(max)\n)\n\ton [PRIMARY]\n\ttextimage_on [PRIMARY]\n\twith (data_compression = page)",
                Format(Table, p));
        }

        // ------------------------------------------------------------------ trigger events

        private const string Trigger = "create trigger dbo.trT on dbo.T after insert, update, delete as begin set nocount on; select 1 end";

        [Fact]
        public void TriggerEventsStayOnOneLineByDefault()
        {
            Assert.Equal(
                "create trigger dbo.trT\non dbo.T\nafter insert, update, delete\nas\nbegin\n\tset nocount on;\n\tselect\n\t\t1\nend",
                Format(Trigger));
        }

        [Fact]
        public void TriggerEventsCanBeStacked()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Trigger.BreakBeforeFirstEvent = true;
            p.Trigger.IndentEvents = Indent.On;
            p.Trigger.StackEvents = StackMode.Simple;
            Assert.Equal(
                "create trigger dbo.trT\non dbo.T\nafter\n\tinsert\n\t,update\n\t,delete\nas\nbegin\n\tset nocount on;\n\tselect\n\t\t1\nend",
                Format(Trigger, p));
        }

        [Fact]
        public void TriggerTypeCanBeIndented()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Trigger.IndentType = Indent.On;
            var sql = "create trigger trX on dbo.T instead of insert as select 1";
            Assert.Equal("create trigger trX\non dbo.T\n\tinstead of insert\nas\n\tselect\n\t\t1", Format(sql, p));
        }

        // ------------------------------------------------------------------ MERGE TOP and WITH hints

        private const string Merge = "merge top (10) percent into dbo.T with (holdlock, rowlock) as tgt using dbo.S as src on tgt.id = src.id when matched then delete;";

        [Fact]
        public void MergeTopAndHintsKeepTheirDefaultSpacing()
        {
            var once = Format(Merge);
            Assert.StartsWith("merge top (10) percent\ninto dbo.T with (holdlock, rowlock) as tgt", once);
        }

        [Fact]
        public void MergeTopAndHintSpacingFollowsTheProfile()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Merge.Top.SpaceAfterTop = false;
            p.Merge.Top.SpacesWithinBraces = true;
            p.Merge.Hints.SpaceBeforeHints = false;
            p.Merge.Hints.SpacesWithinBraces = true;
            var once = Format(Merge, p);
            Assert.StartsWith("merge top( 10 ) percent\ninto dbo.T with( holdlock, rowlock ) as tgt", once);
        }

        [Fact]
        public void MergeTopPercentAndHintsCanBreak()
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.Merge.Top.BreakBeforeTop = true;
            p.Merge.Top.BreakBeforePercent = true;
            p.Merge.IndentIntoKeyword = Indent.On;
            p.Merge.BreakBeforeTable = true;
            p.Merge.IndentTable = Indent.On;
            p.Merge.Hints.BreakBeforeWith = true;
            p.Merge.Hints.BreakAfterOpenBrace = true;
            p.Merge.Hints.BreakBeforeCloseBrace = true;
            p.Merge.Hints.IndentHints = Indent.On;
            var once = Format(Merge, p);
            Assert.StartsWith("merge\ntop (10)\npercent\n\tinto\n\t\tdbo.T\n\t\twith (\n\t\t\tholdlock, rowlock\n\t\t) as tgt", once);
        }

        // ------------------------------------------------------------------ import

        [Fact]
        public void DevartImportReadsTheNewOptions()
        {
            const string xml = @"<Profile><FormatOptions>
  <PropertyValue Name=""Select_Compute_LineBreakAfterCompute"">true</PropertyValue>
  <SubOptions Name=""Select_Compute_IndentComputeExpression""><PropertyValue Name=""Indent"">true</PropertyValue><PropertyValue Name=""Size"">0</PropertyValue></SubOptions>
  <SubOptions Name=""Labels_IndentLabel""><PropertyValue Name=""Indent"">true</PropertyValue><PropertyValue Name=""Style"">5</PropertyValue></SubOptions>
  <PropertyValue Name=""CreateTable_LineBreakBeforeStorageOptions"">true</PropertyValue>
  <PropertyValue Name=""CreateTable_StackStorageOptions"">true</PropertyValue>
  <PropertyValue Name=""CreateTable_StackStorageOptionsMode"">1</PropertyValue>
  <PropertyValue Name=""Trigger_Events_LineBreakBeforeFirstEvent"">true</PropertyValue>
  <PropertyValue Name=""Trigger_Events_StackEventsList"">true</PropertyValue>
  <PropertyValue Name=""Trigger_Events_StackEventsListMode"">1</PropertyValue>
  <PropertyValue Name=""Merge_TopClause_InsertSpaceAfterTop"">false</PropertyValue>
  <PropertyValue Name=""Merge_Into_With_LineBreakBeforeWith"">true</PropertyValue>
  <SubOptions Name=""Merge_Into_IndentTable""><PropertyValue Name=""Indent"">true</PropertyValue><PropertyValue Name=""Size"">0</PropertyValue></SubOptions>
</FormatOptions></Profile>";
            var p = DevartProfileImporter.Import(xml, "t").Profile;
            Assert.True(p.Select.Compute.BreakAfter);
            Assert.True(p.Select.Compute.IndentBody.Enabled);
            Assert.Equal(LabelIndent.LeftmostColumn, p.Labels.IndentStyle);
            Assert.True(p.CreateTable.Storage.BreakBefore);
            Assert.Equal(StackMode.Simple, p.CreateTable.Storage.Stack);
            Assert.True(p.Trigger.BreakBeforeFirstEvent);
            Assert.Equal(StackMode.Simple, p.Trigger.StackEvents);
            Assert.False(p.Merge.Top.SpaceAfterTop);
            Assert.True(p.Merge.Hints.BreakBeforeWith);
            Assert.True(p.Merge.IndentTable.Enabled);
        }

        [Fact]
        public void LabelIndentOffImportsAsCode()
        {
            const string xml = @"<Profile><FormatOptions>
  <SubOptions Name=""Labels_IndentLabel""><PropertyValue Name=""Indent"">false</PropertyValue><PropertyValue Name=""Style"">2</PropertyValue></SubOptions>
</FormatOptions></Profile>";
            Assert.Equal(LabelIndent.AsCode, DevartProfileImporter.Import(xml, "t").Profile.Labels.IndentStyle);
        }
    }
}
