DELETE FROM Sales.SalesPersonQuotaHistory FROM Sales.SalesOrderDetail sod, Sales.SalesPersonQuotaHistory AS spqh INNER JOIN Sales.SalesPerson AS sp ON spqh.BusinessEntityID = sp.BusinessEntityID WHERE sp.SalesYTD > 2500000.00;
-- @expected
delete from Sales.SalesPersonQuotaHistory
	from Sales.SalesOrderDetail sod, Sales.SalesPersonQuotaHistory as spqh
	inner join Sales.SalesPerson as sp
		on spqh.BusinessEntityID = sp.BusinessEntityID
where
	sp.SalesYTD > 2500000.00;
