using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>
/// A <see cref="MigrationScriptVisitor"/> that follows control flow conservatively, for rules whose
/// answer depends on what has run before a statement:
/// <list type="bullet">
/// <item>Transaction depth across <c>BEGIN</c>/<c>COMMIT</c>/<c>ROLLBACK</c>, keeping savepoints.</item>
/// <item>Only one <c>IF</c>/<c>ELSE</c> branch runs and a <c>WHILE</c> body may run zero times, so
/// after them the deepest possible transaction state is kept.</item>
/// <item><see cref="Scope"/>: the branches/loop bodies enclosing the current statement, so facts
/// established inside a branch are only trusted inside that same branch.</item>
/// </list>
/// </summary>
public abstract class ExecutionPathVisitor : MigrationScriptVisitor
{
    private readonly int _baseDepth;
    private readonly HashSet<string> _savepoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<int> _scope = [];

    protected ExecutionPathVisitor(int initialTransactionDepth = 0)
    {
        _baseDepth = initialTransactionDepth;
        TransactionDepth = initialTransactionDepth;
    }

    protected int TransactionDepth { get; private set; }

    protected bool InTransaction => TransactionDepth > 0;

    /// <summary>Start offsets of the enclosing IF/ELSE branches and WHILE bodies, outermost first.</summary>
    protected IReadOnlyList<int> Scope => _scope;

    /// <summary>True when the current statement may not run (it is inside an IF or WHILE).</summary>
    protected bool IsConditional => _scope.Count > 0;

    /// <summary>True when something established in <paramref name="scope"/> also holds at the current statement.</summary>
    protected bool IsVisibleFromHere(IReadOnlyList<int> scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.Count <= _scope.Count && scope.Select((offset, i) => _scope[i] == offset).All(same => same);
    }

    public override void ExplicitVisit(IfStatement node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.Predicate.Accept(this);
        var before = TransactionDepth;
        VisitBranch(node.ThenStatement);
        var afterThen = TransactionDepth;
        TransactionDepth = before;
        if (node.ElseStatement is not null)
        {
            VisitBranch(node.ElseStatement);
        }

        TransactionDepth = Math.Max(afterThen, TransactionDepth);
    }

    public override void ExplicitVisit(WhileStatement node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.Predicate.Accept(this);
        var before = TransactionDepth;
        VisitBranch(node.Statement);
        TransactionDepth = Math.Max(before, TransactionDepth);
    }

    public override void Visit(BeginTransactionStatement node) => TransactionDepth++;

    public override void Visit(CommitTransactionStatement node) => TransactionDepth = Math.Max(_baseDepth, TransactionDepth - 1);

    public override void Visit(SaveTransactionStatement node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (NameOf(node.Name) is { } name)
        {
            _savepoints.Add(name);
        }
    }

    // ROLLBACK TRAN <savepoint> undoes work but keeps the outer transaction open.
    public override void Visit(RollbackTransactionStatement node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (NameOf(node.Name) is not { } name || !_savepoints.Contains(name))
        {
            TransactionDepth = _baseDepth;
            _savepoints.Clear();
        }
    }

    private void VisitBranch(TSqlStatement statement)
    {
        _scope.Add(statement.StartOffset);
        statement.Accept(this);
        _scope.RemoveAt(_scope.Count - 1);
    }

    private static string? NameOf(IdentifierOrValueExpression? name) => name?.Identifier?.Value ?? name?.Value;
}
