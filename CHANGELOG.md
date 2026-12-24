# Changelog

All notable changes to this project are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). Until 1.0, minor versions may break
the API.

## [Unreleased]

## [0.1.0-preview.6] - 2026-12-24

### Added

- GitHub Action that audits the migrations of a pull request, annotates the migration classes,
  writes a job summary and fails the job at a severity you choose.
- `ef-sql-guard-mcp audit <script.sql>`: the same audit as a command with an exit code, for other
  build systems.

## [0.1.0-preview.5] - 2026-12-24

### Added

- `analyze_ef_log`: finds N+1 and identical queries, row-by-row writes and procedure calls in an
  EF Core command log, per request. It reads a local file or pasted text from the console
  formatters, `LogTo` or Serilog, needs no database and leaves parameter values out of the result.

### Fixed

- `ESG001` and `ESG008` treat an added column without `NULL` or `NOT NULL` as `NOT NULL` when the
  script changes that default, for example with `SET ANSI_NULL_DFLT_OFF ON`. `ESG001` also reports
  an added primary key column without a default.
- With a database in a Turkish or Azeri collation, where `i` and `I` are different letters, the
  audit no longer mistakes one table or column for another.

## [0.1.0-preview.4] - 2026-12-24

### Added

- `audit_ef_migration` uses the database in `EF_SQL_GUARD_CONNECTION`, when one is set, to read
  the current column types, indexes and edition of the tables a script alters. `ESG003` no longer
  reports changes that only touch metadata, such as widening `nvarchar(100)` to `nvarchar(200)`,
  and `ESG005` sees indexes that already exist. The new `databaseNote` field says what was read,
  or why the audit fell back to the script alone.
- `ESG007` (High): a table or column renamed with `sp_rename`, or a table moved to another schema,
  which breaks the application version that is still running.
- `ESG008` (Medium): an added column that is written to every existing row: `rowversion`,
  `IDENTITY`, persisted computed columns, and defaults on `max`, `xml` and CLR types, from
  `NEWID()` or `WITH VALUES` on a nullable column. With a database on Standard, Web or Express
  edition, any `NOT NULL` default.

### Changed

- Scripts with these renames or added columns are no longer reported as safe for zero downtime.

## [0.1.0-preview.3] - 2026-12-21

### Changed

- All three MCP tools explain when to use them and which JSON fields they return.
  The SQL tools describe the default input limit of 2,000,000 characters.
- `inspect_schema_safe` exposes the existing limit of one to five table names in its
  input schema and explains how missing or inaccessible tables appear in `notFound`.
  SQL execution behavior and result formats are unchanged.

## [0.1.0-preview.2] - 2026-12-19

A packaging release: the analyzer and the MCP tools are unchanged.

### Added

- The NuGet package has an icon, `docs/logo.svg` rendered at 512 px.
- The README installs the server from NuGet with `dnx`, and the server is listed in the MCP
  Registry as `io.github.erenemrearik/ef-sql-guard`.

### Fixed

- `server.json` names `https://api.nuget.org/v3/index.json` as the NuGet base URL, the value the
  MCP Registry accepts. The 0.1.0-preview.1 package still carries the old value.

## [0.1.0-preview.1] - 2026-12-18

The first preview of EF SQL Guard, a read-only MCP server that lets AI agents check EF Core
migrations and queries against SQL Server.

### Added

- Migration safety analyzer (`SqlAnalysis.Core`), built on ScriptDom, with six rules:
  - `ESG001`: a `NOT NULL` column added without a default;
  - `ESG002`: a dropped column or table;
  - `ESG003`: `ALTER COLUMN` with a data type;
  - `ESG004`: an index built without `ONLINE = ON`;
  - `ESG005`: a foreign key without a supporting index;
  - `ESG006`: an unbatched `UPDATE` or `DELETE` inside a transaction.

  The analyzer follows execution paths, transaction depth and `IF`/`ELSE` branches, and analyses
  constant dynamic SQL. It recognises the dynamic default-constraint drop that EF Core emits.
- Execution plan summaries. The estimated plan comes from `SET SHOWPLAN_XML ON`, so the query is
  compiled but never run. The summary lists:
  - scans that filter rows;
  - key and RID lookups;
  - implicit conversions;
  - joins without a predicate;
  - columns without statistics;
  - missing-index suggestions.
- Catalog reader for approximate row counts, indexes and foreign keys, including whether each
  foreign key has a supporting index.
- `EfSqlGuard.Mcp`, a local STDIO MCP server with three read-only tools:
  - `audit_ef_migration`, which needs no database;
  - `analyze_ef_query`;
  - `inspect_schema_safe`.
- Packaging as a .NET tool with `.mcp/server.json` for NuGet and the official MCP Registry.
- `BrokenShop.Api`, a sample EF Core app with deliberate mistakes: a risky release migration,
  scans, a key lookup, a missing index and an N+1 loop.
- 48 hand-labelled eval cases, run by CI against SQL Server 2025 on every push:
  - migration audit: 32 of 36 exactly right, no misses, 4 known false alarms;
  - plan summary: 11 of 12 exactly right, 1 miss.
- A terminal demo (`demo/Demo.cs`) that calls the MCP server on the sample like an agent would.
  On the sample's two queries, the agent reads about 820 characters of plan summary instead of
  about 14,000 characters of plan XML.

### Known limitations

- `ESG003` also flags metadata-only changes, such as widening `nvarchar` or dropping `NOT NULL`.
- `ESG005` cannot see indexes that already exist in the database.
- On Standard and Express editions, adding a `NOT NULL` column with a default rewrites every row.
  The audit does not report this yet.
- A query plan shows one query at a time, so N+1 loops have to be found in the C# code.

[Unreleased]: https://github.com/erenemrearik/dotnet-ai-agent-suite/compare/v0.1.0-preview.6...HEAD
[0.1.0-preview.6]: https://github.com/erenemrearik/dotnet-ai-agent-suite/compare/v0.1.0-preview.5...v0.1.0-preview.6
[0.1.0-preview.5]: https://github.com/erenemrearik/dotnet-ai-agent-suite/compare/v0.1.0-preview.4...v0.1.0-preview.5
[0.1.0-preview.4]: https://github.com/erenemrearik/dotnet-ai-agent-suite/compare/v0.1.0-preview.3...v0.1.0-preview.4
[0.1.0-preview.3]: https://github.com/erenemrearik/dotnet-ai-agent-suite/compare/v0.1.0-preview.2...v0.1.0-preview.3
[0.1.0-preview.2]: https://github.com/erenemrearik/dotnet-ai-agent-suite/compare/v0.1.0-preview.1...v0.1.0-preview.2
[0.1.0-preview.1]: https://github.com/erenemrearik/dotnet-ai-agent-suite/releases/tag/v0.1.0-preview.1
