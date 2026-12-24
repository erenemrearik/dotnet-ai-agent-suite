using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SqlAnalysis.Core.CommandLog;

/// <summary>One "Executed DbCommand" entry.</summary>
/// <param name="Sql">The command text.</param>
/// <param name="Request">Identifies the request that ran it, or null when the log does not show one.</param>
/// <param name="Overlap">Numbers the stretch of overlapping requests it is in when they hide its own, otherwise 0.</param>
/// <param name="Parameters">As logged; values are <c>'?'</c> unless sensitive data logging is on.</param>
/// <param name="Milliseconds">The logged duration.</param>
/// <param name="Line">1-based line of the entry.</param>
internal sealed record LoggedCommand(string Sql, string Parameters, long Milliseconds, int Line, string? Request, int Overlap)
{
    /// <summary>
    /// Length of the part of <see cref="Sql"/> that is certainly SQL. The rest may be other output of
    /// the application, so it only helps to tell statements apart and must not be shown.
    /// </summary>
    public int ShownLength { get; init; } = Sql.Length;

    /// <summary>The text of a <c>CommandType.StoredProcedure</c> command is only a name: make it the call it is.</summary>
    public LoggedCommand WithType(string? commandType) => commandType == "StoredProcedure"
        ? this with { Sql = "EXEC " + Sql, ShownLength = ShownLength + "EXEC ".Length }
        : this;
}

/// <summary>
/// Reads EF Core's "Executed DbCommand" entries from the console formatters (simple, single-line,
/// systemd, JSON, with or without scopes), <c>LogTo</c> and Serilog text or JSON files. A request
/// is known by the RequestId scope or else by ASP.NET Core's "Request starting" entries.
/// </summary>
internal sealed partial class CommandLogReader
{
    private const string Executed = "Executed DbCommand (";
    private const int MaxHeaderLines = 200;
    private const int MaxEndpointLength = 200;

    private readonly Dictionary<string, string> _endpoints = new(StringComparer.Ordinal);
    private readonly StringBuilder _header = new();
    private readonly StringBuilder _sql = new();
    private LoggedCommand? _pending;
    private int _headerLines;
    private int _headerStart;
    private bool _isIndented;
    private bool _isInText;
    private int _commentDepth;
    private bool _isInFirstComment;
    private int? _shownLength;
    private string? _commandType;
    private HashSet<string> _parameterNames = [];
    private string? _scopeRequest;
    private int _line;
    private int _requestsStarted;
    private int _requestsActive;
    private bool _isOverlapping;
    private int _overlaps;

    /// <summary>True when a request started before the previous one ended and no RequestId tells them apart.</summary>
    public bool HasOverlappingRequests { get; private set; }

    /// <summary>
    /// The first request of each stretch of overlapping ones, and the number of the stretch: some of
    /// the commands in it may be the request's too.
    /// </summary>
    public Dictionary<string, int> OverlappedRequests { get; } = new(StringComparer.Ordinal);

    private int Overlap => _isOverlapping && Request is null ? _overlaps : 0;

    private string? Request =>
        _scopeRequest ?? (_requestsActive > 0 && !_isOverlapping ? string.Create(CultureInfo.InvariantCulture, $"#{_requestsStarted}") : null);

    /// <summary>Route or action of a request, when "Executing endpoint" was logged.</summary>
    public string? EndpointOf(string? request) => request is null ? null : _endpoints.GetValueOrDefault(request);

    public IEnumerable<LoggedCommand> Read(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            _line++;
            var line = raw.Contains('\e', StringComparison.Ordinal) ? AnsiColor().Replace(raw, string.Empty) : raw;
            if (_pending is not null)
            {
                if (ContinuesSql(line))
                {
                    ReadTokens(line);
                    _sql.Append(line).Append('\n');
                    continue;
                }

                yield return Complete();
            }

            if (_headerLines > 0 && !EntryStart().IsMatch(line))
            {
                // A logged value with a line break splits the header.
                _header.Append('\n').Append(line);
                _headerLines++;
            }
            else if (line.StartsWith('{') && ReadJson(line, out var command))
            {
                if (command is not null)
                {
                    yield return command;
                }

                continue;
            }
            else if (!StartsHeader(line))
            {
                continue;
            }

            if (ReadHeader(line))
            {
                yield return Complete();
            }
        }

