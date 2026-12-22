using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BrokenShop.Api.Data;
using Microsoft.EntityFrameworkCore;
using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.Schema;
using SqlAnalysis.Core.ScriptDom;
using SqlAnalysis.Core.Tests;

// Scores the migration audit and the plan summary against the hand-labelled cases in
// evals/migrations and evals/queries, prints a Markdown report, and exits with 1 when a case
// differs from its labels in a way the case does not already declare as a known gap.
//
// dotnet run --project evals/EfSqlGuard.Evals [-- --require-server]
//
// Query cases need SQL Server (SQLANALYSIS_TEST_SQLSERVER, or LocalDB on Windows); without one they
// are skipped, unless --require-server is given.
var requireServer = args.Contains("--require-server");
var evals = Cases.FindEvalsDirectory();
var results = new List<CaseResult>();

var connectedResults = new List<CaseResult>();

var analyzer = new MigrationSafetyAnalyzer();
var migrationCases = Cases.Load(Path.Combine(evals, "migrations"));
foreach (var c in migrationCases)
{
    var found = analyzer.Audit(c.Sql).Findings.Select(f => f.RuleId).ToHashSet(StringComparer.Ordinal);
    results.Add(CaseResult.Score(c, found));
}

var queryCases = Cases.Load(Path.Combine(evals, "queries"));
var (master, skipReason) = await TestSqlServer.GetAsync();
if (master is null)
{
    if (requireServer)
    {
        await Console.Error.WriteLineAsync($"Query cases need SQL Server: {skipReason}");
        return 1;
    }
}
else
{
    await using var database = await TestDatabase.CreateAsync(master, "EfSqlGuardEvals");
    await using (var db = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlServer(database.ConnectionString).Options))
    {
        await ShopDatabase.SetupAsync(db);
    }

    var fetcher = new ShowPlanXmlFetcher(database.ConnectionString);
    var summarizer = new ShowPlanSummarizer();
    foreach (var c in queryCases)
    {
        var summary = summarizer.Summarize(await fetcher.FetchAsync(c.Sql));
        results.Add(CaseResult.Score(c, Labels.Of(summary)));
    }

    // Score migration cases again with the database they run on. The declared gaps are about what
    // the script alone cannot show, so here the audit must match the labels exactly.
    foreach (var c in migrationCases.Where(c => c.Given is not null))
    {
        await using var before = await TestDatabase.CreateAsync(master, "EfSqlGuardEvals");
        await TestSqlServer.ExecuteAsync(before.ConnectionString, c.Given!);
        var schema = await new MigrationDatabaseReader(before.ConnectionString)
            .ReadAsync(MigrationSafetyAnalyzer.FindAlteredTables(c.Sql));
        var found = analyzer.Audit(c.Sql, new MigrationAuditOptions { Database = schema })
            .Findings.Select(f => f.RuleId).ToHashSet(StringComparer.Ordinal);
        connectedResults.Add(CaseResult.Score(
            c with { KnownFalsePositives = new HashSet<string>(), KnownFalseNegatives = new HashSet<string>() }, found));
    }
}

Console.Write(Report.Markdown(results, master is null ? queryCases.Count : 0, skipReason));
Console.Write(Report.Connected(results, connectedResults));
return results.Concat(connectedResults).Any(r => r.Unexpected.Count > 0) ? 1 : 0;

/// <summary>One labelled case: the SQL and what a correct tool reports for it.</summary>
internal sealed record Case(
    string Name,
    string Sql,
    IReadOnlySet<string> Expected,
    IReadOnlySet<string> KnownFalsePositives,
    IReadOnlySet<string> KnownFalseNegatives,
    string Why,
    string? Gap,
    string? Given);

