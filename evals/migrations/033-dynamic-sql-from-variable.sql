-- expect: ESG000
-- why: SQL built at run time cannot be checked, so the script cannot be called safe.

DECLARE @sql nvarchar(max) = N'ALTER TABLE [Customers] DROP COLUMN [LegacyCode];';
EXEC(@sql);
