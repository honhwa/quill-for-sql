SELECT 1
GO
-- noformat
select   a,b   from   t
-- endnoformat
SELECT 2
-- @expected
select
	1
GO

-- noformat
select   a,b   from   t
-- endnoformat
select
	2
