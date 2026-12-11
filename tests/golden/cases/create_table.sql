CREATE TABLE [Person].[Address] ([AddressID] [int] IDENTITY(1,1) NOT NULL, [AddressLine] [nvarchar](60) NOT NULL, [City] [nvarchar](30) NOT NULL)
-- @expected
create table [Person].[Address]
(
	[AddressID] [int] identity (1, 1) not null
	,[AddressLine] [nvarchar](60) not null
	,[City] [nvarchar](30) not null
)
