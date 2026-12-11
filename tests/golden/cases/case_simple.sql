SELECT CASE ProductLine WHEN 'R' THEN 'Road' WHEN 'M' THEN 'Mountain' ELSE 'Other' END AS Category FROM Production.Product
-- @expected
select
	case ProductLine
		when 'R' then
			'Road'
		when 'M' then
			'Mountain'
		else
			'Other'
	end as Category
from
	Production.Product
