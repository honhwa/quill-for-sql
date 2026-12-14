using System.Collections.Generic;
using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Join suggestions from names, for tables no foreign key relates.</summary>
    public class JoinNamingTests
    {
        private static readonly CompletionEngine Engine = new CompletionEngine(new CompletionSettings(), new FormatProfile(), 170);

        private static DbColumn Col(string name, string type, bool pk = false) => new DbColumn { Name = name, DataType = type, IsPrimaryKey = pk };

        private static DbObject Table(string name, params DbColumn[] cols) =>
            new DbObject { Schema = "dbo", Name = name, Kind = DbObjectKind.Table, Columns = cols.ToList() };

        // Shipment has a surrogate Id and, like many older schemas, a ShipmentId of its own that is not the key.
        private static readonly StaticMetadata Md = new StaticMetadata(new DatabaseModel
        {
            Name = "Freight",
            DefaultSchema = "dbo",
            Objects =
            {
                Table("Shipment", Col("Id", "bigint", pk: true), Col("ShipmentId", "varchar(20)"), Col("CarrierId", "bigint"), Col("Weight", "decimal(12, 6)")),
                Table("Shipment_Leg", Col("Id", "bigint", pk: true), Col("ShipmentId", "bigint"), Col("Leg_ContainerId", "bigint"), Col("Miles", "int")),
                Table("Shipment_Note", Col("Id", "bigint", pk: true), Col("Shipment_Id", "bigint"), Col("Note", "nvarchar(max)")),
                Table("Carriers", Col("Id", "bigint", pk: true), Col("Name", "nvarchar(100)")),
                Table("tblInvoice", Col("InvoiceID", "int", pk: true), Col("ShipmentId", "bigint")),
                Table("Leg_Container", Col("Id", "bigint", pk: true), Col("Code", "varchar(10)")),
            },
            ForeignKeys =
            {
                new DbForeignKey
                {
                    Name = "FK_Shipment_Leg_Leg_Container", ParentSchema = "dbo", ParentTable = "Shipment_Leg",
                    ReferencedSchema = "dbo", ReferencedTable = "Leg_Container",
                    Columns = { new KeyValuePair<string, string>("Leg_ContainerId", "Id") },
                },
            },
        });

        private static CompletionList At(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            return Engine.Complete(textWithCaret.Remove(caret, 1), caret, Md);
        }

        private static List<string> Joins(CompletionList list) =>
            list.Items.Where(i => i.Kind == CompletionKind.Join).Select(i => i.InsertText).ToList();

        [Theory]
        [InlineData("OrderId", "Order", true)]
        [InlineData("OrderID", "Order", true)]
        [InlineData("Order_Id", "Order", true)]
        [InlineData("OrderId", "Orders", true)]
        [InlineData("CategoryId", "Categories", true)]
        [InlineData("StatusId", "Statuses", true)]
        [InlineData("CustomerId", "tblCustomer", true)]
        [InlineData("LineItemId", "Order_LineItem", true)]
        [InlineData("OrderLineItemId", "Order_LineItem", true)]
        [InlineData("Id", "Order", false)]
        [InlineData("OrderDate", "Order", false)]
        [InlineData("ReorderId", "Order", false)]
        public void Refers(string column, string table, bool expected) =>
            Assert.Equal(expected, JoinNaming.Refers(column, table));

        [Fact]
        public void On_NamedColumnPointsAtTheKeyNotTheLookalike()
        {
            var list = At("select * from Shipment as s join Shipment_Leg as sl on |");
            Assert.Equal("sl.ShipmentId = s.Id", list.Items[0].InsertText);
            Assert.Equal(CompletionKind.Join, list.Items[0].Kind);
            // Not the same-named ShipmentId (a varchar on Shipment), and never Id = Id.
            Assert.Equal(new[] { "sl.ShipmentId = s.Id" }, Joins(list));
        }

        [Fact]
        public void On_SameNamedKeyColumnsComeAfterNames()
        {
            // tblInvoice.ShipmentId and Shipment_Leg.ShipmentId: no table is named Shipment here, so the shared name is the guess.
            var joins = Joins(At("select * from Shipment_Leg as sl join tblInvoice as ti on |"));
            Assert.Equal(new[] { "ti.ShipmentId = sl.ShipmentId" }, joins);
        }

        [Fact]
        public void On_TheOtherDirection()
        {
            var list = At("select * from Shipment as s join Carriers as c on |");
            Assert.Equal("c.Id = s.CarrierId", list.Items[0].InsertText);
        }

        [Fact]
        public void On_UnderscoreAndPrefixedNames()
        {
            Assert.Equal("sn.Shipment_Id = s.Id", At("select * from Shipment as s join Shipment_Note as sn on |").Items[0].InsertText);
            Assert.Equal("ti.ShipmentId = s.Id", At("select * from Shipment as s join tblInvoice as ti on |").Items[0].InsertText);
        }

        [Fact]
        public void On_ForeignKeyWinsOverNames()
        {
            var joins = Joins(At("select * from Shipment_Leg as sl join Leg_Container as lc on |"));
            Assert.Equal(new[] { "lc.Id = sl.Leg_ContainerId" }, joins);
        }

        [Fact]
        public void On_JoinSuggestionsComeBeforeColumns()
        {
            var list = At("select * from Shipment as s join Shipment_Leg as sl on |");
            int lastJoin = list.Items.ToList().FindLastIndex(i => i.Kind == CompletionKind.Join);
            int firstColumn = list.Items.ToList().FindIndex(i => i.Kind == CompletionKind.Column);
            Assert.True(lastJoin >= 0 && firstColumn > lastJoin);
        }

        [Fact]
        public void Join_OffersTablesRelatedByNames()
        {
            var joins = Joins(At("select * from Shipment as s join |"));
            Assert.Contains("Shipment_Leg as sl on sl.ShipmentId = s.Id", joins);
            Assert.Contains("Shipment_Note as sn on sn.Shipment_Id = s.Id", joins);
            Assert.Contains("Carriers as c on c.Id = s.CarrierId", joins);
            Assert.Contains("tblInvoice as i on i.ShipmentId = s.Id", joins);
            Assert.DoesNotContain(joins, j => j.StartsWith("Leg_Container"));
        }

        [Fact]
        public void Join_ForeignKeysFirstAndNoRepeats()
        {
            var list = At("select * from Shipment_Leg as sl join |");
            var joins = Joins(list);
            Assert.Equal("Leg_Container as lc on lc.Id = sl.Leg_ContainerId", joins[0]);
            Assert.Contains("Shipment as s on s.Id = sl.ShipmentId", joins);
            Assert.Equal(joins.Count, joins.Distinct().Count());
        }

        [Fact]
        public void TypesOfDifferentKindsDoNotJoin()
        {
            // Shipment.ShipmentId is varchar: no "s.ShipmentId = ..." guess against a bigint key.
            var joins = Joins(At("select * from Shipment_Leg as sl join Shipment as s on |"));
            Assert.Equal("s.Id = sl.ShipmentId", joins[0]);
        }
    }
}
