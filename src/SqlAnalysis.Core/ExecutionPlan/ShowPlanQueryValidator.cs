using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.ExecutionPlan;

/// <summary>
/// Decides whether SQL may be sent to a server for its estimated plan. SHOWPLAN_XML compiles
/// without executing, but the check is a second wall: only one batch of SELECT and DECLARE
/// statements passes, so nothing can turn SHOWPLAN off, change data or reach another server.
/// </summary>
internal static class ShowPlanQueryValidator
{
    /// <summary>Returns why <paramref name="sql"/> must not be sent, or null when it is safe.</summary>
    public static string? FindProblem(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return "The query is empty.";
        }

        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(sql);
        var fragment = (TSqlScript)parser.Parse(reader, out var errors);
        if (errors.Count > 0)
        {
            var error = errors[0];
            return $"The query could not be parsed (line {error.Line}): {error.Message}";
        }

        // A trailing GO adds no batch, but SqlCommand would send it to the server, which rejects it.
        if (fragment.Batches.Count != 1 || fragment.ScriptTokenStream.Any(t => t.TokenType == TSqlTokenType.Go))
        {
            return "Send exactly one batch; GO separators are not allowed.";
        }

        var statements = fragment.Batches[0].Statements;
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case SelectStatement { Into: not null }:
                    return $"SELECT ... INTO creates a table (line {statement.StartLine}); remove the INTO clause.";
                case SelectStatement or DeclareVariableStatement:
                    continue;
                case ExecuteStatement:
                    return $"EXEC is not allowed (line {statement.StartLine}). SQL Server returns no plan for "
                        + "sp_executesql under SHOWPLAN; send the statement with DECLARE lines instead, "
                        + "as EF Core's ToQueryString() writes it.";
                default:
                    return $"Only SELECT and DECLARE statements can be analysed; found "
                        + $"{statement.GetType().Name.Replace("Statement", string.Empty, StringComparison.Ordinal)} "
                        + $"at line {statement.StartLine}.";
            }
        }

        if (!statements.OfType<SelectStatement>().Any())
        {
            return "The query has no SELECT statement to analyse.";
        }

        var remote = new RemoteAccessFinder();
        fragment.Accept(remote);
        return remote.Problem;
    }

    /// <summary>Finds anything that would make the server contact another data source while compiling.</summary>
    private sealed class RemoteAccessFinder : TSqlFragmentVisitor
    {
        public string? Problem { get; private set; }

        public override void Visit(SchemaObjectName node)
        {
            if (node.ServerIdentifier is not null)
            {
                Report(node, "Linked-server (four-part) names are not allowed");
            }
        }

        public override void Visit(OpenRowsetTableReference node) => Report(node, "OPENROWSET is not allowed");

        public override void Visit(BulkOpenRowset node) => Report(node, "OPENROWSET(BULK ...) is not allowed");

        public override void Visit(InternalOpenRowset node) => Report(node, "OPENROWSET is not allowed");

        public override void Visit(OpenRowsetCosmos node) => Report(node, "OPENROWSET is not allowed");

        public override void Visit(OpenQueryTableReference node) => Report(node, "OPENQUERY is not allowed");

        public override void Visit(AdHocTableReference node) => Report(node, "OPENDATASOURCE is not allowed");

        private void Report(TSqlFragment node, string message) =>
            Problem ??= $"{message} (line {node.StartLine}).";
    }
}
