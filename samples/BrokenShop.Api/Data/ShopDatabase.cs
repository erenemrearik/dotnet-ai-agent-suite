using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BrokenShop.Api.Data;

/// <summary>Creates, fills and scripts the BrokenShop database.</summary>
public static class ShopDatabase
{
    public const string DefaultConnectionString =
        @"Server=(localdb)\MSSQLLocalDB;Database=BrokenShop;Integrated Security=true;TrustServerCertificate=true";

    public const int CustomerCount = 2_000;
    public const int ProductCount = 100;
    public const int OrderCount = 50_000;
    public const int OrderLineCount = 150_000;

    /// <summary>Applies every migration, then adds sample rows to an empty database.</summary>
    public static async Task SetupAsync(ShopContext db, CancellationToken cancellationToken = default)
    {
        await db.Database.MigrateAsync(cancellationToken);
        if (await db.Customers.AnyAsync(cancellationToken))
        {
            return;
        }

        // One transaction, so a cancelled or failed seed leaves no rows behind and the next setup
        // starts over instead of seeing customers and skipping the rest.
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(SeedSql, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The T-SQL that <c>dotnet ef migrations script</c> would print: from the migration after
    /// <paramref name="fromMigration"/> (or the first one) up to <paramref name="toMigration"/>
    /// (or the last one).
    /// </summary>
    public static string Script(ShopContext db, string? fromMigration = null, string? toMigration = null) =>
        db.GetService<IMigrator>().GenerateScript(fromMigration, toMigration);

    // Set-based inserts keep setup to a few seconds. Customers, products and orders get explicit
    // ids 1..n: a rolled-back seed still uses up identity values, so a retry that relied on the
    // identity would get ids the foreign keys below do not point at.
    private static readonly string SeedSql = $"""
        SET NOCOUNT ON;

        WITH n AS (SELECT TOP ({OrderLineCount}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
                   FROM sys.all_objects AS a CROSS JOIN sys.all_objects AS b)
        SELECT CAST(i AS int) AS i INTO #n FROM n;

        SET IDENTITY_INSERT Customers ON;
        INSERT Customers (Id, FullName, Email)
        SELECT i, CONCAT(N'Customer ', i), CONCAT(N'customer', i, N'@example.com')
        FROM #n WHERE i <= {CustomerCount};
        SET IDENTITY_INSERT Customers OFF;

        SET IDENTITY_INSERT Products ON;
        INSERT Products (Id, Name, Price)
        SELECT i, CONCAT(N'Product ', i), 5 + i % 95
        FROM #n WHERE i <= {ProductCount};
        SET IDENTITY_INSERT Products OFF;

        SET IDENTITY_INSERT Orders ON;
        INSERT Orders (Id, CustomerId, CreatedAt, Status, Total, TrackingCode)
        SELECT i, 1 + i % {CustomerCount}, DATEADD(MINUTE, -15 * i, CAST('20261201' AS datetime2)),
               CHOOSE(1 + i % 4, N'Pending', N'Paid', N'Shipped', N'Cancelled'), 10 + i % 500,
               CONCAT(N'TRK-', i)
        FROM #n WHERE i <= {OrderCount};
        SET IDENTITY_INSERT Orders OFF;

        INSERT OrderLines (OrderId, ProductId, Quantity, UnitPrice)
        SELECT 1 + i % {OrderCount}, 1 + i % {ProductCount}, 1 + i % 5, 5 + i % 95
        FROM #n;

        DROP TABLE #n;
        """;
}
