using System.Text;
using System.Text.RegularExpressions;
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
internal sealed partial class DynamicSqlFinder(int initialTransactionDepth)
    : ExecutionPathVisitor(initialTransactionDepth)
{
    private readonly List<DynamicSql> _found = [];
    private readonly HashSet<int> _constraintDrops = [];

    // Local variables live for one batch, so quoted-name variables are collected per batch as the
    // visitor enters it.
    private HashSet<string> _quotedNameVariables = [];

    public static IReadOnlyList<DynamicSql> Find(MigrationScript script)
    {
        var finder = new DynamicSqlFinder(script.Options.AssumeImplicitTransaction ? 1 : 0);
        script.Script.Accept(finder);
        return finder._found;
    }

    /// <summary>
    /// Offsets of the EXEC statements that are EF Core's drop of a column's default constraint
    /// (see <see cref="DropsConstraintNamedByVariable"/>), which change no column, index or name.
    /// </summary>
    public static HashSet<int> FindConstraintDrops(TSqlScript script)
    {
        var finder = new DynamicSqlFinder(0);
        script.Accept(finder);
        return finder._constraintDrops;
    }

    public override void Visit(TSqlBatch node) => _quotedNameVariables = QuotedNameVariables.Find(node);

    public override void Visit(ExecuteStatement node)
    {
        if (!IsDynamicSql(node))
        {
            return;
        }

        if (node.ExecuteSpecification.ExecutableEntity is ExecutableStringList list && DropsConstraintNamedByVariable(list.Strings))
        {
            _constraintDrops.Add(node.StartOffset);
            return;
        }

        _found.Add(new DynamicSql(node.StartLine, ConstantSql(node), InTransaction));
    }

    /// <summary>True for <c>EXEC('...')</c> and <c>sp_executesql</c>, false for any other procedure call.</summary>
    public static bool IsDynamicSql(ExecuteStatement node) => node.ExecuteSpecification?.ExecutableEntity switch
    {
        ExecutableStringList => true,
        ExecutableProcedureReference procedure => IsSpExecuteSql(procedure),
        _ => false,
    };

    /// <summary>The SQL a dynamic call runs when it is a constant string, otherwise null.</summary>
    public static string? ConstantSql(ExecuteStatement node) => node.ExecuteSpecification?.ExecutableEntity switch
    {
        ExecutableStringList list when list.Strings.All(s => s is StringLiteral) =>
            string.Concat(list.Strings.Cast<StringLiteral>().Select(s => s.Value)),
        ExecutableProcedureReference procedure when IsSpExecuteSql(procedure) =>
            (procedure.Parameters.FirstOrDefault()?.ParameterValue as StringLiteral)?.Value,
        _ => null,
    };

    /// <summary>
    /// True only for EF Core's exact <c>EXEC(N'ALTER TABLE [T] DROP CONSTRAINT ' + @var + ';')</c>,
    /// which it emits before every DropColumn and AlterColumn to remove the column's default, with
    /// <c>@var</c> read from <c>sys.default_constraints</c>. The text must be an <c>N'...'</c> literal
    /// (a non-Unicode one is code-page converted, which can turn look-alike characters into
    /// <c>]</c>). The variable must sit right after
    /// <c>DROP CONSTRAINT </c> with only <c>;</c> after it, and must be declared in the same batch as
    /// <c>nvarchar(max)</c> and only ever set to <c>QUOTENAME(...)</c> there. It then cannot come
    /// from outside the batch, cannot be truncated or code-page converted, and holds NULL or one
    /// delimited name: the statement can do nothing but drop a constraint, which changes no data.
    /// Anything else built from variables stays unanalysable.
    /// </summary>
    private bool DropsConstraintNamedByVariable(IList<ValueExpression> parts) =>
        parts is [StringLiteral { IsNational: true } prefix, VariableReference variable, ..]
        && (parts.Count == 2 || parts is [_, _, StringLiteral { Value: ";" }])
        && EfDropConstraintPrefix().IsMatch(prefix.Value)
        && _quotedNameVariables.Contains(variable.Name);

    /// <summary><c>ALTER TABLE [table] DROP CONSTRAINT </c> or with <c>[schema].[table]</c>, as EF Core writes it.</summary>
    [GeneratedRegex(@"^ALTER TABLE (?:\[(?:[^\]]|\]\])+\]\.)?\[(?:[^\]]|\]\])+\] DROP CONSTRAINT $", RegexOptions.CultureInvariant)]
    private static partial Regex EfDropConstraintPrefix();

    /// <summary>
    /// Variables of one batch that are declared there as <c>nvarchar(max)</c> and whose every write
    /// there is <c>QUOTENAME(...)</c>, so their value is NULL or a single delimited name. Any other
    /// write disqualifies a variable: an initializer, SET or SELECT with another expression or a
    /// compound operator, an OUTPUT parameter, FETCH ... INTO or UPDATE ... SET @variable.
    /// Procedure and function parameters are not declarations: their values come from the caller.
    /// Writes are matched ignoring case, so any spelling disqualifies a name; the returned names
    /// keep the declared spelling and are matched exactly, because on a case-sensitive server
    /// <c>@name</c> and <c>@Name</c> are different variables. Under an accent- or width-insensitive
    /// collation a non-ASCII name such as <c>@vár</c> can be the same variable as <c>@var</c>, so a
    /// write to any non-ASCII name disqualifies the whole batch.
    /// </summary>
    private sealed class QuotedNameVariables : TSqlFragmentVisitor
    {
        private readonly HashSet<string> _declared = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _onlyQuoteName = new(StringComparer.OrdinalIgnoreCase);
        private bool _nonAsciiWrite;

        public static HashSet<string> Find(TSqlBatch batch)
        {
            var visitor = new QuotedNameVariables();
            batch.Accept(visitor);
            if (visitor._nonAsciiWrite)
            {
                return [];
            }

            return visitor._declared
                .Where(name => visitor._onlyQuoteName.GetValueOrDefault(name))
                .ToHashSet(StringComparer.Ordinal);
        }

        public override void Visit(DeclareVariableElement node)
        {
            var name = node.VariableName.Value;
            if (node is ProcedureParameter || !IsNVarCharMax(node.DataType))
            {
                Write(name, quoted: false);
                return;
            }

            _declared.Add(name);
            if (node.Value is not null)
            {
                Write(name, IsQuoteName(node.Value));
            }
        }

        private static bool IsNVarCharMax(DataTypeReference? type) =>
            type is SqlDataTypeReference { SqlDataTypeOption: SqlDataTypeOption.NVarChar, Parameters: [MaxLiteral] };

        public override void Visit(SetVariableStatement node) =>
            Write(node.Variable?.Name, node.AssignmentKind == AssignmentKind.Equals && IsQuoteName(node.Expression));

        public override void Visit(SelectSetVariable node) =>
            Write(node.Variable?.Name, node.AssignmentKind == AssignmentKind.Equals && IsQuoteName(node.Expression));

        public override void Visit(ExecuteParameter node)
        {
            if (node.IsOutput && node.ParameterValue is VariableReference variable)
            {
                Write(variable.Name, quoted: false);
            }
        }

        public override void Visit(FetchCursorStatement node)
        {
            foreach (var variable in node.IntoVariables)
            {
                Write(variable.Name, quoted: false);
            }
        }

        public override void Visit(AssignmentSetClause node) => Write(node.Variable?.Name, quoted: false);

        private void Write(string? name, bool quoted)
        {
            if (name is not null)
            {
                _nonAsciiWrite |= !Ascii.IsValid(name);
                _onlyQuoteName[name] = quoted && _onlyQuoteName.GetValueOrDefault(name, true);
            }
        }

        private static bool IsQuoteName(ScalarExpression? expression) =>
            expression is FunctionCall { CallTarget: null } call
            && string.Equals(call.FunctionName?.Value, "QUOTENAME", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSpExecuteSql(ExecutableProcedureReference procedure) =>
        string.Equals(
            procedure.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value,
            "sp_executesql",
            StringComparison.OrdinalIgnoreCase);
}
