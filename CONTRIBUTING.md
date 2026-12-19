# Contributing

Thanks for taking a look. The most useful thing you can send is a migration script that the
analyzer gets wrong: an unsafe statement it misses, or a safe one it flags.

## Set up

```bash
git clone https://github.com/erenemrearik/dotnet-ai-agent-suite.git
cd dotnet-ai-agent-suite
git config core.hooksPath .githooks
```

You need the .NET 10 SDK or newer. The projects target `net10.0`, so with a newer SDK you
also need the .NET 10 runtime.

## Check your change

```bash
dotnet build
dotnet test
```

- The build treats warnings as errors and runs the .NET analyzers, so a clean build is part of
  the check.
- Tests use xUnit v3 on Microsoft Testing Platform. Migration script fixtures live in
  `tests/SqlAnalysis.Core.Tests/TestData/`.
- Tests that need SQL Server use the server in the `SQLANALYSIS_TEST_SQLSERVER` connection
  string, or LocalDB on Windows, and are skipped when neither is there. A server set in the
  variable must be reachable, or those tests fail. CI runs them against a SQL Server 2025
  container. To do the same locally:

  ```bash
  docker run -d --name sqlanalysis-test -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='<password>' \
    -p 1433:1433 mcr.microsoft.com/mssql/server:2025-latest
  export SQLANALYSIS_TEST_SQLSERVER='Server=localhost,1433;User ID=sa;Password=<password>;TrustServerCertificate=true'
  dotnet test
  ```

  Memory-optimized table tests need a full SQL Server; LocalDB skips them.

## Reporting a wrong result

Open an issue with the bug template. Please include:

- the smallest T-SQL script that shows the problem
- the findings you got (rule id, line, message) and what you expected
- where the script came from (EF Core version, hand-written, another tool)

Remove table names, data and connection strings you don't want to make public first.

## Code rules

- The tools are read-only. Nothing may change a database, its schema or its data.
- Every rule has tests for the statements it flags and for the safe variants it must not flag.
  A fixed false positive or false negative gets a regression test.
- A finding says what is unsafe and gives a safer alternative.
- Package versions live in `Directory.Packages.props` (central package management).

## Commits and pull requests

- [Conventional Commits](https://www.conventionalcommits.org): `feat:`, `fix:`, `docs:`,
  `test:` and so on, imperative mood, subject at most 72 characters, a short body saying why.
- One logical change per commit.
- The hooks in `.githooks/` check the format, reject AI attribution trailers, and refuse paths
  you list in your own `.git/info/exclude`. Two optional local settings add checks:
  `git config --add hooks.denyPushRef '<glob>'` refuses matching refs on push, and
  `git config hooks.requireEmailSuffix '<suffix>'` refuses other commit emails. A change to the
  hooks needs a case in `tests/githooks/run.sh`; run it with `sh tests/githooks/run.sh`.

Small pull requests get reviewed faster. For a larger change, open an issue first so we can
agree on the approach.
