-- expect: none
-- why: Seeks IX_Orders_CustomerId; about 25 key lookups for one customer is cheap.

DECLARE @customerId int = 7;

SELECT [o].[Id], [o].[CreatedAt], [o].[CustomerId], [o].[Status], [o].[Total], [o].[TrackingCode]
FROM [Orders] AS [o]
WHERE [o].[CustomerId] = @customerId
