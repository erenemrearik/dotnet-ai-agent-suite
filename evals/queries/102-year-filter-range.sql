-- expect: none
-- why: A half-open date range on CreatedAt seeks IX_Orders_CreatedAt.

DECLARE @from datetime2 = '20260101';
DECLARE @to datetime2 = '20270101';

SELECT [o].[Id], [o].[CreatedAt]
FROM [Orders] AS [o]
WHERE [o].[CreatedAt] >= @from AND [o].[CreatedAt] < @to
