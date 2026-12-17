-- expect: ESG002
-- why: EF Core's --idempotent script wraps the DROP COLUMN in EXEC(N'...'); it still deletes data.

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201000000_DropLegacyCode'
)
BEGIN
    EXEC(N'ALTER TABLE [Customers] DROP COLUMN [LegacyCode]');
END;
