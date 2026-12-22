# Evals

51 hand-labelled cases that score `audit_ef_migration` and the plan summary behind
`analyze_ef_query` against what a careful reviewer would say about the same SQL. The unit
tests pin individual behaviours; the evals measure how often the tools are right on SQL that
looks like real EF Core output, including the cases they get wrong.

```bash
dotnet run --project evals/EfSqlGuard.Evals
```

The runner prints a Markdown report: precision and recall per label, the known gaps, and any
unexpected difference. It exits with 1 when a case differs from its labels in a way the case does
not declare, or when a declared gap no longer happens (so the labels stay honest after a fix).
CI runs it against SQL Server 2025 and shows the report on the run page.

## Cases

- `migrations/` (39 cases) — scripts in the shape `dotnet ef migrations script` produces,
  including EF Core's default-constraint drop and `--idempotent` wrapping, plus hand-written
  steps. Scored by rule id (`ESG001` … `ESG008`, `ESG000` for SQL that cannot be checked).
  Cases with a `given` header are audited a second time with that schema in a throw-away
  database, as `audit_ef_migration` does when a connection is configured. There the known gaps
  do not count: the audit must match the labels exactly.
- `queries/` (12 cases) — queries in the shape `ToQueryString()` produces, run against the
  [BrokenShop sample](../samples/BrokenShop.Api) database (50,000 orders). The runner creates a
  throw-away database, seeds it, and drops it afterwards. Scored by plan finding of Medium
  severity or worse (`IndexScan:Orders`, `KeyLookup:Orders`, `NoJoinPredicate`, …) and by
  missing-index suggestion (`MissingIndex:Orders.Status`, table and first key column).
  These need SQL Server: set `SQLANALYSIS_TEST_SQLSERVER`, or use LocalDB on Windows; without
  one they are skipped (`-- --require-server` makes that an error).

Each case is one `.sql` file whose leading comments label it:

```sql
-- expect: ESG004
-- known-false-positive: ESG005
-- why: One sentence a reviewer would accept as the reason.
```

| Header | Meaning |
| --- | --- |
| `expect` | Labels a correct tool reports, comma separated, or `none`. Required. |
| `why` | Why those labels are right. Required. |
| `known-false-positive` | A label the tool reports wrongly today. The case still counts against precision. |
| `known-false-negative` | A label the tool misses today. The case still counts against recall. |
| `gap` | A real risk no rule covers yet; listed in the report, not scored. |
| `given` | Migration cases only: T-SQL, on one line, that creates the tables as they are before the migration. |

## Adding a case

Write the SQL a real migration or query would produce, label it from what SQL Server actually
does (not from what the tool reports), and run the eval. If the tool disagrees, either fix the
tool or declare the gap in the case; do not change the label to match the tool.
