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
        private static readonly CompletionEngine Engine = new CompletionEngine(new CompletionSettings(), TestProfiles.LowerCaseLeadingCommas(), 170);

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
                // A bigint key plus a guid named after the table; children point at the guid.
                Table("Order", Col("Id", "bigint", pk: true), Col("OrderId", "uniqueidentifier"), Col("Total", "money")),
                Table("OrderNote", Col("Id", "bigint", pk: true), Col("OrderId", "uniqueidentifier"), Col("Note", "nvarchar(max)")),
                Table("OrderLine", Col("Id", "bigint", pk: true), Col("OrderId", "bigint"), Col("Qty", "int")),
                // snake_case, one int key.
                Table("customer", Col("id", "int", pk: true), Col("name", "nvarchar(100)")),
                Table("invoice", Col("id", "int", pk: true), Col("customer_id", "int"), Col("amount", "money")),
                // Guids named differently on each side.
                Table("Parcel", Col("Id", "bigint", pk: true), Col("ParcelGuid", "uniqueidentifier")),
                Table("Parcel_Scan", Col("Id", "bigint", pk: true), Col("Parcel_Guid", "uniqueidentifier")),
                Table("Parcel_Label", Col("Id", "bigint", pk: true), Col("ParcelUid", "uniqueidentifier")),
                // Two references to the same table, each with a word before its name.
                Table("Transfer", Col("Id", "bigint", pk: true), Col("FromShipmentId", "bigint"), Col("ToShipmentId", "bigint")),
                // An int key and a bigint named after the table: the reference is a bigint, so the bigint wins.
                Table("Batch", Col("Id", "int", pk: true), Col("BatchId", "bigint")),
                Table("Batch_Item", Col("Id", "bigint", pk: true), Col("BatchId", "bigint")),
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

        /// <summary>The tables put first after JOIN (related to one already in FROM), closest first as the list sorts them.</summary>
        private static List<string> Related(CompletionList list) =>
            list.Items.Where(i => i.Group == 0 && i.Kind == CompletionKind.Table).OrderBy(i => i.Order).Select(i => i.Label).ToList();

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
        [InlineData("order_id", "Order", true)]
        [InlineData("Order_Guid", "Order", true)]
        [InlineData("OrderUid", "Orders", true)]
        [InlineData("OrderNo", "Order", true)]
        [InlineData("OrderNumber", "Order", true)]
        [InlineData("FromShipmentId", "Shipment", false)]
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
        public void ForeignKeyColumnsKnowWhatTheyPointAt()
        {
            var db = Md.Current;
            var col = db.Find("dbo", "Shipment_Leg").Columns.First(c => c.Name == "Leg_ContainerId");
            Assert.Equal("Leg_Container.Id", col.References);
            Assert.Null(db.Find("dbo", "Shipment_Leg").Columns.First(c => c.Name == "ShipmentId").References);
        }

        [Fact]
        public void Prefixed_OnlyWhenAllowed()
        {
            Assert.True(JoinNaming.Match("FromShipmentId", "Shipment", allowPrefix: true).Prefixed);
            Assert.False(JoinNaming.Match("FromShipmentId", "Shipment", allowPrefix: false).Found);
            Assert.False(JoinNaming.Match("ReorderId", "Order", allowPrefix: true).Found);
            Assert.True(JoinNaming.Match("ToShipmentId", "Shipment", allowPrefix: true).Found);
            Assert.True(JoinNaming.Match("to_shipment_id", "Shipment", allowPrefix: true).Found);
            Assert.False(JoinNaming.Match("Reorder_Id", "Order", allowPrefix: true).Found);
        }

        [Fact]
        public void On_GuidReferencePointsAtTheGuidNotTheBigintKey()
        {
            var joins = Joins(At("select * from [Order] as o join OrderNote as n on |"));
            Assert.Equal("n.OrderId = o.OrderId", joins[0]);
            Assert.DoesNotContain("n.OrderId = o.Id", joins);
        }

        [Fact]
        public void On_BigintReferencePointsAtTheBigintKey()
        {
            var joins = Joins(At("select * from [Order] as o join OrderLine as ol on |"));
            Assert.Equal("ol.OrderId = o.Id", joins[0]);
            Assert.DoesNotContain("ol.OrderId = o.OrderId", joins);
        }

        [Fact]
        public void On_SnakeCase()
        {
            Assert.Equal("i.customer_id = c.id", Joins(At("select * from customer as c join invoice as i on |"))[0]);
        }

        [Fact]
        public void On_GuidsNamedDifferently()
        {
            Assert.Equal("ps.Parcel_Guid = p.ParcelGuid", Joins(At("select * from Parcel as p join Parcel_Scan as ps on |"))[0]);
            Assert.Equal("pl.ParcelUid = p.ParcelGuid", Joins(At("select * from Parcel as p join Parcel_Label as pl on |"))[0]);
        }

        [Fact]
        public void On_PrefixedReferencesAreOffered()
        {
            var joins = Joins(At("select * from Shipment as s join Transfer as t on |"));
            Assert.Contains("t.FromShipmentId = s.Id", joins);
            Assert.Contains("t.ToShipmentId = s.Id", joins);
        }

        [Fact]
        public void Join_PrefixedReferencesAreNotRelatedTables()
        {
            var related = Related(At("select * from Shipment as s join |"));
            Assert.NotEmpty(related);
            Assert.DoesNotContain("Transfer", related);
        }

        [Fact]
        public void On_ExactTypeBeatsCompatibleType()
        {
            var joins = Joins(At("select * from Batch as b join Batch_Item as bi on |"));
            Assert.Equal(new[] { "bi.BatchId = b.BatchId", "bi.BatchId = b.Id" }, joins.Take(2));
        }

        [Fact]
        public void Join_GuidChildIsOfferedOnItsGuid()
        {
            var list = At("select * from [Order] as o join |");
            Assert.Contains("OrderNote", Related(list));
            Assert.Contains("OrderLine", Related(list));
            Assert.Contains("OrderNote as [on] ", list.Items.Select(i => i.InsertText)); // "on" is reserved
            Assert.Equal("on [on].OrderId = o.OrderId", At("select * from [Order] as o join OrderNote as [on] |").Items[0].InsertText);
            Assert.Equal("on ol.OrderId = o.Id", At("select * from [Order] as o join OrderLine as ol |").Items[0].InsertText);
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
        public void Join_PutsTablesRelatedByNamesFirst()
        {
            var related = Related(At("select * from Shipment as s join |"));
            Assert.Contains("Shipment_Leg", related);
            Assert.Contains("Shipment_Note", related);
            Assert.Contains("Carriers", related);
            Assert.Contains("tblInvoice", related);
            Assert.DoesNotContain("Leg_Container", related);
        }

        [Fact]
        public void Join_ForeignKeysFirstAndNoRepeats()
        {
            var list = At("select * from Shipment_Leg as sl join |");
            var related = Related(list);
            Assert.Equal("Leg_Container", related[0]);
            Assert.Contains("Shipment", related);
            var tables = list.Items.Where(i => i.Kind == CompletionKind.Table).Select(i => i.Label).ToList();
            Assert.Equal(tables.Count, tables.Distinct().Count());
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
