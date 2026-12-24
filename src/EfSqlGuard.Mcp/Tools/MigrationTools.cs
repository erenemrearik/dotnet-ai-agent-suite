using System.ComponentModel;
using ModelContextProtocol.Server;
using SqlAnalysis.Core.Models;

namespace EfSqlGuard.Mcp.Tools;

[McpServerToolType]
public sealed class MigrationTools(MigrationAuditor auditor, EfSqlGuardOptions options)
{
    [McpServerTool(
        Name = "audit_ef_migration",
        Title = "Audit EF Core migration",
        ReadOnly = true,
        Idempotent = true,
        OpenWorld = false)]
    [Description("Audit migration T-SQL for drops, renames, type changes, rewrites, offline indexes, "
        + "unindexed FKs, unbatched updates. Never runs it; reads the schema of a configured "
        + "database (databaseNote). JSON: isSafeForZeroDowntime, findings (ruleId, severity, "
        + "lineNumber, message, safeAlternative), truncated. For SELECTs use analyze_ef_query.")]
    public async Task<MigrationAuditResult> AuditEfMigrationAsync(
        [Description("dotnet ef migrations script output (default max 2,000,000 characters).")] string migrationSql,
        CancellationToken cancellationToken)
    {
        ToolInput.Require(migrationSql, nameof(migrationSql), options.MaxSqlCharacters);
        return await auditor.AuditAsync(migrationSql, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
