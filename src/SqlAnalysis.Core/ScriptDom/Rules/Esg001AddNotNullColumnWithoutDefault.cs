using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>
/// ESG001: <c>ALTER TABLE ... ADD col ... NOT NULL</c> without a DEFAULT. On a table with rows this
/// fails outright; with a hand-written backfill it takes a schema-modification lock for the whole update.
/// </summary>
public sealed class Esg001AddNotNullColumnWithoutDefault : IMigrationRule
{
    public string RuleId => "ESG001";

    public string Title => "NOT NULL column added without a default";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    // SQL Server generates rowversion (alias: timestamp) values for existing rows, e.g. EF Core concurrency tokens.
    private static bool IsRowVersion(DataTypeReference? type) =>
        type is SqlDataTypeReference { SqlDataTypeOption: SqlDataTypeOption.Rowversion or SqlDataTypeOption.Timestamp };

    // DEFAULT NULL / DEFAULT (NULL) cannot fill a NOT NULL column.
    private static bool FillsRows(DefaultConstraintDefinition? constraint) => constraint?.Expression switch
    {
        null => false,
        var expression => !IsNull(expression),
    };

    private static bool IsNull(ScalarExpression expression) => expression switch
    {
        NullLiteral => true,
        ParenthesisExpression parenthesis => IsNull(parenthesis.Expression),
        _ => false,
    };

    private sealed class Visitor(Esg001AddNotNullColumnWithoutDefault rule, MigrationScript script) : MigrationScriptVisitor
    {
        public List<MigrationFinding> Findings { get; } = [];

        public override void Visit(AlterTableAddTableElementStatement node)
        {
            if (node.Definition is null || script.IsEmptyAt(node.SchemaObjectName, node))
            {
                return;
            }

            // A default can also be declared table-level: ADD c INT NOT NULL, CONSTRAINT DF DEFAULT 0 FOR c.
            var tableLevelDefaults = node.Definition.TableConstraints
                .OfType<DefaultConstraintDefinition>()
                .Where(d => d.Column is not null && FillsRows(d))
                .Select(d => d.Column.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var column in node.Definition.ColumnDefinitions)
            {
                var isNotNull = column.Constraints.OfType<NullableConstraintDefinition>().Any(c => !c.Nullable);
                var fillsItself = FillsRows(column.DefaultConstraint)
                    || tableLevelDefaults.Contains(column.ColumnIdentifier.Value)
                    || column.IdentityOptions is not null
                    || column.ComputedColumnExpression is not null
                    || IsRowVersion(column.DataType);
                if (!isNotNull || fillsItself)
                {
                    continue;
                }

                var table = MigrationScript.DisplayName(node.SchemaObjectName);
                Findings.Add(new MigrationFinding(
                    rule.RuleId,
                    Severity.High,
                    column.StartLine,
                    $"Column '{column.ColumnIdentifier.Value}' is added to '{table}' as NOT NULL without a DEFAULT: this fails if the table has rows.",
                    "Add the column as NULL, backfill it in batches, then ALTER it to NOT NULL; or add it WITH a runtime-constant DEFAULT (metadata-only on SQL Server 2012+ Enterprise and Azure SQL)."));
            }
        }
    }
}
