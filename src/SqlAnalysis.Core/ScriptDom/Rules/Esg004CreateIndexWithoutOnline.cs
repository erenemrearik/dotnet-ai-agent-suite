using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>ESG004: <c>CREATE INDEX</c> on an existing table without <c>ONLINE = ON</c> blocks writes while it builds.</summary>
public sealed class Esg004CreateIndexWithoutOnline : IMigrationRule
{
    public string RuleId => "ESG004";

    public string Title => "Index created without ONLINE = ON";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    private sealed class Visitor(Esg004CreateIndexWithoutOnline rule, MigrationScript script) : MigrationScriptVisitor
    {
        public List<MigrationFinding> Findings { get; } = [];

        public override void Visit(CreateIndexStatement node)
        {
            if (script.IsEmptyAt(node.OnName, node) || MigrationScript.IsTemporary(node.OnName))
            {
                return;
            }

            var isOnline = node.IndexOptions.OfType<OnlineIndexOption>().Any(o => o.OptionState == OptionState.On);
            if (isOnline)
            {
                return;
            }

            Findings.Add(new MigrationFinding(
                rule.RuleId,
                Severity.Medium,
                node.StartLine,
                $"Index '{node.Name.Value}' on '{MigrationScript.DisplayName(node.OnName)}' is built offline: writes to the table are blocked until it finishes.",
                "Add WITH (ONLINE = ON) on Enterprise/Developer editions and Azure SQL (EF Core: .IsCreatedOnline()); on Standard edition schedule it in a maintenance window."));
        }
    }
}
