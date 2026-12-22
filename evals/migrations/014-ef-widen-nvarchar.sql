-- expect: none
-- known-false-positive: ESG003
-- given: CREATE TABLE [Products] ([Id] int NOT NULL PRIMARY KEY, [Name] nvarchar(100) NOT NULL);
-- why: Widening nvarchar(100) to nvarchar(200) changes only metadata (9 log records for 20,000 rows, on Express and Developer alike); EF's default-constraint drop around it changes no data.

BEGIN TRANSACTION;
DECLARE @var nvarchar(max);
SELECT @var = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Products]') AND [c].[name] = N'Name');
IF @var IS NOT NULL EXEC(N'ALTER TABLE [Products] DROP CONSTRAINT ' + @var + ';');
ALTER TABLE [Products] ALTER COLUMN [Name] nvarchar(200) NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_WidenName', N'10.0.16');

COMMIT;
GO
