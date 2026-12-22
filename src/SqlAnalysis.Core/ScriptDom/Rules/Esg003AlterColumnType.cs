using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>
/// ESG003: <c>ALTER COLUMN</c> that changes the data type. Unless it only widens a variable-length
/// column, SQL Server rewrites every row under a schema-modification lock; a non-Unicode target
/// type can also silently lose characters (NVARCHAR to VARCHAR). When the current column is known,
/// changes that only touch metadata are not reported.
/// </summary>
public sealed class Esg003AlterColumnType : IMigrationRule
{
    private static readonly HashSet<SqlDataTypeOption> NonUnicodeText =
    [
        SqlDataTypeOption.Char,
        SqlDataTypeOption.VarChar,
        SqlDataTypeOption.Text,
    ];

    public string RuleId => "ESG003";

    public string Title => "Column data type changed";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    private sealed class Visitor(Esg003AlterColumnType rule, MigrationScript script) : MigrationScriptVisitor
    {
        public List<MigrationFinding> Findings { get; } = [];

        public override void Visit(AlterTableAlterColumnStatement node)
        {
            // DataType is null for ALTER COLUMN ... ADD/DROP ROWGUIDCOL, PERSISTED, etc.
            if (node.DataType is null || script.IsEmptyAt(node.SchemaObjectName, node))
            {
                return;
            }

            var table = MigrationScript.DisplayName(node.SchemaObjectName);
            var column = node.ColumnIdentifier.Value;
            var existing = script.DatabaseColumnAt(node.SchemaObjectName, column, node);
            var change = existing is null
                ? ColumnChange.Unknown
                : ColumnChangeClassifier.Classify(node, existing, script.Options.Database?.Collation);
            if (change == ColumnChange.MetadataOnly)
            {
                return;
            }

            var isNonUnicode = node.DataType is SqlDataTypeReference sql && NonUnicodeText.Contains(sql.SqlDataTypeOption);

            var finding = isNonUnicode
                ? new MigrationFinding(
                    rule.RuleId,
                    Severity.High,
                    node.StartLine,
                    $"Column '{table}.{column}' is altered to a non-Unicode type: if it was NVARCHAR/NCHAR, characters outside the code page are lost, and the table is rewritten under a schema lock.",
                    "Add a new column with the target type, backfill and verify it in batches, switch the code over, then drop the old column in a later release.")
                : new MigrationFinding(
                    rule.RuleId,
                    Severity.Medium,
                    node.StartLine,
                    $"Column '{table}.{column}' changes type: unless this only widens a variable-length column, SQL Server rewrites every row under a schema-modification lock.",
                    "Confirm the change is a pure widening (e.g. VARCHAR(50) to VARCHAR(100)); otherwise use a new column plus batched backfill.");

            // Not "safe": an unchanged column usually means the audit reads a database that already
            // has this migration, while the target still has the old type. Judge the script alone.
            Findings.Add(change == ColumnChange.None
                ? finding with
                {
                    Message = finding.Message + " The connected database already has this definition, so the migration may already be applied there and the previous type is unknown.",
                }
                : finding);
        }
    }
}
