-- expect: ESG004
-- why: EF Core creates an index for the new foreign key, so lookups are supported; the index itself is built offline.

BEGIN TRANSACTION;
ALTER TABLE [Orders] ADD [WarehouseId] int NULL;

CREATE INDEX [IX_Orders_WarehouseId] ON [Orders] ([WarehouseId]);

ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses_WarehouseId] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddWarehouse', N'10.0.16');

COMMIT;
GO
