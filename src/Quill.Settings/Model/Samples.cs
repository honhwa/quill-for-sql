using System;
using System.Collections.Generic;
using System.Linq;

namespace Quill.Settings.Model
{
    /// <summary>A built-in piece of SQL for the preview. All of them use one made-up schema (a plant nursery).</summary>
    public sealed class Sample
    {
        public Sample(string id, string title, string sql, params string[] sections)
        {
            Id = id;
            Title = title;
            Sql = sql.Replace("\r\n", "\n").Trim() + "\n";
            Sections = sections;
        }

        public string Id { get; }
        public string Title { get; }
        public string Sql { get; }
        /// <summary>Option path prefixes this sample is written for ("select", "routine.body" ...).</summary>
        public string[] Sections { get; }
        public override string ToString() => Title;
    }

    public static class Samples
    {
        public static readonly IReadOnlyList<Sample> All = new[]
        {
            new Sample("select", "SELECT with joins",
@"select top 10 p.PlantId, p.CommonName, s.SupplierName, count(*) as Shipments, sum(sl.Quantity * sl.UnitPrice) as Total
from dbo.Plant p inner join dbo.ShipmentLine sl on sl.PlantId = p.PlantId and sl.Quantity > 0 left join dbo.Supplier s on s.SupplierId = p.SupplierId
where p.IsPerennial = 1 and (p.Zone between 4 and 7 or p.Zone is null) and p.CommonName like N'%fern%'
group by p.PlantId, p.CommonName, s.SupplierName having sum(sl.Quantity) > 100 order by Total desc, p.CommonName;
select PlantId, CommonName into #Ferns from dbo.Plant where Genus = 'Dryopteris' order by CommonName option (recompile);
select PlantId, CommonName from dbo.Plant where Zone = 5 for json path;",
                "select", "text", "lists"),

            new Sample("subqueries", "Subqueries and CTEs",
@"with Recent as (select ShipmentId, SupplierId, ReceivedOn from dbo.Shipment where ReceivedOn >= dateadd(day, -30, getdate())),
Totals (SupplierId, Lines) as (select r.SupplierId, count(*) from Recent r join dbo.ShipmentLine sl on sl.ShipmentId = r.ShipmentId group by r.SupplierId)
select su.SupplierName, t.Lines, (select max(r.ReceivedOn) from Recent r where r.SupplierId = su.SupplierId) as LastDelivery
from dbo.Supplier su join Totals t on t.SupplierId = su.SupplierId
where exists (select 1 from dbo.Plant p where p.SupplierId = su.SupplierId and p.IsPerennial = 1)
and su.SupplierId in (select SupplierId from dbo.PreferredSupplier where Active = 1)
and su.Region in (select g.Region from (select Region, count(*) as Houses from dbo.Greenhouse group by Region) g where g.Houses > 2);",
                "subquery", "select.cte"),

            new Sample("insert", "INSERT",
@"insert into dbo.Plant (CommonName, Genus, Zone, SupplierId) output inserted.PlantId, inserted.CommonName values (N'Lady fern', 'Athyrium', 4, 12), (N'Hosta', 'Hosta', 3, 7);
insert dbo.PlantArchive (PlantId, CommonName, ArchivedOn) select PlantId, CommonName, getdate() from dbo.Plant where Discontinued = 1;",
                "insert"),

            new Sample("update", "UPDATE",
@"update p set p.Price = p.Price * 1.05, p.UpdatedOn = getdate(), p.UpdatedBy = suser_sname()
output deleted.Price as OldPrice, inserted.Price as NewPrice
from dbo.Plant p join dbo.Supplier s on s.SupplierId = p.SupplierId where s.Region = 'North' and p.Discontinued = 0 option (maxdop 1);",
                "update"),

            new Sample("delete", "DELETE",
@"delete from sl output deleted.ShipmentLineId from dbo.ShipmentLine sl join dbo.Shipment s on s.ShipmentId = sl.ShipmentId
where s.ReceivedOn < '2020-01-01' and sl.Quantity = 0 option (maxdop 1);",
                "delete"),

            new Sample("merge", "MERGE",
@"merge top (100) percent into dbo.Plant with (holdlock) as t using (select PlantId, CommonName, Price from staging.PlantFeed) as s on t.PlantId = s.PlantId
when matched and t.Price <> s.Price then update set t.Price = s.Price, t.UpdatedOn = getdate()
when not matched by target then insert (PlantId, CommonName, Price) values (s.PlantId, s.CommonName, s.Price)
when not matched by source then delete output $action, inserted.PlantId;",
                "merge"),

            new Sample("case", "CASE",
@"select p.CommonName, case when p.Zone < 4 then 'Cold' when p.Zone between 4 and 7 and p.IsPerennial = 1 then 'Temperate' else 'Warm' end as Climate,
case p.Light when 'S' then 'Sun' when 'P' then 'Part shade' else 'Shade' end as Light from dbo.Plant p;
declare @Label varchar(20); set @Label = case when @Label is null then 'none' else @Label end;",
                "case"),

            new Sample("declare-exec", "DECLARE, cursors and EXEC",
@"declare @SupplierId int = 12, @From date = '2024-03-01', @Note nvarchar(200);
declare @Plants table (PlantId int primary key, CommonName nvarchar(100) not null);
declare PlantCursor cursor local fast_forward for select PlantId, CommonName from dbo.Plant where SupplierId = @SupplierId;
exec dbo.usp_ReorderPlants @SupplierId = @SupplierId, @From = @From, @DryRun = 1;",
                "declare", "execute"),

            new Sample("control-flow", "IF, WHILE, TRY and labels",
@"begin try begin tran; if @Count > 0 and @DryRun = 0 begin update dbo.Plant set Price = Price * 1.1 where SupplierId = @SupplierId; end
else if @Count = 0 print 'Nothing to do'; else begin print 'Dry run'; end;
while @Batch < 10 and @Stop = 0 begin set @Batch += 1; end; commit; end try
begin catch rollback; goto ErrorHandler; end catch
ErrorHandler: print error_message();",
                "code", "labels"),

            new Sample("procedure", "CREATE PROCEDURE",
@"create procedure dbo.usp_ReorderPlants @SupplierId int, @From date = null, @DryRun bit = 0 with recompile as begin set nocount on;
select PlantId, CommonName from dbo.Plant where SupplierId = @SupplierId and (@From is null or AddedOn >= @From); end",
                "routine"),

            new Sample("function", "CREATE FUNCTION",
@"create function dbo.fn_PlantsInZone (@Zone int) returns table as return (select PlantId, CommonName from dbo.Plant where Zone = @Zone);
go
create function dbo.fn_ZoneName (@Zone int) returns varchar(20) with schemabinding as begin return case when @Zone < 4 then 'Cold' else 'Warm' end; end",
                "routine"),

            new Sample("trigger", "CREATE TRIGGER",
@"create trigger dbo.trg_Plant_Audit on dbo.Plant with execute as owner after insert, update as begin set nocount on;
insert dbo.PlantAudit (PlantId, ChangedOn) select PlantId, getdate() from inserted; end",
                "trigger"),

            new Sample("view", "CREATE VIEW",
@"create view dbo.vw_PerennialPlants (PlantId, CommonName, Supplier) with schemabinding as select p.PlantId, p.CommonName, s.SupplierName
from dbo.Plant p join dbo.Supplier s on s.SupplierId = p.SupplierId where p.IsPerennial = 1;",
                "view"),

            new Sample("create-table", "CREATE TABLE",
@"create table dbo.Greenhouse (GreenhouseId int identity(1, 1) not null constraint PK_Greenhouse primary key, Name nvarchar(100) not null,
Region varchar(20) null, AreaSqM decimal(9, 2) not null default 0, Heated bit not null) on [PRIMARY] with (data_compression = page);",
                "createTable"),