internal static partial class Cases
{
    /// <summary>The <c>evals</c> folder, found by walking up from the current directory.</summary>
    public static string FindEvalsDirectory()
    {
        for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "evals");
            if (Directory.Exists(Path.Combine(candidate, "migrations")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("Run this from inside the repository: no evals/migrations folder found.");
    }

    /// <summary>
    /// Reads <c>*.sql</c> files whose leading comment lines are <c>-- expect: a, b</c> (or
    /// <c>none</c>), optionally <c>-- known-false-positive:</c>, <c>-- known-false-negative:</c> and
    /// <c>-- gap:</c>, <c>-- given:</c> (T-SQL for the database before the migration), and
    /// <c>-- why:</c>.
    /// </summary>
    public static List<Case> Load(string directory)
    {
        var cases = new List<Case>();
        foreach (var path in Directory.GetFiles(directory, "*.sql").Order(StringComparer.Ordinal))
        {
            var text = File.ReadAllText(path);
            var header = text.Split('\n')
                .TakeWhile(line => line.StartsWith("--", StringComparison.Ordinal))
                .Select(line => HeaderLine().Match(line))
                .Where(m => m.Success)
                .ToDictionary(m => m.Groups["key"].Value, m => m.Groups["value"].Value.Trim(), StringComparer.Ordinal);
            var name = Path.GetFileNameWithoutExtension(path);
            if (!header.TryGetValue("expect", out var expect) || !header.TryGetValue("why", out var why))
            {
                throw new InvalidDataException($"{name}: every case needs '-- expect:' and '-- why:' lines.");
            }

            cases.Add(new Case(
                name,
                text,
                Set(expect),
                Set(header.GetValueOrDefault("known-false-positive")),
                Set(header.GetValueOrDefault("known-false-negative")),
                why,
                header.GetValueOrDefault("gap"),
                header.GetValueOrDefault("given")));
        }

        return cases;
    }

    private static HashSet<string> Set(string? labels) =>
        labels is null or "none"
            ? []
            : labels.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"^--\s*(?<key>[a-z-]+):(?<value>.*)$")]
    private static partial Regex HeaderLine();
}

internal static partial class Labels
{
    /// <summary>
    /// Plan findings of Medium severity or worse: scans and lookups as <c>Kind:Table</c>, other
    /// kinds as just <c>Kind</c>; missing indexes as <c>MissingIndex:Table.FirstKeyColumn</c>.
    /// Low findings are advice, not problems, so they are not scored.
    /// </summary>
    public static HashSet<string> Of(PlanSummary summary)
    {
        var labels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in summary.Findings.Where(f => f.Severity >= Severity.Medium))
        {
            var table = TableName().Match(finding.Message);
            var namesTable = finding.Kind is PlanFindingKind.TableScan or PlanFindingKind.IndexScan
                or PlanFindingKind.KeyLookup or PlanFindingKind.RidLookup;
            labels.Add(namesTable && table.Success ? $"{finding.Kind}:{table.Groups[1].Value}" : finding.Kind.ToString());
        }

        foreach (var index in summary.MissingIndexes)
        {
            labels.Add($"MissingIndex:{Unquote(index.Table)}.{Unquote(index.KeyColumns.Count > 0 ? index.KeyColumns[0] : "?")}");
        }

        return labels;
    }

    private static string Unquote(string name) => name[(name.LastIndexOf('[') + 1)..].TrimEnd(']');

    [GeneratedRegex(@"\[[^\]]+\]\.\[([^\]]+)\]")]
    private static partial Regex TableName();
}

/// <summary>How the tool's labels for one case compare with the expected ones.</summary>
internal sealed record CaseResult(
    Case Case,
    IReadOnlySet<string> Found,
    IReadOnlySet<string> FalsePositives,
    IReadOnlySet<string> FalseNegatives,
    IReadOnlyList<string> Unexpected)
{
    public static CaseResult Score(Case c, IReadOnlySet<string> found)
    {
        var falsePositives = found.Except(c.Expected).ToHashSet(StringComparer.Ordinal);
        var falseNegatives = c.Expected.Except(found).ToHashSet(StringComparer.Ordinal);
        var unexpected = new List<string>();
        unexpected.AddRange(falsePositives.Except(c.KnownFalsePositives).Select(l => $"unexpected false positive {l}"));
        unexpected.AddRange(falseNegatives.Except(c.KnownFalseNegatives).Select(l => $"unexpected false negative {l}"));
        // A declared gap that no longer happens means the case header is out of date.
        unexpected.AddRange(c.KnownFalsePositives.Except(falsePositives).Select(l => $"known false positive {l} no longer reported"));
        unexpected.AddRange(c.KnownFalseNegatives.Except(falseNegatives).Select(l => $"known false negative {l} is now found"));
        return new CaseResult(c, found, falsePositives, falseNegatives, unexpected);
    }
}

