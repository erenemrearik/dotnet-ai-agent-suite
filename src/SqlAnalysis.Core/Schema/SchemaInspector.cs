using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.Schema;

/// <summary>Reads indexes, approximate row counts and foreign keys of named tables.</summary>
public interface ISchemaInspector
{
    /// <summary>Summarises the tables named in <paramref name="tableNames"/>.</summary>
    /// <exception cref="ArgumentException">A name is not a one- or two-part table name, or too many names were given.</exception>
    /// <exception cref="SqlException">The server could not be reached or refused the catalog query.</exception>
    Task<SchemaSummary> InspectAsync(IReadOnlyList<string> tableNames, CancellationToken cancellationToken = default);
}

/// <summary>Limits for a schema request.</summary>
public sealed record SchemaInspectorOptions
{
    public static SchemaInspectorOptions Default { get; } = new();

    /// <summary>Seconds the catalog query may run before it is cancelled.</summary>
    public int CommandTimeoutSeconds { get; init; } = 10;

    /// <summary>
    /// Most table names accepted in one request, and most tables reported: an unqualified name
    /// can match a table in every schema.
    /// </summary>
    public int MaxTables { get; init; } = 5;

    public int MaxIndexesPerTable { get; init; } = 20;

    public int MaxForeignKeysPerTable { get; init; } = 20;

    /// <summary>Most columns listed per index key, include list or foreign key.</summary>
    public int MaxColumns { get; init; } = 10;

    /// <summary>Longest filtered-index definition reported, in characters.</summary>
    public int MaxFilterCharacters { get; init; } = 200;
}

/// <summary>
/// Reads table metadata from SQL Server's catalog views (<c>sys.tables</c>, <c>sys.indexes</c>,
/// <c>sys.partitions</c>, <c>sys.foreign_keys</c>). It reads no table data, and table names reach
/// the server only as parameters. A login with <c>db_datareader</c> sees every table; filter
/// definitions of filtered indexes also need VIEW DEFINITION.
/// </summary>
/// <remarks>
/// Every limit is applied in the query, which returns one row past each limit so truncation can
/// be reported; foreign-key index support is decided in SQL over all indexes.
/// </remarks>
public sealed class SchemaInspector : ISchemaInspector
{
    private readonly string _connectionString;
    private readonly SchemaInspectorOptions _options;

