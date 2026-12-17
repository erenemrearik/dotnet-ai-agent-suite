-- expect: none
-- known-false-positive: ESG005
-- why: IX_Orders_CustomerId already exists in the database (created by an earlier migration), so the foreign key is supported.

ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]);