internal static class Report
{
    public static string Markdown(List<CaseResult> results, int skippedQueries, string skipReason)
    {
        var md = new StringBuilder();
        // Three disjoint groups: a case whose declared gap has gone away is unexpected (its header
        // is stale) even though the tool now matches its labels.
        var unexpected = results.Count(r => r.Unexpected.Count > 0);
        var exact = results.Count(r => r.Unexpected.Count == 0 && r.FalsePositives.Count + r.FalseNegatives.Count == 0);
        var knownOnly = results.Count(r => r.Unexpected.Count == 0 && r.FalsePositives.Count + r.FalseNegatives.Count > 0);
        md.AppendLine("## EfSqlGuard eval");
        md.AppendLine();
        md.AppendLine(Invariant(
            $"{results.Count} cases: {exact} match their labels exactly, {knownOnly} differ only by a declared known gap, {unexpected} differ unexpectedly."));
        if (skippedQueries > 0)
        {
            md.AppendLine();
            md.AppendLine(Invariant($"{skippedQueries} query cases were skipped: {skipReason}"));
        }

        md.AppendLine();
        md.AppendLine("| Label | Cases expecting it | Found correctly | False positives | False negatives | Precision | Recall |");
        md.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
        var labels = results.SelectMany(r => r.Case.Expected.Concat(r.Found)).Distinct().Order(StringComparer.Ordinal);
        foreach (var label in labels)
        {
            var expected = results.Count(r => r.Case.Expected.Contains(label));
            var truePositives = results.Count(r => r.Case.Expected.Contains(label) && r.Found.Contains(label));
            var falsePositives = results.Count(r => r.FalsePositives.Contains(label));
            var falseNegatives = results.Count(r => r.FalseNegatives.Contains(label));
            var precision = Percent(truePositives, truePositives + falsePositives);
            var recall = Percent(truePositives, expected);
            md.AppendLine(Invariant(
                $"| `{label}` | {expected} | {truePositives} | {falsePositives} | {falseNegatives} | {precision} | {recall} |"));
        }

        var safeCases = results.Where(r => r.Case.Expected.Count == 0).ToList();
        md.AppendLine();
        md.AppendLine(Invariant(
            $"Cases with nothing to report: {safeCases.Count(r => r.Found.Count == 0)} of {safeCases.Count} got no finding."));

        AppendList(md, "Known gaps", results
            .Where(r => r.FalsePositives.Count + r.FalseNegatives.Count > 0 && r.Unexpected.Count == 0)
            .Select(r => $"`{r.Case.Name}`: {Describe(r)}. {r.Case.Why}"));
        AppendList(md, "Risks no rule covers", results
            .Where(r => r.Case.Gap is not null)
            .Select(r => $"`{r.Case.Name}`: {r.Case.Gap}"));
        AppendList(md, "Unexpected differences", results
            .Where(r => r.Unexpected.Count > 0)
            .Select(r => $"`{r.Case.Name}`: {string.Join("; ", r.Unexpected)} (found: {Labels(r.Found)})"));
        return md.ToString();
    }

    /// <summary>The cases scored a second time against the database they run on.</summary>
    public static string Connected(List<CaseResult> scriptOnly, List<CaseResult> connected)
    {
        if (connected.Count == 0)
        {
            return string.Empty;
        }

        var md = new StringBuilder();
        md.AppendLine();
        md.AppendLine("### With the database connected");
        md.AppendLine();
        md.AppendLine(Invariant(
            $"{connected.Count} migration cases were audited again with the schema they run on: {connected.Count(r => r.Unexpected.Count == 0)} match their labels exactly."));
        md.AppendLine();
        md.AppendLine("| Case | Expected | Script only | With the database |");
        md.AppendLine("| --- | --- | --- | --- |");
        foreach (var r in connected)
        {
            var alone = scriptOnly.Single(s => s.Case.Name == r.Case.Name);
            md.AppendLine(Invariant(
                $"| `{r.Case.Name}` | {Labels(r.Case.Expected)} | {Labels(alone.Found)} | {Labels(r.Found)}{(r.Unexpected.Count > 0 ? " (unexpected)" : "")} |"));
        }

        return md.ToString();
    }

    private static string Describe(CaseResult r) => string.Join(", ",
        r.FalsePositives.Select(l => $"false positive {l}").Concat(r.FalseNegatives.Select(l => $"false negative {l}")));

    private static string Labels(IReadOnlySet<string> labels) => labels.Count == 0 ? "none" : string.Join(", ", labels.Order(StringComparer.Ordinal));

    private static void AppendList(StringBuilder md, string title, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (list.Count == 0)
        {
            return;
        }

        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"### {title}");
        md.AppendLine();
        foreach (var item in list)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- {item}");
        }
    }

    private static string Percent(int part, int whole) =>
        whole == 0 ? "n/a" : (100.0 * part / whole).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
