INSERT INTO Production.UnitMeasure VALUES (N'FT2', N'Square Feet ', '20080923'), (N'Y', N'Yards', '20080923');
-- @expected
insert into Production.UnitMeasure
values
	(
		N'FT2'
		,N'Square Feet '
		,'20080923'
	), (
		N'Y'
		,N'Yards'
		,'20080923'
	);
