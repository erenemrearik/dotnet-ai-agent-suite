#:project ../src/SqlAnalysis.Core/SqlAnalysis.Core.csproj
#:project ../samples/BrokenShop.Api/BrokenShop.Api.csproj
#:package ModelContextProtocol
// EF Core builds its model at run time, which NativeAOT (the file-based app default) does not allow.
#:property PublishAot=false

// Shows what an agent gets back when it calls the EF SQL Guard tools on the BrokenShop sample: the
// audit of the release migration, and the plan summaries of two queries next to their raw plans.
//
// dotnet build src/EfSqlGuard.Mcp -c Release
// dotnet run demo/Demo.cs
//
// The demo creates a database of its own with a new name on each run, migrates and seeds it, and
// drops it at the end, so the sample's destructive migration never runs against other data. The
// server and login come from the EF_SQL_GUARD_DEMO_SERVER connection string, LocalDB by default;
// any database or database file it names is ignored. An environment variable keeps a password off
// the command line. That login creates the database, so it is also the one the MCP server uses
// here; outside a throw-away demo, give the server a login with only db_datareader and SHOWPLAN.
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrokenShop.Api;
using BrokenShop.Api.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SqlAnalysis.Core.ExecutionPlan;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var serverDll = FindServer();
var connectionString = new SqlConnectionStringBuilder(
    Environment.GetEnvironmentVariable("EF_SQL_GUARD_DEMO_SERVER") is { Length: > 0 } server
        ? server
        : ShopDatabase.DefaultConnectionString)
{
    InitialCatalog = $"EfSqlGuardDemo_{Guid.NewGuid():N}",
    AttachDBFilename = "",
}.ConnectionString;
// Ctrl+C stops the demo between steps instead of killing it, so the database is still dropped.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

await using var db = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlServer(connectionString).Options);
try
{
    // The release is audited against the database it would run on, so it is not applied yet.
    await db.Database.MigrateAsync("Initial", stop.Token);
    await RunAsync(db, connectionString, serverDll, stop.Token);
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.Error.WriteLine("Stopped.");
    return 1;
}
finally
{
    await db.Database.EnsureDeletedAsync(CancellationToken.None);
}

return 0;

static async Task RunAsync(ShopContext db, string connectionString, string serverDll, CancellationToken cancellationToken)
{
    // The server runs as its own process over stdio, as an MCP client would start it.
    await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
    {
        Name = "ef-sql-guard",
        Command = "dotnet",
        Arguments = [serverDll],
        EnvironmentVariables = new Dictionary<string, string?> { ["EF_SQL_GUARD_CONNECTION"] = connectionString },
    }), cancellationToken: cancellationToken);

    // 1. The release migration, as `dotnet ef migrations script Initial Release` prints it.
    var migration = ShopDatabase.Script(db, "Initial", "Release");
    Heading($"The BrokenShop release migration ({Lines(migration)} lines of SQL)");
    Call("audit_ef_migration");
    using (var audit = JsonDocument.Parse(await CallAsync(client, "audit_ef_migration", "migrationSql", migration, cancellationToken)))
    {
        var root = audit.RootElement;
        foreach (var finding in root.GetProperty("findings").EnumerateArray())
        {
            Finding(
                $"{finding.GetProperty("ruleId").GetString()} {finding.GetProperty("severity").GetString(),-8} line {finding.GetProperty("lineNumber").GetInt32()}",
                finding.GetProperty("message").GetString()!);
        }

        Console.WriteLine($"  safe for zero downtime: {root.GetProperty("isSafeForZeroDowntime").GetBoolean()}");
    }

    // 2. Two queries, as EF Core's ToQueryString() prints them, and their plan summaries. They need
    // the released schema and rows to plan for.
    await ShopDatabase.SetupAsync(db, cancellationToken);
    var rawTotal = 0;
    var summaryTotal = 0;
    foreach (var name in (string[])["orders-in-year", "orders-with-status"])
    {
        var sql = ShopQueries.Samples(db).Single(sample => sample.Name == name).Sql;
        var rawPlan = await new ShowPlanXmlFetcher(connectionString).FetchAsync(sql, cancellationToken);
        Heading($"The \"{name}\" query ({Lines(sql)} lines of SQL)");
        Call("analyze_ef_query");
        var summaryJson = await CallAsync(client, "analyze_ef_query", "sql", sql, cancellationToken);
        using var summary = JsonDocument.Parse(summaryJson);
        foreach (var finding in summary.RootElement.GetProperty("findings").EnumerateArray())
        {
            Finding(
                $"{finding.GetProperty("kind").GetString()} {finding.GetProperty("severity").GetString()}",
                finding.GetProperty("message").GetString()!);
        }

        foreach (var index in summary.RootElement.GetProperty("missingIndexes").EnumerateArray())
        {
            var included = Columns(index, "includedColumns");
            Finding(
                $"MissingIndex {index.GetProperty("impactPercent").GetDouble():0}% cheaper",
                $"an index on {index.GetProperty("table").GetString()} keyed on {Columns(index, "keyColumns")}"
                    + (included.Length > 0 ? $", including {included}" : ""));
        }

        Console.WriteLine($"  summary {Size(summaryJson)}, raw SHOWPLAN_XML {Size(rawPlan)}");
        rawTotal += rawPlan.Length;
        summaryTotal += summaryJson.Length;
    }

    Heading($"The agent read {summaryTotal:N0} characters of plan summary instead of {rawTotal:N0} of plan XML");
}

static async Task<string> CallAsync(McpClient client, string tool, string argument, string value, CancellationToken cancellationToken)
{
    var result = await client.CallToolAsync(tool, new Dictionary<string, object?> { [argument] = value }, cancellationToken: cancellationToken);
    var text = result.Content.OfType<TextContentBlock>().Single().Text;
    return result.IsError == true ? throw new InvalidOperationException($"{tool} failed: {text}") : text;
}

// The server is started from its build output, so the demo shows the code in this checkout.
static string FindServer()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "DotnetAiSuite.slnx")))
        {
            var dll = Path.Combine(dir.FullName, "src", "EfSqlGuard.Mcp", "bin", "Release", "net10.0", "EfSqlGuard.Mcp.dll");
            return File.Exists(dll) ? dll : throw new FileNotFoundException("Build the server first: dotnet build src/EfSqlGuard.Mcp -c Release", dll);
        }
    }

    throw new DirectoryNotFoundException("Run the demo from inside the repository.");
}

static void Heading(string text)
{
    Console.WriteLine();
    Console.WriteLine($"# {text}");
}

static void Call(string tool) => Console.WriteLine($"> {tool}");

// A finding is a label line and its message wrapped below it, so it reads in a narrow terminal.
static void Finding(string label, string message)
{
    Console.WriteLine($"  {label}");
    var line = new StringBuilder("    ");
    foreach (var word in message.Split(' '))
    {
        if (line.Length + word.Length > 96)
        {
            Console.WriteLine(line.ToString().TrimEnd());
            line.Clear().Append("    ");
        }

        line.Append(word).Append(' ');
    }

    Console.WriteLine(line.ToString().TrimEnd());
}

static string Columns(JsonElement index, string property) =>
    string.Join(", ", index.GetProperty(property).EnumerateArray().Select(column => column.GetString()));

static int Lines(string text) => text.TrimEnd().Split('\n').Length;

// About four characters per token is the usual rough estimate for English text and code.
static string Size(string text) => $"{text.Length:N0} chars (~{text.Length / 4:N0} tokens)";
