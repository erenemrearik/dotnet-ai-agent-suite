-- expect: none
-- known-false-positive: ESG005
-- given: CREATE TABLE [Orders] ([Id] int NOT NULL PRIMARY KEY, [CustomerId] int NOT NULL INDEX [IX_Orders_CustomerId]);
-- why: IX_Orders_CustomerId already exists in the database (created by an earlier migration), so the foreign key is supported.

ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]);
