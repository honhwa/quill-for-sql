using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Quill.Core.Completion;
using Quill.Core.Crud;
using Quill.Core.Json;
using Quill.Core.Settings;
using Xunit;
using IdentifierBracketing = Quill.Core.Settings.IdentifierBracketing;

namespace Quill.Core.Tests
{
    public class CrudTests
    {
        private static DbColumn Col(string name, string type, bool pk = false, bool identity = false, bool computed = false, bool nullable = false, bool hasDefault = false) =>
            new DbColumn { Name = name, DataType = type, IsPrimaryKey = pk, IsIdentity = identity, IsComputed = computed, Nullable = nullable, HasDefault = hasDefault };

        private static DbObject Table(string schema, string name, params DbColumn[] cols) =>
            new DbObject { Schema = schema, Name = name, Kind = DbObjectKind.Table, Columns = cols.ToList() };

        private static readonly DbObject Customer = Table("Sales", "Customer",
            Col("CustomerID", "int", pk: true, identity: true),
            Col("Name", "nvarchar(50)"),
            Col("Email", "varchar(100)", nullable: true),
            Col("CreatedAt", "datetime2", hasDefault: true),
            Col("Region", "char(2)", nullable: true, hasDefault: true));

        private static readonly DbObject OrderLine = Table("Sales", "OrderLine",
            Col("OrderID", "int", pk: true),
            Col("LineNumber", "smallint", pk: true),
            Col("ProductID", "int"),
            Col("Quantity", "decimal(9, 2)"),
            Col("LineTotal", "money", computed: true),
            Col("RowVer", "timestamp"));

        private static readonly DbObject AuditLog = Table("dbo", "AuditLog",
            Col("LoggedAt", "datetime"),
            Col("Message", "nvarchar(max)", nullable: true));

        private static readonly DbObject Activity = Table("dbo", "Activity",
            Col("ActivityID", "bigint", identity: true),
            Col("Kind", "varchar(20)"));

        private static readonly DbObject Reserved = Table("dbo", "Order",
            Col("Key", "int", pk: true),
            Col("Unit Price", "money"),
            Col("Select", "bit", nullable: true));

        private static readonly DbObject Counter = Table("dbo", "Counter",
            Col("ID", "int", pk: true, identity: true),
            Col("Stamp", "rowversion"),
            Col("Twice", "int", computed: true));

        private static QuillEngine Engine(Action<CrudSettings> configure = null, FormatProfile profile = null)
        {
            var settings = new QuillSettings();
            configure?.Invoke(settings.Crud);
            return new QuillEngine(settings, profile ?? TestProfiles.LowerCaseLeadingCommas());
        }

        /// <summary>The unformatted script, whitespace collapsed and lower-cased, for fragment checks.</summary>
        private static string Raw(DbObject table, Action<CrudSettings> configure = null)
        {
            var settings = new CrudSettings();
            configure?.Invoke(settings);
            var result = new CrudGenerator(settings).Generate(table);
            Assert.True(result.Success, result.Message);
            AssertParses(result.Script);
            return Flat(result.Script);
        }

        private static string Flat(string s) => Regex.Replace(s, @"\s+", " ").Trim().ToLowerInvariant();

        /// <summary>The one procedure in a script that creates <paramref name="name"/> (flattened).</summary>
        private static string Proc(string flat, string name)
        {
            int at = flat.IndexOf("create procedure " + name.ToLowerInvariant() + " ", StringComparison.Ordinal);
            Assert.True(at >= 0, "procedure " + name + " not in script: " + flat);
            var end = new Regex(@" go( |$)").Match(flat, at);
            return flat.Substring(at, (end.Success ? end.Index : flat.Length) - at);
        }

        private static void AssertParses(string script)
        {
            using (var reader = new StringReader(script))
            {
                new TSql170Parser(true).Parse(reader, out IList<ParseError> errors);
                Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Line}:{e.Column} {e.Message}")) + "\n" + script);
            }
        }

        // ---------------------------------------------------------------- the four procedures

        [Fact]
        public void IdentityKey_FourProceduresFormattedAndParsing()
        {
            var result = Engine().GenerateCrud(Customer);
            Assert.True(result.Success, result.Message);
            Assert.Empty(result.Diagnostics);
            Assert.Equal(new[] { "Sales.usp_Customer_Select", "Sales.usp_Customer_Insert", "Sales.usp_Customer_Update", "Sales.usp_Customer_Delete" }, result.Procedures);
            Assert.Empty(result.Notes);
            AssertParses(result.Script);
            // Already in the profile's layout: formatting again changes nothing.
            Assert.False(Engine().FormatDocument(result.Script).Changed);
        }

