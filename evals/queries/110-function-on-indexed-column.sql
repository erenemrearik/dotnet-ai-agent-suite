-- expect: IndexScan:Orders
-- why: DATEADD on the column hides it from IX_Orders_CreatedAt.

DECLARE @since datetime2 = '20261101';

SELECT [o].[Id]
FROM [Orders] AS [o]
WHERE DATEADD(day, 30, [o].[CreatedAt]) >= @since
