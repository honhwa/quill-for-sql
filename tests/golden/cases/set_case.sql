SET @Gender = CASE WHEN @g = 'M' THEN 'Male' ELSE 'Female' END
-- @expected
set @Gender =
	case
		when @g = 'M' then
			'Male'
		else
			'Female'
	end