        [Fact]
        public void Select_ReturnsAllWhenParametersAreNull()
        {
            var select = Proc(Raw(Customer), "Sales.usp_Customer_Select");
            Assert.Contains("@customerid int = null as", select);
            Assert.Contains("select customerid, name, email, createdat, region from sales.customer", select);
            Assert.Contains("where (customerid = @customerid or @customerid is null)", select);
            Assert.Contains("set nocount on; set xact_abort on; begin tran;", select);
            Assert.Contains("commit;", select);
        }

        [Fact]
        public void Select_WithoutReturnAll_RequiresTheKey()
        {
            var select = Proc(Raw(Customer, s => s.Select.ReturnAllIfParametersNull = false), "Sales.usp_Customer_Select");
            Assert.Contains("@customerid int as", select);
            Assert.Contains("where customerid = @customerid", select);
            Assert.DoesNotContain("is null", select);
        }

        [Fact]
        public void Insert_SkipsIdentityAndReturnsTheNewRow()
        {
            var insert = Proc(Raw(Customer), "Sales.usp_Customer_Insert");
            Assert.DoesNotContain("@customerid", insert);
            Assert.Contains("insert into sales.customer (name, email, createdat, region) values (@name, @email, @createdat, @region);", insert);
            Assert.Contains("where customerid = scope_identity();", insert);
            Assert.DoesNotContain("/*", insert);
            // Nullable without a default: optional. With a default, or not nullable: required.
            Assert.Contains("@email varchar(100) = null", insert);
            Assert.Contains("@region char(2) as", insert);
            Assert.Contains("@createdat datetime2,", insert);
            Assert.Contains("@name nvarchar(50),", insert);
        }

        [Fact]
        public void Insert_ReturnRowOff_CommentsTheSelectOut()
        {
            var insert = Proc(Raw(Customer, s => s.Insert.ReturnInsertedRow = false), "Sales.usp_Customer_Insert");
            Assert.Contains("/* select customerid", insert);
            Assert.Contains("where customerid = scope_identity(); */", insert);
        }

        [Fact]
        public void Update_SetsNonKeyColumnsAndReturnsTheRow()
        {
            var update = Proc(Raw(Customer), "Sales.usp_Customer_Update");
            Assert.Contains("@customerid int, @name nvarchar(50), @email varchar(100), @createdat datetime2, @region char(2) as", update);
            Assert.Contains("update sales.customer set name = @name, email = @email, createdat = @createdat, region = @region where customerid = @customerid;", update);
            Assert.Contains("select customerid, name, email, createdat, region from sales.customer where customerid = @customerid;", update);

            var noReturn = Proc(Raw(Customer, s => s.Update.ReturnUpdatedRow = false), "Sales.usp_Customer_Update");
            Assert.Contains("/* select", noReturn);
        }

        [Fact]
        public void Delete_ByKey()
        {
            var delete = Proc(Raw(Customer), "Sales.usp_Customer_Delete");
            Assert.Contains("@customerid int as", delete);
            Assert.Contains("delete from sales.customer where customerid = @customerid;", delete);
        }

        [Fact]
        public void ExistingProcedureIsDroppedFirst()
        {
            var flat = Raw(Customer);
            Assert.Contains("if object_id(n'sales.usp_customer_select', n'p') is not null drop procedure sales.usp_customer_select; go", flat);
        }

        // ---------------------------------------------------------------- keys and column kinds

        [Fact]
        public void CompositeKey_ComputedAndRowversionAreNeverWritten()
        {
            var flat = Raw(OrderLine);
            var insert = Proc(flat, "Sales.usp_OrderLine_Insert");
            Assert.Contains("insert into sales.orderline (orderid, linenumber, productid, quantity) values (@orderid, @linenumber, @productid, @quantity);", insert);
            Assert.Contains("where orderid = @orderid and linenumber = @linenumber;", insert);
            Assert.DoesNotContain("@linetotal", insert);
            Assert.DoesNotContain("@rowver", insert);

            var update = Proc(flat, "Sales.usp_OrderLine_Update");
            Assert.Contains("set productid = @productid, quantity = @quantity where orderid = @orderid and linenumber = @linenumber;", update);
            Assert.DoesNotContain("linetotal =", update);
            Assert.DoesNotContain("rowver =", update);

            var select = Proc(flat, "Sales.usp_OrderLine_Select");
            Assert.Contains("select orderid, linenumber, productid, quantity, linetotal, rowver from", select);
            Assert.Contains("(orderid = @orderid or @orderid is null) and (linenumber = @linenumber or @linenumber is null)", select);

            var delete = Proc(flat, "Sales.usp_OrderLine_Delete");
            Assert.Contains("@orderid int, @linenumber smallint as", delete);
        }

