using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.ScriptDom.Rules;

namespace SqlAnalysis.Core.ScriptDom;

/// <summary>Audits a migration T-SQL script for statements that are unsafe on a live database.</summary>
public interface IMigrationSafetyAnalyzer
{
    MigrationAuditResult Audit(string migrationSql, MigrationAuditOptions? options = null);
}

/// <summary>
/// Parses the script once with ScriptDom and runs every <see cref="IMigrationRule"/> over it.
/// Pure and thread-safe: it never touches a database.
/// </summary>
public sealed class MigrationSafetyAnalyzer : IMigrationSafetyAnalyzer
{
    /// <summary>Rule id for SQL that could not be analysed: parse errors and dynamic SQL built at run time.</summary>
    public const string ParseErrorRuleId = "ESG000";

    private readonly IReadOnlyList<IMigrationRule> _rules;

    public MigrationSafetyAnalyzer()
        : this(DefaultRules)
    {
    }

    public MigrationSafetyAnalyzer(IEnumerable<IMigrationRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = rules.ToList();
    }

    /// <summary>The built-in rule set, in rule-id order.</summary>
    public static IReadOnlyList<IMigrationRule> DefaultRules { get; } =
    [
        new Esg001AddNotNullColumnWithoutDefault(),
        new Esg002DropColumnOrTable(),
        new Esg003AlterColumnType(),
        new Esg004CreateIndexWithoutOnline(),
        new Esg005ForeignKeyWithoutIndex(),
        new Esg006UnbatchedDmlInTransaction(),
    ];

    /// <summary>How deep EXEC('...EXEC(...)...') nesting is followed before giving up.</summary>
    private const int MaxDynamicSqlDepth = 3;

    public MigrationAuditResult Audit(string migrationSql, MigrationAuditOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(migrationSql);
        options ??= MigrationAuditOptions.Default;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxFindings);

        return Summarise(Analyse(migrationSql, options, depth: 0), options.MaxFindings);
    }

    private List<MigrationFinding> Analyse(string sql, MigrationAuditOptions options, int depth)
    {
        // TSql170 = SQL Server 2025 grammar; it also accepts every older construct EF Core emits.
        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(sql);
        var fragment = parser.Parse(reader, out var errors);
        if (errors.Count > 0)
        {
            return errors.Select(ToFinding).ToList();
        }

        var script = MigrationScript.Create((TSqlScript)fragment, options);
        var findings = _rules.SelectMany(rule => rule.Evaluate(script)).ToList();

        // Rules never see SQL inside EXEC('...') / sp_executesql: parse constant payloads on their own
        // and report payloads built at run time, so dynamic SQL can never make a script look safe.
        foreach (var dynamic in DynamicSqlFinder.Find(script))
        {
            if (dynamic.Sql is null || depth >= MaxDynamicSqlDepth)
            {
                findings.Add(Unanalysable(dynamic.Line));
                continue;
            }

            var innerOptions = options with { AssumeImplicitTransaction = dynamic.InTransaction };
            findings.AddRange(Analyse(dynamic.Sql, innerOptions, depth + 1)
                .Select(f => f with { LineNumber = dynamic.Line + f.LineNumber - 1 }));
        }

        return findings;
    }

    private static MigrationAuditResult Summarise(List<MigrationFinding> findings, int maxFindings)
    {
        var ordered = findings
            .OrderBy(f => f.LineNumber)
            .ThenByDescending(f => f.Severity)
            .ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ToList();

        var isSafe = ordered.TrueForAll(f => f.Severity < Severity.Medium);
        var truncated = ordered.Count > maxFindings;
        return new MigrationAuditResult(isSafe, truncated ? ordered.Take(maxFindings).ToList() : ordered, truncated);
    }

    private static MigrationFinding Unanalysable(int line) => new(
        ParseErrorRuleId,
        Severity.Medium,
        line,
        "Dynamic SQL built at run time cannot be analysed; its statements were not checked.",
        "Review the generated SQL by hand, or replace the dynamic SQL with static statements.");

    private static MigrationFinding ToFinding(ParseError error) => new(
        ParseErrorRuleId,
        Severity.High,
        error.Line,
        $"The script could not be parsed: {error.Message}",
        "Fix the syntax error; no safety rules were evaluated.");
}
