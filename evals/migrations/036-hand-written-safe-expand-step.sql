-- expect: none
-- why: The expand step of an expand/contract change: a nullable column and an online index.

ALTER TABLE [Orders] ADD [ShippedAt] datetime2 NULL;
CREATE INDEX [IX_Orders_ShippedAt] ON [Orders] ([ShippedAt]) WITH (ONLINE = ON);