        [Fact]
        public void NoKey_SelectsEverythingAndSkipsUpdateAndDelete()
        {
            var result = new CrudGenerator(new CrudSettings()).Generate(AuditLog);
            Assert.True(result.Success, result.Message);
            AssertParses(result.Script);
            Assert.Equal(new[] { "dbo.usp_AuditLog_Select", "dbo.usp_AuditLog_Insert" }, result.Procedures);
            Assert.Contains(result.Notes, n => n.StartsWith("dbo.usp_AuditLog_Update was not generated"));
            Assert.Contains(result.Notes, n => n.StartsWith("dbo.usp_AuditLog_Delete was not generated"));
            Assert.Contains(result.Notes, n => n.StartsWith("dbo.usp_AuditLog_Insert does not return the new row"));

            var flat = Flat(result.Script);
            Assert.StartsWith("-- dbo.usp_auditlog_select has no parameters", flat);
            var select = Proc(flat, "dbo.usp_AuditLog_Select");
            Assert.Contains("create procedure dbo.usp_auditlog_select as set nocount on;", select);
            Assert.Contains("from dbo.auditlog ;", select);
            Assert.DoesNotContain("where", select);
            var insert = Proc(flat, "dbo.usp_AuditLog_Insert");
            Assert.DoesNotContain("select", insert);
            Assert.Contains("@message nvarchar(max) = null", insert);
        }

        [Fact]
        public void NoPrimaryKey_IdentityIsTheRowKey()
        {
            var result = new CrudGenerator(new CrudSettings()).Generate(Activity);
            Assert.Equal(4, result.Procedures.Count);
            Assert.Contains(result.Notes, n => n.Contains("no primary key; the identity column ActivityID"));
            var flat = Flat(result.Script);
            Assert.Contains("where activityid = scope_identity();", Proc(flat, "dbo.usp_Activity_Insert"));
            Assert.Contains("delete from dbo.activity where activityid = @activityid;", Proc(flat, "dbo.usp_Activity_Delete"));
        }

        [Fact]
        public void OnlyGeneratedColumns_InsertUsesDefaultValuesAndUpdateIsSkipped()
        {
            var result = new CrudGenerator(new CrudSettings()).Generate(Counter);
            AssertParses(result.Script);
            var flat = Flat(result.Script);
            var insert = Proc(flat, "dbo.usp_Counter_Insert");
            Assert.Contains("create procedure dbo.usp_counter_insert as", insert);
            Assert.Contains("insert into dbo.counter default values;", insert);
            Assert.Contains("where id = scope_identity();", insert);
            Assert.DoesNotContain(result.Procedures, p => p.EndsWith("_Update"));
            Assert.Contains(result.Notes, n => n.Contains("no columns to update"));
        }

        [Fact]
        public void ReservedAndIrregularNamesAreBracketed()
        {
            var result = Engine().GenerateCrud(Reserved);
            Assert.True(result.Success, result.Message);
            Assert.Empty(result.Diagnostics);
            var flat = Flat(new CrudGenerator(new CrudSettings()).Generate(Reserved).Script);
            var insert = Proc(flat, "dbo.usp_Order_Insert");
            Assert.Contains("insert into dbo.[order] ([key], [unit price], [select]) values (@key, @unit_price, @select);", insert);
            Assert.Contains("@unit_price money", insert);
            Assert.Contains("where [key] = @key;", insert);
        }

        [Fact]
        public void ParameterNamesStayUnique()
        {
            var t = Table("dbo", "Odd", Col("A B", "int", pk: true), Col("A_B", "int"), Col("1st", "int"));
            var flat = Flat(new CrudGenerator(new CrudSettings()).Generate(t).Script);
            Assert.Contains("[a b] = @a_b", flat);
            Assert.Contains("a_b = @a_b2", flat);
            Assert.Contains("[1st] = @_1st", flat);
        }

