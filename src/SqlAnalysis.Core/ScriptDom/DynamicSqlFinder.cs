using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>A dynamic SQL call found in a script.</summary>
/// <param name="Line">Line of the <c>EXEC</c> statement.</param>
/// <param name="Sql">The SQL text when it is a constant string; null when built from variables.</param>
/// <param name="InTransaction">Whether the call may run inside an open transaction.</param>
public sealed record DynamicSql(int Line, string? Sql, bool InTransaction);

/// <summary>
/// Finds <c>EXEC('...')</c> and <c>EXEC sp_executesql N'...'</c> calls. ScriptDom keeps their SQL as
/// string literals, so rules never see it unless the analyzer parses it separately. EF Core
/// idempotent scripts wrap some statements this way.
/// </summary>
internal sealed class DynamicSqlFinder(int initialTransactionDepth) : ExecutionPathVisitor(initialTransactionDepth)
{
    private readonly List<DynamicSql> _found = [];

    public static IReadOnlyList<DynamicSql> Find(MigrationScript script)
    {
        var finder = new DynamicSqlFinder(script.Options.AssumeImplicitTransaction ? 1 : 0);
        script.Script.Accept(finder);
        return finder._found;
    }

    public override void Visit(ExecuteStatement node)
    {
        switch (node.ExecuteSpecification?.ExecutableEntity)
        {
            case ExecutableStringList list:
                Add(node, list.Strings.All(s => s is StringLiteral)
                    ? string.Concat(list.Strings.Cast<StringLiteral>().Select(s => s.Value))
                    : null);
                break;

            case ExecutableProcedureReference procedure when IsSpExecuteSql(procedure):
                Add(node, procedure.Parameters.FirstOrDefault()?.ParameterValue is StringLiteral literal ? literal.Value : null);
                break;
        }
    }

    private void Add(TSqlFragment node, string? sql) => _found.Add(new DynamicSql(node.StartLine, sql, InTransaction));

    private static bool IsSpExecuteSql(ExecutableProcedureReference procedure) =>
        string.Equals(
            procedure.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value,
            "sp_executesql",
            StringComparison.OrdinalIgnoreCase);
}
