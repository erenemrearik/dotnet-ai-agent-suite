-- expect: none
-- why: The table was created in the same transaction and holds only the rows just inserted.

BEGIN TRANSACTION;
CREATE TABLE [Settings] ([Key] nvarchar(50) NOT NULL PRIMARY KEY, [Value] nvarchar(200) NULL);
INSERT INTO [Settings] ([Key], [Value]) VALUES (N'Theme', N'Light');
UPDATE [Settings] SET [Value] = N'Dark';

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261201000000_AddSettings', N'10.0.16');

COMMIT;
GO
