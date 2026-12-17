using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>
/// One migration safety rule. Implementations are stateless: create a
/// <see cref="Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragmentVisitor"/> inside
/// <see cref="Evaluate"/> rather than keeping state on the rule.
/// </summary>
public interface IMigrationRule
{
    /// <summary>Stable identifier such as <c>ESG001</c>; never reuse a retired id.</summary>
    string RuleId { get; }

    /// <summary>Short human-readable title.</summary>
    string Title { get; }

    IEnumerable<MigrationFinding> Evaluate(MigrationScript script);
}
