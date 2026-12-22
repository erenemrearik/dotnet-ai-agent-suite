-- expect: ESG003
-- given: CREATE TABLE [OrderLines] ([Id] int NOT NULL PRIMARY KEY, [Quantity] int NOT NULL);
-- why: int to bigint rewrites every row under a schema-modification lock (20,017 log records for 20,000 rows).

BEGIN TRANSACTION;
ALTER TABLE [OrderLines] ALTER COLUMN [Quantity] bigint NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_QuantityBigint', N'10.0.16');

COMMIT;
GO
