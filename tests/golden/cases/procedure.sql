CREATE PROCEDURE HumanResources.uspGetEmployees @LastName nvarchar(50), @FirstName nvarchar(50) AS SET NOCOUNT ON; SELECT FirstName FROM HumanResources.vEmployee
-- @expected
create procedure HumanResources.uspGetEmployees
	@LastName nvarchar(50)
	,@FirstName nvarchar(50)
as
set nocount on;
select
	FirstName
from
	HumanResources.vEmployee
