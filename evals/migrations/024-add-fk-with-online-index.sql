-- expect: none
-- why: The supporting index is built online before the foreign key is added.

ALTER TABLE [Orders] ADD [WarehouseId] int NULL;
CREATE INDEX [IX_Orders_WarehouseId] ON [Orders] ([WarehouseId]) WITH (ONLINE = ON);
ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses_WarehouseId] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);
