<p align="center">
  <img src="docs/logo.svg" width="96" height="96" alt="dotnet-ai-agent-suite logo: code brackets around a connector">
</p>

# dotnet-ai-agent-suite

Read-only .NET tools that let AI agents analyse SQL Server safely. The goal is to expose them as
Model Context Protocol (MCP) servers.

## Status

Early stage, work in progress. APIs may change.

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
| `ESG006` | Unbatched `UPDATE`/`DELETE` inside a transaction | Medium |

`ESG000` is reported when the script cannot be parsed or dynamic SQL cannot be analysed.

The analyzer follows execution paths. It skips procedure, function and trigger bodies. It also
tracks tables created earlier in the same script, transaction depth and `IF`/`ELSE` branches, and
it analyses constant dynamic SQL (`EXEC`, `sp_executesql`) up to three levels deep.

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

## Planned

An MCP server that exposes the migration audit and the plan summary to AI agents.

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
