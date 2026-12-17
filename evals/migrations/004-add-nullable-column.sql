-- expect: none
-- why: A nullable column is added as metadata only.

BEGIN TRANSACTION;
ALTER TABLE [Customers] ADD [Note] nvarchar(200) NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddNote', N'10.0.16');

COMMIT;
GO
