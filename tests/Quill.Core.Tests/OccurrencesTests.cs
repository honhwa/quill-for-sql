using System.Linq;
using System.Text;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class OccurrencesTests
    {
        private static readonly QuillEngine Engine = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
        private static readonly StaticMetadata Md = SignatureHelpTests.Shop();

        /// <summary>The text (without the '|' caret marker) with every highlighted span wrapped in braces.</summary>
        private static string Marked(string textWithCaret, ICompletionMetadata md = null)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.True(caret >= 0, "no caret marker");
            string text = textWithCaret.Remove(caret, 1);
            var spans = Engine.OccurrencesAt(text, caret, md);
            var sb = new StringBuilder();
            int at = 0;
            foreach (var s in spans.OrderBy(x => x.Start))
            {
                sb.Append(text, at, s.Start - at).Append('{').Append(text, s.Start, s.Length).Append('}');
                at = s.End;
            }
            return sb.Append(text, at, text.Length - at).ToString();
        }

        private static void Same(string expected, string textWithCaret, ICompletionMetadata md = null) =>
            Assert.Equal(expected, Marked(textWithCaret, md));

        private static void Nothing(string textWithCaret) =>
            Assert.Equal(textWithCaret.Replace("|", ""), Marked(textWithCaret));

        // ---------------------------------------------------------------- variables, temp tables, cursors

        [Fact]
        public void Variables_WholeBatch_CaseInsensitive()
        {
            Same("declare {@x} int = 1; select {@x} + {@X}; set {@x} = 2;",
                "declare @x int = 1; select @x| + @X; set @x = 2;");
            Same("create procedure p {@Id} int as select * from t where id = {@Id}",
                "create procedure p @Id int as select * from t where id = @Id|");
        }

        [Fact]
        public void Variables_StopAtGo()
        {
            Same("declare {@x} int\nGO\nselect @x", "declare @x| int\nGO\nselect @x");
        }

        [Fact]
        public void GlobalVariables_AreNotHighlighted()
        {
            Nothing("select @@rowcount|, @@rowcount");
        }

        [Fact]
        public void TempTables_WholeBatch()
        {
            Same("create table {#t} (id int); insert into {#t} (id) values (1); select {#t}.id from {#t}",
                "create table #t (id int); insert into #t| (id) values (1); select #t.id from #t");
        }

        [Fact]
        public void Cursors_WholeBatch()
        {
            Same("declare {cur} cursor for select 1; open {cur}; fetch next from {cur}; close {cur}; deallocate {cur};",
                "declare cur cursor for select 1; open cur|; fetch next from cur; close cur; deallocate cur;");
        }

        // ---------------------------------------------------------------- aliases

        [Fact]
        public void Alias_DefinitionAndQualifiers_InTheStatement()
        {
            const string expected = "select {c}.CustomerID, {c}.PersonID from Sales.Customer {c} where {c}.TerritoryID = 1; select c.x from Sales.Customer c";
            Same(expected, "select c.CustomerID, c.PersonID from Sales.Customer c| where c.TerritoryID = 1; select c.x from Sales.Customer c");
            Same(expected, "select c|.CustomerID, c.PersonID from Sales.Customer c where c.TerritoryID = 1; select c.x from Sales.Customer c");
        }

        [Fact]
        public void Alias_WithAs_AndBrackets()
        {
            Same("select {[o]}.Status from Sales.SalesOrderHeader as {[o]} where {o}.TotalDue > 0",
                "select [o].Status from Sales.SalesOrderHeader as [o|] where o.TotalDue > 0");
        }

        [Fact]
        public void Alias_UpdateTargetNamesTheAlias()
        {
            Same("update {c} set {c}.PersonID = 1 from Sales.Customer {c} where {c}.CustomerID = 2",
                "update c set c.PersonID = 1 from Sales.Customer c| where c.CustomerID = 2");
        }

        [Fact]
        public void Alias_SubqueryScopes()
        {
            const string sql = "select a.x from A a where exists (select 1 from B a where a.y = 1)";
            Same("select {a}.x from A {a} where exists (select 1 from B a where a.y = 1)",
                "select a|.x from A a where exists (select 1 from B a where a.y = 1)");
            Same("select a.x from A a where exists (select 1 from B {a} where {a}.y = 1)",
                sql.Replace("a.y", "a|.y"));
        }

        [Fact]
        public void Alias_UnionMembersAreSeparateScopes()
        {
            Same("select {c}.x from A {c} union all select c.y from B c",
                "select c|.x from A c union all select c.y from B c");
            Same("select c.x from A c union all select {c}.y from B {c}",
                "select c.x from A c union all select c|.y from B c");
        }

        [Fact]
        public void Alias_DerivedTable()
        {
            Same("select {d}.n from (select count(*) as n from t) {d} where {d}.n > 1",
                "select d.n from (select count(*) as n from t) d| where d.n > 1");
        }

        // ---------------------------------------------------------------- columns

        [Fact]
        public void Column_Qualified_OnlyThatSource()
        {
            Same("select {o.CustomerID}".Replace("{o.CustomerID}", "o.{CustomerID}") + ", c.CustomerID from Sales.SalesOrderHeader o join Sales.Customer c on c.CustomerID = o.{CustomerID}",
                "select o.CustomerID|, c.CustomerID from Sales.SalesOrderHeader o join Sales.Customer c on c.CustomerID = o.CustomerID");
        }

        [Fact]
        public void Column_Unqualified_SingleSource()
        {
            Same("select {CustomerID}, PersonID from Sales.Customer where {CustomerID} > 1 order by {customerid}",
                "select CustomerID|, PersonID from Sales.Customer where CustomerID > 1 order by customerid");
            Same("select c.{CustomerID} from Sales.Customer c where {CustomerID} = 1",
                "select c.CustomerID| from Sales.Customer c where CustomerID = 1");
        }

        [Fact]
        public void Column_MetadataDecidesTheOwner()
        {
            const string sql = "select Status| from Sales.Customer c join Sales.SalesOrderHeader soh on soh.CustomerID = c.CustomerID where soh.Status = 1 and c.Status = 2";
            // Only SalesOrderHeader has Status, so c.Status is something else.
            Same("select {Status} from Sales.Customer c join Sales.SalesOrderHeader soh on soh.CustomerID = c.CustomerID where soh.{Status} = 1 and c.Status = 2", sql, Md);
            // Without metadata the owner is unknown: every Status in the statement.
            Same("select {Status} from Sales.Customer c join Sales.SalesOrderHeader soh on soh.CustomerID = c.CustomerID where soh.{Status} = 1 and c.{Status} = 2", sql);
        }

        [Fact]
        public void Column_InsertColumnListBelongsToTheTarget()
        {
            Same("insert into Sales.Customer ({PersonID}) select PersonID from Production.Product",
                "insert into Sales.Customer (PersonID|) select PersonID from Production.Product");
        }

        [Fact]
        public void Column_StatementScope()
        {
            Same("select {Name} from Production.Product; select Name from Production.Product",
                "select Name| from Production.Product; select Name from Production.Product");
        }

        [Fact]
        public void Column_BracketedAndPlainAreTheSame()
        {
            Same("select {[CustomerID]} from Sales.Customer where {CustomerID} = 1",
                "select [CustomerID|] from Sales.Customer where CustomerID = 1");
        }

        [Fact]
        public void Column_UpdateSet()
        {
            Same("update Sales.Customer set {PersonID} = 1 where {PersonID} = 2 and TerritoryID = 3",
                "update Sales.Customer set PersonID| = 1 where PersonID = 2 and TerritoryID = 3");
        }

        [Fact]
        public void Merge_AliasesAndInsertColumns()
        {
            const string sql = "merge Sales.Customer as t using (select CustomerID, PersonID from Production.Product) as s on t.CustomerID = s.CustomerID " +
                "when matched then update set t.PersonID = s.PersonID when not matched then insert (CustomerID) values (s.CustomerID);";
            Same("merge Sales.Customer as {t} using (select CustomerID, PersonID from Production.Product) as s on {t}.CustomerID = s.CustomerID " +
                "when matched then update set {t}.PersonID = s.PersonID when not matched then insert (CustomerID) values (s.CustomerID);",
                sql.Replace("as t ", "as t| "));
            Same("merge Sales.Customer as t using (select CustomerID, PersonID from Production.Product) as s on t.{CustomerID} = s.CustomerID " +
                "when matched then update set t.PersonID = s.PersonID when not matched then insert ({CustomerID}) values (s.CustomerID);",
                sql.Replace("insert (CustomerID)", "insert (CustomerID|)"));
        }

        // ---------------------------------------------------------------- objects and schemas

        [Fact]
        public void Table_WholeBatch_WithTableQualifiers()
        {
            Same("select Sales.{Customer}.CustomerID, {Customer}.PersonID from Sales.{Customer}; update Sales.{customer} set PersonID = 1",
                "select Sales.Customer.CustomerID, Customer.PersonID from Sales.Customer|; update Sales.customer set PersonID = 1");
        }

        [Fact]
        public void Table_AliasedReferencesHighlightOnlyTheName()
        {
            Same("select c.CustomerID from Sales.{Customer} c join Sales.SalesOrderHeader soh on soh.CustomerID = c.CustomerID; truncate table Sales.{Customer}",
                "select c.CustomerID from Sales.Customer| c join Sales.SalesOrderHeader soh on soh.CustomerID = c.CustomerID; truncate table Sales.Customer");
        }

        [Fact]
        public void Procedures_AndFunctions()
        {
            Same("exec dbo.{uspGetCustomer} 1; exec {uspGetCustomer} 2; drop procedure dbo.{uspGetCustomer}",
                "exec dbo.uspGetCustomer| 1; exec uspGetCustomer 2; drop procedure dbo.uspGetCustomer");
            Same("select dbo.{ufnGetTotal}(1), dbo.{ufnGetTotal}(2) from dbo.{ufnGetTotal}(3) x",
                "select dbo.ufnGetTotal|(1), dbo.ufnGetTotal(2) from dbo.ufnGetTotal(3) x");
        }

        [Fact]
        public void Schemas()
        {
            Same("select * from {Sales}.Customer c join {Sales}.SalesOrderHeader soh on 1 = 1 join Production.Product p on 1 = 1",
                "select * from Sales|.Customer c join Sales.SalesOrderHeader soh on 1 = 1 join Production.Product p on 1 = 1");
        }

        [Fact]
        public void Cte_DefinitionAndReferences()
        {
            Same("with {cte} as (select CustomerID from Sales.Customer) select {cte}.CustomerID from {cte} join Sales.Customer c on c.CustomerID = {cte}.CustomerID",
                "with cte| as (select CustomerID from Sales.Customer) select cte.CustomerID from cte join Sales.Customer c on c.CustomerID = cte.CustomerID");
        }

        // ---------------------------------------------------------------- nothing to highlight

        [Fact]
        public void Keywords_Literals_Comments_Builtins_Types()
        {
            Nothing("select| 1; select 2");
            Nothing("set nocount| on; set nocount off;");
            Nothing("select 'abc|', 'abc'");
            Nothing("-- note| note\nselect 1");
            Nothing("select getdate|(), getdate()");
            Nothing("declare @a int|, @b int");
            Nothing("select 1|, 1");
        }

        [Fact]
        public void Engine_NeverThrows()
        {
            Assert.Empty(Engine.OccurrencesAt(null, 3));
            Assert.Empty(Engine.OccurrencesAt("", 0));
            Assert.Empty(Engine.OccurrencesAt("select ((( from", 100, Md));
        }

        // ---------------------------------------------------------------- large documents

        [Fact]
        public void BatchWindow_GoLines()
        {
            Assert.True(BatchWindow.IsGoLine("GO\n", 0));
            Assert.True(BatchWindow.IsGoLine("  go 5  \r\n", 0));
            Assert.True(BatchWindow.IsGoLine("GO -- next\n", 0));
            Assert.False(BatchWindow.IsGoLine("GOTO x\n", 0));
            Assert.False(BatchWindow.IsGoLine("go x\n", 0));
        }

        [Fact]
        public void LargeDocument_OnlyTheBatchAroundTheCaretIsRead()
        {
            var filler = new StringBuilder();
            while (filler.Length < BatchWindow.ExactLimit) filler.Append("select @x from t;\n");
            string text = filler + "GO\ndeclare @x int; select @x;\nGO\n" + filler;
            int caret = text.IndexOf("declare @x", System.StringComparison.Ordinal) + 9;
            var (start, end) = BatchWindow.Around(text, caret);
            Assert.Equal(text.IndexOf("declare", System.StringComparison.Ordinal), start);
            Assert.Equal("declare @x int; select @x;\n", text.Substring(start, end - start));
            Assert.Equal(2, Engine.OccurrencesAt(text, caret).Count);
        }
    }
}
