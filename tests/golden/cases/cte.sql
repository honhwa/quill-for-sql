WITH RecentOrders (AccountId, OrderCount) AS (SELECT o.AccountId, COUNT(*) FROM dbo.[Order] AS o GROUP BY o.AccountId) SELECT * FROM RecentOrders;
-- @expected
with RecentOrders (AccountId, OrderCount)
as
(
	select
		o.AccountId
		,count(*)
	from
		dbo.[Order] as o
	group by
		o.AccountId
)
select
	*
from
	RecentOrders;
