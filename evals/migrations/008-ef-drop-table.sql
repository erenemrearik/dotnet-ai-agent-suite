-- expect: ESG002
-- why: Dropping a table deletes its data.

BEGIN TRANSACTION;
DROP TABLE [AuditLog];

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_DropAuditLog', N'10.0.16');

COMMIT;
GO
