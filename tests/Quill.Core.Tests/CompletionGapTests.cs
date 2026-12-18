using System.Collections.Generic;
using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>
    /// Completion outside queries: GRANT / DENY / REVOKE, principals, DDL and maintenance statements, names in
    /// string arguments, inserted / deleted, and Tab after "exec proc" (the parameters). The "Shop" model is
    /// invented.
    /// </summary>
    public class CompletionGapTests
    {
        private static readonly CompletionSettings Settings = new CompletionSettings();
        private static readonly CompletionEngine Engine = new CompletionEngine(Settings, TestProfiles.LowerCaseLeadingCommas(), 170);
        private static readonly CompletionEngine Formatting = new CompletionEngine(Settings, TestProfiles.LowerCaseLeadingCommas(), 170, new FormattingSettings());

        private static DbColumn Col(string name, string type, bool pk = false, bool identity = false) =>
            new DbColumn { Name = name, DataType = type, IsPrimaryKey = pk, IsIdentity = identity };

        private static DbParameter Param(string name, string type, bool output = false, bool hasDefault = false) =>
            new DbParameter { Name = name, DataType = type, IsOutput = output, HasDefault = hasDefault };

        private static StaticMetadata Metadata()
        {
            var db = new DatabaseModel
            {
                Name = "Shop",
                DefaultSchema = "dbo",
                Objects =
                {
                    new DbObject { Schema = "Sales", Name = "Customer", Kind = DbObjectKind.Table, Columns = { Col("CustomerID", "int", pk: true, identity: true), Col("Name", "nvarchar(50)"), Col("TerritoryID", "int") } },
                    new DbObject { Schema = "Sales", Name = "OrderHeader", Kind = DbObjectKind.Table, Columns = { Col("OrderID", "int", pk: true), Col("CustomerID", "int"), Col("OrderDate", "date") } },
                    new DbObject { Schema = "dbo", Name = "Order", Kind = DbObjectKind.Table, Columns = { Col("OrderID", "int", pk: true), Col("Status", "tinyint") } },
                    new DbObject { Schema = "dbo", Name = "vCustomer", Kind = DbObjectKind.View, Columns = { Col("CustomerID", "int"), Col("Name", "nvarchar(50)") } },
                    new DbObject { Schema = "dbo", Name = "Order_GetTotals", Kind = DbObjectKind.Procedure, Parameters = { Param("@OrderId", "int"), Param("@TId", "int") } },
                    new DbObject { Schema = "dbo", Name = "Order_Insert", Kind = DbObjectKind.Procedure, Parameters = { Param("@Status", "tinyint"), Param("@NewId", "int", output: true) } },
                    new DbObject { Schema = "dbo", Name = "Order_Archive", Kind = DbObjectKind.Procedure, Parameters = { Param("@Before", "date") } },
                    new DbObject { Schema = "dbo", Name = "Clr_Notify", Kind = DbObjectKind.Procedure, Parameters = { Param("@Message", "nvarchar(200)", hasDefault: true) } },
                    new DbObject { Schema = "Sales", Name = "Customer_List", Kind = DbObjectKind.Procedure },
                    new DbObject { Schema = "dbo", Name = "fnTotal", Kind = DbObjectKind.ScalarFunction, ReturnType = "money", Parameters = { Param("@OrderID", "int") } },
                    new DbObject { Schema = "dbo", Name = "tvfOrders", Kind = DbObjectKind.TableFunction, Parameters = { Param("@CustomerID", "int") }, Columns = { Col("OrderID", "int") } },
                    new DbObject { Schema = "dbo", Name = "Orders", Kind = DbObjectKind.Synonym, BaseObjectName = "[dbo].[Order]" },
                    new DbObject { Schema = "dbo", Name = "trOrder_Audit", Kind = DbObjectKind.Trigger },
                    new DbObject { Schema = "dbo", Name = "IdList", Kind = DbObjectKind.TableType, Columns = { Col("Id", "int") } },
                },
                Principals =
                {
                    new DbPrincipal { Name = "AppUser", Kind = DbPrincipalKind.User },
                    new DbPrincipal { Name = "dbo", Kind = DbPrincipalKind.User },
                    new DbPrincipal { Name = "CONTOSO\\Analysts", Kind = DbPrincipalKind.Group },
                    new DbPrincipal { Name = "ReportReaders", Kind = DbPrincipalKind.Role },
                    new DbPrincipal { Name = "BillingApp", Kind = DbPrincipalKind.ApplicationRole },
                    new DbPrincipal { Name = "public", Kind = DbPrincipalKind.Role, IsBuiltIn = true },
                    new DbPrincipal { Name = "db_datareader", Kind = DbPrincipalKind.Role, IsBuiltIn = true },
                },
            };
            db.Schemas.Add("Billing");
            var archive = new DatabaseModel { Name = "Archive", DefaultSchema = "dbo" };
            return new StaticMetadata(db, archive)
                .WithDefinition("dbo", "Order_GetTotals", "CREATE PROCEDURE dbo.Order_GetTotals\r\n    @OrderId int,\r\n    @TId int = 0\r\nAS\r\nSELECT OrderID FROM dbo.[Order] WHERE OrderID = @OrderId;\r\n")
                .WithDefinition("dbo", "Order_Insert", "create proc dbo.Order_Insert (@Status tinyint = 1, @NewId int = null output)\r\nwith execute as owner\r\nas\r\nbegin\r\n    set @NewId = 1;\r\nend\r\n");
        }

        private static readonly StaticMetadata Md = Metadata();

        private static CompletionList At(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.True(caret >= 0, "no caret marker");
            return Engine.Complete(textWithCaret.Remove(caret, 1), caret, Md);
        }

        private static List<string> Labels(string textWithCaret) => At(textWithCaret).Items.Select(i => i.Label).ToList();

        private static List<string> Labels(CompletionList list) => list.Items.Select(i => i.Label).ToList();

        private static string InsertOf(CompletionList list, string label) => list.Items.First(i => i.Label == label).InsertText;

        private static string Expand(CompletionEngine engine, string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            string text = textWithCaret.Remove(caret, 1);
            var edit = engine.TryExpand(text, caret, Md);
            if (edit == null) return null;
            return text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
        }

        private static ExpansionKind ExpansionAt(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            return Engine.ExpansionAt(textWithCaret.Remove(caret, 1), caret, Md);
        }

        // ---------------------------------------------------------------- GRANT, DENY, REVOKE

        [Theory]
        [InlineData("grant execute on [dbo].[Order_GetH|] to AppUser")]
        [InlineData("grant execute on dbo.Order_GetH|")]
        [InlineData("grant execute on Order_|")]
        [InlineData("grant exec on object::dbo.|")]
        [InlineData("deny execute on |")]
        [InlineData("revoke execute on dbo.| from AppUser")]
        public void Grant_OnListsProcedures(string textWithCaret)
        {
            var list = At(textWithCaret);
            Assert.Equal("ObjectName", list.Clause);
            Assert.Contains("Order_GetTotals", Labels(list));
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Table);
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Database);
        }

        [Fact]
        public void Grant_ExecuteOn_ProceduresAndScalarFunctionsWithSchemas()
        {
            var list = At("grant execute on |");
            Assert.Contains("Order_GetTotals", Labels(list));
            Assert.Contains("Sales.Customer_List", Labels(list));
            Assert.Contains("fnTotal", Labels(list));
            Assert.Contains("Sales", Labels(list));
            Assert.DoesNotContain("tvfOrders", Labels(list));
            Assert.False(list.Items.First(i => i.Label == "Order_GetTotals").ExpandsDefinition);
        }

        [Fact]
        public void Grant_SelectOn_RowsetsWithoutCallParentheses()
        {
            var list = At("grant select, insert on |");
            Assert.Contains("Sales.Customer", Labels(list));
            Assert.Contains("vCustomer", Labels(list));
            Assert.Equal("tvfOrders", InsertOf(list, "tvfOrders"));
            Assert.Equal("[Order]", InsertOf(list, "Order"));
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Procedure);
        }

        [Fact]
        public void Grant_OtherPermissions_AnyObject()
        {
            var labels = Labels("grant view definition on |");
            Assert.Contains("Order_GetTotals", labels);
            Assert.Contains("Sales.Customer", labels);
        }

        [Fact]
        public void Grant_OnSchemaTypeUserRole()
        {
            Assert.Equal(new[] { "Billing", "dbo", "Sales" }, Labels("grant execute on schema::|").OrderBy(x => x).ToArray());
            Assert.Equal(new[] { "Billing", "dbo", "Sales" }, Labels("grant select on schema :: Sa|").OrderBy(x => x).ToArray());
            var types = At("grant execute on type::|");
            Assert.Contains("IdList", Labels(types));
            Assert.DoesNotContain(types.Items, i => i.Kind == CompletionKind.Table || i.Kind == CompletionKind.Procedure);
            Assert.Equal(new[] { "AppUser", "CONTOSO\\Analysts", "dbo" }, Labels("grant impersonate on user::|").OrderBy(x => x).ToArray());
            Assert.Equal(new[] { "db_datareader", "ReportReaders" }, Labels("grant alter on role::|").OrderBy(x => x).ToArray());
            Assert.Contains("Archive", Labels("grant connect on database::|"));
        }

        [Theory]
        [InlineData("grant execute on dbo.Order_GetTotals to |")]
        [InlineData("grant execute on [dbo].[Order_GetTotals] to AppUser, |")]
        [InlineData("grant create table to |")]
        [InlineData("deny select on Sales.Customer to Rep|")]
        [InlineData("revoke execute on dbo.Order_GetTotals from |")]
        [InlineData("revoke grant option for select on Sales.Customer to |")]
        public void Grant_ToListsGrantees(string textWithCaret)
        {
            var list = At(textWithCaret);
            Assert.Equal("Principal", list.Clause);
            Assert.Equal(new[] { "AppUser", "BillingApp", "CONTOSO\\Analysts", "dbo", "public", "ReportReaders" }, Labels(list).OrderBy(x => x, System.StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.All(list.Items, i => Assert.Equal(CompletionKind.Principal, i.Kind));
            Assert.Equal("[CONTOSO\\Analysts]", InsertOf(list, "CONTOSO\\Analysts"));
            Assert.Equal("public", InsertOf(list, "public"));
        }

        [Fact]
        public void Grant_BuiltInRolesListAfterTheDatabasesOwn()
        {
            var sorted = CompletionMatcher.FilterAndSort(At("grant select on Sales.Customer to |").Items, "", Settings);
            Assert.Equal("public", sorted.Last().Label);
        }

        [Fact]
        public void Grant_AsGrantorTakesFixedRoles()
        {
            Assert.Contains("db_datareader", Labels("grant select on Sales.Customer to AppUser as |"));
        }

        [Fact]
        public void Grant_ColumnsOfTheSecurable()
        {
            Assert.Equal(new[] { "CustomerID", "Name", "TerritoryID" }, Labels("grant select on Sales.Customer (Name, |) to AppUser").OrderBy(x => x).ToArray());
            Assert.Contains("TerritoryID", Labels("grant update on object::Sales.Customer (|"));
        }

        [Theory]
        [InlineData("grant |")]
        [InlineData("grant select, |")]
        [InlineData("deny ex|")]
        [InlineData("revoke grant option for |")]
        public void Grant_PermissionNames(string textWithCaret)
        {
            var list = At(textWithCaret);
            Assert.Equal("Permission", list.Clause);
            Assert.Contains("execute", Labels(list));
            Assert.Contains("view definition", Labels(list));
        }

        [Fact]
        public void Grant_PermissionWordsDoNotStartStatements()
        {
            // SELECT, INSERT, EXECUTE, CREATE... after GRANT and commas are permissions, not new statements.
            Assert.Contains("Sales.Customer", Labels("grant select, insert, update, delete on |"));
            Assert.Contains("Order_GetTotals", Labels("grant execute on |\r\nselect 1"));
            Assert.Contains("Order_GetTotals", Labels("grant execute on dbo.|\r\nexec dbo.Order_GetTotals 1, 2"));
            Assert.Contains("AppUser", Labels("grant execute on dbo.Order_GetTotals to |\r\n\r\nselect 1"));
            // After the grantees, a new statement starts.
            Assert.Contains("Sales.Customer as c", At("grant select on Sales.Customer to AppUser\r\nselect * from |").Items.Select(i => i.InsertText));
            Assert.Contains("Sales.Customer as c", At("grant select on Sales.Customer to AppUser with grant option\r\nselect * from |").Items.Select(i => i.InsertText));
        }

        [Fact]
        public void StatementBoundary_CaretAfterAStatementThatCannotEndThere()
        {
            // Typing above existing code: the caret belongs to the statement it continues.
            Assert.Contains("Sales.Customer", Labels("delete from |\r\nselect 1 from dbo.[Order]"));
            Assert.Contains("Order_GetTotals", Labels("exec |\r\n\r\nselect 1"));
            // A complete statement above: a new one starts at the caret.
            Assert.Contains("select", Labels("set nocount on\r\n|\r\nselect 1"));
            Assert.Contains("select", Labels("select 1 from dbo.[Order]\r\n|\r\nselect 2"));
        }

        // ---------------------------------------------------------------- other places principals go

        [Fact]
        public void AlterRole_MembersAndRoles()
        {
            Assert.Equal(new[] { "AppUser", "CONTOSO\\Analysts", "dbo", "ReportReaders" }, Labels("alter role ReportReaders add member |").OrderBy(x => x, System.StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.Contains("AppUser", Labels("alter role db_datareader drop member |"));
            Assert.Equal(new[] { "db_datareader", "ReportReaders" }, Labels("alter role |").OrderBy(x => x).ToArray());
        }

        [Fact]
        public void AlterAuthorization_SecurableThenOwner()
        {
            Assert.Contains("Order_GetTotals", Labels("alter authorization on |"));
            Assert.Contains("Sales", Labels("alter authorization on schema::|"));
            var owners = Labels("alter authorization on schema::Sales to |");
            Assert.Contains("dbo", owners);
            Assert.Contains("ReportReaders", owners);
            Assert.DoesNotContain("public", owners);
        }

        [Fact]
        public void CreateSchema_Authorization()
        {
            Assert.Contains("AppUser", Labels("create schema Reporting authorization |"));
            Assert.Empty(Labels("create schema |"));
        }

        [Fact]
        public void Users_DropAlterAndDefaultSchema()
        {
            Assert.Equal(new[] { "AppUser", "CONTOSO\\Analysts", "dbo" }, Labels("drop user |").OrderBy(x => x).ToArray());
            Assert.Equal(new[] { "ReportReaders" }, Labels("drop role |"));
            Assert.Contains("AppUser", Labels("alter user |"));
            Assert.Contains("Sales", Labels("alter user AppUser with default_schema = |"));
            Assert.Contains("Billing", Labels("create user Reporter without login with default_schema = |"));
        }

        [Fact]
        public void ExecuteAsUser_NamesGoInAsWritten()
        {
            var list = At("execute as user = '|'");
            Assert.Contains("AppUser", Labels(list));
            Assert.Equal("CONTOSO\\Analysts", InsertOf(list, "CONTOSO\\Analysts"));
            Assert.DoesNotContain("ReportReaders", Labels(list));
        }

        [Fact]
        public void Principals_WaitForTheModel()
        {
            Assert.Empty(Engine.Complete("grant select on t to ", "grant select on t to ".Length, new StaticMetadata(null)).Items);
        }

        // ---------------------------------------------------------------- DROP, TRUNCATE

        [Theory]
        [InlineData("drop table |", "Sales.Customer", "vCustomer")]
        [InlineData("drop table if exists |", "Sales.Customer", "vCustomer")]
        [InlineData("drop table Sales.OrderHeader, |", "Sales.Customer", "vCustomer")]
        [InlineData("truncate table Sales.|", "Customer", "vCustomer")]
        [InlineData("drop view |", "vCustomer", "Sales.Customer")]
        [InlineData("drop procedure if exists dbo.|", "Order_GetTotals", "Customer")]
        [InlineData("drop proc Sales.Customer_List, |", "Order_Insert", "Customer")]
        [InlineData("drop function |", "fnTotal", "Order_GetTotals")]
        [InlineData("drop trigger |", "trOrder_Audit", "Order_GetTotals")]
        [InlineData("drop synonym |", "Orders", "Order")]
        [InlineData("drop type |", "IdList", "Order")]
        public void Drop_ListsTheKind(string textWithCaret, string listed, string notListed)
        {
            var labels = Labels(textWithCaret);
            Assert.Contains(listed, labels);
            Assert.DoesNotContain(notListed, labels);
        }

        [Fact]
        public void Drop_IndexSchemaDatabase()
        {
            Assert.Contains("Sales.Customer", Labels("drop index IX_Customer_Name on |"));
            Assert.Empty(Labels("drop index |"));
            Assert.Equal(new[] { "Billing", "dbo", "Sales" }, Labels("drop schema |").OrderBy(x => x).ToArray());
            Assert.Contains("Archive", Labels("drop database |"));
        }

        // ---------------------------------------------------------------- ALTER TABLE

        [Theory]
        [InlineData("alter table Sales.Customer drop column |")]
        [InlineData("alter table Sales.Customer drop column if exists Name, |")]
        [InlineData("alter table Sales.Customer alter column |")]
        [InlineData("alter table Sales.Customer add constraint PK_Customer primary key clustered (|)")]
        [InlineData("alter table Sales.Customer add constraint UQ_Customer unique (Name, |)")]
        [InlineData("alter table Sales.Customer add constraint DF_Customer_Territory default 0 for |")]
        public void AlterTable_ColumnsOfTheTable(string textWithCaret)
        {
            var list = At(textWithCaret);
            Assert.Equal("TableColumns", list.Clause);
            Assert.Contains("TerritoryID", Labels(list));
            Assert.Contains("CustomerID", Labels(list));
            Assert.DoesNotContain("OrderDate", Labels(list));
        }

        [Fact]
        public void AlterTable_ForeignKeys()
        {
            Assert.Contains("CustomerID", Labels("alter table Sales.OrderHeader add constraint FK_Order_Customer foreign key (|)"));
            Assert.Contains("OrderDate", Labels("alter table Sales.OrderHeader add constraint FK_Order_Customer foreign key (|)"));
            var tables = Labels("alter table Sales.OrderHeader add constraint FK_Order_Customer foreign key (CustomerID) references |");
            Assert.Contains("Sales.Customer", tables);
            Assert.DoesNotContain("vCustomer", tables);
            var columns = Labels("alter table Sales.OrderHeader with check add foreign key (CustomerID) references Sales.Customer (|)");
            Assert.Contains("CustomerID", columns);
            Assert.DoesNotContain("OrderDate", columns);
        }

        [Fact]
        public void AlterTable_TriggersAndSwitch()
        {
            Assert.Equal(new[] { "trOrder_Audit" }, Labels("alter table dbo.[Order] disable trigger |"));
            Assert.Equal(new[] { "trOrder_Audit" }, Labels("alter table dbo.[Order] enable trigger |"));
            Assert.Contains("Sales.Customer", Labels("alter table dbo.[Order] switch to |"));
            Assert.Contains("Sales.Customer", Labels("alter table |"));
            Assert.Empty(Labels("alter table Sales.Customer |"));
        }

        // ---------------------------------------------------------------- indexes, statistics, triggers

        [Fact]
        public void CreateIndex_TableThenItsColumns()
        {
            var tables = Labels("create unique nonclustered index IX_Customer_Name on |");
            Assert.Contains("Sales.Customer", tables);
            Assert.Contains("vCustomer", tables);
            Assert.DoesNotContain("Order_GetTotals", tables);
            Assert.Empty(Labels("create index |"));
            Assert.Equal(new[] { "CustomerID", "Name", "TerritoryID" }, Labels("create index IX_Customer_Name on Sales.Customer (|)").OrderBy(x => x).ToArray());
            Assert.Contains("TerritoryID", Labels("create index IX_Customer_Name on Sales.Customer (Name desc, |)"));
            Assert.Contains("TerritoryID", Labels("create index IX_Customer_Name on Sales.Customer (Name) include (|)"));
            Assert.Contains("TerritoryID", Labels("create index IX_Customer_Name on Sales.Customer (Name) where |"));
            Assert.Contains("Name", Labels("create statistics ST_Customer on Sales.Customer (|"));
            Assert.Empty(Labels("create index IX_Customer_Name on Sales.Customer (Name) with (|"));
        }

        [Fact]
        public void IndexesAndStatistics_OnTables()
        {
            Assert.Contains("Sales.Customer", Labels("alter index all on |"));
            Assert.Contains("Sales.Customer", Labels("alter index IX_Customer_Name on |"));
            Assert.Contains("Sales.Customer", Labels("update statistics |"));
            Assert.Contains("OrderHeader", Labels("update statistics Sales.|"));
        }

        [Fact]
        public void Triggers_EnableDisableCreateAlter()
        {
            Assert.Equal(new[] { "trOrder_Audit" }, At("disable trigger |").Items.Where(i => i.Kind != CompletionKind.Schema).Select(i => i.Label).ToArray());
            Assert.Contains("Sales.Customer", Labels("enable trigger trOrder_Audit on |"));
            Assert.Contains("Sales.Customer", Labels("disable trigger all on |"));
            Assert.Contains("Sales.Customer", Labels("create trigger trCustomer_Audit on |"));
            Assert.Contains("Sales.Customer", Labels("create or alter trigger dbo.trCustomer_Audit on |"));
            Assert.Contains("Sales.Customer", Labels("alter trigger dbo.trOrder_Audit on |"));
            Assert.Empty(Labels("create trigger |"));
        }

        [Fact]
        public void CreateTable_References()
        {
            Assert.Contains("Sales.Customer", Labels("create table dbo.Payment (PaymentID int primary key, OrderID int references |"));
            Assert.Equal(new[] { "OrderID", "Status" }, Labels("create table dbo.Payment (OrderID int not null references dbo.[Order] (|)").OrderBy(x => x).ToArray());
            Assert.Empty(Labels("create table dbo.Payment (Pay|"));
        }

        // ---------------------------------------------------------------- schemas, synonyms, databases

        [Fact]
        public void AlterSchema_SchemaThenTransfer()
        {
            Assert.Contains("Billing", Labels("alter schema |"));
            var objects = Labels("alter schema Billing transfer |");
            Assert.Contains("Sales.Customer", objects);
            Assert.Contains("Order_GetTotals", objects);
            Assert.Contains("Customer_List", Labels("alter schema Billing transfer Sales.|"));
            Assert.Equal(new[] { "IdList" }, At("alter schema Billing transfer type::|").Items.Where(i => i.Kind != CompletionKind.Schema).Select(i => i.Label).ToArray());
        }

        [Fact]
        public void CreateSynonym_ForAnyObject()
        {
            var labels = Labels("create synonym dbo.Customers for |");
            Assert.Contains("Sales.Customer", labels);
            Assert.Contains("Order_GetTotals", labels);
            Assert.Contains("Archive", labels);
            Assert.DoesNotContain("Orders", labels);
            Assert.Contains("Customer", Labels("create synonym dbo.Customers for Sales.|"));
            Assert.Empty(Labels("create synonym |"));
        }

        [Theory]
        [InlineData("backup database |")]
        [InlineData("backup log Ar|")]
        [InlineData("restore database |")]
        [InlineData("alter database |")]
        [InlineData("use |")]
        public void Databases(string textWithCaret)
        {
            var list = At(textWithCaret);
            Assert.Contains("Archive", Labels(list));
            Assert.All(list.Items, i => Assert.Equal(CompletionKind.Database, i.Kind));
        }

        // ---------------------------------------------------------------- DML gaps

        [Fact]
        public void Insert_ColumnList()
        {
            Assert.Contains("TerritoryID", Labels("insert into Sales.Customer (Name, |"));
            Assert.Contains("TerritoryID", Labels("insert Sales.Customer (|"));
        }

        [Fact]
        public void Merge_InsertColumnList()
        {
            var list = At("merge into Sales.Customer as t using dbo.vCustomer as s on t.CustomerID = s.CustomerID\r\nwhen not matched then insert (|");
            Assert.Equal("InsertColumns", list.Clause);
            Assert.Contains("TerritoryID", Labels(list));
            Assert.DoesNotContain("CustomerID", Labels(list)); // identity
        }

        [Fact]
        public void Output_InsertedAndDeleted()
        {
            var labels = Labels("update Sales.Customer set Name = N'x' output deleted.Name, inserted.| where CustomerID = 1");
            Assert.Contains("TerritoryID", labels);
            Assert.Contains("OrderID", Labels("delete from dbo.[Order] output deleted.| where OrderID = 1"));
            Assert.Contains("Status", Labels("insert into dbo.[Order] (OrderID, Status) output inserted.| values (1, 2)"));
        }

        [Fact]
        public void Trigger_InsertedAndDeletedAreTheTriggersTable()
        {
            const string head = "create trigger dbo.trCustomer_Audit on Sales.Customer after update as\r\nbegin\r\n    ";
            Assert.Contains("TerritoryID", Labels(head + "select i.| from inserted i join deleted d on d.CustomerID = i.CustomerID\r\nend"));
            Assert.Contains("TerritoryID", Labels(head + "select inserted.| from inserted\r\nend"));
            Assert.Contains("Name", Labels(head + "update c set Name = deleted.| from Sales.Customer c join deleted on deleted.CustomerID = c.CustomerID\r\nend"));
        }

        // ---------------------------------------------------------------- names in strings

        [Fact]
        public void Strings_ObjectId()
        {
            var list = At("if object_id('|') is not null select 1");
            Assert.Contains("Sales.Customer", Labels(list));
            Assert.Contains("trOrder_Audit", Labels(list));
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Keyword || i.Kind == CompletionKind.Snippet);

            list = At("select object_id(N'Sales.Cu|')");
            Assert.Equal(new[] { "Customer", "Customer_List", "OrderHeader" }, Labels(list).OrderBy(x => x).ToArray());
            Assert.Equal("Customer", InsertOf(list, "Customer"));
            Assert.Equal("Cu", list.Prefix);
            Assert.Equal("select object_id(N'Sales.".Length, list.ReplaceStart);
            Assert.Equal(2, list.ReplaceLength);

            Assert.Equal("[Order]", InsertOf(At("select object_id('dbo.|')"), "Order"));
        }

        [Fact]
        public void Strings_SystemProcedures()
        {
            var text = Labels("exec sp_helptext '|'");
            Assert.Contains("vCustomer", text);
            Assert.Contains("Order_GetTotals", text);
            Assert.DoesNotContain("Sales.Customer", text);

            Assert.Contains("Sales.Customer", Labels("exec sp_help N'|'"));
            Assert.Contains("Sales.Customer", Labels("exec sp_columns @objname = '|'"));
            Assert.Equal(new[] { "CustomerID", "Name", "TerritoryID" }, Labels("exec sp_rename 'Sales.Customer.|', 'FullName', 'COLUMN'").OrderBy(x => x).ToArray());
            Assert.Contains("OrderHeader", Labels("exec sp_rename 'Sales.|', 'OrderHead'"));
            Assert.Empty(Labels("exec sp_rename 'Sales.Customer', '|'"));
        }

        [Fact]
        public void Strings_UnquotedSystemProcedureArgumentGoesInQuoted()
        {
            var list = At("exec sp_help |");
            Assert.Equal("'Sales.Customer'", InsertOf(list, "Sales.Customer"));
            Assert.Equal("'[Order]'", InsertOf(list, "Order"));
            Assert.DoesNotContain(list.Items, i => i.Kind == CompletionKind.Schema);
        }

        [Fact]
        public void Strings_DbccAndColLength()
        {
            Assert.Contains("Sales.Customer", Labels("dbcc checkident ('|', reseed, 1)"));
            Assert.DoesNotContain("vCustomer", Labels("dbcc checkident ('|')"));
            var columns = At("select col_length('Sales.Customer', '|')");
            Assert.Contains("TerritoryID", Labels(columns));
            Assert.Equal("Name", InsertOf(columns, "Name"));
        }

        [Fact]
        public void Strings_RoleMembership()
        {
            Assert.Equal(new[] { "db_datareader", "ReportReaders" }, Labels("exec sp_addrolemember '|', 'AppUser'").OrderBy(x => x).ToArray());
            Assert.Contains("AppUser", Labels("exec sp_addrolemember 'ReportReaders', '|'"));
        }

        [Theory]
        [InlineData("select 'abc |' from Sales.Customer")]
        [InlineData("exec dbo.Order_GetTotals @OrderId = '|'")]
        [InlineData("print '|'")]
        [InlineData("select object_id('a', '|')")]
        [InlineData("exec ('select * from |')")]
        [InlineData("exec sp_executesql N'select * from |'")]
        public void Strings_OtherStringsStaySilent(string textWithCaret)
        {
            Assert.True(At(textWithCaret).IsEmpty);
        }

        [Fact]
        public void Strings_NoTabExpansion()
        {
            Assert.Equal(ExpansionKind.None, ExpansionAt("select object_id('dbo.Order_GetTotals|')"));
            Assert.Null(Expand(Engine, "exec sp_helptext 'dbo.Order_GetTotals|'"));
        }

        // ---------------------------------------------------------------- Tab after "exec proc": the parameters

        [Fact]
        public void ExecParameters_FormattedWithTheProfile()
        {
            Assert.Equal("exec Order_GetTotals\r\n\t@OrderId = null\r\n\t,@TId = 0\r\n", Expand(Formatting, "exec Order_GetTotals|\r\n"));
        }

        [Fact]
        public void ExecParameters_CaretAfterTheLastValue()
        {
            string text = "exec Order_GetTotals";
            var edit = Formatting.TryExpand(text, text.Length, Md);
            Assert.Equal(ExpansionKind.Parameters, edit.Kind);
            string result = text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
            Assert.EndsWith(",@TId = 0", result.Substring(0, edit.Caret));
        }

        [Theory]
        [InlineData("exec dbo.Order_GetTotals|", "exec dbo.Order_GetTotals")]
        [InlineData("execute [dbo].[Order_GetTotals]|", "execute [dbo].[Order_GetTotals]")]
        [InlineData("exec @rc = Order_GetTotals|", "exec @rc = Order_GetTotals")]
        [InlineData("insert into #orders exec dbo.Order_GetTotals|", "insert into #orders exec dbo.Order_GetTotals")]
        public void ExecParameters_NameForms(string textWithCaret, string head)
        {
            Assert.Equal(head + "\r\n\t@OrderId = null\r\n\t,@TId = 0", Expand(Engine, textWithCaret));
        }

        [Fact]
        public void ExecParameters_UnformattedFallbackFollowsTheProfile()
        {
            var profile = TestProfiles.LowerCaseLeadingCommas();
            profile.Text.UseTabs = false;
            profile.Lists.CommaBeforeItem = false;
            var engine = new CompletionEngine(Settings, profile, 170);
            Assert.Equal("    exec Order_GetTotals\n        @OrderId = null,\n        @TId = 0\n", Expand(engine, "    exec Order_GetTotals|\n"));
        }

        [Fact]
        public void ExecParameters_OutputDefaultsAndUnknownDefaults()
        {
            // OUTPUT: "@p = @p output" (a constant cannot take OUTPUT); defaults as the definition writes them.
            Assert.Equal("exec dbo.Order_Insert\r\n\t@Status = 1\r\n\t,@NewId = @NewId output", Expand(Engine, "exec dbo.Order_Insert|"));
            // No definition to read: null, or DEFAULT when the catalog says there is a default.
            Assert.Equal("exec dbo.Order_Archive\r\n\t@Before = null", Expand(Engine, "exec dbo.Order_Archive|"));
            Assert.Equal("exec dbo.Clr_Notify\r\n\t@Message = default", Expand(Engine, "exec dbo.Clr_Notify|"));
        }

        [Fact]
        public void ExecParameters_OnlyWithNothingAfterTheName()
        {
            Assert.Null(Expand(Engine, "exec Order_GetTotals| @OrderId = 1"));
            Assert.Null(Expand(Engine, "exec Order_GetTotals|\r\n\t@OrderId = 1"));
            Assert.Null(Expand(Engine, "exec Order_Get|Header"));
            Assert.Null(Expand(Engine, "exec Sales.Customer_List|"));
            Assert.Null(Expand(Engine, "exec dbo.NoSuchProc|"));
            Assert.Null(Expand(Engine, "select Order_GetTotals|"));
            // The next statement is not in the way.
            Assert.StartsWith("exec Order_GetTotals\r\n\t@OrderId = null", Expand(Engine, "exec Order_GetTotals|\r\nselect 1"));
            Assert.StartsWith("exec Order_GetTotals\r\n\t@OrderId = null", Expand(Engine, "exec Order_GetTotals|;"));
        }

        [Theory]
        [InlineData("exec Order_GetTotals|", ExpansionKind.Parameters)]
        [InlineData("exec @rc = dbo.Order_GetTotals|", ExpansionKind.Parameters)]
        [InlineData("exec Order_GetTotals| 1, 2", ExpansionKind.None)]
        [InlineData("exec Sales.Customer_List|", ExpansionKind.None)]
        [InlineData("exec Order_Get|", ExpansionKind.None)]
        public void ExecParameters_ExpansionAt(string textWithCaret, ExpansionKind expected)
        {
            Assert.Equal(expected, ExpansionAt(textWithCaret));
        }

        [Fact]
        public void ExecParameters_CommittingAProcedureDoesNotExpand()
        {
            // Unlike ALTER targets, the name goes in alone; the hint then offers Tab for the parameters.
            Assert.All(At("exec Order_Get|").Items, i => Assert.False(i.ExpandsDefinition));
        }

        [Fact]
        public void ProcedureDefaults_ReadFromTheHeader()
        {
            var d = ProcedureDefaults.Parse("CREATE PROCEDURE p @a int, @b varchar(10) = 'x', @c int = -1 OUTPUT, @d bit = NULL WITH RECOMPILE, EXECUTE AS OWNER AS SELECT 1 AS x", 170);
            Assert.Null(d["@a"]);
            Assert.Equal("'x'", d["@b"]);
            Assert.Equal("-1", d["@c"]);
            Assert.Equal("NULL", d["@d"]);
            Assert.Null(ProcedureDefaults.Parse("CREATE VIEW v AS SELECT 1 AS x", 170));
            Assert.Null(ProcedureDefaults.Parse(null, 170));
        }

        [Fact]
        public void TableName_BeforeTheDatabaseHasLoaded_IsPendingAndRunsOutOfMatches()
        {
            // The editor must not take this for "no such table": it waits for the load and lists again.
            var loading = new StaticMetadata(null);
            var open = Engine.Complete("select * from ", 14, loading);
            Assert.True(open.MetadataPending);
            Assert.Empty(CompletionMatcher.FilterAndSort(open.Items, "custo", Settings));

            var loaded = Engine.Complete("select * from custo", 19, Metadata());
            Assert.False(loaded.MetadataPending);
            Assert.Contains(CompletionMatcher.FilterAndSort(loaded.Items, "custo", Settings), i => i.FilterText == "Customer");
        }

        private static readonly StaticMetadata Digits = new StaticMetadata(new DatabaseModel
        {
            Name = "Shop",
            DefaultSchema = "dbo",
            Objects =
            {
                new DbObject { Schema = "dbo", Name = "shipment_3pl_rate_lines", Kind = DbObjectKind.Table, Columns = { Col("Id", "int") } },
                new DbObject { Schema = "dbo", Name = "Customer", Kind = DbObjectKind.Table, Columns = { Col("Id", "int") } },
                new DbObject { Schema = "Sales", Name = "Pack5e2Box", Kind = DbObjectKind.Table, Columns = { Col("Id", "int") } },
            },
        });

        [Theory]
        [InlineData("select * from 3", "3", "shipment_3pl_rate_lines")]
        [InlineData("select * from 3pl", "3pl", "shipment_3pl_rate_lines")]
        [InlineData("select * from 3pllines", "3pllines", "shipment_3pl_rate_lines")]
        [InlineData("select * from Customer c join 3plrate", "3plrate", "shipment_3pl_rate_lines")]
        [InlineData("select * from dbo.3pl", "3pl", "shipment_3pl_rate_lines")]
        [InlineData("select * from 5e2b", "5e2b", "Pack5e2Box")]
        public void Names_CanBeTypedFromADigit(string sql, string typed, string expected)
        {
            var list = Engine.Complete(sql, sql.Length, Digits);
            Assert.Equal("TableName", list.Clause);
            Assert.Equal(sql.Length - typed.Length, list.ReplaceStart);
            Assert.Equal(typed, list.Prefix);
            Assert.Equal(expected, CompletionMatcher.FilterAndSort(list.Items, typed, Settings).First(i => i.Kind == CompletionKind.Table).FilterText);
        }

        [Theory]
        [InlineData("select * from Customer where Id = 3")]
        [InlineData("select top 3")]
        [InlineData("select 1.5")]
        [InlineData("select * from Customer where Id in (1, 3")]
        public void Numbers_StayNumbers(string sql)
        {
            // Nothing to replace: the editor takes that for "not a name" and opens no list.
            var list = Engine.Complete(sql, sql.Length, Digits);
            Assert.True(list.IsEmpty || list.ReplaceStart == sql.Length);
        }

        [Fact]
        public void Names_WithTheTypedTextTogether_ComeBeforeScatteredPieces()
        {
            var md = new StaticMetadata(new DatabaseModel
            {
                Name = "Shop",
                DefaultSchema = "dbo",
                Objects =
                {
                    new DbObject { Schema = "dbo", Name = "warehouse_30_pallet_labels", Kind = DbObjectKind.Table },
                    new DbObject { Schema = "dbo", Name = "shop_3pl_rates", Kind = DbObjectKind.Table },
                    new DbObject { Schema = "dbo", Name = "shop_3pl_rate_history", Kind = DbObjectKind.Table },
                    new DbObject { Schema = "dbo", Name = "vw_supplier_costs", Kind = DbObjectKind.View },
                },
            });
            var list = Engine.Complete("select * from 3pl", 17, md);
            var names = CompletionMatcher.FilterAndSort(list.Items, list.Prefix, Settings).Where(i => i.Object != null).Select(i => i.FilterText).ToList();
            Assert.Equal("shop_3pl_rates | shop_3pl_rate_history | warehouse_30_pallet_labels", string.Join(" | ", names));
        }
    }
}