        if (_pending is not null)
        {
            yield return Complete();
        }
    }

    // Handles everything but SQL lines; true when the line starts an "Executed DbCommand" entry.
    private bool StartsHeader(string line)
    {
        _headerLines = 0; // An unfinished header was cut off.
        var start = line.IndexOf(Executed, StringComparison.Ordinal);
        var prefix = start < 0 ? line : line[..start];
        if (EntryStart().IsMatch(line))
        {
            _scopeRequest = null;
        }

        if (RequestScope().Match(prefix) is { Success: true } scope)
        {
            _scopeRequest = scope.Groups[1].Value;
        }

        if (start < 0)
        {
            ReadRequestEvent(line);
            return false;
        }

        _header.Clear().Append(line, start, line.Length - start);
        _isIndented = char.IsWhiteSpace(line[0]); // The console indents the whole message; SQL may have an indent of its own.
        _headerLines = 1;
        _headerStart = _line;
        return true;
    }

    // True when the whole command, SQL included, was on the header line.
    private bool ReadHeader(string lastLine)
    {
        // Match only once, on the line that ends the header, so that a long one is not read again and again.
        if (!lastLine.Contains("CommandTimeout='", StringComparison.Ordinal))
        {
            _headerLines = _headerLines >= MaxHeaderLines ? 0 : _headerLines;
            return false;
        }

        _headerLines = 0;
        var match = CommandHeader().Match(_header.ToString());
        if (!match.Success)
        {
            return false;
        }

        _commandType = match.Groups["type"].Value;
        _parameterNames = SqlShape.ParameterNames(match.Groups["parameters"].Value);
        _shownLength = null;
        _isInText = false;
        _commentDepth = 0;
        _isInFirstComment = false;
        _sql.Clear().Append(match.Groups["sql"].Value.Trim());
        _pending = new LoggedCommand(
            string.Empty, match.Groups["parameters"].Value, Milliseconds(match.Groups["ms"].Value), _headerStart, Request, Overlap);
        return _sql.Length > 0;
    }

    private bool ContinuesSql(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return true;
        }

        // The line after the header is the command. Later ones may be any output of the application,
        // secrets included: they are shown only when they read like the SQL that EF Core writes.
        // The command ends at a line that cannot continue it, or where the indentation of the entry does.
        var isFirst = _sql.Length == 0;
        var continues = (_isIndented ? char.IsWhiteSpace(line[0]) : !EntryStart().IsMatch(line))
            && (isFirst || _isInText || _commentDepth > 0 || AnySqlLine().IsMatch(line) || IsUnfinished());
        if (continues && !isFirst && _shownLength is null
            && !IsShown(line))
        {
            _shownLength = _sql.Length;
        }

        return continues;
    }

    // The comment a command starts with never reaches the result, so only what follows it has to be
    // SQL. What looks like a later comment may be text, such as $$/*$$, and hides nothing for certain.
    private bool IsShown(string line)
    {
        var rest = _isInFirstComment ? line[CommentEnd(line, 0, _commentDepth).Index..] : line;
        return (_isInFirstComment && string.IsNullOrWhiteSpace(rest))
            || (EfSqlLine().IsMatch(rest) && SqlShape.IsCertainlySql(rest, _parameterNames));
    }

    // Remembers whether a line leaves a string or a block comment open, so that the next line belongs
    // to the command whatever it says.
    private void ReadTokens(string line)
    {
        var start = line.AsSpan().TrimStart();
        _isInFirstComment = _sql.Length == 0
            ? start.StartsWith("/*") && CommentEnd(line, line.Length - start.Length + 2, 1).Depth > 0
            : _isInFirstComment && CommentEnd(line, 0, _commentDepth).Depth > 0;
        var close = _isInText ? '\'' : '\0';
        (var i, _commentDepth) = CommentEnd(line, 0, _commentDepth);
        while (i < line.Length)
        {
            var c = line[i];
            var next = i + 1 < line.Length ? line[i + 1] : '\0';
            if (close != '\0')
            {
                close = c == close ? '\0' : close;
            }
            else if (c == '-' && next == '-')
            {
                break;
            }
            else if (c == '/' && next == '*')
            {
                (i, _commentDepth) = CommentEnd(line, i + 2, 1);
                continue;
            }
            else
            {
                close = c switch { '\'' or '"' or '`' => c, '[' => ']', _ => close };
            }

            i++;
        }

        _isInText = close == '\'';
    }

    // Where the block comment that is open at start ends, and how many are still open there. T-SQL nests them.
    private static (int Index, int Depth) CommentEnd(string line, int start, int depth)
    {
        var i = start;
        while (depth > 0 && i < line.Length)
        {
            var step = string.CompareOrdinal(line, i, "/*", 0, 2) == 0 ? 1 : string.CompareOrdinal(line, i, "*/", 0, 2) == 0 ? -1 : 0;
            depth += step;
            i += step == 0 ? 1 : 2;
        }

        return (Math.Min(i, line.Length), depth);
    }

    // True when the SQL so far ends where a statement cannot, such as after the comma of a column list.
    private bool IsUnfinished() =>
        UnfinishedSql().IsMatch(_sql.ToString(Math.Max(0, _sql.Length - 40), Math.Min(40, _sql.Length)));

    private LoggedCommand Complete()
    {
        var command = (_pending! with { Sql = _sql.ToString(), ShownLength = _shownLength ?? _sql.Length }).WithType(_commandType);
        _pending = null;
        return command;
    }

    private void ReadRequestEvent(string message)
    {
        if (RequestStarting().IsMatch(message))
        {
            if (_requestsActive > 0 && _scopeRequest is null && Request is { } overlapped)
            {
                OverlappedRequests[overlapped] = _overlaps + 1;
            }

            _overlaps += _requestsActive > 0 && !_isOverlapping ? 1 : 0;
            _isOverlapping |= _requestsActive > 0; // Which one a command belongs to is unknown until all have finished.
            HasOverlappingRequests |= _isOverlapping && _scopeRequest is null;
            _requestsStarted++;
            _requestsActive++;
        }
        else if (RequestFinished().IsMatch(message))
        {
            _requestsActive = Math.Max(0, _requestsActive - 1);
            _isOverlapping &= _requestsActive > 0;
        }
        else if (Endpoint().Match(message) is { Success: true } endpoint)
        {
            SetEndpoint(endpoint.Groups[1].Value);
        }
    }

    private void SetEndpoint(string name)
    {
        if (Request is { } request && EndpointName().IsMatch(name))
        {
            _endpoints[request] = name.Length <= MaxEndpointLength ? name : string.Concat(name.AsSpan(0, MaxEndpointLength), "...");
        }
    }

    // False when the line is not a JSON log entry after all.
    private bool ReadJson(string line, out LoggedCommand? command)
    {
        command = null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var places = ValuePlaces(root);
            _scopeRequest = Find(places, "RequestId");
            var message = Text(root, "Message") ?? Text(root, "RenderedMessage") ?? Text(root, "@m")
                ?? Text(root, "@mt") ?? Text(root, "MessageTemplate") ?? string.Empty;
            if (!message.StartsWith(Executed, StringComparison.Ordinal))
            {
                // Serilog's compact format has only the template; the name is a property.
                if (message.StartsWith("Executing endpoint ", StringComparison.Ordinal) && Find(places, "EndpointName") is { } endpoint)
                {
                    SetEndpoint(endpoint);
                }
                else
                {
                    ReadRequestEvent(message);
                }

                return true;
            }

            if (Find(places, "commandText") is { } sql)
            {
                command = new LoggedCommand(
                    sql, Find(places, "parameters") ?? string.Empty, Milliseconds(Find(places, "elapsed")), _line, Request, Overlap)
                    .WithType(Find(places, "commandType"));
            }
            else if (CommandHeader().Match(message) is { Success: true } match)
            {
                command = new LoggedCommand(
                    match.Groups["sql"].Value, match.Groups["parameters"].Value, Milliseconds(match.Groups["ms"].Value), _line, Request, Overlap)
                    .WithType(match.Groups["type"].Value);
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Serilog writes values to the entry itself or to Properties, the console to State and Scopes.
    private static List<JsonElement> ValuePlaces(JsonElement root)
    {
        List<JsonElement> places = [root];
        foreach (var name in (ReadOnlySpan<string>)["State", "Properties"])
        {
            if (root.TryGetProperty(name, out var values))
            {
                places.Add(values);
            }
        }

        if (root.TryGetProperty("Scopes", out var scopes) && scopes.ValueKind == JsonValueKind.Array)
        {
            places.AddRange(scopes.EnumerateArray());
        }

        return places;
    }

    private static string? Find(List<JsonElement> places, string name) =>
        places.Select(place => Text(place, name)).FirstOrDefault(value => value is not null);

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number when value.TryGetDouble(out var number) => ((long)number).ToString(CultureInfo.InvariantCulture),
                _ => null,
            }
            : null;

    // EF Core writes the duration with the culture's group separators.
    private static long Milliseconds(string? elapsed) =>
        long.TryParse(string.Concat((elapsed ?? string.Empty).Where(char.IsAsciiDigit)), CultureInfo.InvariantCulture, out var ms) ? ms : 0;

    [GeneratedRegex(@"\e\[[0-9;]*m", RegexOptions.NonBacktracking)]
    private static partial Regex AnsiColor();

    // A console level, a date or time, a Serilog level, a systemd priority or a JSON object.
    [GeneratedRegex("""^(?:(?:trce|dbug|info|warn|fail|crit): |\[?\d{1,4}[-./]\d{1,2}[-./]\d{1,4}|\[?\d{1,2}:\d{2}|\[[A-Z]{3}\]|<\d>|\{")""", RegexOptions.NonBacktracking)]
    private static partial Regex EntryStart();

    [GeneratedRegex(@"^Executed DbCommand \((?<ms>[^)]*)ms\) \[Parameters=\[(?<parameters>.*?)\], CommandType='(?<type>\w+)', CommandTimeout='\d+'\](?<sql>.*)$", RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex CommandHeader();

    private const string SqlLineStart =
        @"^\s*(?:--|/\*|\)|\((?:[@?]|\s*$)|(?:SELECT|FROM|WHERE|AND|OR|ORDER BY|GROUP BY|HAVING|INNER|LEFT|RIGHT|FULL|CROSS|OUTER|JOIN|ON|UNION|EXCEPT|INTERSECT|OFFSET|FETCH|LIMIT|WITH|AS|CASE|WHEN|ELSE|END|INSERT|VALUES|OUTPUT|UPDATE|SET|DELETE|MERGE|USING|RETURNING|DECLARE|EXEC|EXECUTE|APPLY|PIVOT|UNPIVOT|WINDOW|OVER|PARTITION BY|THEN|BETWEEN|LIKE|ESCAPE|COLLATE|NOT EXISTS|EXISTS|IS NULL|IS NOT|FOR (?:JSON|XML|UPDATE|SHARE|SYSTEM_TIME))\b|(?:IN|OPTION) ?\(|[,+=<>])";

    // A clause in upper case, an operator, a parenthesis or a comment.
    [GeneratedRegex(SqlLineStart, RegexOptions.NonBacktracking)]
    private static partial Regex EfSqlLine();

    [GeneratedRegex(SqlLineStart, RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex AnySqlLine();

    [GeneratedRegex(@"(?:[,(=<+]|\b(?:SELECT|DISTINCT|FROM|JOIN|WHERE|AND|OR|NOT|ON|BY|SET|IN|INTO|UPDATE|VALUES)|\bTOP ?\(?[@\w]+\)?(?: PERCENT)?(?: WITH TIES)?)\s*$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex UnfinishedSql();

    // Serilog's compact format stores the template: "Request starting {Protocol} {Method} ...".
    [GeneratedRegex(@"\bRequest starting (?:HTTP/|\{)", RegexOptions.NonBacktracking)]
    private static partial Regex RequestStarting();

    [GeneratedRegex(@"\bRequest finished (?:HTTP/|\{)", RegexOptions.NonBacktracking)]
    private static partial Regex RequestFinished();

    // The scopes of the console: "=> ConnectionId:X => RequestPath:/ RequestId:X:1", on a line of their
    // own or after the category. Other text may mention a RequestId of something else.
    [GeneratedRegex(@"^(?:\s+|\S[^\[]*\[\d+\] )=> (?:.*?\s)??RequestId:([^\s,]+)", RegexOptions.NonBacktracking)]
    private static partial Regex RequestScope();

    // A route, "HTTP: GET /orders/{id:int}", a page, "/Orders/Index", or an action, "Shop.Orders.Get (Shop)".
    // An application can choose any other name, or log text that only looks like this entry.
    [GeneratedRegex(@"^(?:(?:HTTP: [A-Z, ]+ |gRPC - )?/(?:[\w./~()*?-]|\{[\w:.*?(),-]+\})*|[A-Za-z_][\w.+<>`]* \([A-Za-z_][\w.-]*\))$", RegexOptions.NonBacktracking)]
    private static partial Regex EndpointName();

    [GeneratedRegex(@"Executing endpoint '([^']+)'", RegexOptions.NonBacktracking)]
    private static partial Regex Endpoint();
}
