using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>Options that change how a migration script is interpreted.</summary>
public sealed record MigrationAuditOptions
{
    /// <summary>Maximum findings returned; the rest are dropped and the result marked truncated.</summary>
    public int MaxFindings { get; init; } = 25;

    /// <summary>
    /// Treat the whole script as running inside a transaction even without an explicit
    /// <c>BEGIN TRANSACTION</c> (true for <c>dotnet ef database update</c>, which wraps each migration).
    /// </summary>
    public bool AssumeImplicitTransaction { get; init; }

    public static MigrationAuditOptions Default { get; } = new();
}

/// <summary>An index (or PK/unique constraint) the script creates and does not drop again, used to check FK coverage.</summary>
/// <param name="Table">Normalised table name, see <see cref="MigrationScript.TableName"/>.</param>
/// <param name="Name">Index or constraint name, lower case; null when unnamed.</param>
/// <param name="KeyColumns">Key columns in index order, lower case.</param>
/// <param name="IsFiltered">Filtered indexes (<c>WHERE ...</c>) cannot serve every FK lookup.</param>
/// <param name="Scope">IF/WHILE branches the index is created in (see <see cref="ExecutionPathVisitor.Scope"/>); empty when unconditional.</param>
public sealed record ScriptIndex(string Table, string? Name, IReadOnlyList<string> KeyColumns, bool IsFiltered, IReadOnlyList<int> Scope);

/// <summary>
/// A parsed migration script plus facts collected once and shared by every rule. Table facts are
/// positional and conservative: a table only counts as new (and empty) for statements that run
/// after a <c>CREATE TABLE</c> outside any <c>IF</c>/<c>WHILE</c> (EF Core idempotent scripts
/// guard every migration, and an applied migration's table already exists) and before anything
/// writes rows into it.
/// </summary>
public sealed class MigrationScript
{
    private readonly Dictionary<string, TableFacts> _tables;
    private readonly List<int> _useStatements;

    private MigrationScript(TSqlScript script, MigrationAuditOptions options, FactCollector facts)
    {
        Script = script;
        Options = options;
        _tables = facts.Tables;
        _useStatements = facts.UseStatements;
        IndexesCreatedInScript = facts.Indexes;
    }

    public TSqlScript Script { get; }

    public MigrationAuditOptions Options { get; }

    public IReadOnlyList<ScriptIndex> IndexesCreatedInScript { get; }

