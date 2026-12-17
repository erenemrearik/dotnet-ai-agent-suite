-- expect: IndexScan:Customers
-- why: A leading wildcard cannot seek; every customer is read.

DECLARE @text_contains nvarchar(200) = N'%42@%';

SELECT [c].[Id], [c].[FullName], [c].[Email]
FROM [Customers] AS [c]
WHERE [c].[Email] LIKE @text_contains ESCAPE N'\'
