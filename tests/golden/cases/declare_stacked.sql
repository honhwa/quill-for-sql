-- The lower-case profile's DECLARE style (declare.keepFirstOnDeclareLine): first variable on the DECLARE line,
-- the rest lined up under it with tabs for indentation and spaces for alignment.
DECLARE @Find varchar(30) = 'Man%', @Sales money = 10;
declare @total decimal(8,2) = 4882.83
DECLARE @subtotal decimal(8,2) = 4882.83, @tax decimal(18, 2) = 24.41,
    @ship_to_state varchar(2) = 'CO'
declare @t table (id int, name varchar(10))
if 1 = 1 begin declare @a int = 1, @b int = 2 end
-- @expected
-- The lower-case profile's DECLARE style (declare.keepFirstOnDeclareLine): first variable on the DECLARE line,
-- the rest lined up under it with tabs for indentation and spaces for alignment.
declare @Find varchar(30) = 'Man%'
        ,@Sales money = 10;
declare @total decimal(8, 2) = 4882.83
declare @subtotal decimal(8, 2) = 4882.83
        ,@tax decimal(18, 2) = 24.41
        ,@ship_to_state varchar(2) = 'CO'
declare @t table
(
	id int
	,name varchar(10)
)

if 1 = 1
begin
	declare @a int = 1
	        ,@b int = 2
end