        // ---------------------------------------------------------------- options and templates

        [Fact]
        public void DisabledProceduresAreLeftOut()
        {
            var result = new CrudGenerator(new CrudSettings { Delete = { Enabled = false }, Select = { Enabled = false } }).Generate(Customer);
            Assert.Equal(new[] { "Sales.usp_Customer_Insert", "Sales.usp_Customer_Update" }, result.Procedures);

            var none = new CrudSettings();
            none.Select.Enabled = none.Insert.Enabled = none.Update.Enabled = none.Delete.Enabled = false;
            Assert.False(new CrudGenerator(none).Generate(Customer).Success);
        }

        [Fact]
        public void NameTemplateCanMoveProceduresToAnotherSchema()
        {
            var settings = new CrudSettings();
            settings.Select.Name = "api.$table$Get";
            settings.Delete.Name = "[$schema$_$table$_Remove]";
            var result = new CrudGenerator(settings).Generate(Customer);
            Assert.Contains("api.CustomerGet", result.Procedures);
            Assert.Contains("Sales.Sales_Customer_Remove", result.Procedures);
            var flat = Flat(result.Script);
            Assert.Contains("create procedure api.customerget @customerid int = null as", flat);
            Assert.Contains("from sales.customer", Proc(flat, "api.CustomerGet"));
        }

        [Fact]
        public void AlphabeticalColumnOrder()
        {
            var select = Proc(Raw(Customer, s => s.ColumnOrder = CrudColumnOrder.Alphabetical), "Sales.usp_Customer_Select");
            Assert.Contains("select createdat, customerid, email, name, region from", select);
        }

        [Fact]
        public void UseDatabaseHeader()
        {
            var result = new CrudGenerator(new CrudSettings()).Generate(Customer, database: "Shop Data");
            Assert.StartsWith("use [shop data]; go", Flat(result.Script));
        }

        [Fact]
        public void NotATable()
        {
            var view = new DbObject { Schema = "dbo", Name = "vCustomers", Kind = DbObjectKind.View, Columns = { Col("CustomerID", "int") } };
            var result = Engine().GenerateCrud(view);
            Assert.False(result.Success);
            Assert.Contains("not a table", result.Message);
            Assert.False(Engine().GenerateCrud(null).Success);
        }

        [Fact]
        public void CustomTemplate()
        {
            var settings = new CrudSettings();
            settings.Delete.Template =
                "-- $procedure$ for $schema; format=\"id\"$.$table; format=\"id\"$ costs $5, see $unknown$\n" +
                "create procedure $procedureSchema$.$procedure$\n" +
                "    $parameters$\n" +
                "as\n" +
                "$if(select)$\n" +
                "select 1;\n" +
                "$else$\n" +
                "delete $table; format=\"id\"$ where $where$;\n" +
                "$endif$\n" +
                "go\n";
            var result = new CrudGenerator(settings).Generate(Reserved);
            var script = TestPaths.Lf(result.Script);
            Assert.Contains("-- usp_Order_Delete for dbo.[Order] costs $5, see $unknown$\ncreate procedure dbo.usp_Order_Delete\n    @Key int\nas\ndelete [Order] where [Key] = @Key;\ngo", script);
        }

        [Fact]
        public void Template_StandaloneLines()
        {
            var vars = new Dictionary<string, object> { ["list"] = "a,\nb", ["empty"] = "", ["on"] = true };
            string t = "x\n    $list$\n  $empty$\n  $if(on)$\ny\n  $endif$\nz $if(!on)$no$else$yes$endif$\n";
            Assert.Equal("x\n    a,\n    b\ny\nz yes\n", CrudTemplate.Render(t, vars, IdentifierBracketing.IfRequired));
        }

        [Fact]
        public void Template_Formats()
        {
            Assert.Equal("[O'Brien]", CrudTemplate.ApplyFormat("O'Brien", "id", IdentifierBracketing.IfRequired));
            Assert.Equal("[O''Brien]", CrudTemplate.ApplyFormat("O'Brien", "string", IdentifierBracketing.IfRequired));
            Assert.Equal("[Customer]", CrudTemplate.ApplyFormat("Customer", "quoted", IdentifierBracketing.IfRequired));
            Assert.Equal("Customer", CrudTemplate.ApplyFormat("Customer", "id", IdentifierBracketing.IfRequired));
            Assert.Equal("[Customer]", CrudTemplate.ApplyFormat("Customer", "id", IdentifierBracketing.Always));
        }

