-- expect: none
-- gap: Renaming a column breaks the previous app version during a rolling deploy; no rule covers it.
-- why: sp_rename changes no data, so no rule applies.

BEGIN TRANSACTION;
EXEC sp_rename N'[Customers].[Name]', N'FullName', 'COLUMN';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_RenameName', N'10.0.16');

COMMIT;
GO
