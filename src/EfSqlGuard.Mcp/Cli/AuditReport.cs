using System.Text.RegularExpressions;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.ScriptDom;

namespace EfSqlGuard.Mcp.Cli;

/// <param name="Finding">The finding, without control characters.</param>
/// <param name="Migration">Id of the migration the statement belongs to, or null when the script does not say.</param>
/// <param name="Fails">True when it is severe enough to fail the build.</param>
internal sealed record ReportedFinding(MigrationFinding Finding, string? Migration, bool Fails)
{
    public string Location => $"line {Finding.LineNumber}{(Migration is null ? string.Empty : $" ({Migration})")}";
}

/// <param name="ScriptName">File name of the script.</param>
/// <param name="Findings">All findings, most severe first.</param>
/// <param name="DatabaseNote">How a configured database was used, or null.</param>
/// <param name="MigrationsFolder">Folder with the migration classes, or null.</param>
internal sealed partial record AuditReport(
    string ScriptName,
    IReadOnlyList<ReportedFinding> Findings,
    string? DatabaseNote,
    string? MigrationsFolder)
{
    // Longer than any message of the rules, so only an absurd name is cut.
    private const int MaxTextLength = 500;

    // EF Core stores ids in nvarchar(150).
    private const int MaxMigrationIdLength = 150;

    // The parser quotes the text it stopped at, which can be a value, and build logs may be public.
    private const string ParseErrorMessage = "The script could not be parsed: syntax error on this line.";

    public int FailingCount => Findings.Count(f => f.Fails);

    public string Summary => Findings.Count == 0
        ? "No unsafe statements found."
        : $"{Findings.Count} finding{(Findings.Count == 1 ? string.Empty : "s")}, {FailingCount} severe enough to fail.";

    public static AuditReport Create(MigrationAuditResult result, string sql, AuditArguments arguments)
    {
        var migrations = FindMigrations(sql);
        return new AuditReport(
            Clean(Path.GetFileName(arguments.Script)),
            [.. result.Findings
                .OrderByDescending(f => f.Severity)
                .ThenBy(f => f.LineNumber)
                .Select(f => new ReportedFinding(
                    f with
                    {
                        Message = IsParseError(f) ? ParseErrorMessage : Clean(f.Message),
                        SafeAlternative = Clean(f.SafeAlternative),
                    },
                    migrations.FirstOrDefault(m => m.Line >= f.LineNumber).Id,
                    f.Severity >= arguments.FailOn || (IsParseError(f) && arguments.FailOn is not null)))],
            result.DatabaseNote is { } note ? Clean(note) : null,
            arguments.Migrations);
    }

    public async Task WriteTextAsync(TextWriter output)
    {
        foreach (var reported in Findings)
        {
            var finding = reported.Finding;
            await output.WriteLineAsync($"{finding.RuleId} {finding.Severity}, {reported.Location}").ConfigureAwait(false);
            await output.WriteLineAsync($"  {finding.Message}").ConfigureAwait(false);
            await output.WriteLineAsync($"  Safer: {finding.SafeAlternative}\n").ConfigureAwait(false);
        }

        if (DatabaseNote is not null)
        {
            await output.WriteLineAsync(DatabaseNote).ConfigureAwait(false);
        }

        await output.WriteLineAsync(Summary).ConfigureAwait(false);
    }

    // No rule ran on SQL that does not parse, so it must not pass because the threshold is higher.
    // Dynamic SQL built at run time has the same rule, but Medium severity.
    private static bool IsParseError(MigrationFinding finding) =>
        finding is { RuleId: MigrationSafetyAnalyzer.ParseErrorRuleId, Severity: Severity.High };

    // EF Core ends each migration by recording its id, so a statement belongs to the next id recorded.
    private static List<(int Line, string? Id)> FindMigrations(string sql)
    {
        var migrations = new List<(int Line, string? Id)>();
        var line = 1;
        var position = 0;
        foreach (Match match in RecordedMigration().Matches(sql))
        {
            line += sql.AsSpan(position, match.Index - position).Count('\n');
            position = match.Index;
            var id = match.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal);
            migrations.Add((line, id.Length <= MaxMigrationIdLength ? Clean(id) : null));
        }

        return migrations;
    }

    // Names come from the script, and a line break or an escape sequence would let them forge output.
    private static string Clean(string text) =>
        string.Concat((text.Length > MaxTextLength ? $"{text[..MaxTextLength]}..." : text).Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c));

    [GeneratedRegex(@"\(\[MigrationId\], \[ProductVersion\]\)\s+VALUES \(N'(\d{14}_(?:[^']|'')+)', N'", RegexOptions.NonBacktracking)]
    private static partial Regex RecordedMigration();
}
