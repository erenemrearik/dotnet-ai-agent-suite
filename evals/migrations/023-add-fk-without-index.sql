-- expect: ESG005
-- why: Without an index on WarehouseId, every delete from Warehouses scans Orders.

ALTER TABLE [Orders] ADD [WarehouseId] int NULL;
ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses_WarehouseId] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);
