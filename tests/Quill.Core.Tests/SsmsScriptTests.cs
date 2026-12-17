using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Quill.Core.Search;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Script CREATE: scripts laid out the way SSMS's Script ... as CREATE writes them.</summary>
    public class SsmsScriptTests
    {
        private static readonly DateTime When = new DateTime(2026, 12, 16, 18, 58, 10);

        private static string Date
        {
            get { return When.ToString(CultureInfo.CurrentCulture); }
        }

        private static ScriptTableColumn Col(string name, string type, bool nullable = false) =>
            new ScriptTableColumn { Name = name, Type = type, Nullable = nullable };

        [Theory]
        [InlineData("int", false, 4, 10, 0, "[int]")]
        [InlineData("nvarchar", false, -1, 0, 0, "[nvarchar](max)")]
        [InlineData("nvarchar", false, 24, 0, 0, "[nvarchar](12)")]
        [InlineData("varchar", false, 50, 0, 0, "[varchar](50)")]
        [InlineData("varbinary", false, -1, 0, 0, "[varbinary](max)")]
        [InlineData("decimal", false, 9, 18, 6, "[decimal](18, 6)")]
        [InlineData("datetime2", false, 8, 27, 7, "[datetime2](7)")]
        [InlineData("time", false, 5, 16, 7, "[time](7)")]
        [InlineData("float", false, 8, 53, 0, "[float]")]
        [InlineData("float", false, 4, 24, 0, "[float](24)")]
        [InlineData("Phone", true, 20, 0, 0, "[dbo].[Phone]")]
        public void ColumnTypes_AsSsmsWritesThem(string name, bool userDefined, int maxLength, int precision, int scale, string expected)
        {
            Assert.Equal(expected, SsmsScript.ColumnType(name, "dbo", userDefined, maxLength, precision, scale));
        }

        [Fact]
        public void Table_LikeSsms()
        {
            var t = new ScriptTable { Schema = "Sales", Name = "Orders", DataSpace = "PRIMARY", TextImage = "PRIMARY" };
            t.Columns.Add(new ScriptTableColumn { Name = "Id", Type = "[bigint]", Identity = true });
            t.Columns.Add(Col("CustomerId", "[bigint]"));
            t.Columns.Add(Col("Note", "[nvarchar](max)", true));
            t.Columns.Add(new ScriptTableColumn { Name = "Total", Type = "[decimal](18, 6)", Default = "((0.0))", DefaultName = "DF__Orders__Total__1A2B3C4D", DefaultSystemNamed = true });
            t.Columns.Add(new ScriptTableColumn { Name = "Status", Type = "[int]", Default = "((1))", DefaultName = "DF_Orders_Status" });
            t.Columns.Add(new ScriptTableColumn { Name = "Tax", Computed = "([Total]*(0.2))", Persisted = true, Nullable = true });
            var pk = new ScriptKey { Name = "PK_Orders", Primary = true, Clustered = true, OptimizeForSequentialKey = false };
            pk.Columns.Add(new KeyValuePair<string, bool>("Id", false));
            t.Keys.Add(pk);
            var fk = new ScriptForeignKey { Name = "FK_Orders_Customers", ReferencedSchema = "Sales", ReferencedTable = "Customers", OnDelete = "CASCADE" };
            fk.Columns.Add("CustomerId");
            fk.ReferencedColumns.Add("Id");
            t.ForeignKeys.Add(fk);
            t.Checks.Add(new ScriptCheck { Name = "CK_Orders_Total", Definition = "([Total]>=(0))" });
            t.Properties.Add(new ScriptProperty { Name = "MS_Description", Value = "What the customer's order came to" , Column = "Total" });
            t.Properties.Add(new ScriptProperty { Name = "MS_Description", Value = "One row per order" });

            string expected =
                "USE [Shop]\nGO\n\n" +
                "/****** Object:  Table [Sales].[Orders]    Script Date: " + Date + " ******/\n" +
                "SET ANSI_NULLS ON\nGO\n\n" +
                "SET QUOTED_IDENTIFIER ON\nGO\n\n" +
                "CREATE TABLE [Sales].[Orders](\n" +
                "\t[Id] [bigint] IDENTITY(1,1) NOT NULL,\n" +
                "\t[CustomerId] [bigint] NOT NULL,\n" +
                "\t[Note] [nvarchar](max) NULL,\n" +
                "\t[Total] [decimal](18, 6) NOT NULL,\n" +
                "\t[Status] [int] NOT NULL,\n" +
                "\t[Tax]  AS ([Total]*(0.2)) PERSISTED,\n" +
                " CONSTRAINT [PK_Orders] PRIMARY KEY CLUSTERED \n" +
                "(\n" +
                "\t[Id] ASC\n" +
                ")WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]\n" +
                ") ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]\nGO\n\n" +
                "ALTER TABLE [Sales].[Orders] ADD  DEFAULT ((0.0)) FOR [Total]\nGO\n\n" +
                "ALTER TABLE [Sales].[Orders] ADD  CONSTRAINT [DF_Orders_Status]  DEFAULT ((1)) FOR [Status]\nGO\n\n" +
                "ALTER TABLE [Sales].[Orders]  WITH CHECK ADD  CONSTRAINT [FK_Orders_Customers] FOREIGN KEY([CustomerId])\n" +
                "REFERENCES [Sales].[Customers] ([Id])\n" +
                "ON DELETE CASCADE\nGO\n\n" +
                "ALTER TABLE [Sales].[Orders] CHECK CONSTRAINT [FK_Orders_Customers]\nGO\n\n" +
                "ALTER TABLE [Sales].[Orders]  WITH CHECK ADD  CONSTRAINT [CK_Orders_Total] CHECK  (([Total]>=(0)))\nGO\n\n" +
                "ALTER TABLE [Sales].[Orders] CHECK CONSTRAINT [CK_Orders_Total]\nGO\n\n" +
                "EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'What the customer''s order came to' , @level0type=N'SCHEMA',@level0name=N'Sales', @level1type=N'TABLE',@level1name=N'Orders', @level2type=N'COLUMN',@level2name=N'Total'\nGO\n\n" +
                "EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'One row per order' , @level0type=N'SCHEMA',@level0name=N'Sales', @level1type=N'TABLE',@level1name=N'Orders'\nGO\n\n";
            Assert.Equal(expected, SsmsScript.Table(t, "Shop", When));
        }

        [Fact]
        public void Table_HeapWithoutKeys_LastColumnHasNoComma_DisabledForeignKey()
        {
            var t = new ScriptTable { Schema = "dbo", Name = "Log", DataSpace = "PRIMARY" };
            t.Columns.Add(Col("At", "[datetime2](7)"));
            t.Columns.Add(Col("Message", "[nvarchar](400)", true));
            var fk = new ScriptForeignKey { Name = "FK_Log_Users", ReferencedSchema = "dbo", ReferencedTable = "Users", Disabled = true, NotTrusted = true };
            fk.Columns.Add("UserId");
            fk.ReferencedColumns.Add("Id");
            t.ForeignKeys.Add(fk);
            string script = SsmsScript.Table(t, "Shop", When);
            Assert.Contains("CREATE TABLE [dbo].[Log](\n\t[At] [datetime2](7) NOT NULL,\n\t[Message] [nvarchar](400) NULL\n) ON [PRIMARY]\nGO\n\n", script);
            Assert.Contains("ALTER TABLE [dbo].[Log]  WITH NOCHECK ADD  CONSTRAINT [FK_Log_Users] FOREIGN KEY([UserId])\nREFERENCES [dbo].[Users] ([Id])\nGO\n\n", script);
            Assert.Contains("ALTER TABLE [dbo].[Log] NOCHECK CONSTRAINT [FK_Log_Users]\nGO\n\n", script);
        }

        [Fact]
        public void Table_SeveralKeys_CommaAfterEach_FillFactorAndOlderServers()
        {
            var t = new ScriptTable { Schema = "dbo", Name = "Codes", DataSpace = "PRIMARY" };
            t.Columns.Add(Col("Id", "[int]"));
            t.Columns.Add(Col("Code", "[varchar](10)"));
            var pk = new ScriptKey { Name = "PK_Codes", Primary = true, Clustered = true, FillFactor = 90 };
            pk.Columns.Add(new KeyValuePair<string, bool>("Id", false));
            var uq = new ScriptKey { Name = "UQ_Codes_Code", Clustered = false };
            uq.Columns.Add(new KeyValuePair<string, bool>("Code", true));
            t.Keys.Add(uq);
            t.Keys.Add(pk);
            string script = SsmsScript.Table(t, "Shop", When);
            Assert.Contains(
                "\t[Code] [varchar](10) NOT NULL,\n" +
                " CONSTRAINT [PK_Codes] PRIMARY KEY CLUSTERED \n(\n\t[Id] ASC\n)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, FILLFACTOR = 90) ON [PRIMARY],\n" +
                " CONSTRAINT [UQ_Codes_Code] UNIQUE NONCLUSTERED \n(\n\t[Code] DESC\n)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]\n" +
                ") ON [PRIMARY]\nGO\n\n", script);
        }

        [Fact]
        public void TableType_LikeSsms()
        {
            var t = new ScriptTable { Schema = "dbo", Name = "IdList", IsTableType = true };
            t.Columns.Add(Col("Id", "[int]"));
            t.Columns.Add(new ScriptTableColumn { Name = "Weight", Type = "[int]", Nullable = true, Default = "((1))" });
            var pk = new ScriptKey { Name = "PK__TT_IdList__123", Primary = true, SystemNamed = true, Clustered = true };
            pk.Columns.Add(new KeyValuePair<string, bool>("Id", false));
            t.Keys.Add(pk);
            Assert.Equal(
                "USE [Shop]\nGO\n\n" +
                "/****** Object:  UserDefinedTableType [dbo].[IdList]    Script Date: " + Date + " ******/\n" +
                "CREATE TYPE [dbo].[IdList] AS TABLE(\n" +
                "\t[Id] [int] NOT NULL,\n" +
                "\t[Weight] [int] NULL DEFAULT ((1)),\n" +
                "\tPRIMARY KEY CLUSTERED \n(\n\t[Id] ASC\n)WITH (IGNORE_DUP_KEY = OFF)\n" +
                ")\nGO\n\n", SsmsScript.Table(t, "Shop", When));
        }

        [Fact]
        public void Module_StoredSqlBetweenTheSetOptions()
        {
            string definition = "CREATE PROCEDURE Sales.GetCart @CartId int\nAS\nSELECT 1;\n";
            Assert.Equal(
                "USE [Shop]\nGO\n\n" +
                "/****** Object:  StoredProcedure [Sales].[GetCart]    Script Date: " + Date + " ******/\n" +
                "SET ANSI_NULLS ON\nGO\n\n" +
                "SET QUOTED_IDENTIFIER OFF\nGO\n\n" +
                definition + "\nGO\n\n",
                SsmsScript.Module("Shop", "StoredProcedure", "Sales", "GetCart", definition.Replace("\n", "\r\n"), true, false, When));

            string trigger = SsmsScript.Module("Shop", "Trigger", "Sales", "Orders_Audit", "CREATE TRIGGER Sales.Orders_Audit ON Sales.Orders AFTER UPDATE AS SELECT 1", true, true, When,
                trailer: "ALTER TABLE [Sales].[Orders] ENABLE TRIGGER [Orders_Audit]");
            Assert.EndsWith("AS SELECT 1\nGO\n\nALTER TABLE [Sales].[Orders] ENABLE TRIGGER [Orders_Audit]\nGO\n\n", trigger);
        }

        [Fact]
        public void Synonym_LikeSsms()
        {
            Assert.Equal(
                "USE [Shop]\nGO\n\n" +
                "/****** Object:  Synonym [dbo].[Stock]    Script Date: " + Date + " ******/\n" +
                "CREATE SYNONYM [dbo].[Stock] FOR [Warehouse].[dbo].[Stock]\nGO\n\n",
                SsmsScript.Synonym("Shop", "dbo", "Stock", "[Warehouse].[dbo].[Stock]", When));
        }
    }
}