            new Sample("union", "UNION and EXCEPT",
@"select PlantId, CommonName from dbo.Plant where Zone < 4 union all select PlantId, CommonName from dbo.PlantArchive where Zone < 4
except select PlantId, CommonName from dbo.Discontinued;",
                "union"),

            new Sample("spacing", "Spaces and letter case",
@"SELECT P.PlantId,P.CommonName,ISNULL(P.Price,0)AS Price,CAST(P.AreaSqM AS DECIMAL(9,2))AS Area,GETDATE()AS Today,geography::Point(47.6,-122.3,4326)AS Spot,
dbo.fn_ZoneName(P.Zone)AS ZoneName,@Zone AS RequestedZone FROM dbo.Plant AS P WHERE P.Price*2>=10 AND P.CommonName<>N'' AND [P].[Zone]=@Zone;",
                "spacing", "textCase", "lists"),

            new Sample("batches", "Batches and blank lines",
@"use Garden
go
select PlantId from dbo.Plant where Zone = 4;



select SupplierId from dbo.Supplier where Region = 'North';
go
-- noformat
select   PlantId ,  CommonName   from   dbo.Plant   -- written by hand, kept as is
-- endnoformat
select count(*) from dbo.Shipment;",
                "misc"),
        };

        public static Sample Find(string id) => All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>The samples written for an option, best match (longest section prefix) first.</summary>
        public static IEnumerable<Sample> For(string optionPath)
        {
            return All
                .Select(s => (s, len: s.Sections.Where(p => optionPath.Equals(p, StringComparison.OrdinalIgnoreCase) || optionPath.StartsWith(p + ".", StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Length).DefaultIfEmpty(0).Max()))
                .Where(x => x.len > 0)
                .OrderByDescending(x => x.len)
                .Select(x => x.s);
        }
    }
}
