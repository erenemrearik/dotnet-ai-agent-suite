-- expect: ESG006
-- why: One DELETE of old rows inside the migration transaction holds its locks until COMMIT.

BEGIN TRANSACTION;
DELETE FROM [AuditLog] WHERE [CreatedAt] < '20250101';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_PurgeAuditLog', N'10.0.16');

COMMIT;
GO
