# EfSqlGuard.Mcp

<!-- mcp-name: io.github.erenemrearik/ef-sql-guard -->

A local (stdio) MCP server that lets AI agents check EF Core work against SQL Server without
running anything. All tools are read-only.

| Tool | What it does | Needs a database |
| --- | --- | --- |
| `audit_ef_migration` | Flags statements in a migration script that are unsafe on a live database: `NOT NULL` columns without a default, dropped columns and tables, type changes that rewrite every row, offline index builds, foreign keys without an index, unbatched data changes inside a transaction | No |
| `analyze_ef_query` | Summarises the estimated plan of a query from EF Core's `ToQueryString()`: scans that filter row by row, key lookups, implicit conversions, joins without a predicate, missing indexes | Yes |
| `inspect_schema_safe` | Row counts, indexes and foreign keys (with whether each has a supporting index) for up to 5 tables, from catalog views only | Yes |

## Use it

Needs the .NET 10 SDK or later, which provides `dnx`. Most MCP clients accept:

```json
{
  "mcpServers": {
    "ef-sql-guard": {
      "command": "dnx",
      "args": ["EfSqlGuard.Mcp@0.1.0-preview.1", "--yes"],
      "env": {
        "EF_SQL_GUARD_CONNECTION": "Server=...;Database=...;User Id=plan_reader;Password=...;TrustServerCertificate=true"
      }
    }
  }
}
```

`EF_SQL_GUARD_CONNECTION` is optional: without it `audit_ef_migration` still works, and the
database tools explain how to configure one. Use a login that has only `db_datareader` and
`SHOWPLAN`, on a non-production database. Query plans are estimated with `SET SHOWPLAN_XML ON`,
so queries are compiled but never run.

Source, rules, accuracy figures and a sample project:
https://github.com/erenemrearik/dotnet-ai-agent-suite
