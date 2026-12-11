-- Regression: IF / ELSE IF chains, BEGIN TRAN body, TRY/CATCH, comments in leading-comma lists.
IF @x = 1 BEGIN SELECT 1 END ELSE IF @x = 2 SELECT 2 ELSE BEGIN SELECT 3 END
BEGIN TRY
BEGIN TRAN
UPDATE dbo.T SET a = 1 WHERE b = 2
COMMIT
END TRY
BEGIN CATCH
ROLLBACK
END CATCH
SELECT a, -- first
  -- own line
  b FROM t
-- @expected
-- Regression: IF / ELSE IF chains, BEGIN TRAN body, TRY/CATCH, comments in leading-comma lists.
if @x = 1
begin
	select
		1
end
else if @x = 2
	select
		2
else
begin
	select
		3
end

begin try
	begin tran
		update dbo.T
		set
			a = 1
		where
			b = 2
	commit
end try
begin catch
	rollback
end catch
select
	a -- first
	-- own line
	,b
from
	t
