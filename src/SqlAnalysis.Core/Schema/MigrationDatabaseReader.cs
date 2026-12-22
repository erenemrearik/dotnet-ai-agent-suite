using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace SqlAnalysis.Core.Schema;

/// <summary>Reads the facts a migration audit needs about the tables a script changes.</summary>
public interface IMigrationDatabaseReader
{
    /// <summary>Reads the tables with these names, in every schema they exist in.</summary>
    /// <exception cref="SqlException">The server could not be reached or refused the catalog query.</exception>
    Task<MigrationDatabase> ReadAsync(IReadOnlyCollection<string> tableNames, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads column types, indexes and the edition from SQL Server's catalog views. It reads no table
/// data, the query text is fixed, and table names reach the server only as parameters.
/// </summary>
public sealed class MigrationDatabaseReader : IMigrationDatabaseReader
{
    /// <summary>
    /// Default for the most tables read for one script, counted over every schema. Above it none is
    /// read (see <see cref="MigrationDatabase.TooManyTables"/>).
    /// </summary>
    public const int MaxTables = 200;

    private const int CommandTimeoutSeconds = 10;
    private const int MaxConnectTimeoutSeconds = 10;

    private readonly string _connectionString;
    private readonly int _maxTables;

    public MigrationDatabaseReader(string connectionString, int maxTables = MaxTables)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // Each name is a parameter, and a command takes at most 2,100.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTables);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxTables, 2000);
        _maxTables = maxTables;

        // Same reasoning as the plan fetcher: ReadOnly intent routes, it does not restrict.
        var builder = new SqlConnectionStringBuilder(connectionString) { ApplicationIntent = ApplicationIntent.ReadOnly };

        // The audit works without these facts, so an unreachable server must not hold it up.
        // 0 means no limit.
        if (builder.ConnectTimeout is 0 or > MaxConnectTimeoutSeconds)
        {
            builder.ConnectTimeout = MaxConnectTimeoutSeconds;
        }

        _connectionString = builder.ConnectionString;
    }

    public async Task<MigrationDatabase> ReadAsync(
        IReadOnlyCollection<string> tableNames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tableNames);

        // Longer names cannot exist, and a truncated parameter could match a different table.
        var names = tableNames.Where(n => n.Length is > 0 and <= 128).ToList();
        var tooManyNames = names.Count > _maxTables;
        if (tooManyNames)
        {
            names.Clear(); // The edition is still worth reading.
        }

        var connection = new SqlConnection(_connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = new SqlCommand(BuildQuery(names.Count), connection) { CommandTimeout = CommandTimeoutSeconds };
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.Add(new SqlParameter("@maxTables", SqlDbType.Int) { Value = _maxTables });
                for (var i = 0; i < names.Count; i++)
                {
                    command.Parameters.Add(new SqlParameter(Placeholder(i), SqlDbType.NVarChar, 128) { Value = names[i] });
                }

                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var database = await ReadAsync(reader, cancellationToken).ConfigureAwait(false);
                    return tooManyNames ? database with { TooManyTables = true } : database;
                }
            }
        }
    }

    private static string Placeholder(int index) => string.Create(CultureInfo.InvariantCulture, $"@n{index}");

    // Only parameter placeholders are generated here; no requested name is part of the text.
    private static string BuildQuery(int nameCount)
    {
        var named = nameCount == 0
            ? "1 = 0"
            : $"t.name IN ({string.Join(", ", Enumerable.Range(0, nameCount).Select(Placeholder))})";
        var filter = $"@tooMany = 0 AND {named}";

        return $"""
            DECLARE @tooMany bit = CASE WHEN (SELECT COUNT(*) FROM sys.tables AS t WHERE {named}) > @maxTables THEN 1 ELSE 0 END;

            SELECT CONVERT(int, SERVERPROPERTY('EngineEdition')),
                CONVERT(nvarchar(128), DATABASEPROPERTYEX(DB_NAME(), 'Collation')), @tooMany;

            SELECT t.object_id, s.name, t.name,
                CASE WHEN t.is_memory_optimized = 1
                          OR EXISTS (SELECT 1 FROM sys.indexes AS i WHERE i.object_id = t.object_id AND i.type IN (5, 6))
                    THEN CAST(0 AS bit) ELSE CAST(1 AS bit) END
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE {filter};

            SELECT c.object_id, c.name,
                CASE WHEN ty.is_user_defined = 0 AND ty.is_assembly_type = 0 THEN ty.name END,
                CONVERT(int, c.max_length), CONVERT(int, c.precision), CONVERT(int, c.scale), c.collation_name,
                ISNULL(c.is_nullable, CAST(1 AS bit)),
                CASE WHEN EXISTS (SELECT 1 FROM sys.index_columns AS ic
                                  WHERE ic.object_id = c.object_id AND ic.column_id = c.column_id)
                    THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END,
                CASE WHEN EXISTS (SELECT 1 FROM sys.foreign_key_columns AS k
                                  WHERE (k.parent_object_id = c.object_id AND k.parent_column_id = c.column_id)
                                     OR (k.referenced_object_id = c.object_id AND k.referenced_column_id = c.column_id))
                       OR EXISTS (SELECT 1 FROM sys.index_columns AS ic
                                  JOIN sys.indexes AS i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                                  WHERE ic.object_id = c.object_id AND ic.column_id = c.column_id AND i.is_primary_key = 1)
                    THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END,
                CASE WHEN c.is_computed = 1 OR c.is_sparse = 1 OR c.is_identity = 1 OR c.is_filestream = 1
                          OR c.encryption_type IS NOT NULL
                    THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END
            FROM sys.columns AS c
            JOIN sys.tables AS t ON t.object_id = c.object_id
            JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            WHERE {filter};

            SELECT i.object_id, i.index_id, i.name,
                CASE WHEN i.is_primary_key = 1 OR i.is_unique_constraint = 1 THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END,
                c.name
            FROM sys.indexes AS i
            JOIN sys.tables AS t ON t.object_id = i.object_id
            JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
            JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.type IN (1, 2) AND i.is_disabled = 0 AND i.has_filter = 0 AND i.is_hypothetical = 0 AND {filter}
            ORDER BY i.object_id, i.index_id, ic.key_ordinal;
            """;
    }

    private static async Task<MigrationDatabase> ReadAsync(SqlDataReader reader, CancellationToken cancellationToken)
    {
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        // 3 = Enterprise, Developer and Evaluation; 5 = Azure SQL Database; 8 = Managed Instance.
        var addsInMetadata = !reader.IsDBNull(0) && reader.GetInt32(0) is 3 or 5 or 8;
        var collation = reader.IsDBNull(1) ? null : reader.GetString(1);
        var tooManyTables = reader.GetBoolean(2);

        var tables = new List<(int Id, string Schema, string Name, bool IsPlainRowstore)>();
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
        }

        var columns = new List<(int TableId, DatabaseColumn Column)>();
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add((reader.GetInt32(0), new DatabaseColumn(
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetBoolean(7),
                reader.GetBoolean(8),
                reader.GetBoolean(9),
                reader.GetBoolean(10))));
        }

        var keys = new List<(int TableId, int IndexId, string Name, bool IsConstraint, string Column)>();
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            keys.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetBoolean(3), reader.GetString(4)));
        }

        var columnsByTable = columns.ToLookup(c => c.TableId, c => c.Column);
        var keysByTable = keys.ToLookup(k => k.TableId);
        return new MigrationDatabase(addsInMetadata, collation, tables
            .Select(t => new DatabaseTable(
                t.Schema,
                t.Name,
                t.IsPlainRowstore,
                columnsByTable[t.Id].ToList(),
                keysByTable[t.Id]
                    .GroupBy(k => k.IndexId)
                    .Select(i => new DatabaseIndex(i.First().Name, i.First().IsConstraint, i.Select(k => k.Column).ToList()))
                    .ToList()))
            .ToList())
        {
            TooManyTables = tooManyTables,
        };
    }
}
