using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using SqlAnalysis.Core.Schema;

namespace EfSqlGuard.Mcp.Tests;

/// <summary>How <c>audit_ef_migration</c> uses the configured database, and what it says when it cannot.</summary>
public sealed class MigrationAuditDatabaseTests
{
    private const string WidenName = "ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;";
    private const string Unreachable = "Server=tcp:127.0.0.1,1;Database=SecretShop;User Id=secret_login;Password=hunter2;Connect Timeout=1";

    private static readonly MigrationDatabase Database = new(
        AddsConstantDefaultsInMetadata: true,
        "Latin1_General_CI_AS",
        [
            new DatabaseTable(
                "dbo",
                "Orders",
                IsPlainRowstore: true,
                [new DatabaseColumn("Name", "nvarchar", 200, 0, 0, "Latin1_General_CI_AS", IsNullable: false)],
                Indexes: []),
        ]);

    private static async Task<JsonElement> AuditAsync(InMemoryServer server, string sql)
    {
        var result = await server.CallAsync("audit_ef_migration", "migrationSql", sql);
        result.IsError.ShouldNotBe(true);
        return JsonElement.Parse(string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text)));
    }

    [Fact]
    public async Task The_configured_database_refines_the_audit_and_is_mentioned()
    {
        var reader = new FixedReader(Database);
        await using var server = await InMemoryServer.StartAsync(
            new EfSqlGuardOptions { ConnectionString = Unreachable },
            services => services.AddSingleton<IMigrationDatabaseReader>(reader));

        var audit = await AuditAsync(server, WidenName + "\nALTER TABLE [Nope] ADD [Flag] bit NULL;");

        audit.GetProperty("isSafeForZeroDowntime").GetBoolean().ShouldBeTrue();
        audit.GetProperty("databaseNote").GetString()!.ShouldContain("1 of 2 altered table names");
        reader.Requested.ShouldBe(["Orders", "Nope"], ignoreOrder: true);
    }

    [Fact]
    public async Task Without_a_database_the_result_has_no_note()
    {
        await using var server = await InMemoryServer.StartAsync();

        var audit = await AuditAsync(server, WidenName);

        audit.GetProperty("isSafeForZeroDowntime").GetBoolean().ShouldBeFalse();
        audit.TryGetProperty("databaseNote", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Scripts_that_alter_no_table_do_not_contact_the_database()
    {
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { ConnectionString = Unreachable });

        var audit = await AuditAsync(server, "DROP TABLE [Orders];");

        audit.GetProperty("findings").GetArrayLength().ShouldBe(1);
        audit.TryGetProperty("databaseNote", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task An_unreachable_database_falls_back_to_the_script_without_naming_the_server()
    {
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { ConnectionString = Unreachable });

        var audit = await AuditAsync(server, WidenName);

        audit.GetProperty("findings").GetArrayLength().ShouldBe(1);
        var note = audit.GetProperty("databaseNote").GetString()!;
        note.ShouldContain("without the database");
        note.ShouldContain("Could not connect");
        foreach (var secret in new[] { "127.0.0.1", "SecretShop", "secret_login", "hunter2" })
        {
            note.ShouldNotContain(secret);
        }
    }

    [Fact]
    public async Task Too_many_matching_tables_leave_only_the_edition()
    {
        var reader = new FixedReader(Database with { Tables = [], TooManyTables = true });
        await using var server = await InMemoryServer.StartAsync(
            new EfSqlGuardOptions { ConnectionString = Unreachable },
            services => services.AddSingleton<IMigrationDatabaseReader>(reader));

        var audit = await AuditAsync(server, WidenName);

        audit.GetProperty("findings").GetArrayLength().ShouldBe(1);
        audit.GetProperty("databaseNote").GetString()!.ShouldContain("only the edition");
    }

    [Theory]
    [InlineData("Server=x;Pasword=hunter2")]
    [InlineData("Server=x;Password=hunter2;User Id=u;Min Pool Size=9;Max Pool Size=2")] // Parses, but cannot be opened.
    public async Task An_invalid_connection_string_falls_back_to_the_script_without_quoting_it(string connectionString)
    {
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { ConnectionString = connectionString });

        var audit = await AuditAsync(server, WidenName);

        audit.GetProperty("findings").GetArrayLength().ShouldBe(1);
        audit.GetProperty("databaseNote").GetString()!.ShouldContain("not a valid SQL Server connection string");
        audit.GetProperty("databaseNote").GetString()!.ShouldNotContain("hunter2");
    }

    private sealed class FixedReader(MigrationDatabase database) : IMigrationDatabaseReader
    {
        public IReadOnlyCollection<string> Requested { get; private set; } = [];

        public Task<MigrationDatabase> ReadAsync(IReadOnlyCollection<string> tableNames, CancellationToken cancellationToken = default)
        {
            Requested = tableNames;
            return Task.FromResult(database);
        }
    }
}
