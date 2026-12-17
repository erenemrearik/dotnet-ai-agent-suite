-- expect: none
-- why: The table is created in the same script, so it is empty when the column is added.

BEGIN TRANSACTION;
CREATE TABLE [Tags] (
    [Id] int NOT NULL IDENTITY,
    CONSTRAINT [PK_Tags] PRIMARY KEY ([Id])
);

ALTER TABLE [Tags] ADD [Name] nvarchar(50) NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddTags', N'10.0.16');

COMMIT;
GO
