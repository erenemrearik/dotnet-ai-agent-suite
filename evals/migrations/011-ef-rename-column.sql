-- expect: ESG007
-- why: The app version still running during a rolling deploy queries Name and fails with "Invalid column name".

BEGIN TRANSACTION;
EXEC sp_rename N'[Customers].[Name]', N'FullName', 'COLUMN';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_RenameName', N'10.0.16');

COMMIT;
GO
