using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class CompletionTests
    {
        private static readonly CompletionSettings Settings = new CompletionSettings();
        private static readonly CompletionEngine Engine = new CompletionEngine(Settings, TestProfiles.LowerCaseLeadingCommas(), 170);

        private const string ProcDefinition =
            "\r\n-- gets one customer\r\nCREATE PROCEDURE dbo.uspGetCustomer\r\n    @CustomerID int,\r\n    @Verbose bit = 0\r\nAS\r\nBEGIN\r\n    SELECT * FROM Sales.Customer WHERE CustomerID = @CustomerID;\r\nEND\r\n";

        private static DbColumn Col(string name, string type, bool pk = false, bool identity = false, bool computed = false, bool nullable = false) =>
            new DbColumn { Name = name, DataType = type, IsPrimaryKey = pk, IsIdentity = identity, IsComputed = computed, Nullable = nullable };

        private static DbObject Table(string schema, string name, params DbColumn[] cols) =>
            new DbObject { Schema = schema, Name = name, Kind = DbObjectKind.Table, Columns = cols.ToList() };

        private static DbForeignKey Fk(string name, string ps, string pt, string rs, string rt, params (string p, string r)[] cols) => new DbForeignKey
        {
            Name = name,
            ParentSchema = ps,
            ParentTable = pt,
            ReferencedSchema = rs,
            ReferencedTable = rt,
            Columns = cols.Select(c => new KeyValuePair<string, string>(c.p, c.r)).ToList(),
        };

        private static StaticMetadata Metadata()
        {
            var db = new DatabaseModel
            {
                Name = "Shop",
                DefaultSchema = "dbo",
                Objects =
                {
                    Table("Sales", "Customer",
                        Col("CustomerID", "int", pk: true, identity: true),
                        Col("PersonID", "int", nullable: true),
                        Col("TerritoryID", "int", nullable: true),
                        Col("AccountNumber", "varchar(10)", computed: true)),
                    Table("Sales", "SalesOrderHeader",
                        Col("SalesOrderID", "int", pk: true, identity: true),
                        Col("OrderDate", "datetime"),
                        Col("CustomerID", "int"),
                        Col("TotalDue", "money"),
                        Col("Status", "tinyint")),
                    Table("Sales", "SalesOrderDetail",
                        Col("SalesOrderID", "int", pk: true),
                        Col("SalesOrderDetailID", "int", pk: true),
                        Col("ProductID", "int"),
                        Col("OrderQty", "smallint")),
                    Table("Production", "Product",
                        Col("ProductID", "int", pk: true),
                        Col("Name", "nvarchar(50)")),
                    Table("dbo", "Order", Col("OrderID", "int", pk: true), Col("CustomerID", "int")),
                    Table("dbo", "Order_Number", Col("Id", "int", pk: true)),
                    Table("dbo", "tblCustomerNote", Col("NoteID", "int", pk: true), Col("CustomerID", "int"), Col("Note", "nvarchar(max)")),
                    new DbObject { Schema = "dbo", Name = "vCustomerOrders", Kind = DbObjectKind.View, Columns = { Col("CustomerID", "int"), Col("OrderCount", "int") } },
                    new DbObject
                    {
                        Schema = "dbo", Name = "uspGetCustomer", Kind = DbObjectKind.Procedure,
                        Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" }, new DbParameter { Name = "@Verbose", DataType = "bit", HasDefault = true } },
                    },
                    new DbObject
                    {
                        Schema = "dbo", Name = "ufnGetTotal", Kind = DbObjectKind.ScalarFunction, ReturnType = "money",
                        Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" } },
                    },
                    new DbObject
                    {
                        Schema = "dbo", Name = "tvfOrders", Kind = DbObjectKind.TableFunction,
                        Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" } },
                        Columns = { Col("SalesOrderID", "int"), Col("TotalDue", "money") },
                    },
                },
                ForeignKeys =
                {
                    Fk("FK_SalesOrderHeader_Customer", "Sales", "SalesOrderHeader", "Sales", "Customer", ("CustomerID", "CustomerID")),
                    Fk("FK_SalesOrderDetail_SalesOrderHeader", "Sales", "SalesOrderDetail", "Sales", "SalesOrderHeader", ("SalesOrderID", "SalesOrderID")),
                    Fk("FK_SalesOrderDetail_Product", "Sales", "SalesOrderDetail", "Production", "Product", ("ProductID", "ProductID")),
                },
            };
            return new StaticMetadata(db).WithDefinition("dbo", "uspGetCustomer", ProcDefinition);
        }

        private static readonly StaticMetadata Md = Metadata();

        /// <summary>Completes at the '|' in the text.</summary>
        private static CompletionList At(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.True(caret >= 0, "no caret marker");
            return Engine.Complete(textWithCaret.Remove(caret, 1), caret, Md);
        }

        private static string Expand(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            string text = textWithCaret.Remove(caret, 1);
            var edit = Engine.TryExpand(text, caret, Md);
            if (edit == null) return null;
            return text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
        }

        private static List<string> Inserts(CompletionList list) => list.Items.Select(i => i.InsertText).ToList();

        private static List<string> Labels(CompletionList list) => list.Items.Select(i => i.Label).ToList();

        // ---------------------------------------------------------------- tables and aliases

        [Fact]
        public void From_ListsTablesWithGeneratedAlias()
        {
            var list = At("select * from |");
            Assert.Contains("Sales.SalesOrderHeader as soh", Inserts(list));
            Assert.Contains("vCustomerOrders as co", Inserts(list));
            Assert.Contains("[Order] as o", Inserts(list));
            Assert.Contains("Sales", Labels(list));
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Procedure);
        }

        [Fact]
        public void From_SchemaQualifierListsOnlyThatSchema()
        {
            var list = At("select * from Sales.|");
            Assert.Contains("Customer as c", Inserts(list));
            Assert.DoesNotContain(list.Items, i => i.Label == "Product");
        }

        [Fact]
        public void From_DatabaseQualifierListsItsTablesWithTheirSchema()
        {
            var archive = new DatabaseModel
            {
                Name = "Archive",
                DefaultSchema = "dbo",
                Objects = { Table("dbo", "OldOrders", Col("OrderID", "int")), Table("audit", "Changes", Col("ChangeID", "int")) },
            };
            var md = new StaticMetadata(Metadata().Current, archive);
            string text = "select * from Archive.Old";
            var list = Engine.Complete(text, text.Length, md);
            Assert.StartsWith("dbo.OldOrders", list.Items[0].InsertText);
            Assert.Equal("OldOrders", list.Items[0].Label);

            text = "select * from Archive.";
            var all = Engine.Complete(text, text.Length, md);
            Assert.Contains(all.Items, i => i.InsertText.StartsWith("audit.Changes") && i.Label == "audit.Changes");
            Assert.Contains(all.Items, i => i.Kind == CompletionKind.Schema && i.Label == "audit");
            Assert.DoesNotContain(all.Items, i => i.Label == "Customer");
        }

        [Fact]
        public void From_AliasIgnoresTheWordBeingTyped()
        {
            // "c" is the half-typed table name, not an alias in use.
            Assert.Contains("Sales.Customer as c", Inserts(At("select * from [Order] as o\r\n\r\nselect * from c|")));
            Assert.Contains("Sales.Customer as c", Inserts(At("select * from cust|")));
            Assert.Contains("Sales.Customer as c ", Inserts(At("select * from Sales.Customer as x join c|"))); // then the ON conditions
        }

        [Theory]
        [InlineData("declare @t table (id int); select * from @t|", "@t as t")]
        [InlineData("declare @OrderLines table (id int); select * from Sales.Customer as c join @Ord|", "@OrderLines as ol")]
        [InlineData("declare @t table (id int); delete from @t|", "@t")]
        [InlineData("declare @t table (id int); insert into @t|", "@t")]
        public void TableVariable_GetsAnAliasWhereOneFits(string text, string expected)
        {
            var inserts = Inserts(At(text));
            Assert.Contains(expected, inserts);
            if (!expected.Contains(" as ")) Assert.DoesNotContain(inserts, i => i.StartsWith(expected + " as", System.StringComparison.Ordinal));
        }

        [Fact]
        public void From_AliasesInOtherStatementsAreFree()
        {
            Assert.Contains("Sales.Customer as c", Inserts(At("select * from Sales.Customer as c where c.CustomerID = 1\r\n\r\nselect * from cust|")));
            Assert.Contains("Sales.Customer as c", Inserts(At("select * from Sales.Customer as c;\r\nselect * from cust|")));
            // In the same statement (a subquery) it is still taken.
            Assert.Contains("Sales.Customer as c1", Inserts(At("select * from Sales.Customer as c where exists (select * from cust|")));
        }

        [Theory]
        [InlineData("delete from cust|", "Sales.Customer")]
        [InlineData("delete top (10) from cust|", "Sales.Customer")]
        [InlineData("delete top (10) percent from cust|", "Sales.Customer")]
        [InlineData("with x as (select 1 as a) delete from cust|", "Sales.Customer")]
        [InlineData("delete c from cust|", "Sales.Customer as c")]
        [InlineData("delete from Sales.Customer from cust|", "Sales.Customer as c")]
        public void Delete_TheTargetTakesNoAlias(string text, string expected)
        {
            Assert.Contains(expected, Inserts(At(text)));
            if (!expected.Contains(" as ")) Assert.DoesNotContain(Inserts(At(text)), i => i.StartsWith("Sales.Customer as", System.StringComparison.Ordinal));
        }

        [Fact]
        public void From_AliasAvoidsOnesAlreadyUsed()
        {
            var list = At("select * from Sales.Customer as c join |");
            Assert.Contains("Sales.Customer as c1 ", Inserts(list)); // after JOIN a space follows, for the ON conditions
            var list2 = At("select * from dbo.Order_Number as x, Sales.Customer as c, |");
            Assert.Contains("tblCustomerNote as cn", Inserts(list2));
        }

        [Theory]
        [InlineData("Order_Notes", null, "ono")]          // a plain name
        [InlineData("<Order_Notes>", null, "ono")]        // SQL Complete's form
        [InlineData("[dbo].[Order_Notes]", "dbo", "ono")]
        [InlineData("<Sales>.<Order_*>", "Sales", "ono")]
        [InlineData("<Sales>.<Order_*>", "dbo", null)]   // another schema
        [InlineData("Sales.Order_Notes", null, null)]     // schema unknown counts as dbo
        [InlineData("dbo.Order_Notes", null, "ono")]
        [InlineData("order_notes", "x", "ono")]           // any case, any schema
        [InlineData("Order_No?es", null, "ono")]
        [InlineData("Order_Note", null, null)]
        public void Alias_RuleMasks(string mask, string schema, string expected)
        {
            var rules = new List<AliasRule> { new AliasRule { Mask = mask, Alias = "ono" } };
            Assert.Equal(expected, AliasGenerator.FromRules("Order_Notes", schema, rules));
        }

        [Fact]
        public void Alias_ExactNameBeatsAnEarlierWildcard()
        {
            var rules = new List<AliasRule> { new AliasRule { Mask = "Order_*", Alias = "o" }, new AliasRule { Mask = "Order_Notes", Alias = "ono" } };
            Assert.Equal("ono", AliasGenerator.FromRules("Order_Notes", null, rules));
            Assert.Equal("o", AliasGenerator.FromRules("Order_Lines", null, rules));
        }

        [Fact]
        public void Alias_RuleIsUsedInCompletionAndJoins()
        {
            var settings = new CompletionSettings();
            settings.Aliases.Rules.Add(new AliasRule { Mask = "Customer", Alias = "cust" });
            Assert.Equal("cust", AliasGenerator.Generate("Customer", settings.Aliases, null, "dbo"));
            Assert.Equal("cust1", AliasGenerator.Generate("Customer", settings.Aliases, new[] { "cust" }, "dbo"));
        }

        [Fact]
        public void Alias_Rules()
        {
            var s = new AliasSettings();
            Assert.Equal("soh", AliasGenerator.Generate("SalesOrderHeader", s, null));
            Assert.Equal("cn", AliasGenerator.Generate("tblCustomerNote", s, null));
            Assert.Equal("co", AliasGenerator.Generate("vCustomerOrders", s, null));
            Assert.Equal("v", AliasGenerator.Generate("Vendor", s, null));
            Assert.Equal("c1", AliasGenerator.Generate("Customer", s, new[] { "c" }));
            // A reserved word is bracketed, generated or from a rule.
            Assert.Equal("[on]", AliasGenerator.Generate("Order_Number", s, null));
            Assert.Equal("[on]", AliasGenerator.Generate("Order_Number", new AliasSettings { Rules = { new AliasRule { Mask = "Order_*", Alias = "on" } } }, null));
            Assert.Equal("pc", AliasGenerator.Generate("ProductCategory", new AliasSettings { Rules = { new AliasRule { Mask = "Product*", Alias = "pc" } } }, null));
        }

        [Theory]
        [InlineData("efile_data_file47", "edf")]
        [InlineData("Sales2024", "s")]
        [InlineData("Order_2024_Archive", "oa")]
        [InlineData("tbl_2024", "t")]
        public void Alias_LeavesNumbersOut(string table, string alias)
        {
            Assert.Equal(alias, AliasGenerator.Generate(table, new AliasSettings(), null));
        }

        // ---------------------------------------------------------------- joins

        [Fact]
        public void Join_RelatedTablesFirst_ThenTheirOnConditions()
        {
            var list = At("select * from Sales.SalesOrderHeader as soh join |");
            Assert.Equal(CompletionKind.Table, list.Items[0].Kind);
            var related = list.Items.Where(i => i.Group == 0).Select(i => i.InsertText).ToList();
            Assert.Contains("Sales.Customer as c ", related);
            Assert.Contains("Sales.SalesOrderDetail as sod ", related);
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Join);
            // Picked, a table ends with a space and the list comes back with its ON conditions.
            Assert.All(list.Items.Where(i => i.Kind == CompletionKind.Table), i => Assert.True(i.ThenList));
            Assert.Equal("on c.CustomerID = soh.CustomerID", At("select * from Sales.SalesOrderHeader as soh join Sales.Customer as c |").Items[0].InsertText);
        }

        [Fact]
        public void Join_NoOnConditionToFollow_AfterFromApplyOrCrossJoin()
        {
            Assert.DoesNotContain(At("select * from |").Items, i => i.ThenList);
            Assert.DoesNotContain(At("select * from Sales.SalesOrderHeader as soh cross join |").Items, i => i.ThenList);
            Assert.DoesNotContain(At("select * from Sales.SalesOrderHeader as soh cross apply |").Items, i => i.ThenList);
        }

        [Fact]
        public void On_SuggestsForeignKeyCondition()
        {
            var list = At("select * from Sales.SalesOrderHeader as soh join Sales.Customer as c on |");
            Assert.Equal("c.CustomerID = soh.CustomerID", list.Items[0].InsertText);
        }

        [Fact]
        public void AfterJoinedTable_SuggestsOnConditionAndNoSecondAs()
        {
            var list = At("select * from Sales.SalesOrderHeader as soh join Sales.Customer as c |");
            Assert.Equal("on c.CustomerID = soh.CustomerID", list.Items[0].InsertText);
            Assert.DoesNotContain("as", Inserts(list));
            Assert.Contains("where", Inserts(list));
        }

        [Fact]
        public void AfterJoinedTable_TypingOnKeepsTheCondition()
        {
            var list = At("select * from Sales.SalesOrderHeader as soh left join Sales.Customer as c o|");
            Assert.Equal("on c.CustomerID = soh.CustomerID", list.Items[0].InsertText);
        }

        [Fact]
        public void AfterFromOrCrossJoin_NoOnCondition()
        {
            Assert.DoesNotContain(At("select * from Sales.SalesOrderHeader as soh |").Items, i => i.Kind == CompletionKind.Join);
            Assert.DoesNotContain(At("select * from Sales.SalesOrderHeader as soh cross join Sales.Customer as c |").Items, i => i.Kind == CompletionKind.Join);
        }

        [Fact]
        public void On_ReverseOffPutsEarlierTableFirst()
        {
            var engine = new CompletionEngine(new CompletionSettings { ReverseJoinCondition = false }, TestProfiles.LowerCaseLeadingCommas(), 170);
            string text = "select * from Sales.SalesOrderHeader as soh join Sales.Customer as c on ";
            var list = engine.Complete(text, text.Length, Md);
            Assert.Equal("soh.CustomerID = c.CustomerID", list.Items[0].InsertText);
        }

        [Fact]
        public void On_WithoutForeignKeyMatchesKeyColumnNames()
        {
            var list = At("select * from Sales.Customer as c join tblCustomerNote as cn on |");
            Assert.Contains("cn.CustomerID = c.CustomerID", Inserts(list));
        }

        // ---------------------------------------------------------------- columns

        [Fact]
        public void Columns_ThroughAlias()
        {
            var list = At("select soh.| from Sales.SalesOrderHeader as soh");
            Assert.Equal(new[] { "SalesOrderID", "OrderDate", "CustomerID", "TotalDue", "Status" }, Labels(list));
        }

        [Fact]
        public void Columns_UnqualifiedAreInsertedWithAlias()
        {
            var list = At("select | from Sales.SalesOrderHeader as soh join Sales.Customer as c on c.CustomerID = soh.CustomerID");
            Assert.Contains("soh.OrderDate", Inserts(list));
            Assert.Contains("c.PersonID", Inserts(list));
            // CustomerID exists in both: labels say which.
            Assert.Contains("soh.CustomerID", Labels(list));
            Assert.Contains("c.CustomerID", Labels(list));
        }

        [Fact]
        public void Columns_InWhereAfterAnd()
        {
            var list = At("select * from Sales.Customer c where c.CustomerID = 1 and |");
            Assert.Contains("c.TerritoryID", Inserts(list));
        }

        [Fact]
        public void Columns_TableNameAsQualifierWithoutAlias()
        {
            var list = At("select Customer.| from Sales.Customer");
            Assert.Contains("PersonID", Labels(list));
        }

        [Fact]
        public void Columns_SecondQueryOfUnion()
        {
            var list = At("select c.CustomerID from Sales.Customer c union all select p.| from Production.Product p");
            Assert.Equal(new[] { "ProductID", "Name" }, Labels(list));
        }

        [Fact]
        public void Columns_Cte()
        {
            var list = At("with totals as (select CustomerID, Total = sum(TotalDue) from Sales.SalesOrderHeader group by CustomerID)\nselect t.| from totals t");
            Assert.Equal(new[] { "CustomerID", "Total" }, Labels(list));
        }

        [Fact]
        public void Columns_DerivedTable()
        {
            var list = At("select d.| from (select soh.CustomerID, sum(soh.TotalDue) as Total from Sales.SalesOrderHeader soh group by soh.CustomerID) d");
            Assert.Equal(new[] { "CustomerID", "Total" }, Labels(list));
        }

        [Fact]
        public void Columns_TempTableAndTableVariable()
        {
            var list = At("create table #work (Id int, Amount money);\nselect w.| from #work w");
            Assert.Equal(new[] { "Id", "Amount" }, Labels(list));
            var list2 = At("declare @ids table (Id int primary key, Name varchar(20));\nselect i.| from @ids i");
            Assert.Equal(new[] { "Id", "Name" }, Labels(list2));
        }

        [Fact]
        public void Columns_SelectIntoTempTable()
        {
            var list = At("select c.CustomerID, c.PersonID into #c from Sales.Customer c;\nselect x.| from #c x");
            Assert.Equal(new[] { "CustomerID", "PersonID" }, Labels(list));
        }

        [Fact]
        public void Columns_CorrelatedSubquerySeesOuterAlias()
        {
            var list = At("select * from Sales.Customer c where exists (select 1 from Sales.SalesOrderHeader soh where soh.CustomerID = c.|)");
            Assert.Contains("CustomerID", Labels(list));
            var list2 = At("select * from Sales.Customer c where exists (select 1 from Sales.SalesOrderHeader soh where |)");
            Assert.Contains("c.PersonID", Inserts(list2));
            Assert.Contains("soh.TotalDue", Inserts(list2));
        }

        [Fact]
        public void Columns_UpdateSet()
        {
            var list = At("update Sales.Customer set |");
            Assert.Equal(new[] { "PersonID", "TerritoryID" }, Labels(list).Where(l => !l.StartsWith("@")).ToArray());
            var list2 = At("update c set | from Sales.Customer c");
            Assert.Contains("PersonID", Labels(list2));
        }

        [Fact]
        public void Columns_InsertList()
        {
            var list = At("insert into Sales.SalesOrderHeader (|");
            Assert.Equal("(all columns)", list.Items[0].Label);
            Assert.Equal("OrderDate, CustomerID, TotalDue, Status", list.Items[0].InsertText);
        }

        [Fact]
        public void Columns_StatementAfterAnother()
        {
            var list = At("select 1\nselect c.| from Sales.Customer c");
            Assert.Contains("PersonID", Labels(list));
            var list2 = At("select * from Production.Product p\nselect | from Sales.Customer c");
            Assert.Contains("c.PersonID", Inserts(list2));
            Assert.DoesNotContain("p.Name", Inserts(list2));
        }

        [Fact]
        public void Columns_InsideIfBlock()
        {
            var list = At("if exists (select 1 from Sales.Customer)\nbegin\n\tselect c.| from Sales.Customer c\nend");
            Assert.Contains("PersonID", Labels(list));
        }

        // ---------------------------------------------------------------- other lists

        [Fact]
        public void Exec_ListsProceduresThenParameters()
        {
            var list = At("exec |");
            Assert.Contains("uspGetCustomer", Labels(list));
            var list2 = At("exec dbo.uspGetCustomer @CustomerID = 1, |");
            Assert.Equal(new[] { "@Verbose" }, list2.Items.Where(i => i.Kind == CompletionKind.Parameter).Select(i => i.Label).ToArray());
        }

        [Fact]
        public void Exec_ParametersKeepDeclaredOrder()
        {
            var list = At("exec dbo.uspGetCustomer |");
            var sorted = CompletionMatcher.FilterAndSort(list.Items, "", Settings);
            Assert.Equal(new[] { "@CustomerID", "@Verbose" }, sorted.Where(i => i.Kind == CompletionKind.Parameter).Select(i => i.Label).ToArray());
        }

        [Fact]
        public void UseStatementSwitchesDatabase()
        {
            Assert.Equal("Shop", Engine.DatabaseInUse("use master\ngo\nuse [Shop];\nselect ", 30));
            Assert.Null(Engine.DatabaseInUse("-- use master\nselect 1", 20));
            Assert.Equal("master", Engine.DatabaseInUse("use master\nselect * from t option (use hint ('x'))", 50));
        }

        [Fact]
        public void Alter_ListsProcedures()
        {
            var list = At("alter procedure |");
            Assert.Contains("uspGetCustomer", Labels(list));
            Assert.True(list.Items.First(i => i.Label == "uspGetCustomer").ExpandsDefinition);
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Table);
        }

        [Fact]
        public void Functions_ScalarUdfIsSchemaQualified()
        {
            var list = At("select | from Sales.Customer c");
            var f = list.Items.First(i => i.Label == "dbo.ufnGetTotal");
            Assert.Equal("dbo.ufnGetTotal()", f.InsertText);
            Assert.Equal("dbo.ufnGetTotal(".Length, f.CaretOffset);
            Assert.Equal("getdate()", list.Items.First(i => i.Label == "getdate").InsertText);
        }

        [Fact]
        public void StatementStart_Keywords()
        {
            var list = At("sel|");
            Assert.Contains("select", Labels(list));
        }

        [Fact]
        public void NothingInCommentsOrStrings()
        {
            Assert.True(At("-- select * from |").IsEmpty);
            Assert.True(At("select 'abc |' from Sales.Customer").IsEmpty);
            Assert.True(At("/* from | */").IsEmpty);
        }

        [Fact]
        public void Variables()
        {
            var list = At("declare @count int, @name varchar(10);\nselect @|");
            Assert.Equal(new[] { "@count", "@name" }, Labels(list));
        }

        // ---------------------------------------------------------------- Tab expansions

        [Fact]
        public void Star_SingleTableWithAlias()
        {
            Assert.Equal(
                "select\r\n\tc.CustomerID\r\n\t,c.PersonID\r\n\t,c.TerritoryID\r\n\t,c.AccountNumber\r\nfrom Sales.Customer as c",
                Expand("select *| from Sales.Customer as c"));
        }

        [Fact]
        public void Star_NoAlias()
        {
            Assert.Equal("select\n\tProductID\n\t,Name\nfrom\n\tProduction.Product", Expand("select *|\nfrom\n\tProduction.Product"));
        }

        [Fact]
        public void Star_Qualified()
        {
            Assert.Equal(
                "select\r\n\tp.ProductID\r\n\t,p.Name\r\n\t,c.CustomerID from Production.Product p cross join Sales.Customer c",
                Expand("select p.*|, c.CustomerID from Production.Product p cross join Sales.Customer c"));
        }

        [Fact]
        public void Star_NotInCount()
        {
            Assert.Null(Expand("select count(*|) from Sales.Customer c"));
        }

        [Fact]
        public void Star_TopAndMultipleLines()
        {
            Assert.Equal(
                "select top 10\n\tp.ProductID\n\t,p.Name\nfrom Production.Product p",
                Expand("select top 10 *|\nfrom Production.Product p"));
        }

        [Fact]
        public void Star_OnItsOwnLineKeepsItsIndent()
        {
            Assert.Equal(
                "\tselect\n\t\tp.ProductID\n\t\t,p.Name\n\tfrom Production.Product p",
                Expand("\tselect\n\t\t*|\n\tfrom Production.Product p"));
        }

        [Fact]
        public void Star_AfterLeadingComma()
        {
            Assert.Equal(
                "select\n\tc.CustomerID\n\t,p.ProductID\n\t,p.Name\nfrom Production.Product p cross join Sales.Customer c",
                Expand("select\n\tc.CustomerID\n\t,p.*|\nfrom Production.Product p cross join Sales.Customer c"));
        }

        [Fact]
        public void Star_InSubqueryIndentsFromItsSelect()
        {
            Assert.Equal(
                "select x.ProductID\nfrom\n\t(\n\t\tselect\n\t\t\tProductID\n\t\t\t,Name\n\t\tfrom Production.Product\n\t) as x",
                Expand("select x.ProductID\nfrom\n\t(\n\t\tselect *| from Production.Product\n\t) as x"));
        }

        [Theory]
        [InlineData("select\n\t*| \nfrom Production.Product")]
        [InlineData("select\n\t *| \nfrom Production.Product")]
        [InlineData("select *| from Production.Product")]
        public void Star_AlignFirstItem(string textWithCaret)
        {
            var profile = TestProfiles.LowerCaseLeadingCommas();
            profile.Lists.AlignFirstItem = true;
            var engine = new CompletionEngine(Settings, profile, 170);
            int caret = textWithCaret.IndexOf('|');
            string text = textWithCaret.Remove(caret, 1);
            var edit = engine.TryExpand(text, caret, Md);
            Assert.NotNull(edit);
            string result = text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
            Assert.StartsWith("select\n\t ProductID\n\t,Name", result.Replace("\r\n", "\n"));
        }

        [Fact]
        public void Star_TrailingCommaProfileAndSpaces()
        {
            var profile = TestProfiles.LowerCaseLeadingCommas();
            profile.Lists.CommaBeforeItem = false;
            profile.Text.UseTabs = false;
            var engine = new CompletionEngine(Settings, profile, 170);
            string text = "select * from Production.Product";
            var edit = engine.TryExpand(text, "select *".Length, Md);
            Assert.NotNull(edit);
            string result = text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
            Assert.Equal("select\r\n    ProductID,\r\n    Name\r\nfrom Production.Product", result);
        }

        private static readonly CompletionEngine Formatting =
            new CompletionEngine(Settings, TestProfiles.LowerCaseLeadingCommas(), 170, new FormattingSettings());

        private static (string text, int caret) ExpandFormatted(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            string text = textWithCaret.Remove(caret, 1);
            var edit = Formatting.TryExpand(text, caret, Md);
            Assert.NotNull(edit);
            return (text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length), edit.Caret);
        }

        [Fact]
        public void Star_FormatsTheStatementWithTheProfile()
        {
            var (text, caret) = ExpandFormatted("select *| from Sales.Customer c\r\n");
            Assert.Equal("select\r\n\tc.CustomerID\r\n\t,c.PersonID\r\n\t,c.TerritoryID\r\n\t,c.AccountNumber\r\nfrom\r\n\tSales.Customer c\r\n", text);
            Assert.Equal(text.IndexOf("c.AccountNumber") + "c.AccountNumber".Length, caret);
        }

        [Fact]
        public void Star_FormatsOnlyItsOwnStatement()
        {
            var (text, _) = ExpandFormatted("select   1\n\nselect p.*| from Production.Product p\n\nselect   2\n");
            Assert.Equal("select   1\n\nselect\n\tp.ProductID\n\t,p.Name\nfrom\n\tProduction.Product p\n\nselect   2\n", text);
        }

        [Fact]
        public void Star_UnfinishedStatementFallsBackToStacking()
        {
            var (text, _) = ExpandFormatted("select *| from Production.Product p where");
            Assert.Equal("select\r\n\tp.ProductID\r\n\t,p.Name\r\nfrom Production.Product p where", text);
        }

        [Fact]
        public void Alter_FillsDefinition()
        {
            string result = Expand("alter procedure dbo.uspGetCustomer|");
            Assert.Equal(
                "-- gets one customer\r\nalter PROCEDURE dbo.uspGetCustomer\r\n    @CustomerID int,\r\n    @Verbose bit = 0\r\nAS\r\nBEGIN\r\n    SELECT * FROM Sales.Customer WHERE CustomerID = @CustomerID;\r\nEND",
                result);
        }

        [Fact]
        public void Alter_CaretStaysAfterTheName()
        {
            string text = "use Shop\ngo\nalter proc uspGetCustomer\n";
            var edit = Engine.TryExpand(text, text.Length - 1, Md);
            string result = text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
            Assert.Equal("use Shop\ngo\n-- gets one customer\nalter PROCEDURE dbo.uspGetCustomer", result.Substring(0, edit.Caret));
        }

        [Fact]
        public void Alter_TabAgainDoesNotFillTwice()
        {
            string text = "alter procedure dbo.uspGetCustomer";
            var edit = Engine.TryExpand(text, text.Length, Md);
            string once = text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
            Assert.Null(Engine.TryExpand(once, edit.Caret, Md));
        }

        [Theory]
        [InlineData("alter procedure dbo.uspGetCustomer|", ExpansionKind.Definition)]
        [InlineData("alter proc uspGetCustomer|", ExpansionKind.Definition)]
        [InlineData("alter view vCustomerOrders|", ExpansionKind.Definition)]
        [InlineData("alter view vNoSuchView|", ExpansionKind.None)]
        [InlineData("alter procedure dbo.uspGetCustomer| @CustomerID int as select 1", ExpansionKind.None)]
        [InlineData("alter proc uspGet|Customer", ExpansionKind.None)]
        [InlineData("select *| from Sales.Customer", ExpansionKind.Columns)]
        [InlineData("select CustomerID| from Sales.Customer", ExpansionKind.None)]
        public void ExpansionAt_SaysWhatTabWouldDo(string textWithCaret, ExpansionKind expected)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.Equal(expected, Engine.ExpansionAt(textWithCaret.Remove(caret, 1), caret, Md));
        }

        [Fact]
        public void Alter_FillsWhenAnotherStatementFollows()
        {
            Assert.NotNull(Expand("alter procedure dbo.uspGetCustomer|\n\nselect 1"));
        }

        [Theory]
        [InlineData("ALTER VIEW [dbo] . [v] AS SELECT 1", "ALTER VIEW [dbo] . [v]")]
        [InlineData("/* c */ ALTER FUNCTION f() RETURNS int AS BEGIN RETURN 1 END", "/* c */ ALTER FUNCTION f")]
        [InlineData("ALTER TRIGGER s.t ON s.x AFTER INSERT AS SELECT 1", "ALTER TRIGGER s.t")]
        public void NameEndInAlter_FindsTheName(string body, string upToName)
        {
            Assert.Equal(upToName.Length, CompletionEngine.NameEndInAlter(body, 170));
        }

        [Fact]
        public void Alter_WithoutSchemaAndAfterOtherStatements()
        {
            string result = Expand("use Shop\ngo\nalter proc uspGetCustomer|\n");
            Assert.StartsWith("use Shop\ngo\n-- gets one customer\nalter PROCEDURE dbo.uspGetCustomer\n", result);
        }

        [Fact]
        public void Alter_NotWhenBodyFollows()
        {
            Assert.Null(Expand("alter procedure dbo.uspGetCustomer| @x int as select 1"));
        }

        [Fact]
        public void ToAlter_CreateOrAlter()
        {
            Assert.Equal("ALTER VIEW v AS SELECT 1", CompletionEngine.ToAlter("CREATE OR ALTER VIEW v AS SELECT 1", "ALTER", 170));
        }

        // ---------------------------------------------------------------- matching

        [Fact]
        public void Matcher_Scores()
        {
            Assert.Equal(0, CompletionMatcher.Score("Customer", "customer"));
            Assert.Equal(1, CompletionMatcher.Score("CustomerID", "cust"));
            Assert.Equal(2, CompletionMatcher.Score("SalesOrderHeader", "soh"));
            Assert.Equal(2, CompletionMatcher.Score("SalesOrderHeader", "SalOH"));
            Assert.Equal(3, CompletionMatcher.Score("SalesOrderHeader", "Order"));
            Assert.Equal(4, CompletionMatcher.Score("SalesOrderHeader", "rder"));
            Assert.Equal(-1, CompletionMatcher.Score("SalesOrderHeader", "xyz"));
        }

        [Theory]
        [InlineData("filelog", 3)]   // file + log, words after the first
        [InlineData("datafile", 3)]
        [InlineData("FILELOG", 3)]
        [InlineData("flelog", 6)]    // the letters in order, with gaps
        [InlineData("eata", 6)]
        [InlineData("fi", 3)]        // a later occurrence starts a word (file)
        [InlineData("il", 4)]        // two letters inside words: contains only
        [InlineData("df", -1)]       // two letters: no humps from a later word, no fuzzy
        [InlineData("logfile", -1)]  // out of order
        public void Matcher_LaterWordsAndFuzzy(string typed, int expected)
        {
            Assert.Equal(expected, CompletionMatcher.Score("efile_data_file_log", typed));
        }

        [Fact]
        public void Matcher_FuzzyCanBeTurnedOff()
        {
            Assert.Equal(-1, CompletionMatcher.Score("efile_data_file_log", "flelog", fuzzy: false));
            var settings = new CompletionSettings { FuzzyFiltering = false };
            var items = new[] { new CompletionItem { Label = "efile_data_file_log" } };
            Assert.Empty(CompletionMatcher.FilterAndSort(items, "flelog", settings));
            Assert.Single(CompletionMatcher.FilterAndSort(items, "filelog", settings)); // later-word humps stay
        }

        [Fact]
        public void Matcher_AWordMatchInALaterGroupBeatsScatteredLetters()
        {
            // Typing "ident": the tables only hold the letters scattered; the database has a word starting with them.
            var items = new[]
            {
                new CompletionItem { Label = "BridgeEntries", Kind = CompletionKind.Table, Group = 0 },
                new CompletionItem { Label = "RideEvents", Kind = CompletionKind.Table, Group = 0 },
                new CompletionItem { Label = "Sales_IdentityArchive", Kind = CompletionKind.Database, Group = 2 },
            };
            var sorted = CompletionMatcher.FilterAndSort(items, "ident", Settings);
            Assert.Equal("Sales_IdentityArchive", sorted[0].Label);
            Assert.Equal(3, sorted.Count);
        }

        [Fact]
        public void Matcher_GroupsStillOrderMatchesOfTheSameKind()
        {
            // Both match where a word starts: the table's group comes first.
            var items = new[]
            {
                new CompletionItem { Label = "Sales_IdentityArchive", Kind = CompletionKind.Database, Group = 2 },
                new CompletionItem { Label = "UserIdentities", Kind = CompletionKind.Table, Group = 0 },
            };
            var sorted = CompletionMatcher.FilterAndSort(items, "ident", Settings);
            Assert.Equal("UserIdentities", sorted[0].Label);
        }

        [Fact]
        public void Matcher_FuzzyRanksAfterCloserMatches_TighterFirst()
        {
            var items = new[]
            {
                new CompletionItem { Label = "fxlxexlxoxg" },          // fuzzy, six runs
                new CompletionItem { Label = "efile_data_file_log" },  // fuzzy, three runs (f, le, log)
                new CompletionItem { Label = "flelogs" },              // prefix
            };
            var sorted = CompletionMatcher.FilterAndSort(items, "flelog", Settings);
            Assert.Equal(new[] { "flelogs", "efile_data_file_log", "fxlxexlxoxg" }, sorted.Select(i => i.Label).ToArray());
            Assert.Equal(2, CompletionMatcher.FuzzyCost("efile_data_file_log", "flelog"));
            Assert.Equal(0, CompletionMatcher.FuzzyCost("xxfilelogxx", "filelog"));
            Assert.Equal(1, CompletionMatcher.FuzzyCost("efile_data_file_log", "filelog"));
            Assert.Equal(-1, CompletionMatcher.FuzzyCost("efile_data_file_log", "filelogx"));
        }

        [Fact]
        public void Matcher_JoinOnTheNameBeatsLettersScatteredThroughTheCondition()
        {
            // "invoiceno": Invoice + No(tes) in the table's name, against letters that are only in order across the
            // whole suggestion ("Invoice_ReferenceNumber as irn on ...": n in Reference, o in "on").
            var items = new[]
            {
                new CompletionItem { Label = "Invoice_ReferenceNumber as irn on irn.InvoiceId = i.Id", FilterText = "Invoice_ReferenceNumber", Kind = CompletionKind.Join, Order = 0 },
                new CompletionItem { Label = "Invoice_Notes as n on n.InvoiceId = i.Id", FilterText = "Invoice_Notes", Kind = CompletionKind.Join, Order = 1 },
                new CompletionItem { Label = "Sales.Invoice_Lines as il on il.InvoiceId = i.Id", FilterText = "Invoice_Lines", Kind = CompletionKind.Join },
            };
            var sorted = CompletionMatcher.FilterAndSort(items, "invoiceno", Settings);
            Assert.Equal(new[] { "Invoice_Notes" }, sorted.Select(i => i.FilterText).ToArray());
            // The schema in front of the name still counts.
            Assert.Equal("Invoice_Lines", CompletionMatcher.FilterAndSort(items, "sil", Settings)[0].FilterText);
        }

        [Theory]
        [InlineData("ORN")]
        [InlineData("orn")]
        public void Matcher_WordInitialsBeatAHumpThatContinuesAWord(string typed)
        {
            var items = new[]
            {
                new CompletionItem { Label = "Order_Notes" },            // Or + N
                new CompletionItem { Label = "Order_ReferenceNumber" },  // O + R + N
            };
            var sorted = CompletionMatcher.FilterAndSort(items, typed, Settings);
            Assert.Equal("Order_ReferenceNumber", sorted[0].Label);
            Assert.Equal(0, CompletionMatcher.HumpCost("Order_ReferenceNumber", typed));
            Assert.Equal(1, CompletionMatcher.HumpCost("Order_Notes", typed));
        }

        [Fact]
        public void Matcher_WholeWordsBeatLettersScatteredOverLaterWords()
        {
            var items = new[]
            {
                new CompletionItem { Label = "shop_data_order_line_grid_note_entries" }, // shop + line (or shop + lin + e)
                new CompletionItem { Label = "shop_data_order3_lost_in_new_events" },    // shop + l + i + n + e
                new CompletionItem { Label = "shop_data_order_line_sub_returns" },
                new CompletionItem { Label = "shop_data_order_line" },                   // shop + line, nothing after
            };
            var sorted = CompletionMatcher.FilterAndSort(items, "shopline", Settings);
            Assert.Equal("shop_data_order_line", sorted[0].Label);
            Assert.Equal("shop_data_order3_lost_in_new_events", sorted[sorted.Count - 1].Label);
            Assert.Equal(0, CompletionMatcher.HumpCost("shop_data_order_line", "shopline"));
        }

        [Theory]
        [InlineData("#moo", "moo", 1)]
        [InlineData("#moo", "mo", 1)]
        [InlineData("##moo", "moo", 1)]
        [InlineData("#moo", "#moo", 0)]
        [InlineData("@TotalCount", "tot", 1)]
        [InlineData("@TotalCount", "TC", 2)]
        [InlineData("#OrderLines", "OL", 2)]
        [InlineData("#moo", "oo", 4)]
        public void Matcher_TempTablesAndVariablesMatchAfterTheSign(string candidate, string typed, int expected)
        {
            Assert.Equal(expected, CompletionMatcher.Score(candidate, typed));
        }

        [Fact]
        public void Matcher_PrefixBeatsCamelCase()
        {
            var items = new[]
            {
                new CompletionItem { Label = "SalesOrderHeader" },
                new CompletionItem { Label = "Sohns" },
            };
            var sorted = CompletionMatcher.FilterAndSort(items, "soh", Settings);
            Assert.Equal("Sohns", sorted[0].Label);
        }
    }
}
