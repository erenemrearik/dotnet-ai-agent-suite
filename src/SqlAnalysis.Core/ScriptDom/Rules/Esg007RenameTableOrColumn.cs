using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom.Rules;

/// <summary>
/// ESG007: a table or column renamed with <c>sp_rename</c>, or a table moved to another schema. No
/// data changes, but the application version that is still running uses the old name and fails
/// until the new one is deployed everywhere.
/// </summary>
public sealed class Esg007RenameTableOrColumn : IMigrationRule
{
    private const int MaxShownName = 200;

    // Renaming these does not change how queries name a table or column.
    private static readonly HashSet<string> HarmlessTypes = new(StringComparer.OrdinalIgnoreCase) { "INDEX", "STATISTICS", "USERDATATYPE" };

    public string RuleId => "ESG007";

    public string Title => "Table or column renamed";

    public IEnumerable<MigrationFinding> Evaluate(MigrationScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var visitor = new Visitor(this, script);
        script.Script.Accept(visitor);
        return visitor.Findings;
    }

    private sealed class Visitor(Esg007RenameTableOrColumn rule, MigrationScript script) : MigrationScriptVisitor
    {
        public List<MigrationFinding> Findings { get; } = [];

        public override void Visit(ExecuteStatement node)
        {
            if (node.ExecuteSpecification?.ExecutableEntity is not ExecutableProcedureReference procedure
                || !string.Equals(
                    procedure.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value,
                    "sp_rename",
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var oldName = Argument(procedure, 0, "@objname");
            var newName = Argument(procedure, 1, "@newname");
            var type = Argument(procedure, 2, "@objtype");
            if (type is not null && HarmlessTypes.Contains(type))
            {
                return;
            }

            var isColumn = string.Equals(type, "COLUMN", StringComparison.OrdinalIgnoreCase);
            if (oldName is not null && IsOnNewTable(oldName, isColumn, node))
            {
                return;
            }

            var what = isColumn ? "Column" : "Table or object";
            Add(node, $"{what} '{Shown(oldName)}' is renamed to '{Shown(newName)}'");
        }

        // The arguments are strings of any length, unlike identifiers, and the message must stay short.
        private static string Shown(string? name) => name switch
        {
            null => "(from a variable)",
            { Length: > MaxShownName } => name[..MaxShownName] + "...",
            _ => name,
        };

        public override void Visit(AlterSchemaStatement node)
        {
            if (node.ObjectKind is SecurityObjectKind.NotSpecified or SecurityObjectKind.Object
                && node.ObjectName is { } name && !script.IsCreatedBefore(name, node))
            {
                Add(node, $"'{MigrationScript.DisplayName(name)}' is moved to schema '{node.Name?.Value}'");
            }
        }

        private void Add(TSqlFragment node, string change) => Findings.Add(new MigrationFinding(
            rule.RuleId,
            Severity.High,
            node.StartLine,
            $"{change}: the application version still running uses the old name and fails until the new version is deployed everywhere.",
            "Keep the database name and map the new one in EF Core (HasColumnName/ToTable); or add the new column, write both, backfill in batches, and drop the old one in a later release."));

        // Nothing deployed can use a table this script creates.
        private bool IsOnNewTable(string name, bool isColumn, ExecuteStatement node)
        {
            var parsed = new TSql170Parser(initialQuotedIdentifiers: true)
                .ParseSchemaObjectName(new StringReader(name), out var errors);
            if (errors.Count > 0 || parsed is null)
            {
                return false;
            }

            if (!isColumn)
            {
                return script.IsCreatedBefore(parsed, node);
            }

            // For a column the last part is the column: drop it to get the table.
            if (parsed.Identifiers.Count is < 2 or > 3)
            {
                return false;
            }

            var table = new SchemaObjectName();
            foreach (var identifier in parsed.Identifiers.SkipLast(1))
            {
                table.Identifiers.Add(identifier);
            }

            return script.IsCreatedBefore(table, node);
        }

        private static string? Argument(ExecutableProcedureReference procedure, int position, string name)
        {
            var named = procedure.Parameters.FirstOrDefault(p =>
                string.Equals(p.Variable?.Name, name, StringComparison.OrdinalIgnoreCase));
            var argument = named
                ?? (position < procedure.Parameters.Count && procedure.Parameters[position].Variable is null
                    ? procedure.Parameters[position]
                    : null);
            return argument?.ParameterValue switch
            {
                StringLiteral literal => literal.Value,
                IdentifierLiteral identifier => identifier.Value, // EXEC sp_rename a, b, COLUMN
                _ => null,
            };
        }
    }
}