    public SchemaInspector(string connectionString, SchemaInspectorOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _options = options ?? SchemaInspectorOptions.Default;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.CommandTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxTables);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxIndexesPerTable);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxForeignKeysPerTable);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxColumns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxFilterCharacters);

        // Same reasoning as the plan fetcher: ReadOnly intent routes, it does not restrict.
        _connectionString = new SqlConnectionStringBuilder(connectionString)
        {
            ApplicationIntent = ApplicationIntent.ReadOnly,
        }.ConnectionString;
    }

    public async Task<SchemaSummary> InspectAsync(
        IReadOnlyList<string> tableNames,
        CancellationToken cancellationToken = default)
    {
        var requested = TableNameParser.Parse(tableNames, _options.MaxTables);

        var connection = new SqlConnection(_connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var command = new SqlCommand(BuildQuery(requested.Count), connection)
            {
                CommandTimeout = _options.CommandTimeoutSeconds,
            };
            await using (command.ConfigureAwait(false))
            {
                for (var i = 0; i < requested.Count; i++)
                {
                    command.Parameters.Add(NameParameter(string.Create(CultureInfo.InvariantCulture, $"@s{i}"), requested[i].Schema));
                    command.Parameters.Add(NameParameter(string.Create(CultureInfo.InvariantCulture, $"@n{i}"), requested[i].Table));
                }

                command.Parameters.Add(IntParameter("@maxTables", _options.MaxTables));
                command.Parameters.Add(IntParameter("@maxIndexes", _options.MaxIndexesPerTable));
                command.Parameters.Add(IntParameter("@maxForeignKeys", _options.MaxForeignKeysPerTable));
                command.Parameters.Add(IntParameter("@maxColumns", _options.MaxColumns));
                command.Parameters.Add(IntParameter("@maxFilter", _options.MaxFilterCharacters));

                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    return await ReadSummaryAsync(reader, requested, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private static SqlParameter NameParameter(string name, string? value) =>
        new(name, SqlDbType.NVarChar, 128) { Value = (object?)value ?? DBNull.Value };

    private static SqlParameter IntParameter(string name, int value) =>
        new(name, SqlDbType.Int) { Value = value };

    // Only parameter placeholders are generated here; no requested name is part of the text.
    private static string BuildQuery(int nameCount)
    {
        var rows = string.Join(
            ", ",
            Enumerable.Range(0, nameCount).Select(i => string.Create(CultureInfo.InvariantCulture, $"({i}, @s{i}, @n{i})")));

        // matches: every (requested name, table) pair. targets: the first @maxTables distinct
        // tables in request order, so a name that matches many schemas stays bounded.
        var ctes = $"""
            WITH matches AS (
                SELECT r.ordinal, t.object_id, s.name AS schema_name, t.name AS table_name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN (VALUES {rows}) AS r(ordinal, schema_name, table_name)
                    ON t.name = r.table_name AND (r.schema_name IS NULL OR s.name = r.schema_name)
            ),
            targets AS (
                SELECT TOP (@maxTables) object_id, MIN(ordinal) AS ordinal,
                    MIN(schema_name) AS schema_name, MIN(table_name) AS table_name
                FROM matches
                GROUP BY object_id
                ORDER BY MIN(ordinal), MIN(schema_name), MIN(table_name)
            )
            """;

        var sql = new StringBuilder();
        sql.AppendLine(CultureInfo.InvariantCulture, $"""
            {ctes}
            SELECT DISTINCT ordinal FROM matches;
            """);

        sql.AppendLine(CultureInfo.InvariantCulture, $"""
            {ctes}
            SELECT COUNT(DISTINCT object_id) FROM matches;
            """);

        sql.AppendLine(CultureInfo.InvariantCulture, $"""
            {ctes}
            SELECT tg.object_id, tg.schema_name, tg.table_name,
                ISNULL((SELECT SUM(p.rows) FROM sys.partitions AS p
                        WHERE p.object_id = tg.object_id AND p.index_id IN (0, 1)), 0) AS row_count,
                -- Memory-optimized tables list a HEAP row (index_id 0) too, but they have no RID
                -- lookups and cannot take a clustered rowstore index, so they are not reported as heaps.
                CASE WHEN EXISTS (SELECT 1 FROM sys.indexes AS h WHERE h.object_id = tg.object_id AND h.index_id = 0)
                          AND NOT EXISTS (SELECT 1 FROM sys.tables AS t
                                          WHERE t.object_id = tg.object_id AND t.is_memory_optimized = 1)
                    THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS is_heap
            FROM targets AS tg
            ORDER BY tg.ordinal, tg.schema_name, tg.table_name;
            """);

        // Partition columns (key_ordinal 0, not included) are left out; columnstore columns are
        // reported by SQL Server as included columns. XML and spatial indexes (types 3 and 4) have
        // key_ordinal 0 on their one indexed column, which is kept and shown as the key.
        // Key and included columns are ranked apart.
        sql.AppendLine(CultureInfo.InvariantCulture, $"""
            {ctes},
            ranked AS (
                SELECT i.object_id, i.index_id, i.name, i.type_desc, i.is_unique, i.is_primary_key, i.is_disabled,
                    i.has_filter, LEFT(i.filter_definition, @maxFilter + 1) AS filter_definition,
                    DENSE_RANK() OVER (PARTITION BY i.object_id ORDER BY i.index_id) AS index_rank
                FROM sys.indexes AS i
                WHERE i.object_id IN (SELECT object_id FROM targets) AND i.index_id > 0 AND i.is_hypothetical = 0
            ),
            columns_ranked AS (
                SELECT ic.object_id, ic.index_id, ic.column_id, ic.is_included_column, ic.is_descending_key,
                    ROW_NUMBER() OVER (PARTITION BY ic.object_id, ic.index_id, ic.is_included_column
                                       ORDER BY ic.key_ordinal, ic.index_column_id) AS column_rank
                FROM sys.index_columns AS ic
                JOIN sys.indexes AS ix ON ix.object_id = ic.object_id AND ix.index_id = ic.index_id
                WHERE ic.object_id IN (SELECT object_id FROM targets)
                    AND (ic.key_ordinal > 0 OR ic.is_included_column = 1 OR ix.type IN (3, 4))
            )
            SELECT r.object_id, r.index_id, r.name, r.type_desc, r.is_unique, r.is_primary_key, r.is_disabled,
                r.has_filter, r.filter_definition, c.name AS column_name, cr.is_included_column, cr.is_descending_key
            FROM ranked AS r
            LEFT JOIN columns_ranked AS cr ON cr.object_id = r.object_id AND cr.index_id = r.index_id
                AND cr.column_rank <= @maxColumns + 1
            LEFT JOIN sys.columns AS c ON c.object_id = cr.object_id AND c.column_id = cr.column_id
            WHERE r.index_rank <= @maxIndexes + 1
            ORDER BY r.object_id, r.index_id, cr.is_included_column, cr.column_rank;
            """);

        // An index supports a foreign key when its first n key columns are exactly the key's n
        // columns (compared by column id). Disabled, filtered (they miss rows outside the filter)
        // and columnstore indexes (types 5 and 6, no keys) do not count; a hash index (type 7)
        // only seeks with every key column, so its key must be exactly the foreign key.
        sql.AppendLine(CultureInfo.InvariantCulture, $"""
            {ctes},
            keys AS (
                SELECT fk.parent_object_id, fk.object_id, fk.name, fk.referenced_object_id,
                    fk.delete_referential_action_desc, fk.is_disabled, fk.is_not_trusted,
                    (SELECT COUNT(*) FROM sys.foreign_key_columns AS k WHERE k.constraint_object_id = fk.object_id) AS column_count,
                    DENSE_RANK() OVER (PARTITION BY fk.parent_object_id ORDER BY fk.name, fk.object_id) AS key_rank
                FROM sys.foreign_keys AS fk
                WHERE fk.parent_object_id IN (SELECT object_id FROM targets)
            ),
            supported AS (
                SELECT f.object_id,
                    CASE WHEN EXISTS (
                        SELECT 1 FROM sys.indexes AS i
                        WHERE i.object_id = f.parent_object_id AND i.type IN (1, 2, 7)
                            AND i.is_disabled = 0 AND i.has_filter = 0 AND i.is_hypothetical = 0
                            AND f.column_count = (
                                SELECT COUNT(*) FROM sys.index_columns AS ic
                                JOIN sys.foreign_key_columns AS k
                                    ON k.constraint_object_id = f.object_id AND k.parent_column_id = ic.column_id
                                WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
                                    AND ic.key_ordinal BETWEEN 1 AND f.column_count)
                            AND (i.type <> 7 OR f.column_count = (
                                SELECT COUNT(*) FROM sys.index_columns AS ic
                                WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0)))
                    THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS has_supporting_index
                FROM keys AS f
                WHERE f.key_rank <= @maxForeignKeys
            )
            SELECT f.parent_object_id, f.object_id, f.name, rs.name AS referenced_schema, rt.name AS referenced_table,
                pc.name AS column_name, rc.name AS referenced_column, f.delete_referential_action_desc,
                f.is_disabled, f.is_not_trusted, ISNULL(sp.has_supporting_index, CAST(0 AS bit)) AS has_supporting_index
            FROM keys AS f
            JOIN sys.foreign_key_columns AS fkc
                ON fkc.constraint_object_id = f.object_id AND fkc.constraint_column_id <= @maxColumns + 1
            JOIN sys.columns AS pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
            LEFT JOIN sys.columns AS rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
            LEFT JOIN sys.objects AS rt ON rt.object_id = f.referenced_object_id
            LEFT JOIN sys.schemas AS rs ON rs.schema_id = rt.schema_id
            LEFT JOIN supported AS sp ON sp.object_id = f.object_id
            WHERE f.key_rank <= @maxForeignKeys + 1
            ORDER BY f.parent_object_id, f.key_rank, fkc.constraint_column_id;
            """);

        return sql.ToString();
    }

    private async Task<SchemaSummary> ReadSummaryAsync(
        SqlDataReader reader,
        IReadOnlyList<RequestedTable> requested,
        CancellationToken cancellationToken)
    {
        var found = new HashSet<int>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found.Add(reader.GetInt32(0));
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var matchedTables = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? reader.GetInt32(0) : 0;

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var tables = new List<TableRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add(new TableRow(
                reader.GetInt32(0),
                Quote(reader.GetString(1), reader.GetString(2)),
                reader.GetInt64(3),
                reader.GetBoolean(4)));
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var indexes = new List<IndexRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var objectId = reader.GetInt32(0);
            var indexId = reader.GetInt32(1);
            var index = indexes.Count > 0 && indexes[^1].ObjectId == objectId && indexes[^1].IndexId == indexId
                ? indexes[^1]
                : null;
            if (index is null)
            {
                index = new IndexRow(
                    objectId,
                    indexId,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetBoolean(4),
                    reader.GetBoolean(5),
                    reader.GetBoolean(6),
                    reader.GetBoolean(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8));
                indexes.Add(index);
            }

            if (!reader.IsDBNull(9))
            {
                var column = reader.GetString(9);
                if (reader.GetBoolean(10))
                {
                    index.Included.Add(column);
                }
                else
                {
                    index.Keys.Add(reader.GetBoolean(11) ? column + " DESC" : column);
                }
            }
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var foreignKeys = new List<ForeignKeyRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var foreignKeyId = reader.GetInt32(1);
            var foreignKey = foreignKeys.Count > 0 && foreignKeys[^1].ForeignKeyId == foreignKeyId ? foreignKeys[^1] : null;
            if (foreignKey is null)
            {
                foreignKey = new ForeignKeyRow(
                    reader.GetInt32(0),
                    foreignKeyId,
                    reader.GetString(2),
                    reader.IsDBNull(3) || reader.IsDBNull(4) ? "(not visible)" : Quote(reader.GetString(3), reader.GetString(4)),
                    reader.GetString(7),
                    !reader.GetBoolean(8) && !reader.GetBoolean(9),
                    reader.GetBoolean(10));
                foreignKeys.Add(foreignKey);
            }

            foreignKey.Columns.Add(reader.GetString(5));
            foreignKey.ReferencedColumns.Add(reader.IsDBNull(6) ? "(not visible)" : reader.GetString(6));
        }

        // Drain any trailing results so errors raised after the last row are not lost.
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
        {
        }

        var summary = Assemble(tables, indexes, foreignKeys, requested, found);
        return matchedTables > tables.Count ? summary with { Truncated = true } : summary;
    }

    private SchemaSummary Assemble(
        List<TableRow> tables,
        List<IndexRow> indexes,
        List<ForeignKeyRow> foreignKeys,
        IReadOnlyList<RequestedTable> requested,
        HashSet<int> found)
    {
        var truncated = false;

        IReadOnlyList<string> Cap(List<string> columns)
        {
            if (columns.Count <= _options.MaxColumns)
            {
                return columns;
            }

            truncated = true;
            return columns.GetRange(0, _options.MaxColumns);
        }

        string? CapFilter(string? filter)
        {
            if (filter is null || filter.Length <= _options.MaxFilterCharacters)
            {
                return filter;
            }

            truncated = true;
            return string.Concat(filter.AsSpan(0, _options.MaxFilterCharacters), "...");
        }

        var summaries = new List<TableSummary>(tables.Count);
        foreach (var table in tables)
        {
            var tableIndexes = indexes.Where(i => i.ObjectId == table.ObjectId).ToList();
            var tableForeignKeys = foreignKeys.Where(f => f.ObjectId == table.ObjectId).ToList();

            var indexSummaries = tableIndexes
                .Take(_options.MaxIndexesPerTable)
                .Select(i => new IndexSummary(
                    i.Name,
                    i.Type,
                    i.IsUnique,
                    i.IsPrimaryKey,
                    i.IsDisabled,
                    Cap(i.Keys),
                    Cap(i.Included),
                    i.IsFiltered,
                    CapFilter(i.Filter)))
                .ToList();

            var foreignKeySummaries = tableForeignKeys
                .Take(_options.MaxForeignKeysPerTable)
                .Select(f => new ForeignKeySummary(
                    f.Name,
                    Cap(f.Columns),
                    f.ReferencedTable,
                    Cap(f.ReferencedColumns),
                    f.OnDelete,
                    f.HasSupportingIndex,
                    f.IsTrusted))
                .ToList();

            // The query returns one row past each limit, so more rows than the limit means more exist.
            truncated |= tableIndexes.Count > _options.MaxIndexesPerTable
                || tableForeignKeys.Count > _options.MaxForeignKeysPerTable;

            summaries.Add(new TableSummary(table.Name, table.RowCount, table.IsHeap, indexSummaries, foreignKeySummaries));
        }

        var notFound = requested.Where((_, ordinal) => !found.Contains(ordinal)).Select(r => r.Input).ToList();
        return new SchemaSummary(summaries, notFound, truncated);
    }

    private static string Quote(string schema, string name) =>
        $"[{schema.Replace("]", "]]", StringComparison.Ordinal)}].[{name.Replace("]", "]]", StringComparison.Ordinal)}]";

    private sealed record TableRow(int ObjectId, string Name, long RowCount, bool IsHeap);

    private sealed record IndexRow(
        int ObjectId,
        int IndexId,
        string Name,
        string Type,
        bool IsUnique,
        bool IsPrimaryKey,
        bool IsDisabled,
        bool IsFiltered,
        string? Filter)
    {
        public List<string> Keys { get; } = [];

        public List<string> Included { get; } = [];
    }

    private sealed record ForeignKeyRow(
        int ObjectId,
        int ForeignKeyId,
        string Name,
        string ReferencedTable,
        string OnDelete,
        bool IsTrusted,
        bool HasSupportingIndex)
    {
        public List<string> Columns { get; } = [];

        public List<string> ReferencedColumns { get; } = [];
    }
}
