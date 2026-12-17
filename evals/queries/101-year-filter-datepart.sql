-- expect: IndexScan:Orders
-- why: DATEPART(year, CreatedAt) hides the column from IX_Orders_CreatedAt, so every order is read.

DECLARE @year int = 2026;

SELECT [o].[Id], [o].[CreatedAt], [o].[Status], [o].[Total]
FROM [Orders] AS [o]
WHERE DATEPART(year, [o].[CreatedAt]) = @year
