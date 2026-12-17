-- expect: ESG005
-- why: A filtered index cannot serve lookups for rows outside its filter.

ALTER TABLE [Orders] ADD [WarehouseId] int NULL;
CREATE INDEX [IX_Orders_WarehouseId] ON [Orders] ([WarehouseId]) WHERE [WarehouseId] IS NOT NULL WITH (ONLINE = ON);
ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses_WarehouseId] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);
