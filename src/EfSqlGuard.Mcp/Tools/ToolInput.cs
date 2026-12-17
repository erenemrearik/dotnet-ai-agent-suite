using System.Globalization;
using ModelContextProtocol;

namespace EfSqlGuard.Mcp.Tools;

/// <summary>Input checks shared by the tools; failures reach the agent as tool errors it can fix.</summary>
internal static class ToolInput
{
    public static void Require(string? value, string name, int maxCharacters)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new McpException($"{name} is empty.");
        }

        if (value.Length > maxCharacters)
        {
            throw new McpException(string.Create(
                CultureInfo.InvariantCulture,
                $"{name} is {value.Length:N0} characters; the limit is {maxCharacters:N0}."));
        }
    }
}