        [Fact]
        public void QuoteInTableNameStillParses()
        {
            var t = Table("dbo", "O'Brien", Col("ID", "int", pk: true, identity: true), Col("Name", "nvarchar(20)"));
            var result = Engine().GenerateCrud(t);
            Assert.True(result.Success, result.Message);
            Assert.Empty(result.Diagnostics);
            Assert.Contains("N'dbo.[usp_O''Brien_Select]'", result.Script);
        }

        [Fact]
        public void FormatsWithBuiltInDefaults()
        {
            var engine = Engine(profile: new FormatProfile());
            foreach (var t in new[] { Customer, OrderLine, AuditLog, Reserved, Counter })
            {
                var result = engine.GenerateCrud(t, "Shop");
                Assert.True(result.Success, result.Message);
                Assert.Empty(result.Diagnostics);
                AssertParses(result.Script);
                Assert.False(engine.FormatDocument(result.Script).Changed, t.Name + " is not a fixed point");
            }
        }

        [Fact]
        public void SettingsBindFromJson()
        {
            var s = JsonBinder.Read<QuillSettings>("{ \"crud\": { \"columnOrder\": \"alphabetical\", \"select\": { \"name\": \"$table$_Get\", \"returnAllIfParametersNull\": false }, \"delete\": { \"enabled\": false } } }");
            Assert.Equal(CrudColumnOrder.Alphabetical, s.Crud.ColumnOrder);
            Assert.Equal("$table$_Get", s.Crud.Select.Name);
            Assert.False(s.Crud.Select.ReturnAllIfParametersNull);
            Assert.False(s.Crud.Delete.Enabled);
            Assert.True(s.Crud.Insert.Enabled);
            Assert.Equal("usp_$table$_Insert", s.Crud.Insert.Name);
            Assert.True(s.Crud.Update.ReturnUpdatedRow);

            var json = JsonBinder.Write(new QuillSettings());
            Assert.Contains("\"returnInsertedRow\": true", json);
            Assert.Contains("\"name\": \"usp_$table$_Select\"", json);
        }

        // ---------------------------------------------------------------- which table

        private static CrudTableName NameAt(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            return CrudTarget.At(textWithCaret.Remove(caret, 1), caret);
        }

        [Theory]
        [InlineData("select * from Sales.Cust|omer c", "Sales.Customer")]
        [InlineData("select * from Sales.Customer| c", "Sales.Customer")]
        [InlineData("select * from Sa|les.Customer", "Sales.Customer")]
        [InlineData("select * from [Shop].[dbo].[Or|der]", "Shop.dbo.Order")]
        [InlineData("select * from dbo.Se|t", "dbo.Set")]
        [InlineData("select * from Shop..Cust|omer", "Shop..Customer")]
        [InlineData("exec x; select 1 from Customer|", "Customer")]
        [InlineData("select * from srv.Shop.dbo.Custo|mer", "Shop.dbo.Customer")]
        public void NameUnderCaret(string text, string expected)
        {
            var name = NameAt(text);
            Assert.NotNull(name);
            Assert.Equal(expected, string.Join(".", new[] { name.Database, name.Schema, name.Name }.SkipWhile(string.IsNullOrEmpty)));
        }

        [Theory]
        [InlineData("select * fr|om Customer")]
        [InlineData("select * from Customer   |  where 1 = 1")]
        [InlineData("select '|Customer'")]
        [InlineData("|")]
        public void NoNameUnderCaret(string text) => Assert.Null(NameAt(text));

        [Theory]
        [InlineData("select * from Sales.Cust|omer c", "Sales.Customer", 14, 14)]
        [InlineData("select * from S|ales.Customer", "Sales.Customer", 14, 14)]
        [InlineData("select * from [Shop].[dbo].[Or|der]", "Shop.dbo.Order", 14, 20)]
        [InlineData("|Customer", "Customer", 0, 8)]
        public void NameUnderMouse(string textWithMouse, string expected, int start, int length)
        {
            int at = textWithMouse.IndexOf('|');
            var name = CrudTarget.NameAt(textWithMouse.Remove(at, 1), at, out int s, out int l);
            Assert.NotNull(name);
            Assert.Equal(expected, name.ToString());
            Assert.Equal(start, s);
            Assert.Equal(length, l);
        }

