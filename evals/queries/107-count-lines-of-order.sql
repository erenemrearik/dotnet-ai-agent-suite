-- expect: none
-- why: COUNT on IX_OrderLines_OrderId is a narrow seek with no lookups.

DECLARE @orderId int = 7;

SELECT COUNT(*)
FROM [OrderLines] AS [o]
WHERE [o].[OrderId] = @orderId
