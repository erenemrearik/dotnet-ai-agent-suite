using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>
/// ESG005: a foreign key whose columns are not the leading key columns of any index created in the
/// script or already in the database, when that is known. Without one, every DELETE/UPDATE on the
/// referenced table scans the referencing table.
/// </summary>
public sealed class Esg005ForeignKeyWithoutIndex : IMigrationRule
{
    public string RuleId => "ESG005";

    public string Title => "Foreign key without a supporting index";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    private sealed class Visitor(Esg005ForeignKeyWithoutIndex rule, MigrationScript script) : ExecutionPathVisitor
    {
        public List<MigrationFinding> Findings { get; } = [];

        /// <summary>
        /// True when an unfiltered, still-enabled index on <paramref name="table"/> starts with exactly the
        /// FK columns (any order) and is created on every path that creates the FK: unconditionally, or
        /// in the same IF/WHILE branch. A filtered index cannot serve lookups outside its predicate.
        /// </summary>
        private bool IsCovered(string table, List<string> fkColumns) =>
            script.IndexesCreatedInScript.Any(index =>
                index.Table == table
                && !index.IsFiltered
                && IsVisibleFromHere(index.Scope)
                && StartsWith(index.KeyColumns, fkColumns));

        private static bool StartsWith(IReadOnlyList<string> keyColumns, List<string> fkColumns) =>
            keyColumns.Count >= fkColumns.Count
            && keyColumns.Take(fkColumns.Count).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(fkColumns);

        public override void Visit(CreateTableStatement node) => CheckDefinition(node.SchemaObjectName, node.Definition, alter: null);

        public override void Visit(AlterTableAddTableElementStatement node) => CheckDefinition(node.SchemaObjectName, node.Definition, node);

        // FKs appear table-level (CONSTRAINT FK FOREIGN KEY (cols) ...) or inline on a column (col int REFERENCES T).
        // Only an ALTER TABLE can find indexes that already exist.
        private void CheckDefinition(SchemaObjectName table, TableDefinition? definition, AlterTableStatement? alter)
        {
            if (definition is null)
            {
                return;
            }

            foreach (var fk in definition.TableConstraints.OfType<ForeignKeyConstraintDefinition>())
            {
                Check(table, fk, fk.Columns.Select(c => c.Value.ToLowerInvariant()).ToList(), alter);
            }

            foreach (var column in definition.ColumnDefinitions)
            {
                foreach (var fk in column.Constraints.OfType<ForeignKeyConstraintDefinition>())
                {
                    Check(table, fk, [column.ColumnIdentifier.Value.ToLowerInvariant()], alter);
                }
            }
        }

        private void Check(SchemaObjectName tableName, ForeignKeyConstraintDefinition fk, List<string> columns, AlterTableStatement? alter)
        {
            if (columns.Count == 0
                || IsCovered(MigrationScript.TableName(tableName), columns)
                || (alter is not null && script.DatabaseIndexesAt(tableName, columns, alter).Any(index => StartsWith(index.KeyColumns, columns))))
            {
                return;
            }

            var table = MigrationScript.DisplayName(tableName);
            var name = fk.ConstraintIdentifier?.Value ?? "(unnamed)";
            Findings.Add(new MigrationFinding(
                rule.RuleId,
                Severity.Medium,
                fk.StartLine,
                $"Foreign key '{name}' on '{table}' ({string.Join(", ", columns)}) has no index in this script starting with those columns: deletes/updates on '{MigrationScript.DisplayName(fk.ReferenceTableName)}' will scan '{table}'.",
                $"Create an index on '{table}' ({string.Join(", ", columns)}) in the same migration, unless one already exists in the database."));
        }
    }
}
