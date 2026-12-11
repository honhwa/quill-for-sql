UPDATE TOP (10) HumanResources.Employee SET VacationHours = VacationHours * 1.25, ModifiedDate = GETDATE() OUTPUT inserted.BusinessEntityID, deleted.VacationHours INTO @MyTableVar WHERE (VacationHours = 10 OR VacationHours = 20)
-- @expected
update top (10) HumanResources.Employee
set
	VacationHours = VacationHours * 1.25
	,ModifiedDate = getdate()
output inserted.BusinessEntityID, deleted.VacationHours
into @MyTableVar
where
	(VacationHours = 10
	or VacationHours = 20)
