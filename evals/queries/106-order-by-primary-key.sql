-- expect: none
-- why: A primary key seek.

DECLARE @id int = 42;

SELECT [o].[Id], [o].[Total]
FROM [Orders] AS [o]
WHERE [o].[Id] = @id