        [Theory]
        [InlineData("select * from Customer| c")] // just after the name is not on it
        [InlineData("select * fr|om Customer")]
        [InlineData("select '|Customer'")]
        [InlineData("select 1|")]
        public void NoNameUnderMouse(string textWithMouse)
        {
            int at = textWithMouse.IndexOf('|');
            Assert.Null(CrudTarget.NameAt(textWithMouse.Remove(at, 1), at, out _, out _));
        }

        [Fact]
        public void ColumnDefinitions_DeclareATableShapedLikeIt()
        {
            var engine = new QuillEngine(new QuillSettings(), new FormatProfile());
            var invoice = new DbObject
            {
                Schema = "Sales", Name = "Invoice", Kind = DbObjectKind.Table, Columns =
                {
                    new DbColumn { Name = "InvoiceID", DataType = "int", IsIdentity = true, IsPrimaryKey = true },
                    new DbColumn { Name = "Total", DataType = "decimal(18, 2)" },
                    new DbColumn { Name = "Note", DataType = "nvarchar(max)", Nullable = true },
                    new DbColumn { Name = "Order", DataType = "int", Nullable = true },
                },
            };
            Assert.Equal("InvoiceID INT NOT NULL,\nTotal DECIMAL(18, 2) NOT NULL,\nNote NVARCHAR(MAX) NULL,\n[Order] INT NULL",
                engine.ColumnDefinitions(invoice).Replace(Environment.NewLine, "\n"));
            Assert.Null(engine.ColumnDefinitions(new DbObject { Name = "NoColumns" }));
        }

        [Fact]
        public void SelectionAndTypedNames()
        {
            Assert.Equal("Customer", CrudTarget.At("select * from Sales.Customer", 0, 20, 8).Name);
            Assert.Null(CrudTarget.At("select * from Sales.Customer", 0, 0, 13));
            // Not a name: the caret decides.
            Assert.Equal("Sales.Customer", CrudTarget.At("select * from Sales.Customer", 28, 0, 28).ToString());
            // Inside a word (vim visual mode): the caret decides.
            Assert.Equal("Sales.Customer", CrudTarget.At("select * from Sales.Customer", 21, 21, 1).ToString());
            Assert.Equal("Sales", CrudTarget.Parse(" Sales.Customer; ").Schema);
            Assert.Equal("Order Details", CrudTarget.Parse("[Order Details]").Name);
            Assert.Equal("Set", CrudTarget.Parse("Queue.Set").Name);
            Assert.Null(CrudTarget.Parse("Sales Customer"));
            Assert.Null(CrudTarget.Parse("Sales."));
            Assert.Null(CrudTarget.Parse(""));
        }

        [Fact]
        public void ResolveAgainstMetadata()
        {
            var db = new DatabaseModel
            {
                Name = "Shop",
                Objects =
                {
                    Customer,
                    new DbObject { Schema = "dbo", Name = "vCustomers", Kind = DbObjectKind.View },
                    new DbObject { Schema = "dbo", Name = "Clients", Kind = DbObjectKind.Synonym, BaseObjectName = "[Shop].[Sales].[Customer]" },
                },
            };
            var md = new StaticMetadata(db);

            Assert.Same(Customer, CrudTarget.Resolve(md, CrudTarget.Parse("Sales.Customer"), out _, out _));
            Assert.Same(Customer, CrudTarget.Resolve(md, CrudTarget.Parse("Customer"), out _, out _));
            Assert.Same(Customer, CrudTarget.Resolve(md, CrudTarget.Parse("Clients"), out _, out _));

            Assert.Null(CrudTarget.Resolve(md, CrudTarget.Parse("vCustomers"), out string error, out bool pending));
            Assert.Contains("not a table", error);
            Assert.False(pending);

            Assert.Null(CrudTarget.Resolve(md, CrudTarget.Parse("Sales.Nope"), out error, out pending));
            Assert.Contains("not found", error);

            Assert.Null(CrudTarget.Resolve(md, CrudTarget.Parse("Other.dbo.Customer"), out _, out pending));
            Assert.True(pending);

            Assert.Null(CrudTarget.Resolve(null, CrudTarget.Parse("Customer"), out error, out _));
            Assert.Contains("connection", error);
        }
    }
}
