-- expect: none
-- why: Order lines of one order joined to products by primary key: seeks only.

DECLARE @orderId int = 7;

SELECT [o].[Id], [p].[Name], [o].[Quantity]
FROM [OrderLines] AS [o]
INNER JOIN [Products] AS [p] ON [o].[ProductId] = [p].[Id]
WHERE [o].[OrderId] = @orderId
