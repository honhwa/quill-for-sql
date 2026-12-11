-- From the options guide: Devart's SELECT sample with Ian's profile.
select c.FirstName, c.LastName as ln, e.JobTitle into dbo.EmployeeAddresses from Person.Person as c, HumanResources.Employee as e join Person.Address as a on e.ModifiedDate = a.ModifiedDate and e.rowguid = a.rowguid join Person.Person p on e.BusinessEntityID = p.BusinessEntityID where a.AddressLine1 is not null and (a.PostalCode is not null or a.PostalCode is not null) group by c.FirstName, c.LastName order by ln asc, ct;
-- @expected
-- From the options guide: Devart's SELECT sample with Ian's profile.
select
	c.FirstName
	,c.LastName as ln
	,e.JobTitle
into
	dbo.EmployeeAddresses
from
	Person.Person as c
	,HumanResources.Employee as e
	join Person.Address as a on e.ModifiedDate = a.ModifiedDate and e.rowguid = a.rowguid
	join Person.Person p on e.BusinessEntityID = p.BusinessEntityID
where
	a.AddressLine1 is not null
	and (a.PostalCode is not null
		or a.PostalCode is not null)
group by
	c.FirstName
	,c.LastName
order by
	ln asc
	,ct;
