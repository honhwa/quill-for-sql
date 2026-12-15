using System.Collections.Generic;
using System.Linq;
using Quill.Core.Completion;

static class Schema
{
    static DbColumn Col(string name, string type, bool pk = false, bool identity = false, bool nullable = false) =>
        new DbColumn { Name = name, DataType = type, IsPrimaryKey = pk, IsIdentity = identity, Nullable = nullable };

    static DbObject Table(string schema, string name, params DbColumn[] cols) =>
        new DbObject { Schema = schema, Name = name, Kind = DbObjectKind.Table, Columns = cols.ToList() };

    static DbForeignKey Fk(string pt, string col, string rt, string rcol) => new DbForeignKey
    {
        Name = "FK_" + pt + "_" + rt, ParentSchema = "Sales", ParentTable = pt, ReferencedSchema = "Sales", ReferencedTable = rt,
        Columns = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(col, rcol) },
    };

    public const string ProcDefinition =
@"CREATE PROCEDURE Sales.GetCustomerOrders
    @CustomerId int,
    @Since date = NULL
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        o.OrderId,
        o.OrderDate,
        o.Status,
        o.Total
    FROM
        Sales.Orders o
    WHERE
        o.CustomerId = @CustomerId
        AND (@Since IS NULL OR o.OrderDate >= @Since)
    ORDER BY
        o.OrderDate DESC;
END
";

    public static StaticMetadata Build()
    {
        var db = new DatabaseModel
        {
            Name = "Shop",
            DefaultSchema = "dbo",
            Schemas = { "dbo", "Sales" },
            Objects =
            {
                Table("Sales", "Customers",
                    Col("CustomerId", "int", pk: true, identity: true),
                    Col("Name", "nvarchar(100)"),
                    Col("Email", "varchar(200)", nullable: true),
                    Col("City", "nvarchar(60)", nullable: true),
                    Col("IsActive", "bit"),
                    Col("CreatedAt", "datetime2")),
                Table("Sales", "Orders",
                    Col("OrderId", "int", pk: true, identity: true),
                    Col("CustomerId", "int"),
                    Col("OrderDate", "date"),
                    Col("Status", "tinyint"),
                    Col("Total", "decimal(12,2)"),
                    Col("ShippedAt", "datetime2", nullable: true)),
                Table("Sales", "OrderLines",
                    Col("OrderLineId", "int", pk: true, identity: true),
                    Col("OrderId", "int"),
                    Col("ProductId", "int"),
                    Col("Quantity", "int"),
                    Col("UnitPrice", "decimal(10,2)")),
                Table("Sales", "Products",
                    Col("ProductId", "int", pk: true, identity: true),
                    Col("Name", "nvarchar(100)"),
                    Col("Category", "nvarchar(50)"),
                    Col("Price", "decimal(10,2)"),
                    Col("Discontinued", "bit")),
                new DbObject { Schema = "Sales", Name = "OrderSummary", Kind = DbObjectKind.View, Columns = { Col("OrderId", "int"), Col("Lines", "int"), Col("Total", "decimal(12,2)") } },
                new DbObject
                {
                    Schema = "Sales", Name = "GetCustomerOrders", Kind = DbObjectKind.Procedure,
                    Parameters = { new DbParameter { Name = "@CustomerId", DataType = "int" }, new DbParameter { Name = "@Since", DataType = "date", HasDefault = true } },
                },
                new DbObject
                {
                    Schema = "Sales", Name = "GetOrderLines", Kind = DbObjectKind.Procedure,
                    Parameters = { new DbParameter { Name = "@OrderId", DataType = "int" } },
                },
                new DbObject
                {
                    Schema = "Sales", Name = "GetTopProducts", Kind = DbObjectKind.Procedure,
                    Parameters = { new DbParameter { Name = "@Count", DataType = "int", HasDefault = true } },
                },
            },
            ForeignKeys =
            {
                Fk("Orders", "CustomerId", "Customers", "CustomerId"),
                Fk("OrderLines", "OrderId", "Orders", "OrderId"),
                Fk("OrderLines", "ProductId", "Products", "ProductId"),
            },
        };
        return new StaticMetadata(db).WithDefinition("Sales", "GetCustomerOrders", ProcDefinition);
    }
}
