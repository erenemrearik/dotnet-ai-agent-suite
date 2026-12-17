-- expect: ESG005
-- why: An index on (CreatedAt, WarehouseId) cannot seek on WarehouseId alone.

ALTER TABLE [Orders] ADD [WarehouseId] int NULL;
CREATE INDEX [IX_Orders_CreatedAt_WarehouseId] ON [Orders] ([CreatedAt], [WarehouseId]) WITH (ONLINE = ON);
ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses_WarehouseId] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);
