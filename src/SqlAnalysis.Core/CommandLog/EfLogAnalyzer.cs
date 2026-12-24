using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.CommandLog;

/// <summary>Finds statements an application runs over and over in an EF Core command log.</summary>
public interface IEfLogAnalyzer
{
    LogAnalysis Analyze(IEnumerable<string> lines);
}

/// <summary>
/// Groups the logged commands by request and statement shape and reports the shapes that repeat:
/// N+1 queries, identical queries and row-by-row writes. Pure and thread-safe; it needs no database.
/// </summary>
public sealed class EfLogAnalyzer : IEfLogAnalyzer
{
    /// <summary>Runs in one request before a statement is reported.</summary>
    public const int MinExecutions = 5;

    private const int HighExecutions = 25;
    private const int MaxFindings = 10;
    private const int MaxSqlLength = 400;
    private const int MaxTagLength = 200;

    public LogAnalysis Analyze(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var reader = new CommandLogReader();
        var groups = new Dictionary<(string? Request, int Overlap, UInt128 Shape), Repeats>();
        var previous = new Dictionary<(string? Request, int Overlap), string?>();
        var texts = new HashSet<string>(StringComparer.Ordinal); // One copy of each text, however many requests show it.
        var commandCount = 0;
        foreach (var command in reader.Read(lines))
        {
            commandCount++;
            var shape = SqlShape.Of(command.Sql, command.Parameters);
            var request = (command.Request, command.Overlap);
            if (shape.Kind == StatementKind.Other)
            {
                // Not a query to loop over, and perhaps not even SQL when the log was cut off.
                previous[request] = null;
                continue;
            }

            var shown = Shared(texts, Cut(
                command.ShownLength == command.Sql.Length
                    ? shape.Shown
                    : SqlShape.Of(command.Sql[..command.ShownLength], command.Parameters).Shown + " ...",
                MaxSqlLength));
            var key = (command.Request, command.Overlap, Shape: Digest(shape.Key));
            if (!groups.TryGetValue(key, out var repeats))
            {
                repeats = new Repeats(command.Request, key.Shape, shape.Kind, command.Line)
                {
                    Sql = shown!,
                    Tag = Shared(texts, Cut(shape.Tag, MaxTagLength)),
                    PrecedingSql = previous.GetValueOrDefault(request),
                };
                groups.Add(key, repeats);
            }

            repeats.Add(command, shape);
            previous[request] = shown;
        }

        // Too few to report by themselves, but the rest may be among the commands of the overlap that followed.
        foreach (var part in groups.Values.Where(g => g.Count < MinExecutions && g.Request is not null))
        {
            if (reader.OverlappedRequests.TryGetValue(part.Request!, out var overlap)
                && groups.TryGetValue((null, overlap, part.Shape), out var rest))
            {
                rest.Add(part);
            }
        }

        var findings = groups.Values
            .Where(g => g.Count >= MinExecutions)
            .GroupBy(g => (g.Shape, g.Kind, IsKnownRequest: g.Request is not null)) // Whole-log counts must not hide a request's.
            .Select(sameShape => ToFinding([.. sameShape], reader))
            .OrderByDescending(f => f.Severity)
            .ThenByDescending(f => f.Executions)
            .ThenBy(f => f.LineNumber)
            .ToList();
        var requests = previous.Keys.Count(k => k.Request is not null);
        return new LogAnalysis(
            commandCount,
            requests,
            [.. findings.Take(MaxFindings)],
            findings.Count > MaxFindings,
            Note(commandCount, requests, reader.HasOverlappingRequests));
    }

    private static LogFinding ToFinding(List<Repeats> requests, CommandLogReader reader)
    {
        var worst = requests.MaxBy(r => r.Count)!;
        var isKnownRequest = worst.Request is not null;
        return new LogFinding(
            worst.Kind,
            isKnownRequest && worst.Count >= HighExecutions ? Severity.High : Severity.Medium,
            worst.Count,
            worst.Milliseconds,
            isKnownRequest ? requests.Count : 0,
            reader.EndpointOf(worst.Request),
            worst.Line,
            worst.Sql,
            worst.Tag,
            worst.PrecedingSql,
            Message(worst.Kind, worst.Count, isKnownRequest));
    }

