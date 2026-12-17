# Plan fixtures

Estimated plans (`SET SHOWPLAN_XML ON`) captured from SQL Server 2025 LocalDB (17.0.4025.3) on a
synthetic database. To regenerate them, create this schema, then fetch each query's plan with
`ShowPlanXmlFetcher` and save the XML under the file name shown.

```sql
CREATE TABLE dbo.Customers (Id int NOT NULL PRIMARY KEY, Email varchar(100) NOT NULL);
CREATE INDEX IX_Customers_Email ON dbo.Customers (Email);
CREATE TABLE dbo.Orders (Id int IDENTITY PRIMARY KEY, CustomerId int NOT NULL, Status varchar(20) NOT NULL,
  CreatedAt datetime2 NOT NULL, Total decimal(10,2) NOT NULL, Note nvarchar(200) NULL);
CREATE INDEX IX_Orders_CustomerId ON dbo.Orders (CustomerId);
CREATE TABLE dbo.EventLog (Id int NOT NULL, Kind varchar(20) NOT NULL, At datetime2 NOT NULL); -- heap
-- Rows: Orders 200,000 (CustomerId = i % 20000, Status 'open' for every fifth row), Customers 20,000,
-- EventLog 100,000 (Kind = 'k' + i % 50); then UPDATE STATISTICS on all three.
```

| File | Query |
| --- | --- |
| `clean-seek` | `SELECT Id, Total FROM dbo.Orders WHERE Id = 42;` |
| `heap-table-scan` | `SELECT Id, At FROM dbo.EventLog WHERE Kind = 'k7';` |
| `key-lookup` | `SELECT Id, Total, Status FROM dbo.Orders WHERE CustomerId = 7;` |
| `missing-index` | `SELECT Id, Total FROM dbo.Orders WHERE Status = 'open' AND CreatedAt >= '2026-03-01' AND CreatedAt < '2026-03-02';` |
| `implicit-convert` | `SELECT Id FROM dbo.Customers WHERE Email = N'user5@example.com';` |
| `no-join-predicate` | `SELECT TOP (10) c.Id, o.Id FROM dbo.Customers c, dbo.Orders o;` |
| `ef-declare` | `DECLARE @__customerId_0 int = 7;` then the EF Core SELECT on `CustomerId = @__customerId_0` |
| `ef-sp-executesql` | the same query wrapped in `EXEC sp_executesql` (captured directly; the fetcher rejects EXEC) |
| `two-selects` | `SELECT COUNT(*) FROM dbo.Orders; SELECT COUNT(*) FROM dbo.Customers;` |
