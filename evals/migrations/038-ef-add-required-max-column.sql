-- expect: ESG008
-- why: A string property without a maximum length becomes nvarchar(max), whose default is written to every row even on Developer edition (20,019 log records for 20,000 rows).

BEGIN TRANSACTION;
ALTER TABLE [Orders] ADD [Notes] nvarchar(max) NOT NULL DEFAULT N'';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddNotes', N'10.0.16');

COMMIT;
GO
