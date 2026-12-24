using System.Reflection;
using System.Text.Json;

namespace EfSqlGuard.Mcp.Tests;

/// <summary>
/// .mcp/server.json travels inside the NuGet package; NuGet.org builds the client configuration
/// from it and the MCP Registry checks it against the package, so it must match the build.
/// </summary>
public sealed class PackageManifestTests
{
    private static readonly string PackageVersion = typeof(EfSqlGuardServer).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion
        .Split('+')[0];

    [Fact]
    public void Server_json_names_this_package_and_version()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "server.json")));
        var root = manifest.RootElement;
        var package = root.GetProperty("packages").EnumerateArray()
            .Single(p => p.GetProperty("registryType").GetString() == "nuget");

        root.GetProperty("version").GetString().ShouldBe(PackageVersion);
        package.GetProperty("version").GetString().ShouldBe(PackageVersion);
        package.GetProperty("identifier").GetString().ShouldBe(typeof(EfSqlGuardServer).Assembly.GetName().Name);
        root.GetProperty("description").GetString()!.Length.ShouldBeLessThanOrEqualTo(100);
    }

    [Fact]
    public void Server_json_declares_the_connection_variable_as_an_optional_secret()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "server.json")));
        var variable = manifest.RootElement.GetProperty("packages")[0].GetProperty("environmentVariables").EnumerateArray()
            .Single(v => v.GetProperty("name").GetString() == EfSqlGuardOptions.ConnectionVariable);

        variable.GetProperty("isRequired").GetBoolean().ShouldBeFalse();
        variable.GetProperty("isSecret").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public void The_github_action_runs_this_version() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "action.yml"))
            .ShouldContain($"dnx EfSqlGuard.Mcp@{PackageVersion} ");
}
