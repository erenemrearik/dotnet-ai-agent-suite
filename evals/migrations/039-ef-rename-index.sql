-- expect: none
-- why: EF Core queries do not name indexes, so the running app version does not notice; only metadata changes.

BEGIN TRANSACTION;
EXEC sp_rename N'[Orders].[IX_Orders_CustomerId]', N'IX_Orders_Customer', 'INDEX';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_RenameIndex', N'10.0.16');

COMMIT;
GO
