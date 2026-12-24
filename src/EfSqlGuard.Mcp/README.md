# EfSqlGuard.Mcp

<!-- mcp-name: io.github.erenemrearik/ef-sql-guard -->

[![Indexed on TensorBlock MCP Index](https://mcp-index.tensorblock.co/v1/servers/github-erenemrearik-dotnet-ai-agent-suite-0095fbf9/badge.svg)](https://www.tensorblock.co/mcp/servers/github-erenemrearik-dotnet-ai-agent-suite-0095fbf9)

A local (stdio) MCP server that lets AI agents check EF Core work against SQL Server without
applying migrations or executing submitted queries. All tools are read-only.

| Tool | What it does | Needs a database |
| --- | --- | --- |
| `audit_ef_migration` | Flags statements in a migration script that are unsafe on a live database: `NOT NULL` columns without a default, dropped columns and tables, renames, type changes and added columns that rewrite every row, offline index builds, foreign keys without an index, unbatched data changes inside a transaction | Optional: with one, it also uses the current schema and edition |
| `analyze_ef_query` | Summarises the estimated plan of a query from EF Core's `ToQueryString()`: scans that filter row by row, key lookups, implicit conversions, joins without a predicate, missing indexes | Yes |
| `inspect_schema_safe` | Row counts, indexes and foreign keys (with whether each has a supporting index) for up to 5 tables, from catalog views only | Yes |
| `analyze_ef_log` | Finds N+1 queries, identical queries and row-by-row writes in a log file with EF Core's executed commands, per request, without returning parameter values | No |

## Use it

Use the .NET 10 SDK or a newer SDK with the .NET 10 runtime. Start with a local migration audit.

```json
{
  "mcpServers": {
    "ef-sql-guard": {
      "command": "dotnet",
      "args": ["dnx", "EfSqlGuard.Mcp@0.1.0-preview.5", "--yes"]
    }
  }
}
```

Ask your agent to call `audit_ef_migration` on `ALTER TABLE Customers DROP COLUMN Email;`.
Expect a critical `ESG002` finding on line 1.

For the schema and plan tools, and for audits with fewer false alarms, set `EF_SQL_GUARD_CONNECTION` in the server environment.
Keep credentials out of source control. Use a login that has only `db_datareader` and
`SHOWPLAN`, on a non-production database. Query plans are estimated with `SET SHOWPLAN_XML ON`,
so queries are compiled but never run.

To check migrations in a build, run `audit <script.sql>`, which exits with 1 when a finding is
`High` or worse, or use the GitHub Action in the repository.

Source, rules, accuracy figures and a sample project:
https://github.com/erenemrearik/dotnet-ai-agent-suite
