using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>
/// ESG008: an added column that SQL Server fills in every existing row under a schema-modification
/// lock. A runtime-constant default is stored only in metadata on Enterprise, Developer and Azure
/// SQL, but not for a nullable column <c>WITH VALUES</c>, for <c>max</c>, <c>xml</c> and CLR types or for <c>NEWID()</c>, and not on Standard,
/// Web and Express. <c>rowversion</c>, <c>IDENTITY</c> and persisted computed columns are written on
/// every edition. The edition is judged only when the database is known.
/// </summary>
public sealed class Esg008AddColumnRewritesRows : IMigrationRule
{
    // Built-in functions that give each row its own value; the others run once per statement.
    private static readonly HashSet<string> PerRowFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "NEWID", "NEWSEQUENTIALID", "CRYPT_GEN_RANDOM",
    };

    public string RuleId => "ESG008";

    public string Title => "Added column rewrites every row";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    private sealed class Visitor(Esg008AddColumnRewritesRows rule, MigrationScript script) : MigrationScriptVisitor
    {
        public List<MigrationFinding> Findings { get; } = [];

        public override void Visit(AlterTableAddTableElementStatement node)
        {
            if (node.Definition is null
                || MigrationScript.IsTemporary(node.SchemaObjectName)
                || script.IsEmptyAt(node.SchemaObjectName, node))
            {
                return;
            }

            foreach (var column in node.Definition.ColumnDefinitions)
            {
                if ((SelfFilled(column) ?? FilledByDefault(column, node.Definition)) is not { } rewrite)
                {
                    continue;
                }

                Findings.Add(new MigrationFinding(
                    rule.RuleId,
                    Severity.Medium,
                    column.StartLine,
                    $"Adding '{MigrationScript.DisplayName(node.SchemaObjectName)}.{column.ColumnIdentifier.Value}' writes a value to every existing row under a schema-modification lock: {rewrite.Reason}.",
                    rewrite.Alternative));
            }
        }

        private static (string Reason, string Alternative)? SelfFilled(ColumnDefinition column)
        {
            const string alternative = "Run it in a low-traffic window after timing it on a copy of the table; on a large table, build a new table and copy rows in batches.";
            if (column.DataType is SqlDataTypeReference { SqlDataTypeOption: SqlDataTypeOption.Rowversion or SqlDataTypeOption.Timestamp })
            {
                return ("each row gets its own rowversion", alternative);
            }

            if (column.IdentityOptions is not null)
            {
                return ("each row gets its own identity value", alternative);
            }

            return column is { ComputedColumnExpression: not null, IsPersisted: true }
                ? ("a persisted computed column is stored in each row", "Add the computed column without PERSISTED; it then changes only metadata and is computed when read.")
                : null;
        }

        private (string Reason, string Alternative)? FilledByDefault(ColumnDefinition column, TableDefinition definition)
        {
            var constraint = column.DefaultConstraint ?? definition.TableConstraints
                .OfType<DefaultConstraintDefinition>()
                .FirstOrDefault(d => string.Equals(d.Column?.Value, column.ColumnIdentifier.Value, StringComparison.OrdinalIgnoreCase));

            // A nullable column stays NULL in existing rows unless WITH VALUES is given. A NOT NULL
            // column without a value fails instead, which ESG001 reports. A primary key implies NOT NULL.
            var isNotNull = column.Constraints.OfType<NullableConstraintDefinition>().Any(c => !c.Nullable)
                || column.Constraints.OfType<UniqueConstraintDefinition>().Any(c => c.IsPrimaryKey)
                || definition.TableConstraints.OfType<UniqueConstraintDefinition>().Any(c => c.IsPrimaryKey
                    && c.Columns.Any(k => string.Equals(MigrationScript.ColumnName(k.Column), column.ColumnIdentifier.Value, StringComparison.OrdinalIgnoreCase)));
            if (constraint?.Expression is null || IsNull(constraint.Expression) || !(isNotNull || constraint.WithValues))
            {
                return null;
            }

            const string backfill = "Add the column as NULL, backfill it in batches, then make it NOT NULL in a later step.";
            if (IsLargeOrClrType(column.DataType))
            {
                return ("SQL Server does this for max, xml and CLR types on every edition",
                    backfill + " For text, a bounded length such as nvarchar(200) avoids the rewrite on Enterprise and Azure SQL.");
            }

            var calls = new PerRowCalls();
            constraint.Expression.Accept(calls);
            if (calls.Found)
            {
                return ("the default is not a runtime constant", backfill);
            }

            // Only NOT NULL columns are documented to keep the default in metadata.
            if (!isNotNull)
            {
                return ("WITH VALUES fills a nullable column in existing rows",
                    "Leave out WITH VALUES, so existing rows stay NULL, and backfill them in batches.");
            }

            return script.Options.Database is { AddsConstantDefaultsInMetadata: false }
                ? ("the edition of the connected server does not keep such defaults in metadata", backfill + " Enterprise and Azure SQL do not need this.")
                : null;
        }
    }

    private static bool IsLargeOrClrType(DataTypeReference? type) => type switch
    {
        SqlDataTypeReference sql => sql.Parameters is [MaxLiteral]
            || sql.SqlDataTypeOption is SqlDataTypeOption.Text or SqlDataTypeOption.NText or SqlDataTypeOption.Image,
        XmlDataTypeReference => true,
        UserDataTypeReference user => user.Name?.BaseIdentifier?.Value?.ToUpperInvariant() is "GEOGRAPHY" or "GEOMETRY" or "HIERARCHYID",
        _ => false,
    };

    private static bool IsNull(ScalarExpression expression) => expression switch
    {
        NullLiteral => true,
        ParenthesisExpression parenthesis => IsNull(parenthesis.Expression),
        _ => false,
    };

    private sealed class PerRowCalls : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        // A name with a schema (dbo.NextCode()) is a user-defined function, which runs per row.
        public override void Visit(FunctionCall node) =>
            Found |= node.CallTarget is not null || PerRowFunctions.Contains(node.FunctionName.Value);

        public override void Visit(NextValueForExpression node) => Found = true;
    }
}
