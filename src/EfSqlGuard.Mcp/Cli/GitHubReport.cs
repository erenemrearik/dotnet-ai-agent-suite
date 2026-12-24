using System.Globalization;
using System.Text;
using SqlAnalysis.Core.Models;

namespace EfSqlGuard.Mcp.Cli;

/// <summary>Writes a report as GitHub Actions annotations and a job summary.</summary>
internal static class GitHubReport
{
    // GitHub shows ten annotations of a kind per step and rejects a summary over 1 MiB.
    private const int MaxRows = 100;

    private static readonly string Shortened =
        string.Create(CultureInfo.InvariantCulture, $"Showing the {MaxRows} most severe findings.");

    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // Links could lead out of the repository.
    };

    public static async Task WriteAsync(AuditReport report, TextWriter output, Func<string, string?> environment)
    {
        var files = FindMigrationFiles(report, environment("GITHUB_WORKSPACE"));
        foreach (var reported in report.Findings.Take(MaxRows))
        {
            var finding = reported.Finding;
            var level = reported.Fails ? "error" : finding.Severity > Severity.Low ? "warning" : "notice";
            var file = reported.Migration is { } id && files.TryGetValue(id, out var path)
                ? $"file={Property(path)},line=1,"
                : string.Empty;
            await output.WriteLineAsync(
                $"::{level} {file}title={Property($"{finding.RuleId} {finding.Severity}")}::"
                + Data($"{finding.Message} Safer: {finding.SafeAlternative} [{report.ScriptName}, {reported.Location}]")).ConfigureAwait(false);
        }

        if (report.Findings.Count > MaxRows)
        {
            await output.WriteLineAsync(Shortened).ConfigureAwait(false);
        }

        if (report.DatabaseNote is { } note)
        {
            await output.WriteLineAsync($"::notice title=Database::{Data(note)}").ConfigureAwait(false);
        }

        await output.WriteLineAsync($"EF SQL Guard: {report.Summary}").ConfigureAwait(false);
        if (environment("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
        {
            await File.AppendAllTextAsync(summary, Markdown(report)).ConfigureAwait(false);
        }
    }

    // Migration id to path in the repository, for the ids that have findings.
    private static Dictionary<string, string> FindMigrationFiles(AuditReport report, string? workspace)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var ids = report.Findings.Select(f => f.Migration).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (report.MigrationsFolder is not { } folder || ids.Count == 0)
        {
            return files;
        }

        var root = Path.GetFullPath(string.IsNullOrEmpty(workspace) ? "." : workspace);
        foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(folder), "*.cs", Recursive))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (ids.Contains(id))
            {
                files.TryAdd(id, Path.GetRelativePath(root, file).Replace('\\', '/'));
            }
        }

        return files;
    }

    private static string Markdown(AuditReport report)
    {
        var text = new StringBuilder("## EF SQL Guard\n\n").Append(Escape(report.Summary)).Append("\n\n");
        if (report.Findings.Count > 0)
        {
            text.Append("| Rule | Severity | Where | Problem | Safer |\n| --- | --- | --- | --- | --- |\n");
            foreach (var reported in report.Findings.Take(MaxRows))
            {
                var finding = reported.Finding;
                text.Append(CultureInfo.InvariantCulture, $"| {finding.RuleId} | {finding.Severity} | {Escape(reported.Location)} ")
                    .Append(CultureInfo.InvariantCulture, $"| {Escape(finding.Message)} | {Escape(finding.SafeAlternative)} |\n");
            }

            if (report.Findings.Count > MaxRows)
            {
                text.Append('\n').Append(Shortened).Append('\n');
            }
        }

        return report.DatabaseNote is { } note ? text.Append('\n').Append(Escape(note)).Append('\n').ToString() : text.ToString();
    }

    // Object names must not turn into links, images or HTML on the run page.
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            _ = c switch
            {
                '<' => escaped.Append("&lt;"),
                '&' => escaped.Append("&amp;"),
                '\\' or '`' or '*' or '_' or '[' or ']' or '|' or '~' or '$' => escaped.Append('\\').Append(c),
                _ => escaped.Append(c),
            };
        }

        return escaped.ToString();
    }

    // The rules of the workflow commands. A path can hold a line break, which would start a new command.
    private static string Data(string text) => text
        .Replace("%", "%25", StringComparison.Ordinal)
        .Replace("\r", "%0D", StringComparison.Ordinal)
        .Replace("\n", "%0A", StringComparison.Ordinal);

    internal static string Property(string text) => Data(text)
        .Replace(":", "%3A", StringComparison.Ordinal)
        .Replace(",", "%2C", StringComparison.Ordinal);
}
