-- expect: ESG005
-- given: CREATE TABLE [Orders] ([Id] int NOT NULL PRIMARY KEY, [CustomerId] int NOT NULL INDEX [IX_Orders_CustomerId]);
-- why: Without an index on WarehouseId, every delete from Warehouses scans Orders.

ALTER TABLE [Orders] ADD [WarehouseId] int NULL;
ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses_WarehouseId] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);
