-- expect: NoJoinPredicate
-- why: Customers and Products are joined with no predicate: 2,000 x 100 rows.

SELECT [c].[Id], [p].[Id]
FROM [Customers] AS [c], [Products] AS [p]
