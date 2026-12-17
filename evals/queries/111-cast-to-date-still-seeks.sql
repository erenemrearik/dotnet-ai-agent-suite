-- expect: none
-- why: SQL Server rewrites CAST(datetime2 AS date) = @d into a range seek on IX_Orders_CreatedAt.

DECLARE @day date = '20261115';

SELECT [o].[Id]
FROM [Orders] AS [o]
WHERE CAST([o].[CreatedAt] AS date) = @day