    public static MigrationScript Create(TSqlScript script, MigrationAuditOptions options)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);

        var collector = new FactCollector();
        script.Accept(collector);
        return new MigrationScript(script, options, collector);
    }

    /// <summary>True when the script unconditionally created <paramref name="table"/> before <paramref name="at"/>.</summary>
    public bool IsCreatedBefore(SchemaObjectName table, TSqlFragment at)
    {
        ArgumentNullException.ThrowIfNull(at);
        return _tables.TryGetValue(TableName(table), out var facts)
            && facts.CreatedAt < at.StartOffset
            && !DatabaseChangedBetween(facts.CreatedAt, at.StartOffset);
    }

    /// <summary>True when <paramref name="table"/> was created by the script and holds no rows yet at <paramref name="at"/>.</summary>
    public bool IsEmptyAt(SchemaObjectName table, TSqlFragment at)
    {
        ArgumentNullException.ThrowIfNull(at);
        return _tables.TryGetValue(TableName(table), out var facts)
            && facts.CreatedAt < at.StartOffset
            && !DatabaseChangedBetween(facts.CreatedAt, at.StartOffset)
            && (facts.FirstWriteAt is null || facts.FirstWriteAt > at.StartOffset);
    }

    // After USE, an unqualified name may refer to a different database's table.
    private bool DatabaseChangedBetween(int from, int to) => _useStatements.Exists(offset => offset > from && offset < to);

    /// <summary>
    /// Normalises a table name to <c>[server.][database.]schema.table</c> in lower case; schema
    /// defaults to <c>dbo</c>. Qualifiers are kept so <c>Archive.dbo.Orders</c> never matches <c>dbo.Orders</c>.
    /// </summary>
    public static string TableName(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string?[] parts =
        [
            name.ServerIdentifier?.Value,
            name.DatabaseIdentifier?.Value,
            name.SchemaIdentifier?.Value ?? "dbo",
            name.BaseIdentifier.Value,
        ];
        return string.Join('.', parts.Where(p => p is not null)).ToLowerInvariant();
    }

    /// <summary>Display form of a table name as written in the script, e.g. <c>dbo.Orders</c>.</summary>
    public static string DisplayName(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.SchemaIdentifier is null
            ? name.BaseIdentifier.Value
            : $"{name.SchemaIdentifier.Value}.{name.BaseIdentifier.Value}";
    }

    public static bool IsTemporary(SchemaObjectName? name) =>
        name?.BaseIdentifier?.Value?.StartsWith('#') == true;

    public static string ColumnName(ColumnReferenceExpression column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.MultiPartIdentifier.Identifiers[^1].Value.ToLowerInvariant();
    }

    private sealed class TableFacts(int createdAt)
    {
        public int CreatedAt { get; } = createdAt;

        public int? FirstWriteAt { get; set; }
    }

    private sealed class FactCollector : ExecutionPathVisitor
    {
        public Dictionary<string, TableFacts> Tables { get; } = new(StringComparer.Ordinal);

        public List<ScriptIndex> Indexes { get; } = [];

        public List<int> UseStatements { get; } = [];

        public override void Visit(UseStatement node) => UseStatements.Add(node.StartOffset);

        // Anything under IF/WHILE may not run (EF idempotent scripts guard each migration with
        // IF NOT EXISTS (... __EFMigrationsHistory ...)), so CREATE TABLE there proves nothing.
        public override void Visit(CreateTableStatement node)
        {
            var table = TableName(node.SchemaObjectName);
            if (!IsConditional)
            {
                Tables.TryAdd(table, new TableFacts(node.StartOffset));
            }

            AddDefinitionIndexes(table, node.Definition);
        }

        public override void Visit(AlterTableAddTableElementStatement node) =>
            AddDefinitionIndexes(TableName(node.SchemaObjectName), node.Definition);

        public override void Visit(CreateIndexStatement node) =>
            Indexes.Add(new ScriptIndex(TableName(node.OnName), Lower(node.Name), KeyColumns(node.Columns), node.FilterPredicate is not null, [.. Scope]));

        // A disabled index cannot serve lookups; a later REBUILD is ignored (conservative).
        public override void Visit(AlterIndexStatement node)
        {
            if (node.AlterIndexType != AlterIndexType.Disable)
            {
                return;
            }

            var table = TableName(node.OnName);
            if (node.All)
            {
                Indexes.RemoveAll(i => i.Table == table);
            }
            else
            {
                RemoveIndex(table, Lower(node.Name));
            }
        }

        // EXEC of a procedure or dynamic SQL can write anywhere: stop treating any table as empty.
        public override void Visit(ExecuteStatement node)
        {
            foreach (var facts in Tables.Values.Where(f => f.FirstWriteAt is null))
            {
                facts.FirstWriteAt = node.StartOffset;
            }
        }

        public override void Visit(DropIndexStatement node)
        {
            foreach (var clause in node.DropIndexClauses)
            {
                switch (clause)
                {
                    case DropIndexClause modern when modern.Object is not null:
                        RemoveIndex(TableName(modern.Object), Lower(modern.Index));
                        break;
                    case BackwardsCompatibleDropIndexClause legacy:
                        // DROP INDEX [schema.]table.index
                        var name = legacy.Index;
                        var table = string.Join('.', new[] { name.SchemaIdentifier?.Value ?? "dbo", name.BaseIdentifier.Value }).ToLowerInvariant();
                        RemoveIndex(table, Lower(name.ChildIdentifier));
                        break;
                }
            }
        }

        public override void Visit(AlterTableDropTableElementStatement node)
        {
            var table = TableName(node.SchemaObjectName);
            foreach (var element in node.AlterTableDropTableElements)
            {
                if (element.TableElementType is TableElementType.Constraint or TableElementType.Index or TableElementType.NotSpecified)
                {
                    RemoveIndex(table, Lower(element.Name));
                }
            }
        }

        public override void Visit(InsertSpecification node) => RecordWrite(node.Target, node.StartOffset);

        public override void Visit(MergeSpecification node) => RecordWrite(node.Target, node.StartOffset);

        public override void Visit(OutputIntoClause node) => RecordWrite(node.IntoTable, node.StartOffset);

        public override void Visit(BulkInsertStatement node) => RecordWrite(node.To, node.StartOffset);

        private void RecordWrite(TableReference target, int offset)
        {
            if (target is NamedTableReference named)
            {
                RecordWrite(named.SchemaObject, offset);
            }
        }

        private void RecordWrite(SchemaObjectName? name, int offset)
        {
            if (name is not null && Tables.TryGetValue(TableName(name), out var facts) && facts.FirstWriteAt is null)
            {
                facts.FirstWriteAt = offset;
            }
        }

        // Table-level PK/UNIQUE constraints, column-level PK/UNIQUE (the column is the key) and inline INDEX clauses.
        private void AddDefinitionIndexes(string table, TableDefinition? definition)
        {
            if (definition is null)
            {
                return;
            }

            foreach (var unique in definition.TableConstraints.OfType<UniqueConstraintDefinition>())
            {
                Indexes.Add(new ScriptIndex(table, Lower(unique.ConstraintIdentifier), KeyColumns(unique.Columns), false, [.. Scope]));
            }

            foreach (var column in definition.ColumnDefinitions)
            {
                foreach (var unique in column.Constraints.OfType<UniqueConstraintDefinition>())
                {
                    Indexes.Add(new ScriptIndex(table, Lower(unique.ConstraintIdentifier), [column.ColumnIdentifier.Value.ToLowerInvariant()], false, [.. Scope]));
                }

                if (column.Index is { } inlineIndex)
                {
                    Indexes.Add(new ScriptIndex(table, Lower(inlineIndex.Name), [column.ColumnIdentifier.Value.ToLowerInvariant()], inlineIndex.FilterPredicate is not null, [.. Scope]));
                }
            }

            foreach (var index in definition.Indexes)
            {
                Indexes.Add(new ScriptIndex(table, Lower(index.Name), KeyColumns(index.Columns), index.FilterPredicate is not null, [.. Scope]));
            }
        }

        private void RemoveIndex(string table, string? name)
        {
            if (name is not null)
            {
                Indexes.RemoveAll(i => i.Table == table && i.Name == name);
            }
        }

        private static string? Lower(Identifier? identifier) => identifier?.Value?.ToLowerInvariant();

        private static List<string> KeyColumns(IList<ColumnWithSortOrder> columns) =>
            columns.Select(c => ColumnName(c.Column)).ToList();
    }
}
