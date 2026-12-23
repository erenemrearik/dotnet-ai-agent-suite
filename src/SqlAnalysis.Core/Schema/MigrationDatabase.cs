using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.Schema;

/// <summary>
/// What a migration audit knows about the database the script will run on, read before the script
/// runs. Rules use it to drop a finding the current schema disproves, and to add one that depends
/// on the edition. It is only as good as the database read: one that already has the migration, or
/// runs another edition than production, gives other answers.
/// </summary>
/// <param name="AddsConstantDefaultsInMetadata">
/// True on Enterprise, Developer, Azure SQL Database and Managed Instance, where adding a column
/// with a runtime-constant default does not touch existing rows.
/// </param>
/// <param name="Collation">The database's default collation; ALTER COLUMN without COLLATE applies it.</param>
/// <param name="Tables">The tables the script names that exist, in every schema they exist in.</param>
public sealed record MigrationDatabase(
    bool AddsConstantDefaultsInMetadata,
    string? Collation,
    IReadOnlyList<DatabaseTable> Tables)
{
    /// <summary>
    /// True when more tables matched than are read, so <see cref="Tables"/> was left empty: a partial
    /// list could make an ambiguous name look unique.
    /// </summary>
    public bool TooManyTables { get; init; }

    /// <summary>
    /// The one table <paramref name="name"/> can mean, or null. An unqualified name depends on the
    /// default schema of whoever runs the migration, and names that differ only by case are
    /// separate tables on a case-sensitive database, so anything ambiguous is no match.
    /// </summary>
    public DatabaseTable? Find(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.ServerIdentifier is not null || name.DatabaseIdentifier is not null)
        {
            return null;
        }

        var matches = Tables
            .Where(t => IsSameName(t.Name, name.BaseIdentifier.Value, Collation)
                && (name.SchemaIdentifier is null || IsSameName(t.Schema, name.SchemaIdentifier.Value, Collation)))
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    internal static bool Same(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether two identifiers may be the same name. In Turkish and Azeri collations <c>i</c> and
    /// <c>I</c> are different letters, so there, and when the collation is unknown, one does not match
    /// the other.
    /// </summary>
    internal static bool IsSameName(string existing, string written, string? collation) =>
        Same(existing, written)
        && (!MayDistinguishDottedI(collation)
            || existing.Zip(written).All(pair => pair.First == pair.Second || pair.First is not ('i' or 'I')));

    private static bool MayDistinguishDottedI(string? collation) =>
        collation is null
        || collation.StartsWith("Turkish_", StringComparison.OrdinalIgnoreCase)
        || collation.StartsWith("Azeri_", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One existing table.</summary>
/// <param name="Schema">Schema name.</param>
/// <param name="Name">Table name without its schema.</param>
/// <param name="IsPlainRowstore">False for memory-optimized tables and tables with a columnstore index, where ALTER costs differ.</param>
/// <param name="Columns">Every column.</param>
/// <param name="Indexes">Enabled, unfiltered rowstore indexes; no other kind serves every foreign-key lookup.</param>
public sealed record DatabaseTable(
    string Schema,
    string Name,
    bool IsPlainRowstore,
    IReadOnlyList<DatabaseColumn> Columns,
    IReadOnlyList<DatabaseIndex> Indexes)
{
    /// <summary>The one column <paramref name="name"/> can mean, or null when there is none or it is ambiguous.</summary>
    /// <param name="name">Column name as the script writes it.</param>
    /// <param name="databaseCollation">See <see cref="MigrationDatabase.Collation"/>; it decides which names are equal.</param>
    public DatabaseColumn? FindColumn(string name, string? databaseCollation)
    {
        var matches = Columns.Where(c => MigrationDatabase.IsSameName(c.Name, name, databaseCollation)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}

/// <summary>One existing column, with its type as <c>sys.columns</c> describes it.</summary>
/// <param name="Name">Column name.</param>
/// <param name="TypeName">Built-in type name in lower case, or null for alias and CLR types.</param>
/// <param name="MaxLength">Length in bytes; -1 for <c>max</c> types.</param>
/// <param name="Precision">Numeric precision, 0 for other types.</param>
/// <param name="Scale">Numeric scale or fractional seconds, 0 for other types.</param>
/// <param name="Collation">Null when the type has none.</param>
/// <param name="IsNullable">True when the column allows NULL.</param>
/// <param name="IsIndexed">In the key or include list of any index.</param>
/// <param name="IsKey">Part of the primary key or of a foreign key on either side, which blocks most ALTER COLUMNs.</param>
/// <param name="IsSpecial">Computed, sparse, encrypted, identity or FILESTREAM.</param>
public sealed record DatabaseColumn(
    string Name,
    string? TypeName,
    int MaxLength,
    int Precision,
    int Scale,
    string? Collation,
    bool IsNullable,
    bool IsIndexed = false,
    bool IsKey = false,
    bool IsSpecial = false);

/// <summary>One existing index.</summary>
/// <param name="Name">Index name, which is also the constraint's name when it backs one.</param>
/// <param name="IsConstraint">Backs a PRIMARY KEY or UNIQUE constraint, so DROP CONSTRAINT removes it.</param>
/// <param name="KeyColumns">Key columns in order.</param>
public sealed record DatabaseIndex(string Name, bool IsConstraint, IReadOnlyList<string> KeyColumns);
