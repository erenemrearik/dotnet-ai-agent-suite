# Security policy

## Supported versions

EF SQL Guard is available as a [NuGet preview](https://www.nuget.org/packages/EfSqlGuard.Mcp).
Fixes go to `main`. Check the [changelog](CHANGELOG.md) for published versions.

## Access and data handling

- Leave `EF_SQL_GUARD_CONNECTION` unset to audit migration SQL without database access.
  When it is set, the audit reads catalog views (column types, indexes, edition) for the
  tables the script alters. It sends their names as parameters and never sends the script.
- Plan analysis and schema inspection need a SQL Server connection. Use a dedicated
  non-production account with `db_datareader` and `SHOWPLAN`. Read-only application
  intent alone does not enforce permissions.
- `analyze_ef_log` reads the local file whose path it is given and refuses network and
  device paths. It returns SQL without literals or parameter values, query tags and
  endpoint names, and no other log content.
  The path is checked before it is opened, so do not name a file in a folder where
  someone you do not trust can swap folders for links.
- Treat input SQL, plans and metadata as sensitive. Tool responses go to the MCP
  client. Keep connection strings out of source control and redact reports.
- The separate demo creates, populates and drops a temporary database using LocalDB
  or `EF_SQL_GUARD_DEMO_SERVER`. Run it only on a disposable development instance.
  The MCP server itself needs no database creation privileges.

## Reporting a vulnerability

Please don't open a public issue. Use GitHub's private reporting instead:
[Report a vulnerability](https://github.com/erenemrearik/dotnet-ai-agent-suite/security/advisories/new).

Include the commit or version, the input that triggers it, and what an attacker gains.
I aim to reply within a week. The advisory is published once the fix is on `main`.

## What counts

The server processes SQL supplied by agents. Please report any of the following.

- A way to make a tool change a database, its schema or its data.
- Input that runs on a server when the tool should only parse it or ask for its plan.
- Connection strings, credentials or database data leaking into tool output or logs.
- Input that makes the analyzer hang or use unbounded memory.

Out of scope: a script the analyzer rates wrongly (a missed or false finding is a bug, so
please open an issue), and issues in SQL Server, EF Core or ScriptDom themselves.
