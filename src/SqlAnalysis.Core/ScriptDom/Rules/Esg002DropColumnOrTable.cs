using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>ESG002: <c>DROP COLUMN</c> or <c>DROP TABLE</c> permanently deletes data.</summary>
public sealed class Esg002DropColumnOrTable : IMigrationRule
{
    private const string Alternative =
        "Use expand/contract: ship a release that no longer reads or writes it, back the data up, and drop it in a later migration.";

    public string RuleId => "ESG002";

    public string Title => "Column or table dropped";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    private sealed class Visitor(Esg002DropColumnOrTable rule, MigrationScript script) : MigrationScriptVisitor
    {
        public List<MigrationFinding> Findings { get; } = [];

        public override void Visit(AlterTableDropTableElementStatement node)
        {
            if (script.IsCreatedBefore(node.SchemaObjectName, node) || MigrationScript.IsTemporary(node.SchemaObjectName))
            {
                return;
            }

            var table = MigrationScript.DisplayName(node.SchemaObjectName);
            foreach (var element in node.AlterTableDropTableElements.Where(e => e.TableElementType == TableElementType.Column))
            {
                Findings.Add(new MigrationFinding(
                    rule.RuleId,
                    Severity.Critical,
                    element.StartLine,
                    $"Dropping column '{element.Name.Value}' from '{table}' permanently deletes its data and breaks any deployed code still using it.",
                    Alternative));
            }
        }

        public override void Visit(DropTableStatement node)
        {
            foreach (var name in node.Objects)
            {
                if (MigrationScript.IsTemporary(name) || script.IsCreatedBefore(name, node))
                {
                    continue;
                }

                Findings.Add(new MigrationFinding(
                    rule.RuleId,
                    Severity.Critical,
                    name.StartLine,
                    $"Dropping table '{MigrationScript.DisplayName(name)}' permanently deletes all of its rows.",
                    Alternative));
            }
        }
    }
}
