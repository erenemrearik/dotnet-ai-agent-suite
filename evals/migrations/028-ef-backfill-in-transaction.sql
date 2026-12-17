-- expect: ESG006
-- why: One UPDATE of every order inside the migration transaction holds its locks until COMMIT.

BEGIN TRANSACTION;
UPDATE [Orders] SET [TrackingCode] = CONCAT(N'TRK-', [Id]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_BackfillTrackingCode', N'10.0.16');

COMMIT;
GO
