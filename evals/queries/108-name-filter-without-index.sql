-- expect: IndexScan:Customers, MissingIndex:Customers.FullName
-- known-false-negative: MissingIndex:Customers.FullName
-- why: Nothing indexes FullName, so every customer is read; an index on FullName turns it into a seek. SQL Server's optimizer makes no missing-index request for this plan and the summary only relays the optimizer's requests, so only the scan is reported.

DECLARE @name varchar(200) = 'Customer 42';

SELECT [c].[Id]
FROM [Customers] AS [c]
WHERE [c].[FullName] = @name
