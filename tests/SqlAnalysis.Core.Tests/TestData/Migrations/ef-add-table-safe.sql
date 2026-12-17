IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
CREATE TABLE [Shipments] (
    [Id] int NOT NULL IDENTITY,
    [OrderId] int NOT NULL,
    [Carrier] nvarchar(100) NOT NULL,
    [ShippedAt] datetime2 NULL,
    CONSTRAINT [PK_Shipments] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Shipments_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]) ON DELETE CASCADE
);

CREATE INDEX [IX_Shipments_OrderId] ON [Shipments] ([OrderId]);

ALTER TABLE [Orders] ADD [Notes] nvarchar(max) NULL;

ALTER TABLE [Orders] ADD [Priority] int NOT NULL DEFAULT 0;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261210093000_AddShipments', N'10.0.1');

COMMIT;
GO
