using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Schema;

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

    /// <summary>
    /// The current state of the database the script will run on, or null to judge the script alone.
    /// </summary>
    public MigrationDatabase? Database { get; init; }

    /// <summary>For SQL inside EXEC: the outer script may have made added columns NOT NULL by default.</summary>
    internal bool AddsNotNullByDefault { get; init; }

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
/// after its <c>CREATE TABLE</c> and inside every <c>IF</c>/<c>WHILE</c>/<c>TRY</c>/<c>CATCH</c>
/// block the creation is in (EF Core idempotent scripts guard every migration, and an applied
/// migration's table already exists), before a <c>DROP TABLE</c> or any <c>EXEC</c> (which may
/// rename or replace it), and before anything writes rows into it. The name must be written
/// exactly as in the <c>CREATE TABLE</c>, schema (or its absence) and case included: an unqualified
/// name follows the caller's default schema, and the database collation may be case-sensitive.
/// A script with <c>ROLLBACK</c> or <c>GOTO</c> trusts no creation, since either can undo or skip
/// one (EF Core scripts use neither).
/// </summary>
public sealed class MigrationScript
{
    private readonly Dictionary<string, List<TableFacts>> _tables;
    private readonly List<int> _useStatements;

    // Null when no existing table is known: nothing then asks whether a fact still holds.
    private readonly SchemaChanges? _changes;

    private MigrationScript(TSqlScript script, MigrationAuditOptions options, FactCollector facts)
    {
        Script = script;
        Options = options;
        _tables = facts.HasRollbackOrGoto ? [] : facts.Tables;
        _useStatements = facts.UseStatements;
        IndexesCreatedInScript = facts.Indexes;
        AddsNotNullByDefault = options.AddsNotNullByDefault || facts.SetsNotNullByDefault;
        _changes = options.Database is { Tables.Count: > 0 } ? SchemaChanges.Find(script) : null;
    }

    /// <summary>
    /// True when the script has a SET that makes columns without NULL or NOT NULL not nullable. Where
    /// it is in the script is ignored, so a column is rather reported than missed.
    /// </summary>
    internal bool AddsNotNullByDefault { get; }

    /// <summary>
    /// Whether an added column is NOT NULL: written so, implied by a primary key, or possibly by a
    /// session setting when neither NULL nor NOT NULL is written.
    /// </summary>
    internal bool IsAddedNotNull(ColumnDefinition column, TableDefinition definition)
    {
        var written = column.Constraints.OfType<NullableConstraintDefinition>().FirstOrDefault();
        if (written is not null)
        {
            return !written.Nullable;
        }

        return AddsNotNullByDefault
            || column.Constraints.OfType<UniqueConstraintDefinition>().Any(c => c.IsPrimaryKey)
            || definition.TableConstraints.OfType<UniqueConstraintDefinition>().Any(c => c.IsPrimaryKey
                && c.Columns.Any(k => string.Equals(ColumnName(k.Column), column.ColumnIdentifier.Value, StringComparison.OrdinalIgnoreCase)));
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

    /// <summary>True when the script certainly created <paramref name="table"/> before <paramref name="at"/> runs.</summary>
    public bool IsCreatedBefore(SchemaObjectName table, TSqlFragment at)
    {
        ArgumentNullException.ThrowIfNull(at);
        return CreatedFacts(table, at) is not null;
    }

    /// <summary>True when <paramref name="table"/> was created by the script and holds no rows yet at <paramref name="at"/>.</summary>
    public bool IsEmptyAt(SchemaObjectName table, TSqlFragment at)
    {
        ArgumentNullException.ThrowIfNull(at);
        return CreatedFacts(table, at) is { } facts
            && (facts.FirstWriteAt is null || facts.FirstWriteAt > at.StartOffset);
    }

    // The latest creation that certainly ran before this statement and that the name, written
    // exactly as here, still refers to.
    private TableFacts? CreatedFacts(SchemaObjectName table, TSqlFragment at)
    {
        ArgumentNullException.ThrowIfNull(table);
        var offset = at.StartOffset;
        return _tables.TryGetValue(TableName(table), out var creations)
            ? creations.LastOrDefault(facts =>
                facts.CreatedAt < offset
                && facts.Blocks.All(block => block.Start <= offset && offset < block.End)
                && (facts.EndedAt is null || facts.EndedAt >= offset)
                && string.Equals(facts.WrittenQualifiers, Qualifiers(table), StringComparison.Ordinal)
                && string.Equals(facts.WrittenName, table.BaseIdentifier.Value, StringComparison.Ordinal)
                && !DatabaseChangedBetween(facts.CreatedAt, offset))
            : null;
    }

    /// <summary>
    /// The existing table <paramref name="table"/> names when <paramref name="at"/> runs, or null when
    /// no database was read or an earlier statement may have changed what the name means.
    /// </summary>
    public DatabaseTable? DatabaseTableAt(SchemaObjectName table, TSqlFragment at)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(at);
        return _changes?.TableIsUntouched(table, at.StartOffset) == true
            ? Options.Database?.Find(table)
            : null;
    }

