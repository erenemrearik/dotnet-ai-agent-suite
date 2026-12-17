using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>
/// A <see cref="MigrationScriptVisitor"/> that follows control flow conservatively, for rules whose
/// answer depends on what has run before a statement:
/// <list type="bullet">
/// <item>Transaction depth across <c>BEGIN</c>/<c>COMMIT</c>/<c>ROLLBACK</c>, keeping savepoints.</item>
/// <item>Only one <c>IF</c>/<c>ELSE</c> branch runs and a <c>WHILE</c> body may run zero times, so
/// after them the deepest possible transaction state is kept.</item>
/// <item><see cref="Scope"/>: the branches, loop bodies and <c>TRY</c>/<c>CATCH</c> blocks enclosing
/// the current statement, so facts established inside one are only trusted inside it. A
/// <c>TRY</c> block may stop at any statement and its <c>CATCH</c> block may not run at all.</item>
/// </list>
/// </summary>
public abstract class ExecutionPathVisitor : MigrationScriptVisitor
{
    private readonly int _baseDepth;
    private readonly HashSet<string> _savepoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<int> _scope = [];
    private readonly List<TSqlFragment> _blocks = [];

    protected ExecutionPathVisitor(int initialTransactionDepth = 0)
    {
        _baseDepth = initialTransactionDepth;
        TransactionDepth = initialTransactionDepth;
    }

    protected int TransactionDepth { get; private set; }

    protected bool InTransaction => TransactionDepth > 0;

    /// <summary>Start offsets of the enclosing IF/ELSE branches, WHILE bodies and TRY/CATCH blocks, outermost first.</summary>
    protected IReadOnlyList<int> Scope => _scope;

    /// <summary>The enclosing blocks themselves, outermost first, for facts that must stay inside them.</summary>
    protected IReadOnlyList<TSqlFragment> EnclosingBlocks => _blocks;

    /// <summary>True when the current statement may not run (it is inside an IF, WHILE, TRY or CATCH).</summary>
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

    // Transaction depth is followed through TRY then CATCH in order, as before; only the scope
    // changes, so nothing created inside either block is trusted after it.
    public override void ExplicitVisit(TryCatchStatement node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VisitBranch(node.TryStatements);
        VisitBranch(node.CatchStatements);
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

    private void VisitBranch(TSqlFragment? statement)
    {
        if (statement is null)
        {
            return;
        }

        _scope.Add(statement.StartOffset);
        _blocks.Add(statement);
        statement.Accept(this);
        _blocks.RemoveAt(_blocks.Count - 1);
        _scope.RemoveAt(_scope.Count - 1);
    }

    private static string? NameOf(IdentifierOrValueExpression? name) => name?.Identifier?.Value ?? name?.Value;
}
