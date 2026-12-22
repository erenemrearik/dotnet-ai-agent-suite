using System.Globalization;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Schema;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>What an ALTER COLUMN does to an existing column.</summary>
internal enum ColumnChange
{
    /// <summary>It rewrites or scans rows, or its cost is not known.</summary>
    Unknown,

    /// <summary>Only metadata changes, whatever the table's size.</summary>
    MetadataOnly,

    /// <summary>The column already has the requested type and nullability.</summary>
    None,
}

/// <summary>
/// Recognises the ALTER COLUMNs that were measured to change only metadata on SQL Server 2025, on
/// Express and Developer alike (8-13 log records for 20,000 rows): widening
/// <c>varchar</c>/<c>nvarchar</c>/<c>varbinary</c> below <c>max</c>, and allowing NULL on a column no
/// index contains (on an indexed column the index is rebuilt). Everything else is
/// <see cref="ColumnChange.Unknown"/>.
/// </summary>
internal static class ColumnChangeClassifier
{
    public static ColumnChange Classify(AlterTableAlterColumnStatement node, DatabaseColumn column, string? databaseCollation)
    {
        if (node.DataType is not SqlDataTypeReference type
            || column is { IsKey: true } or { IsSpecial: true }
            || ChangesStorage(node)
            || !MigrationDatabase.Same(type.SqlDataTypeOption.ToString(), column.TypeName)
            || !KeepsCollation(node, column, databaseCollation))
        {
            return ColumnChange.Unknown;
        }

        var allowsNull = false;
        switch (node.AlterTableAlterColumnOption)
        {
            case AlterTableAlterColumnOption.Null:
                allowsNull = !column.IsNullable;
                break;
            case AlterTableAlterColumnOption.NotNull when column.IsNullable:
                return ColumnChange.Unknown; // Every row is checked.
            case AlterTableAlterColumnOption.NotNull:
                break;
            default:
                // Left out, the nullability follows session settings: known only to be harmless when
                // the column is NOT NULL today, where it either stays or allows NULL.
                if (column.IsNullable)
                {
                    return ColumnChange.Unknown;
                }

                allowsNull = true;
                break;
        }

        if (allowsNull && column.IsIndexed)
        {
            return ColumnChange.Unknown;
        }

        if (IsSameSize(type, column))
        {
            return allowsNull ? ColumnChange.MetadataOnly : ColumnChange.None;
        }

        return Widens(type, column) ? ColumnChange.MetadataOnly : ColumnChange.Unknown;
    }

    // SPARSE and encryption store every existing value in another form.
    private static bool ChangesStorage(AlterTableAlterColumnStatement node) =>
        node.StorageOptions is { SparseOption: not SparseColumnOption.None } or { IsFileStream: true }
        || node.Encryption is not null
        || node.GeneratedAlways is not null;

    // ALTER COLUMN without COLLATE applies the database's default collation, not the column's.
    private static bool KeepsCollation(AlterTableAlterColumnStatement node, DatabaseColumn column, string? databaseCollation) =>
        column.Collation is null
        || MigrationDatabase.Same(node.Collation?.Value ?? databaseCollation, column.Collation);

    private static bool Widens(SqlDataTypeReference type, DatabaseColumn column) =>
        type.SqlDataTypeOption is SqlDataTypeOption.VarChar or SqlDataTypeOption.NVarChar or SqlDataTypeOption.VarBinary
        && column.MaxLength > 0
        && LengthInBytes(type) is { } length
        && length > column.MaxLength;

    private static bool IsSameSize(SqlDataTypeReference type, DatabaseColumn column) => type.SqlDataTypeOption switch
    {
        SqlDataTypeOption.VarChar or SqlDataTypeOption.NVarChar or SqlDataTypeOption.VarBinary
            or SqlDataTypeOption.Char or SqlDataTypeOption.NChar or SqlDataTypeOption.Binary =>
            LengthInBytes(type) == column.MaxLength,
        SqlDataTypeOption.Decimal or SqlDataTypeOption.Numeric =>
            Number(type, 0, 18) == column.Precision && Number(type, 1, 0) == column.Scale,
        SqlDataTypeOption.DateTime2 or SqlDataTypeOption.DateTimeOffset or SqlDataTypeOption.Time =>
            Number(type, 0, 7) == column.Scale,
        // float(1-24) is stored as real, so only the default precision is certainly unchanged.
        SqlDataTypeOption.Float => Number(type, 0, 53) == column.Precision,
        _ => type.Parameters.Count == 0,
    };

    // -1 for max, as sys.columns reports it; null when the length is not a plain number.
    private static int? LengthInBytes(SqlDataTypeReference type)
    {
        if (type.Parameters is [MaxLiteral])
        {
            return -1;
        }

        var bytesPerUnit = type.SqlDataTypeOption is SqlDataTypeOption.NVarChar or SqlDataTypeOption.NChar ? 2 : 1;
        return Number(type, 0, 1) * bytesPerUnit;
    }

    private static int? Number(SqlDataTypeReference type, int index, int defaultValue) =>
        index >= type.Parameters.Count ? defaultValue
        : int.TryParse(type.Parameters[index].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value
        : null;
}
