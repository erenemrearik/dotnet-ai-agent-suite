<p align="center">
  <img src="docs/logo.svg" width="96" height="96" alt="dotnet-ai-agent-suite logo: code brackets around a connector">
</p>

# EF SQL Guard MCP

**Catch risky EF Core migrations before deployment.** Paste a SQL Server migration into
your coding agent and get the affected line, severity and a safer rollout plan.
The migration audit runs locally and needs no database; connect one and it also checks the
current schema, for fewer false alarms.

[![NuGet](https://img.shields.io/nuget/vpre/EfSqlGuard.Mcp)](https://www.nuget.org/packages/EfSqlGuard.Mcp)
[![EF SQL Guard on Glama](https://glama.ai/mcp/servers/erenemrearik/dotnet-ai-agent-suite/badges/score.svg)](https://glama.ai/mcp/servers/erenemrearik/dotnet-ai-agent-suite)
[![Indexed on TensorBlock MCP Index](https://mcp-index.tensorblock.co/v1/servers/github-erenemrearik-dotnet-ai-agent-suite-0095fbf9/badge.svg)](https://www.tensorblock.co/mcp/servers/github-erenemrearik-dotnet-ai-agent-suite-0095fbf9)
[![MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

![EF SQL Guard flags a risky migration and summarises two estimated query plans](docs/demo.gif)

## Quick start

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or a newer SDK
with the .NET 10 runtime. Choose one client. The first launch downloads the preview package
from NuGet. Leave `EF_SQL_GUARD_CONNECTION` unset for this example.

### Claude Code

```bash
claude mcp add ef-sql-guard -- dotnet dnx EfSqlGuard.Mcp@0.1.0-preview.6 --yes
```

### Cursor

Add this to `~/.cursor/mcp.json`. Merge the `ef-sql-guard` entry if `mcpServers` already exists.

```json
{
  "mcpServers": {
    "ef-sql-guard": {
      "command": "dotnet",
      "args": ["dnx", "EfSqlGuard.Mcp@0.1.0-preview.6", "--yes"]
    }
  }
}
```

### Claude Desktop

Open **Settings → Developer → Edit Config**. Merge the entry into `claude_desktop_config.json`,
then quit and reopen Claude.

```json
{
  "mcpServers": {
    "ef-sql-guard": {
      "command": "dotnet",
      "args": ["dnx", "EfSqlGuard.Mcp@0.1.0-preview.6", "--yes"]
    }
  }
}
```

### Codex

```bash
codex mcp add ef-sql-guard -- dotnet dnx EfSqlGuard.Mcp@0.1.0-preview.6 --yes
```

### Goose CLI

With a provider configured in Goose, run this one-off review in PowerShell or Bash.
It uses the NuGet version tested with Goose CLI 1.64.0 on Windows.

```bash
goose run --no-profile --with-extension "dotnet dnx EfSqlGuard.Mcp@0.1.0-preview.6 --yes" -t "Use audit_ef_migration to review this SQL without executing it. Explain the risk and suggest a safer rollout. ALTER TABLE Customers DROP COLUMN Email;"
```

Expect **ESG002 · Critical · line 1**. The tool analyzes the SQL as text.
You can try this without SQL Server. The `--no-profile` flag skips your usual extensions for this run.

### Try it without SQL Server

Start a new session and paste this prompt.

```text
Use audit_ef_migration to review the SQL below. Do not execute it.
Explain the risk and suggest a safer rollout.

ALTER TABLE Customers DROP COLUMN Email;
```

Expect **ESG002 · Critical · line 1**. Deployed code may still depend on `Email`.
Remove those reads and writes first, back up the data and drop the column in a later release.

See [accuracy and limitations](#accuracy) for results on 51 hand-labelled cases.
The [preview API](CHANGELOG.md) may change.

## MCP server

`src/EfSqlGuard.Mcp` exposes these analyses to AI agents as a local STDIO MCP server. All tools
are read-only.

| Tool | Input | Needs a database |
| --- | --- | --- |
| `audit_ef_migration` | `migrationSql`: a migration script, e.g. from `dotnet ef migrations script` | Optional |
| `analyze_ef_query` | `sql`: a query from EF Core's `ToQueryString()` | Yes |
| `inspect_schema_safe` | `tableNames`: up to 5 names such as `dbo.Orders` | Yes |
| `analyze_ef_log` | `logPath` or `logText`: an application log with EF Core's executed commands | No |

With `EF_SQL_GUARD_CONNECTION` set, `audit_ef_migration` reads the column types, indexes and
edition behind the tables a script alters, from catalog views only. It then leaves out changes that
only touch metadata, sees indexes that already exist, and reports defaults that the edition writes
to every row. Point it at a database with the same schema and edition as production, before the
migration is applied. `databaseNote` in the result says what was used. If the database cannot be
read, the audit falls back to the script alone.

`inspect_schema_safe` reads only catalog views. It reports each table's approximate row count, its
indexes and its foreign keys, and it shows whether each foreign key has a supporting index. Table
names are sent as query parameters. Names that point to another database or server are refused.

### Find N+1 queries in a log

An N+1 loop is invisible in any single query plan: each query is fine, there are just too many.
`analyze_ef_log` reads the log instead and reports statements that run five times or more in one
request: N+1 queries, identical queries, row-by-row writes and stored procedure calls. Each finding
has the run count, the total time, the endpoint, the SQL and the query that ran just before, which
is often the one being looped over.

```text
Use analyze_ef_log on C:\logs\shop.log and show me where the N+1 queries come from.
```

EF Core logs commands at `Information` level by default. To let the tool count per request, log
request starts too:

```json
"Logging": {
  "LogLevel": {
    "Microsoft.EntityFrameworkCore.Database.Command": "Information",
    "Microsoft.AspNetCore.Hosting.Diagnostics": "Information",
    "Microsoft.AspNetCore.Routing.EndpointMiddleware": "Information"
  }
}
```

For requests that overlap, turn on `IncludeScopes` so each entry carries its `RequestId`. The tool
reads the console formatters (simple, single-line, JSON), `LogTo` output and Serilog text or
compact JSON. Parameter values and SQL literals are left out of the result, and any word that is
not certainly SQL or a name shows as `?`, which hides unquoted columns in hand-written SQL. Query
tags are kept when they are plain words without digits, or a call site.

### Check migrations in CI

The GitHub Action audits the migrations a pull request adds, marks findings on their migration
classes and fails the job when one is `High` or worse. It never runs the script and needs no
database.

```yaml
name: Migration safety
on: pull_request

permissions:
  contents: read

jobs:
  audit:
    runs-on: ubuntu-latest
    env:
      PROJECT: src/Shop # The project that holds the Migrations folder.
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 2 # The first parent of the merge commit is the base branch.
      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: 10.0.x
      - run: dotnet tool install --global dotnet-ef

      - name: Script the new migrations
        run: |
          last=$(git -c core.quotePath=false ls-tree -r --name-only HEAD^1 -- "$PROJECT/Migrations" \
            | sed -nE '/\.Designer\.cs$/d; s#.*/([0-9]{14}_.+)\.cs$#\1#p' | sort | tail -n 1)
          dotnet ef migrations script "${last:-0}" --project "$PROJECT" --output "$RUNNER_TEMP/migration.sql"

      - uses: erenemrearik/dotnet-ai-agent-suite@v0.1.0-preview.6
        with:
          script: ${{ runner.temp }}/migration.sql
          migrations: ${{ env.PROJECT }}/Migrations
          # fail-on: critical, high (default), medium, low or never
```

A migration dated before the last one on the base branch is not in that script, so rebase and
recreate it first. To accept a finding you have reviewed, make `fail-on` depend on a label:
`fail-on: ${{ contains(github.event.pull_request.labels.*.name, 'migration-reviewed') && 'never' || 'high' }}`,
and re-run the job from a new push, because a re-run keeps the old labels.

Other build systems can run the same check. It exits with 0 when it passes, 1 for findings at or
above `--fail-on` or a script that does not parse, and 2 when it could not run:

```bash
dnx EfSqlGuard.Mcp --prerelease --yes -- audit migration.sql --fail-on high
```

### Results

Results are JSON text, and severities are names such as `"High"`. The tools declare no output
schema, which keeps the tool list small. A rejected input returns a tool error that explains why.

The server is published as [EfSqlGuard.Mcp on NuGet](https://www.nuget.org/packages/EfSqlGuard.Mcp)
and listed in the [MCP Registry](https://registry.modelcontextprotocol.io/v0/servers?search=io.github.erenemrearik/ef-sql-guard)
as `io.github.erenemrearik/ef-sql-guard`.

### Security and permissions

The local server parses migration SQL in memory. It never applies migrations.
`analyze_ef_log` opens only the local file it is given, never a network path.
For query plans, schema inspection or schema-aware audits, supply `EF_SQL_GUARD_CONNECTION` to the server
through your client's environment settings. Keep credentials out of prompts and
version-controlled files. Restart the server after changing the environment.

Use a dedicated non-production login with `db_datareader` and `SHOWPLAN` and no write
permissions. SQL Server compiles the submitted query to estimate its plan.
Schema inspection reads catalog views. Tool results can reveal schema names and SQL details
to your MCP client and its model provider. See [SECURITY.md](SECURITY.md).

### Run from source

To run the server from a clone instead, build it with `dotnet build src/EfSqlGuard.Mcp -c Release`
and use `"command": "dotnet"` with the path to
`src/EfSqlGuard.Mcp/bin/Release/net10.0/EfSqlGuard.Mcp.dll` as the only argument. Start the DLL
itself, not `dotnet run`: build output on stdout would corrupt the protocol.

## Accuracy

51 hand-labelled cases in [`evals/`](evals) score the tools against what a careful reviewer would
say about the same SQL, on SQL Server 2025. CI runs them on every push.

| Tool | Cases | Exactly right | Misses | False alarms |
| --- | ---: | ---: | ---: | ---: |
| Migration audit, script only | 39 | 35 | 0 | 4 (`ESG003` ×3, `ESG005` ×1) |
| Plan summary | 12 | 11 | 1 (missing index SQL Server did not suggest) | 0 |

The false alarms come from what a script does not show. Without a database, `ESG003` flags every
`ALTER COLUMN` with a type, including widening `nvarchar` and dropping `NOT NULL`, which only
change metadata, and `ESG005` cannot see indexes that already exist. The audit also cannot tell
that a `NOT NULL` column with a default rewrites every row on Standard and Express editions.

Seven of the migration cases, those four included, are audited again with their database connected:
all seven match their labels, with no false alarm. See [evals/README.md](evals/README.md) for the
cases and how to add one.

## Migration rules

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
| `ESG003` | `ALTER COLUMN` with a data type (with a database, changes that only touch metadata are left out) | High for `char`/`varchar`/`text` targets, otherwise Medium |
| `ESG004` | Index created without `ONLINE = ON` | Medium |
| `ESG005` | Foreign key without a supporting index in the same script or, with a database, among the existing indexes | Medium |
| `ESG006` | Unbatched `UPDATE`/`DELETE` inside a transaction (tables the script created first are exempt) | Medium |
| `ESG007` | Table or column renamed with `sp_rename`, or moved with `ALTER SCHEMA ... TRANSFER` (indexes and tables the script created first are exempt) | High |
| `ESG008` | Added column written to every existing row: `rowversion`, `IDENTITY`, persisted computed, a default on a `max`, `xml` or CLR type, from `NEWID()` or `WITH VALUES` on a nullable column; with a Standard, Web or Express database, any `NOT NULL` default | Medium |

`ESG000` is reported when the script cannot be parsed or dynamic SQL cannot be analysed.

The analyzer follows execution paths. It skips procedure, function and trigger bodies. It also
tracks tables created earlier in the same script, transaction depth and `IF`/`ELSE` branches, and
it analyses constant dynamic SQL (`EXEC`, `sp_executesql`) up to three levels deep. Dynamic SQL
built from variables is reported as `ESG000`, with one exception: the
`EXEC(N'ALTER TABLE [T] DROP CONSTRAINT ' + @var + ';')` that EF Core emits before dropping or
altering a column. It is recognised only in EF Core's exact form, with `@var` declared in the same
batch as `nvarchar(max)` and set only from `QUOTENAME`.

By default the analyzer only sees the script. To let it use the current schema, read it first with
`MigrationDatabaseReader` and pass it in `MigrationAuditOptions.Database`. It is used only for
statements that no earlier statement could have affected: after an `EXEC`, a `USE` or an earlier
change to the same column, the script is judged alone again. Row counts and data are never read.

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

## Reproduce the demo

The demo calls the MCP server over stdio the way an agent does, on the [BrokenShop sample](#sample).
Run it with `dotnet build src/EfSqlGuard.Mcp -c Release` and then `dotnet run demo/Demo.cs`, which
creates, seeds and drops a temporary `EfSqlGuardDemo_<id>` database on LocalDB, or on the server named by the
`EF_SQL_GUARD_DEMO_SERVER` connection string. [`demo/RenderGif.cs`](demo/RenderGif.cs) turns its
output into the GIF above.

## Sample

[`samples/BrokenShop.Api`](samples/BrokenShop.Api/README.md) is a small EF Core shop API with
deliberate mistakes: a release migration that trips five of the eight rules, queries that scan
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
