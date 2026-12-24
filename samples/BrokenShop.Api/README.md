# BrokenShop.Api

A small EF Core 10 shop API with mistakes left in on purpose, so you can try EfSqlGuard on
something realistic. It has customers, products, orders and order lines, two migrations and four
endpoints.

## Run it

You need SQL Server. LocalDB on Windows works with the default connection string; elsewhere set
`ConnectionStrings__BrokenShop`.

```bash
cd samples/BrokenShop.Api
dotnet run -- setup     # create the database, apply both migrations, add 50,000 orders
dotnet run -- sql       # print the SQL of each sample query, ready for analyze_ef_query
dotnet run -- script --from Initial > release.sql   # the release migration, for audit_ef_migration
dotnet run              # start the API; EF Core logs every SQL command it runs
```

`setup` takes a few seconds and does nothing when the database already has rows.

## The mistakes

### Release migration (`Migrations/*_Release.cs`)

| What the migration does | Rule |
| --- | --- |
| Drops `Customers.LegacyCode` | `ESG002` |
| Adds `Orders.TrackingCode` as `NOT NULL` with no default: the scaffolded `defaultValue: ""` was removed by hand | `ESG001` |
| Backfills `TrackingCode` with one `UPDATE` of every order inside the migration's transaction | `ESG006` |
| Changes `Customers.FullName` from `nvarchar(200)` to `varchar(200)` | `ESG003` |
| Creates `IX_Orders_CreatedAt` without `ONLINE = ON` | `ESG004` |

The `Initial` migration has no findings. EF Core drops a column's default constraint with
dynamic SQL (`EXEC(N'ALTER TABLE ... DROP CONSTRAINT ' + @var + ';')`); the analyzer recognises
that pattern and does not report it.

### Queries (`ShopQueries.cs`, `ShopEndpoints.cs`)

| Endpoint | Mistake | What `analyze_ef_query` shows |
| --- | --- | --- |
| `GET /orders/year/{year}` | `CreatedAt.Year == year` becomes `DATEPART(year, ...)`, which cannot seek; no row limit | Clustered index scan of `Orders` |
| `GET /orders/status/{status}` | No index on `Status`, so SQL Server walks `IX_Orders_CreatedAt` and looks up ~400 orders to find 100; tracked although only read | Key lookups and a missing index on `Orders (Status)` |
| `GET /customers/search?email=` | `Contains` becomes `LIKE '%...%'` | Clustered index scan of `Customers` |
| `GET /customers/{id}/orders` | Counts each order's lines with its own query: N+1 | Nothing: each query is fine alone; the loop is in C# |

The last row is on purpose: a plan only sees one query. `analyze_ef_log` finds the loop in the log:

```bash
dotnet run --Logging:LogLevel:Microsoft.AspNetCore=Information > shop.log
curl http://localhost:5000/customers/7/orders      # in another terminal
```

It reports `SELECT COUNT(*) FROM [OrderLines] ...` with 25 executions in one request.

## Try it with the MCP server

Point `EF_SQL_GUARD_CONNECTION` at the BrokenShop database (see the main
[README](../../README.md#mcp-server)), then ask your agent to audit `release.sql`, analyse the
queries from `dotnet run -- sql`, and inspect `dbo.Orders`.
