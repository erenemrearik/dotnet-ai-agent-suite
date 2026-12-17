-- expect: KeyLookup:Orders, MissingIndex:Orders.Status
-- why: No index on Status: SQL Server walks IX_Orders_CreatedAt and looks up hundreds of orders to find 100.

DECLARE @p int = 100;
DECLARE @status nvarchar(20) = N'Shipped';

SELECT TOP(@p) [o].[Id], [o].[CreatedAt], [o].[CustomerId], [o].[Status], [o].[Total], [o].[TrackingCode]
FROM [Orders] AS [o]
WHERE [o].[Status] = @status
ORDER BY [o].[CreatedAt] DESC
