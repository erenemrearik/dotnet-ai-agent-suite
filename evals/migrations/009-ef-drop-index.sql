-- expect: none
-- why: Dropping an index loses no data; it is a quick metadata change.

BEGIN TRANSACTION;
DROP INDEX [IX_Orders_Status] ON [Orders];

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_DropStatusIndex', N'10.0.16');

COMMIT;
GO
