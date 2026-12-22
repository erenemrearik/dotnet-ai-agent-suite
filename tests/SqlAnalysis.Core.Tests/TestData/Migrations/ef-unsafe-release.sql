BEGIN TRANSACTION;
ALTER TABLE [Orders] ADD [TrackingCode] nvarchar(64) NOT NULL;

ALTER TABLE [Customers] DROP COLUMN [LegacyCode];

ALTER TABLE [Customers] ALTER COLUMN [FullName] varchar(200) NOT NULL;

CREATE INDEX [IX_Orders_CreatedAt] ON [Orders] ([CreatedAt]);

ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses_WarehouseId]
    FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);

EXEC sp_rename N'[Customers].[Phone]', N'PhoneNumber', 'COLUMN';

ALTER TABLE [Orders] ADD [RowVersion] rowversion NOT NULL;

UPDATE [Orders] SET [TrackingCode] = CONCAT(N'TRK-', [Id]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261215120000_UnsafeRelease', N'10.0.1');

COMMIT;
GO
