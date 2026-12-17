-- expect: ESG004
-- why: A filtered index is still built offline without ONLINE = ON.

BEGIN TRANSACTION;
CREATE INDEX [IX_Orders_Status] ON [Orders] ([Status]) WHERE [Status] <> N'Cancelled';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_IndexStatus', N'10.0.16');

COMMIT;
GO
