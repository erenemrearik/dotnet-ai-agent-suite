-- expect: ESG001
-- why: A NOT NULL column with no default fails on a table with rows (the scaffolded defaultValue was deleted by hand).

BEGIN TRANSACTION;
ALTER TABLE [Orders] ADD [TrackingCode] nvarchar(64) NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddTrackingCode', N'10.0.16');

COMMIT;
GO
