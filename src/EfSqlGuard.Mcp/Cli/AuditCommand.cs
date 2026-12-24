using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using SqlAnalysis.Core.Models;

namespace EfSqlGuard.Mcp.Cli;

/// <summary>
/// The <c>audit</c> command: the same check as the MCP tool, with an exit code a build can act on.
/// </summary>
internal static class AuditCommand
{
    public const int Passed = 0;
    public const int Failed = 1;
    public const int NotRun = 2;

    private const string Usage = """
        Usage: ef-sql-guard-mcp audit <script.sql> [options]

        Audits the output of "dotnet ef migrations script" for statements that are unsafe on a live
        SQL Server database. It never runs the script.

          --fail-on <severity>   Lowest severity that fails: critical, high (default), medium, low or never.
          --format <format>      text (default), or github for annotations and a job summary.
          --migrations <folder>  With github, annotate the migration class found in this folder.

        Exit code: 0 passed, 1 findings at or above --fail-on, 2 the audit could not run.
        """;

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        EfSqlGuardOptions? options = null,
        Func<string, string?>? environment = null)
    {
        if (args is ["--help" or "-h"])
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return Passed;
        }

        if (AuditArguments.Parse(args, out var problem) is not { } arguments)
        {
            await error.WriteLineAsync($"{problem}\n\n{Usage}").ConfigureAwait(false);
            return NotRun;
        }

        options ??= EfSqlGuardOptions.FromEnvironment();
        try
        {
            if (await ReadAsync(arguments.Script, options.MaxSqlCharacters).ConfigureAwait(false) is not { } sql)
            {
                await error.WriteLineAsync($"The script is over the limit of {options.MaxSqlCharacters} characters.").ConfigureAwait(false);
                return NotRun;
            }

            // EF Core writes an empty script when there is no migration to apply.
            var result = string.IsNullOrWhiteSpace(sql)
                ? new MigrationAuditResult(IsSafeForZeroDowntime: true, [], Truncated: false)
                : await AuditAsync(sql, options).ConfigureAwait(false);
            var report = AuditReport.Create(result, sql, arguments);
            if (arguments.IsGitHub)
            {
                await GitHubReport.WriteAsync(report, output, environment ?? Environment.GetEnvironmentVariable).ConfigureAwait(false);
            }
            else
            {
                await report.WriteTextAsync(output).ConfigureAwait(false);
            }

            return report.FailingCount > 0 ? Failed : Passed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or McpException)
        {
            await error.WriteLineAsync($"The audit could not run: {e.Message}").ConfigureAwait(false);
            return NotRun;
        }
    }

    // Null when the file is over the limit, without reading the rest of it.
    private static async Task<string?> ReadAsync(string path, int maxCharacters)
    {
        using var reader = new StreamReader(path);
        var text = new StringBuilder();
        var buffer = new char[81920];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            if (text.Length + read > maxCharacters)
            {
                return null;
            }

            text.Append(buffer, 0, read);
        }

        return text.ToString();
    }

    private static async Task<MigrationAuditResult> AuditAsync(string sql, EfSqlGuardOptions options)
    {
        var services = new ServiceCollection().AddEfSqlGuard(options).BuildServiceProvider();
        await using (services.ConfigureAwait(false))
        {
            // All findings: a cap would drop the last ones of the script, however severe.
            return await services.GetRequiredService<MigrationAuditor>().AuditAsync(sql, int.MaxValue).ConfigureAwait(false);
        }
    }
}

/// <param name="Script">Path of the script.</param>
/// <param name="FailOn">Lowest severity that fails the build, or null for none.</param>
/// <param name="IsGitHub">Write GitHub Actions annotations instead of text.</param>
/// <param name="Migrations">Folder with the migration classes, or null.</param>
internal sealed record AuditArguments(string Script, Severity? FailOn, bool IsGitHub, string? Migrations)
{
    /// <summary>Null, with a problem to show, when the arguments are not valid.</summary>
    public static AuditArguments? Parse(string[] args, out string problem)
    {
        var parsed = new AuditArguments(string.Empty, Severity.High, IsGitHub: false, Migrations: null);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (parsed.Script.Length > 0)
                {
                    problem = "Pass one script.";
                    return null;
                }

                parsed = parsed with { Script = args[i] };
                continue;
            }

            var value = i + 1 < args.Length ? args[i + 1] : string.Empty;
            AuditArguments? next = (args[i], value.ToUpperInvariant()) switch
            {
                ("--fail-on", "NEVER") => parsed with { FailOn = null },
                ("--fail-on", "LOW") => parsed with { FailOn = Severity.Low },
                ("--fail-on", "MEDIUM") => parsed with { FailOn = Severity.Medium },
                ("--fail-on", "HIGH") => parsed with { FailOn = Severity.High },
                ("--fail-on", "CRITICAL") => parsed with { FailOn = Severity.Critical },
                ("--format", "TEXT") => parsed with { IsGitHub = false },
                ("--format", "GITHUB") => parsed with { IsGitHub = true },
                ("--migrations", { Length: > 0 }) => parsed with { Migrations = value },
                _ => null,
            };
            if (next is null)
            {
                problem = $"Not a valid option: {args[i]} {value}".TrimEnd();
                return null;
            }

            parsed = next;
            i++;
        }

        problem = parsed.Script.Length > 0 ? string.Empty : "Pass the path of a migration script.";
        return parsed.Script.Length > 0 ? parsed : null;
    }
}
