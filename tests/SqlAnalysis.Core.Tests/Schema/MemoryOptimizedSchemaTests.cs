using SqlAnalysis.Core.Schema;

namespace SqlAnalysis.Core.Tests.Schema;

/// <summary>
/// A database with memory-optimized tables, which need a MEMORY_OPTIMIZED_DATA filegroup.
/// LocalDB cannot host one, so these tests run only against a full SQL Server.
/// </summary>
public sealed class MemoryOptimizedFixture : IAsyncLifetime
{
    private TestDatabase? _database;

    public string? ConnectionString { get; private set; }

    public string SkipReason { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        var (master, skipReason) = await TestSqlServer.GetAsync();
        if (master is null)
        {
            SkipReason = skipReason;
            return;
        }

        if (TestSqlServer.IsLocalDb(master)
            || await TestSqlServer.ScalarAsync<int>(master, "SELECT CAST(SERVERPROPERTY('IsXTPSupported') AS int);") != 1)
        {
            SkipReason = "This SQL Server cannot host memory-optimized tables.";
            return;
        }

        var dataPath = await TestSqlServer.ScalarAsync<string>(
            master, "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000));");
        _database = await TestDatabase.CreateAsync(master, "SqlAnalysisXtp");
        try
        {
            var name = _database.Name;
            var container = $"{dataPath}{name}_xtp".Replace("'", "''", StringComparison.Ordinal);
            await TestSqlServer.ExecuteAsync(master, $"""
                ALTER DATABASE [{name}] ADD FILEGROUP xtp CONTAINS MEMORY_OPTIMIZED_DATA;
                ALTER DATABASE [{name}] ADD FILE (NAME = N'xtp', FILENAME = N'{container}') TO FILEGROUP xtp;
                """);
            await TestSqlServer.ExecuteAsync(_database.ConnectionString, """
                CREATE TABLE dbo.Carts (Id int NOT NULL PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = 64))
                    WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY);
                CREATE TABLE dbo.Coupons (Id int NOT NULL PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = 64))
                    WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY);
                CREATE TABLE dbo.CartItems (
                    Id int NOT NULL PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = 64),
                    CartId int NOT NULL, CouponId int NOT NULL,
                    CONSTRAINT FK_CartItems_Carts FOREIGN KEY (CartId) REFERENCES dbo.Carts (Id),
                    CONSTRAINT FK_CartItems_Coupons FOREIGN KEY (CouponId) REFERENCES dbo.Coupons (Id),
                    INDEX IX_CartItems_CartId HASH (CartId) WITH (BUCKET_COUNT = 64),
                    INDEX IX_CartItems_CouponId_CartId HASH (CouponId, CartId) WITH (BUCKET_COUNT = 64))
                    WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY);
                """);
        }
        catch
        {
            await _database.DisposeAsync();
            throw;
        }

        ConnectionString = _database.ConnectionString;
    }

    public ValueTask DisposeAsync() => _database?.DisposeAsync() ?? ValueTask.CompletedTask;
}

public sealed class MemoryOptimizedSchemaTests(MemoryOptimizedFixture database) : IClassFixture<MemoryOptimizedFixture>
{
    [Fact]
    public async Task A_hash_index_supports_a_foreign_key_only_on_exactly_its_columns()
    {
        Assert.SkipUnless(database.ConnectionString is not null, database.SkipReason);

        var summary = await new SchemaInspector(database.ConnectionString!)
            .InspectAsync(["dbo.CartItems"], TestContext.Current.CancellationToken);

        var table = summary.Tables.ShouldHaveSingleItem();
        table.IsHeap.ShouldBeFalse(); // sys.indexes lists a HEAP row for every memory-optimized table.
        var hash = table.Indexes.Single(i => i.Name == "IX_CartItems_CouponId_CartId");
        hash.Type.ShouldBe("NONCLUSTERED HASH");
        hash.KeyColumns.ShouldBe(["CouponId", "CartId"]);

        table.ForeignKeys.Single(f => f.Name == "FK_CartItems_Carts").HasSupportingIndex.ShouldBeTrue();

        // A hash index finds rows only by its whole key: CouponId alone cannot seek it.
        table.ForeignKeys.Single(f => f.Name == "FK_CartItems_Coupons").HasSupportingIndex.ShouldBeFalse();
    }
}
