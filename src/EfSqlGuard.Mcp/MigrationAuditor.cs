using Microsoft.Data.SqlClient;
using ModelContextProtocol;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.Schema;
using SqlAnalysis.Core.ScriptDom;

namespace EfSqlGuard.Mcp;

/// <summary>Audits a script, with the schema of the configured database when there is one.</summary>
public sealed class MigrationAuditor(
    IMigrationSafetyAnalyzer analyzer,
    IMigrationDatabaseReader databaseReader,
    EfSqlGuardOptions options)
{
    public async Task<MigrationAuditResult> AuditAsync(
        string migrationSql,
        int? maxFindings = null,
        CancellationToken cancellationToken = default)
    {
        var (database, note) = await ReadDatabaseAsync(migrationSql, cancellationToken).ConfigureAwait(false);
        var auditOptions = MigrationAuditOptions.Default with { Database = database };
        return analyzer.Audit(migrationSql, maxFindings is { } max ? auditOptions with { MaxFindings = max } : auditOptions)
            with { DatabaseNote = note };
    }

    // The database only refines the audit, so any failure to read it falls back to the script alone.
    private async Task<(MigrationDatabase? Database, string? Note)> ReadDatabaseAsync(
        string migrationSql,
        CancellationToken cancellationToken)
    {
        const string fallback = "Audited the script without the database.";
        if (options.ConnectionString is null
            || MigrationSafetyAnalyzer.FindAlteredTables(migrationSql) is not { Count: > 0 } tables)
        {
            return (null, null);
        }

        try
        {
            var database = await databaseReader.ReadAsync(tables, cancellationToken).ConfigureAwait(false);
            if (database.TooManyTables)
            {
                return (database, "Used only the edition of the configured database: too many tables have the altered names to read their schema. "
                    + "Valid only if the target has the same edition.");
            }

            var altered = tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var found = altered.Count(name => database.Tables.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)));
            return (database, $"Used the edition and current schema of the configured database ({found} of {altered.Count} altered table names exist there, in any schema). "
                + "Valid only if the target has the same edition and schema and this migration is not applied yet.");
        }
        catch (SqlException e)
        {
            cancellationToken.ThrowIfCancellationRequested(); // SqlClient can report a cancelled call as an error.
            return (null, $"{fallback} {SqlServerErrors.Describe(e, options.ConnectionString, "SQL Server could not read the schema")}");
        }
        catch (McpException e)
        {
            return (null, $"{fallback} {e.Message}"); // The connection string is not valid.
        }
        catch (ArgumentException)
        {
            // SqlConnection refuses some option combinations that the parser accepts.
            return (null, $"{fallback} {Configured<MigrationDatabaseReader>.InvalidMessage}");
        }
        catch (InvalidOperationException e)
        {
            return (null, $"{fallback} {SqlServerErrors.Redact(e.Message, options.ConnectionString)}");
        }
    }
}
