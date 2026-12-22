-- expect: ESG008
-- why: SQL Server writes a rowversion to every existing row under a schema-modification lock, on every edition (20,011 log records for 20,000 rows, on Express and Developer alike).

BEGIN TRANSACTION;
ALTER TABLE [Orders] ADD [RowVersion] rowversion NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddConcurrencyToken', N'10.0.16');

COMMIT;
GO
