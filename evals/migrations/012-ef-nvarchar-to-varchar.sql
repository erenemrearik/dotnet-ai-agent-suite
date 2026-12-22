-- expect: ESG003
-- given: CREATE TABLE [Customers] ([Id] int NOT NULL PRIMARY KEY, [FullName] nvarchar(200) NOT NULL);
-- why: nvarchar to varchar rewrites every row (20,017 log records for 20,000 rows) and loses characters outside the code page.

BEGIN TRANSACTION;
DECLARE @var nvarchar(max);
SELECT @var = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Customers]') AND [c].[name] = N'FullName');
IF @var IS NOT NULL EXEC(N'ALTER TABLE [Customers] DROP CONSTRAINT ' + @var + ';');
ALTER TABLE [Customers] ALTER COLUMN [FullName] varchar(200) NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_FullNameVarchar', N'10.0.16');

COMMIT;
GO
