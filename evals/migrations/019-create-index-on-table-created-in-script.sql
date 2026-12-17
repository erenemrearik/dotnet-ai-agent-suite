-- expect: none
-- why: The table is created in the same script, so the build is instant.

BEGIN TRANSACTION;
CREATE TABLE [Tags] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(50) NOT NULL,
    CONSTRAINT [PK_Tags] PRIMARY KEY ([Id])
);

CREATE UNIQUE INDEX [IX_Tags_Name] ON [Tags] ([Name]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddTags', N'10.0.16');

COMMIT;
GO