    private static string Message(LogFindingKind kind, int count, bool isKnownRequest)
    {
        var runs = string.Create(
            CultureInfo.InvariantCulture,
            $"ran {count} times {(isKnownRequest ? "in one request" : "in this log, possibly in separate requests")}");
        return kind switch
        {
            LogFindingKind.NPlusOne =>
                $"The same query {runs}, once per row of an earlier result (N+1) if it is called in a loop or by lazy loading. "
                + "Load the rows in one query with a projection, Include or Contains.",
            LogFindingKind.DuplicateQuery =>
                $"The same query with the same values {runs}. Run it once and reuse the result.",
            LogFindingKind.RepeatedProcedure =>
                $"The same stored procedure {runs}. If it is called in a loop, pass all rows in one call, for example as a table-valued parameter.",
            _ => $"The same write {runs}. Call SaveChanges once after the loop so EF Core batches it, or use ExecuteUpdate or ExecuteDelete.",
        };
    }

    private static string? Note(int commands, int requests, bool overlapping) => (commands, requests, overlapping) switch
    {
        (0, _, _) => "No 'Executed DbCommand' entries found. Set the log level of Microsoft.EntityFrameworkCore.Database.Command to Information.",
        (_, _, true) => "Requests overlap in this log, so commands logged while they do are counted together. Turn on IncludeScopes to log the RequestId.",
        (_, 0, _) => "The log does not show which request ran a command, so counts cover the whole log. "
            + "Log one request only, or set Microsoft.AspNetCore.Hosting.Diagnostics to Information.",
        _ => null,
    };

    private static string? Cut(string? text, int length) =>
        text is null || text.Length <= length ? text : string.Concat(text.AsSpan(0, length), "...");

    private static string? Shared(HashSet<string> texts, string? text)
    {
        if (text is not null && texts.TryGetValue(text, out var known))
        {
            return known;
        }

        if (text is not null)
        {
            texts.Add(text);
        }

        return text;
    }

    private static UInt128 Digest(string text) =>
        BinaryPrimitives.ReadUInt128LittleEndian(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    /// <summary>
    /// The runs of one statement shape in one request. A log can have hundreds of thousands, so it
    /// keeps digests and what a finding shows, not the commands.
    /// </summary>
    private sealed class Repeats(string? request, UInt128 shape, StatementKind statement, int line)
    {
        private UInt128 _firstValues;
        private bool _hasOtherValues; // They changed between runs, or are hidden so that they may have.

        public string? Request { get; } = request;

        public UInt128 Shape { get; } = shape;

        public int Line { get; } = line;

        public required string Sql { get; init; }

        public string? Tag { get; init; }

        public string? PrecedingSql { get; init; }

        public int Count { get; private set; }

        public long Milliseconds { get; private set; }

        public LogFindingKind Kind =>
            statement == StatementKind.Write ? LogFindingKind.RepeatedWrite
            : statement == StatementKind.Procedure ? LogFindingKind.RepeatedProcedure
            : _hasOtherValues ? LogFindingKind.NPlusOne
            : LogFindingKind.DuplicateQuery;

        public void Add(Repeats other)
        {
            _hasOtherValues |= other._hasOtherValues || other._firstValues != _firstValues;
            Count += other.Count;
            Milliseconds += other.Milliseconds;
        }

        public void Add(LoggedCommand command, SqlShape shape)
        {
            var values = Digest($"{command.Parameters}\0{shape.Literals}");
            _firstValues = Count == 0 ? values : _firstValues;
            _hasOtherValues |= values != _firstValues || command.Parameters.Contains("='?'", StringComparison.Ordinal);
            Count++;
            Milliseconds += command.Milliseconds;
        }
    }
}
