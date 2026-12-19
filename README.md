<p align="center">
  <img src="docs/logo.svg" width="96" height="96" alt="dotnet-ai-agent-suite logo: code brackets around a connector">
</p>

# dotnet-ai-agent-suite

Read-only .NET tools that let AI agents analyse SQL Server safely. The goal is to expose them as
Model Context Protocol (MCP) servers.

![The MCP server auditing the BrokenShop release migration and summarising two query plans](docs/demo.gif)

The demo calls the MCP server over stdio the way an agent does, on the [BrokenShop sample](#sample).
Run it with `dotnet build src/EfSqlGuard.Mcp -c Release` and then `dotnet run demo/Demo.cs`, which
creates its own `EfSqlGuardDemo` database on LocalDB, or on the server named by the
`EF_SQL_GUARD_DEMO_SERVER` connection string. [`demo/RenderGif.cs`](demo/RenderGif.cs) turns its
output into the GIF above.

## Status

Early stage, work in progress. APIs may change. [CHANGELOG.md](CHANGELOG.md) lists the releases.

## Accuracy

48 hand-labelled cases in [`evals/`](evals) score the tools against what a careful reviewer would
say about the same SQL, on SQL Server 2025. CI runs them on every push.

| Tool | Cases | Exactly right | Misses | False alarms |
| --- | ---: | ---: | ---: | ---: |
| Migration audit | 36 | 32 | 0 | 4 (`ESG003` ×3, `ESG005` ×1) |
| Plan summary | 12 | 11 | 1 (missing index SQL Server did not suggest) | 0 |

The false alarms are known: `ESG003` flags every `ALTER COLUMN` with a type, including widening
`nvarchar` and dropping `NOT NULL`, which only change metadata; `ESG005` cannot see indexes that
already exist in the database. The audit also cannot tell that adding a `NOT NULL` column with a
default rewrites every row on Standard and Express editions. See [evals/README.md](evals/README.md)
for the cases and how to add one.

## What works today

`src/SqlAnalysis.Core` contains a T-SQL migration safety analyzer built on
`Microsoft.SqlServer.TransactSql.ScriptDom`. It audits migration scripts, such as scripts generated
by EF Core, and flags statements that are unsafe for zero-downtime deployment on a live database.

```csharp
using SqlAnalysis.Core.ScriptDom;

var result = new MigrationSafetyAnalyzer().Audit(File.ReadAllText("migration.sql"));

foreach (var finding in result.Findings)
    Console.WriteLine($"{finding.RuleId} line {finding.LineNumber} [{finding.Severity}]: {finding.Message}");
```

`Audit` returns `IsSafeForZeroDowntime`, the `Findings` and a `Truncated` flag. Each finding has a
rule id, a severity (`Low`, `Medium`, `High`, `Critical`), a line number, a message and a safer
alternative.

| Rule | Check | Severity |
| --- | --- | --- |
| `ESG001` | `NOT NULL` column added without a default that fills existing rows (`DEFAULT NULL` does not count; `IDENTITY`, computed and `rowversion` columns are exempt) | High |
| `ESG002` | Column or table dropped | Critical |
| `ESG003` | `ALTER COLUMN` with a data type (the previous type is not compared) | High for `char`/`varchar`/`text` targets, otherwise Medium |
| `ESG004` | Index created without `ONLINE = ON` | Medium |
| `ESG005` | Foreign key without a supporting index in the same script | Medium |
| `ESG006` | Unbatched `UPDATE`/`DELETE` inside a transaction (tables the script created first are exempt) | Medium |

`ESG000` is reported when the script cannot be parsed or dynamic SQL cannot be analysed.

The analyzer follows execution paths. It skips procedure, function and trigger bodies. It also
tracks tables created earlier in the same script, transaction depth and `IF`/`ELSE` branches, and
it analyses constant dynamic SQL (`EXEC`, `sp_executesql`) up to three levels deep. Dynamic SQL
built from variables is reported as `ESG000`, with one exception: the
`EXEC(N'ALTER TABLE [T] DROP CONSTRAINT ' + @var + ';')` that EF Core emits before dropping or
altering a column. It is recognised only in EF Core's exact form, with `@var` declared in the same
batch as `nvarchar(max)` and set only from `QUOTENAME`.

The analyzer only sees the script. It does not connect to a database, so it cannot know about
indexes or data that already exist there.

### Execution plan summaries

`ShowPlanXmlFetcher` asks SQL Server for a query's estimated plan with `SET SHOWPLAN_XML ON`, so
the query is compiled but not run. `ShowPlanSummarizer` turns the plan XML into a short list of
findings and missing-index suggestions.

```csharp
using SqlAnalysis.Core.ExecutionPlan;

var plan = await new ShowPlanXmlFetcher(connectionString).FetchAsync(sql);
var summary = new ShowPlanSummarizer().Summarize(plan);
```

The summarizer reports scans that filter rows, key and RID lookups, implicit conversions, joins
without a predicate and columns without statistics. Severity grows with the estimated rows.

The fetcher only accepts one batch of `SELECT` and `DECLARE` statements, which is the form EF
Core's `ToQueryString()` produces. It rejects `EXEC`, including `sp_executesql`, because SQL Server
returns no plan for it under SHOWPLAN. Linked servers and `OPENROWSET` are rejected too. Connect
with a login that has only `db_datareader` and `SHOWPLAN`: `ApplicationIntent=ReadOnly` routes
the connection but does not make it read-only.

## MCP server

`src/EfSqlGuard.Mcp` exposes these analyses to AI agents as a local STDIO MCP server. All tools
are read-only.

| Tool | Input | Needs a database |
| --- | --- | --- |
| `audit_ef_migration` | `migrationSql`: a migration script, e.g. from `dotnet ef migrations script` | No |
| `analyze_ef_query` | `sql`: a query from EF Core's `ToQueryString()` | Yes |
| `inspect_schema_safe` | `tableNames`: up to 5 names such as `dbo.Orders` | Yes |

`inspect_schema_safe` reads only catalog views. It reports each table's approximate row count, its
indexes and its foreign keys, and it shows whether each foreign key has a supporting index. Table
names are sent as query parameters. Names that point to another database or server are refused.

Results are JSON text, and severities are names such as `"High"`. The tools declare no output
schema, which keeps the tool list small. A rejected input returns a tool error that explains why.

The server is published as [EfSqlGuard.Mcp on NuGet](https://www.nuget.org/packages/EfSqlGuard.Mcp)
and listed in the [MCP Registry](https://registry.modelcontextprotocol.io/v0/servers?search=io.github.erenemrearik/ef-sql-guard)
as `io.github.erenemrearik/ef-sql-guard`. `dnx` comes with the .NET 10 SDK and runs it without a
separate install. Most MCP clients accept this configuration:

```json
{
  "mcpServers": {
    "ef-sql-guard": {
      "command": "dnx",
      "args": ["EfSqlGuard.Mcp@0.1.0-preview.2", "--yes"],
      "env": {
        "EF_SQL_GUARD_CONNECTION": "Server=...;Database=...;User Id=plan_reader;Password=..."
      }
    }
  }
}
```

To run the server from a clone instead, build it with `dotnet build src/EfSqlGuard.Mcp -c Release`
and use `"command": "dotnet"` with the path to
`src/EfSqlGuard.Mcp/bin/Release/net10.0/EfSqlGuard.Mcp.dll` as the only argument. Start the DLL
itself, not `dotnet run`: build output on stdout would corrupt the protocol.

`EF_SQL_GUARD_CONNECTION` is optional. Without it, `audit_ef_migration` still works, and the two
database tools return an error that explains how to configure a connection. Use a login that
has only `db_datareader` and `SHOWPLAN` on a non-production database. Connection and login errors
reach the agent without the server, database or login name. The server writes logs to stderr,
because stdout carries the protocol.

## Sample

[`samples/BrokenShop.Api`](samples/BrokenShop.Api/README.md) is a small EF Core shop API with
deliberate mistakes: a release migration that trips five of the six rules, queries that scan
instead of seek, a missing index and an N+1 loop. `dotnet run -- setup` creates its database on
LocalDB or any SQL Server, and `dotnet run -- sql` and `dotnet run -- script` print the SQL to
feed the MCP tools.

## Requirements

- .NET 10 SDK, or a newer SDK plus the .NET 10 runtime. The projects target `net10.0`.
- Tests use xUnit v3 on Microsoft Testing Platform.

## Build and test

```
dotnet build
dotnet test
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). To report a vulnerability, see [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE)