    /// <summary>The existing column, or null when it is unknown or an earlier statement may have changed it.</summary>
    public DatabaseColumn? DatabaseColumnAt(SchemaObjectName table, string column, TSqlFragment at) =>
        DatabaseTableAt(table, at) is { IsPlainRowstore: true } existing
        && _changes?.ColumnIsUntouched(table, column, at.StartOffset) == true
            ? existing.FindColumn(column, Options.Database?.Collation)
            : null;

    /// <summary>
    /// True when an existing index that the script does not drop or disable anywhere starts with exactly
    /// <paramref name="columns"/>, in any order. False when one of them is missing, is added by the
    /// script or could mean two columns.
    /// </summary>
    public bool HasDatabaseIndexOn(SchemaObjectName table, IReadOnlyCollection<string> columns, TSqlFragment at)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (_changes is not { } changes || DatabaseTableAt(table, at) is not { } existing)
        {
            return false;
        }

        // The catalog's own spelling, so key columns can be compared exactly.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            if (changes.AddsColumn(table, column) || existing.FindColumn(column, Options.Database?.Collation) is not { } found)
            {
                return false;
            }

            names.Add(found.Name);
        }

        return existing.Indexes.Any(index => changes.KeepsIndex(existing.Name, index)
            && index.KeyColumns.Count >= names.Count
            && names.SetEquals(index.KeyColumns.Take(names.Count)));
    }

    private static string Qualifiers(SchemaObjectName name) =>
        $"{name.ServerIdentifier?.Value}.{name.DatabaseIdentifier?.Value}.{name.SchemaIdentifier?.Value}";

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

    private sealed class TableFacts(int createdAt, SchemaObjectName name, IReadOnlyList<(int Start, int End)> blocks)
    {
        public int CreatedAt { get; } = createdAt;

        /// <summary>Server, database and schema exactly as written in CREATE TABLE (empty parts when left out).</summary>
        public string WrittenQualifiers { get; } = Qualifiers(name);

        /// <summary>The table name exactly as written in CREATE TABLE.</summary>
        public string WrittenName { get; } = name.BaseIdentifier.Value;

        /// <summary>The IF/WHILE/TRY/CATCH blocks the CREATE TABLE is in; it only holds inside all of them.</summary>
        public IReadOnlyList<(int Start, int End)> Blocks { get; } = blocks;

        public int? FirstWriteAt { get; set; }

        /// <summary>Where the name may stop meaning this table (DROP TABLE, which still acts on it, EXEC, ...).</summary>
        public int? EndedAt { get; set; }
    }

    private sealed class FactCollector : ExecutionPathVisitor
    {
        /// <summary>Every CREATE TABLE per normalised name, in script order.</summary>
        public Dictionary<string, List<TableFacts>> Tables { get; } = new(StringComparer.Ordinal);

        // Creations whose name may still mean them, by bare table name in any schema (an
        // unqualified name follows the caller's default schema, which may not be dbo).
        private readonly Dictionary<string, List<TableFacts>> _live = new(StringComparer.OrdinalIgnoreCase);

        // Whether the statement being visited has CTEs, through which it may write to any table.
        private bool _statementHasCtes;

        public bool HasRollbackOrGoto { get; private set; }

        public override void Visit(StatementWithCtesAndXmlNamespaces node) =>
            _statementHasCtes = node?.WithCtesAndXmlNamespaces?.CommonTableExpressions.Count > 0;

        public List<ScriptIndex> Indexes { get; } = [];

        public List<int> UseStatements { get; } = [];

        public override void Visit(UseStatement node) => UseStatements.Add(node.StartOffset);

        public bool SetsNotNullByDefault { get; private set; }

        public override void Visit(PredicateSetStatement node) =>
            SetsNotNullByDefault |= node.IsOn
                ? node.Options.HasFlag(SetOptions.AnsiNullDfltOff)
                : (node.Options & (SetOptions.AnsiNullDfltOn | SetOptions.AnsiDefaults)) != 0;

        public override void Visit(RollbackTransactionStatement node)
        {
            base.Visit(node);
            HasRollbackOrGoto = true;
        }

        public override void Visit(GoToStatement node) => HasRollbackOrGoto = true;

        // A CREATE TABLE inside IF/WHILE/TRY/CATCH may not run or may fail (EF idempotent scripts
        // guard each migration with IF NOT EXISTS (... __EFMigrationsHistory ...)), so it only
        // proves the table is new for statements inside the same blocks.
        public override void Visit(CreateTableStatement node)
        {
            var table = TableName(node.SchemaObjectName);
            var blocks = EnclosingBlocks.Select(b => (b.StartOffset, b.StartOffset + b.FragmentLength)).ToList();
            if (!Tables.TryGetValue(table, out var creations))
            {
                Tables[table] = creations = [];
            }

            var facts = new TableFacts(node.StartOffset, node.SchemaObjectName, blocks);
            creations.Add(facts);
            if (!_live.TryGetValue(facts.WrittenName, out var live))
            {
                _live[facts.WrittenName] = live = [];
            }

            live.Add(facts);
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

        // DROP TABLE acts on the created table, but afterwards the name may mean a different one.
        // Any schema counts: an unqualified CREATE may have used a default schema other than dbo.
        public override void Visit(DropTableStatement node)
        {
            ArgumentNullException.ThrowIfNull(node);
            foreach (var name in node.Objects)
            {
                if (_live.Remove(name.BaseIdentifier.Value, out var creations))
                {
                    foreach (var facts in creations)
                    {
                        facts.EndedAt ??= node.StartOffset;
                    }
                }
            }
        }

        // EXEC of a procedure or dynamic SQL can write anywhere and rename anything (sp_rename): stop
        // treating any created table as empty, or as the table its name now refers to.
        public override void Visit(ExecuteStatement node) => ForgetAll(node.StartOffset);

        // ALTER SCHEMA ... TRANSFER can move another table into a created table's name.
        public override void Visit(AlterSchemaStatement node) => ForgetAll(node.StartOffset);

        // SWITCH moves rows (a whole partition) between tables, including into a created one.
        public override void Visit(AlterTableSwitchStatement node) => ForgetAll(node.StartOffset);

        // EXECUTE AS and REVERT change the default schema that unqualified names resolve in.
        public override void Visit(ExecuteAsStatement node) => ForgetAll(node.StartOffset);

        public override void Visit(RevertStatement node) => ForgetAll(node.StartOffset);

        private void ForgetAll(int offset)
        {
            foreach (var facts in _live.Values.SelectMany(list => list))
            {
                facts.FirstWriteAt ??= offset;
                facts.EndedAt ??= offset;
            }

            _live.Clear();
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

        // A write counts for every created table with that name in any schema, and for every
        // created table when the statement has CTEs (the target may be a CTE over one of them).
        private void RecordWrite(SchemaObjectName? name, int offset)
        {
            var written = _statementHasCtes
                ? _live.Values.SelectMany(list => list)
                : name?.BaseIdentifier?.Value is { } table && _live.TryGetValue(table, out var list) ? list : [];
            foreach (var facts in written)
            {
                facts.FirstWriteAt ??= offset;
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
