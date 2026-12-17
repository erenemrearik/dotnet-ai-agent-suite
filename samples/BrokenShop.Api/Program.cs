using BrokenShop.Api;
using BrokenShop.Api.Data;
using Microsoft.EntityFrameworkCore;

// dotnet run -- setup                 create the database, apply migrations, add sample rows
// dotnet run -- script [--from Name]  print the migration script (all, or after migration Name)
// dotnet run -- sql                   print the SQL of each sample query
// dotnet run                          start the API
var command = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : null;
var builder = WebApplication.CreateBuilder(command is null ? args : args[1..]);

// EF logs every command it runs; keep that for the API, where the SQL is the point. The one-shot
// commands print SQL to stdout for other tools, so their logs go to stderr, warnings and up only.
if (command is not null)
{
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
}

builder.Services.AddDbContext<ShopContext>(options => options.UseSqlServer(
    builder.Configuration.GetConnectionString("BrokenShop") ?? ShopDatabase.DefaultConnectionString));

var app = builder.Build();

if (command is not null)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    switch (command)
    {
        case "setup":
            await ShopDatabase.SetupAsync(db);
            Console.WriteLine("BrokenShop database is ready.");
            return 0;
        case "script":
            Console.Write(ShopDatabase.Script(db, app.Configuration["from"], app.Configuration["to"]));
            return 0;
        case "sql":
            foreach (var (name, sql) in ShopQueries.Samples(db))
            {
                Console.WriteLine($"-- {name}");
                Console.WriteLine(sql);
                Console.WriteLine();
            }

            return 0;
        default:
            await Console.Error.WriteLineAsync($"Unknown command '{command}'. Use setup, script or sql.");
            return 1;
    }
}

app.MapShopEndpoints();
await app.RunAsync();
return 0;
