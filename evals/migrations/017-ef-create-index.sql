-- expect: ESG004
-- why: An offline index build blocks writes to the table until it finishes.

BEGIN TRANSACTION;
CREATE INDEX [IX_Orders_CreatedAt] ON [Orders] ([CreatedAt]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_IndexCreatedAt', N'10.0.16');

COMMIT;
GO
