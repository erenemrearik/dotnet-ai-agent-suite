using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>
/// ESG006: <c>UPDATE</c>/<c>DELETE</c> without <c>TOP (n)</c> inside a transaction. A data migration
/// over a large table holds its locks (and grows the log) until the migration commits. Tables the
/// script created earlier are left out: the running application does not use them yet, so their
/// locks block nobody.
/// </summary>
public sealed class Esg006UnbatchedDmlInTransaction : IMigrationRule
{
    public string RuleId => "ESG006";

    public string Title => "Unbatched UPDATE/DELETE inside a transaction";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script, script.Options.AssumeImplicitTransaction ? 1 : 0);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    // Transaction state (branches, loops, savepoints) is tracked by ExecutionPathVisitor.
    private sealed class Visitor(Esg006UnbatchedDmlInTransaction rule, MigrationScript script, int initialDepth)
        : ExecutionPathVisitor(initialDepth)
    {
        public List<MigrationFinding> Findings { get; } = [];

        // Visited before the UPDATE/DELETE specifications inside it, including nested ones such as
        // INSERT ... SELECT FROM (DELETE ... OUTPUT ...).
        private bool _statementHasCtes;

        public override void Visit(StatementWithCtesAndXmlNamespaces node) =>
            _statementHasCtes = node?.WithCtesAndXmlNamespaces?.CommonTableExpressions.Count > 0;

        public override void Visit(UpdateSpecification node) => Check(node, "UPDATE");

        public override void Visit(DeleteSpecification node) => Check(node, "DELETE");

        private void Check(UpdateDeleteSpecificationBase node, string verb)
        {
            // TOP (n) PERCENT still touches a share of the whole table in one statement.
            var isBatched = node.TopRowFilter is { Percent: false };
            if (!InTransaction || isBatched || IsNotInUse(node))
            {
                return;
            }

            var target = node.Target is NamedTableReference named
                ? MigrationScript.DisplayName(named.SchemaObject)
                : "the target table";
            Findings.Add(new MigrationFinding(
                rule.RuleId,
                Severity.Medium,
                node.StartLine,
                $"{verb} on '{target}' runs inside a transaction without TOP (n): on a large table it holds locks and grows the log until the migration commits.",
                $"Move the data change out of the schema migration and run it in batches (WHILE loop with {verb} TOP (5000) ... until @@ROWCOUNT = 0), each batch in its own transaction."));
        }

        // Temporary tables, table variables and tables this script created are not used by the
        // running application, so locking them blocks nobody. With a FROM clause or a CTE the
        // target may be an alias of another table, so a name the script created proves nothing.
        private bool IsNotInUse(UpdateDeleteSpecificationBase node) => node.Target switch
        {
            VariableTableReference => true,
            NamedTableReference named => MigrationScript.IsTemporary(named.SchemaObject)
                || (FromClauseOf(node) is null
                    && !_statementHasCtes
                    && script.IsCreatedBefore(named.SchemaObject, node)),
            _ => false,
        };

        private static FromClause? FromClauseOf(UpdateDeleteSpecificationBase node) => node switch
        {
            UpdateSpecification update => update.FromClause,
            DeleteSpecification delete => delete.FromClause,
            _ => null,
        };
    }
}
