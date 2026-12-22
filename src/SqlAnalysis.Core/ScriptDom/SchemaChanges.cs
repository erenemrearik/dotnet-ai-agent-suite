using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Schema;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>
/// Where a script changes tables, columns and indexes, so facts read from the database before the
/// script runs are only used for statements they still hold for. Names are compared without their
/// schema and ignoring case: treating two tables as one only costs a finding that could have been
/// dropped. A non-ASCII name may equal another spelling under the database's collation (Résumé and
/// Resume when accents are ignored), so it counts as any name.
/// </summary>
internal sealed class SchemaChanges : MigrationScriptVisitor
{
    private readonly HashSet<int> _constraintDrops;
    private readonly Dictionary<string, int> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Table, string Column), int> _columns = [];
    private readonly HashSet<(string Table, string Column)> _addedColumns = [];

    // Index names are unique only within their table.
    private readonly HashSet<(string Table, string Index)> _removedIndexes = [];
    private readonly HashSet<string> _tablesWithoutIndexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(int Start, int End)> _loops = [];
    private readonly int _depth;

    // System procedures EF Core calls that never drop or rename an index.
    private static readonly HashSet<string> IndexKeepingProcedures = new(StringComparer.OrdinalIgnoreCase)
    {
        "sp_addextendedproperty", "sp_updateextendedproperty", "sp_dropextendedproperty",
    };

    // Where anything may change: a procedure call, dynamic SQL, another database or another user.
    private int _everythingAt = int.MaxValue;
    private int _firstChangeAt = int.MaxValue;
    private bool _removesAnyConstraint;
    private bool _removesAnyIndex;
    private bool _renames;

    private SchemaChanges(HashSet<int> constraintDrops, int depth)
    {
        _constraintDrops = constraintDrops;
        _depth = depth;
    }

    public static SchemaChanges Find(TSqlScript script) => Find(script, depth: 0);

    private static SchemaChanges Find(TSqlScript script, int depth)
    {
        var changes = new SchemaChanges(DynamicSqlFinder.FindConstraintDrops(script), depth);
        script.Accept(changes);
        return changes;
    }

    public bool TableIsUntouched(SchemaObjectName table, int offset) =>
        !MigrationScript.IsTemporary(table)
        && _everythingAt >= offset
        && _tables.GetValueOrDefault(table.BaseIdentifier.Value, int.MaxValue) >= offset
        && (Ascii.IsValid(table.BaseIdentifier.Value) || _firstChangeAt >= offset)
        // In a loop, a later statement has run before an earlier one.
        && !_loops.Exists(loop => loop.Start <= offset && offset < loop.End);

    public bool ColumnIsUntouched(SchemaObjectName table, string column, int offset) =>
        _columns.GetValueOrDefault(Key(table, column), int.MaxValue) >= offset
        && (Ascii.IsValid(column) || _firstChangeAt >= offset);

    /// <summary>
    /// True when the script adds the column, so no existing index has it: an existing column of that
    /// name was dropped first or differs by case.
    /// </summary>
    public bool AddsColumn(SchemaObjectName table, string column) => _addedColumns.Contains(Key(table, column));

    /// <summary>False when the script drops or disables the index anywhere: afterwards it supports nothing.</summary>
    public bool KeepsIndex(string table, DatabaseIndex index) =>
        !_removesAnyIndex
        // After sp_rename, a removed name may be this index's or its table's new name.
        && !((_renames || !Ascii.IsValid(table) || !Ascii.IsValid(index.Name))
            && (_removedIndexes.Count > 0 || _tablesWithoutIndexes.Count > 0))
        && !_tablesWithoutIndexes.Contains(table)
        && !_removedIndexes.Contains(Key(table, index.Name))
        && !(index.IsConstraint && _removesAnyConstraint);

    public override void ExplicitVisit(WhileStatement node)
    {
        _loops.Add((node.StartOffset, node.StartOffset + node.FragmentLength));
        base.ExplicitVisit(node);
    }

    // A jump can run any statement after any other.
    public override void Visit(GoToStatement node) => _everythingAt = -1;

    public override void Visit(ExecuteStatement node)
    {
        if (_constraintDrops.Contains(node.StartOffset))
        {
            // The name comes from a variable, so it may be any constraint, a unique one included.
            _removesAnyConstraint = true;
        }
        else
        {
            ChangeEverything(node);
            RemoveIndexesIn(node);
        }
    }

    // ChangeEverything only covers later statements, but an index dropped later supports nothing either.
    private void RemoveIndexesIn(ExecuteStatement node)
    {
        if (DynamicSqlFinder.IsDynamicSql(node))
        {
            if (_depth < MigrationSafetyAnalyzer.MaxDynamicSqlDepth
                && DynamicSqlFinder.ConstantSql(node) is { } sql
                && MigrationSafetyAnalyzer.TryParse(sql) is { } script)
            {
                var inner = Find(script, _depth + 1);
                _removedIndexes.UnionWith(inner._removedIndexes);
                _tablesWithoutIndexes.UnionWith(inner._tablesWithoutIndexes);
                _removesAnyConstraint |= inner._removesAnyConstraint;
                _removesAnyIndex |= inner._removesAnyIndex;
                _renames |= inner._renames;
            }
            else
            {
                _removesAnyIndex = true;
            }
        }
        else if (node.ExecuteSpecification?.ExecutableEntity is not ExecutableProcedureReference procedure
            || procedure.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value is not { } name)
        {
            _removesAnyIndex = true;
        }
        else if (string.Equals(name, "sp_rename", StringComparison.OrdinalIgnoreCase))
        {
            _renames = true;
        }
        else
        {
            _removesAnyIndex |= !IndexKeepingProcedures.Contains(name);
        }
    }

    public override void Visit(UseStatement node) => ChangeEverything(node);

    public override void Visit(AlterSchemaStatement node) => ChangeEverything(node);

    public override void Visit(ExecuteAsStatement node) => ChangeEverything(node);

    public override void Visit(RevertStatement node) => ChangeEverything(node);

    public override void Visit(CreateTableStatement node) => ChangeTable(node.SchemaObjectName, node);

    public override void Visit(DropTableStatement node)
    {
        foreach (var name in node.Objects)
        {
            ChangeTable(name, node);
        }
    }

    public override void Visit(AlterTableAlterColumnStatement node) =>
        ChangeColumn(node.SchemaObjectName, node.ColumnIdentifier.Value, node);

    public override void Visit(AlterTableAddTableElementStatement node)
    {
        foreach (var column in node.Definition?.ColumnDefinitions ?? [])
        {
            ChangeColumn(node.SchemaObjectName, column.ColumnIdentifier.Value, node);
            _addedColumns.Add(Key(node.SchemaObjectName, column.ColumnIdentifier.Value));
        }

        // An index added here is not in the facts, and makes allowing NULL on its columns a rebuild.
        if (node.Definition is { } definition && (definition.TableConstraints.Count > 0 || definition.Indexes.Count > 0))
        {
            ChangeKeyColumns(node.SchemaObjectName, node, definition.TableConstraints
                .OfType<UniqueConstraintDefinition>().SelectMany(c => c.Columns)
                .Concat(definition.Indexes.SelectMany(i => i.Columns))
                .Select(c => c.Column)
                .Concat(definition.Indexes.SelectMany(i => i.IncludeColumns)));
            foreach (var column in definition.TableConstraints.OfType<ForeignKeyConstraintDefinition>().SelectMany(f => f.Columns))
            {
                ChangeColumn(node.SchemaObjectName, column.Value, node);
            }
        }
    }

    public override void Visit(AlterTableDropTableElementStatement node)
    {
        foreach (var element in node.AlterTableDropTableElements)
        {
            // In DROP COLUMN a, b the parser may not say which kind b is, so count each name as both.
            if (element.Name is { } name)
            {
                ChangeColumn(node.SchemaObjectName, name.Value, node);
                RemoveIndex(node.SchemaObjectName.BaseIdentifier, name);
            }
        }
    }

    public override void Visit(CreateIndexStatement node)
    {
        // WITH (DROP_EXISTING = ON) replaces the index of that name, maybe with other keys.
        if (node.IndexOptions.Any(o => o.OptionKind == IndexOptionKind.DropExisting))
        {
            RemoveIndex(node.OnName.BaseIdentifier, node.Name);
        }

        ChangeKeyColumns(node.OnName, node, node.Columns.Select(c => c.Column).Concat(node.IncludeColumns));
    }

    // With DROP_EXISTING it can replace a rowstore index of the same name.
    public override void Visit(CreateColumnStoreIndexStatement node)
    {
        ChangeTable(node.OnName, node);
        RemoveIndex(node.OnName.BaseIdentifier, node.Name);
    }

    public override void Visit(DropIndexStatement node)
    {
        foreach (var clause in node.DropIndexClauses)
        {
            switch (clause)
            {
                case DropIndexClause modern:
                    RemoveIndex(modern.Object?.BaseIdentifier, modern.Index);
                    break;
                case BackwardsCompatibleDropIndexClause legacy: // DROP INDEX [schema.]table.index
                    RemoveIndex(legacy.Index?.BaseIdentifier, legacy.Index?.ChildIdentifier);
                    break;
                default:
                    _removesAnyIndex = true;
                    break;
            }
        }
    }

    private void RemoveIndex(Identifier? table, Identifier? index)
    {
        if (table is null || index is null || !Ascii.IsValid(table.Value) || !Ascii.IsValid(index.Value))
        {
            _removesAnyIndex = true;
        }
        else
        {
            _removedIndexes.Add(Key(table.Value, index.Value));
        }
    }

    public override void Visit(AlterIndexStatement node)
    {
        if (node.AlterIndexType != AlterIndexType.Disable)
        {
            return;
        }

        if (node.All)
        {
            _tablesWithoutIndexes.Add(node.OnName.BaseIdentifier.Value);
            _removesAnyIndex |= !Ascii.IsValid(node.OnName.BaseIdentifier.Value);
        }
        else
        {
            RemoveIndex(node.OnName?.BaseIdentifier, node.Name);
        }
    }

    // Statements are visited in script order, so the first offset kept is the earliest.
    private void ChangeEverything(TSqlFragment node) => _everythingAt = Math.Min(_everythingAt, node.StartOffset);

    private void ChangeTable(SchemaObjectName table, TSqlFragment node)
    {
        _tables.TryAdd(table.BaseIdentifier.Value, node.StartOffset);
        NoteChange(node, isAscii: Ascii.IsValid(table.BaseIdentifier.Value));
    }

    private void ChangeColumn(SchemaObjectName table, string column, TSqlFragment node)
    {
        _columns.TryAdd(Key(table, column), node.StartOffset);
        NoteChange(node, isAscii: Ascii.IsValid(table.BaseIdentifier.Value) && Ascii.IsValid(column));
    }

    private void NoteChange(TSqlFragment node, bool isAscii)
    {
        _firstChangeAt = Math.Min(_firstChangeAt, node.StartOffset);
        if (!isAscii)
        {
            ChangeEverything(node);
        }
    }

    private void ChangeKeyColumns(SchemaObjectName table, TSqlFragment node, IEnumerable<ColumnReferenceExpression> columns)
    {
        foreach (var column in columns)
        {
            if (column.MultiPartIdentifier is not null)
            {
                ChangeColumn(table, MigrationScript.ColumnName(column), node);
            }
        }
    }

    private static (string Table, string Name) Key(SchemaObjectName table, string column) => Key(table.BaseIdentifier.Value, column);

    private static (string Table, string Name) Key(string table, string name) => (table.ToUpperInvariant(), name.ToUpperInvariant());
}
