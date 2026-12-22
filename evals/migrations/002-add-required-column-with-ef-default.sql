-- expect: none
-- gap: On Standard and Express the same ADD rewrites every row under a schema-modification lock (20,019 log records for 20,000 rows on Express); the audit reports it (ESG008) only when a database is connected, because the script does not show the edition.
-- why: On Enterprise and Developer editions, adding a NOT NULL column with a constant default only stores the default in metadata (21 log records for 20,000 rows on SQL Server 2025 Developer).

BEGIN TRANSACTION;
ALTER TABLE [Orders] ADD [TrackingCode] nvarchar(64) NOT NULL DEFAULT N'';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddTrackingCode', N'10.0.16');

COMMIT;
GO
