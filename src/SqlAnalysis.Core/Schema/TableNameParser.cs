using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlAnalysis.Core.Schema;

/// <summary>A requested table: the text as given, and its parsed schema (optional) and name.</summary>
internal sealed record RequestedTable(string Input, string? Schema, string Table);

/// <summary>
/// Parses table names such as <c>Orders</c>, <c>dbo.Orders</c> or <c>[sales].[Order Lines]</c>
/// with ScriptDom. Three- and four-part names are refused: only the connected database is inspected.
/// </summary>
internal static class TableNameParser
{
    // SQL Server identifiers are at most 128 characters (ScriptDom refuses longer ones). Quoted
    // with every ] doubled, a two-part name is at most 2 * (2 * 128 + 2) + 1 = 517 characters.
    private const int MaxNameLength = 517;

    public static IReadOnlyList<RequestedTable> Parse(IReadOnlyList<string> names, int maxTables)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
        {
            throw new ArgumentException("Give at least one table name.", nameof(names));
        }

        if (names.Count > maxTables)
        {
            throw new ArgumentException($"Give at most {maxTables} table names; {names.Count} were given.", nameof(names));
        }

        return names.Select(ParseOne).ToList();
    }

    private static RequestedTable ParseOne(string? input)
    {
        var name = input?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("A table name is empty.", nameof(input));
        }

        if (name.Length > MaxNameLength)
        {
            throw new ArgumentException($"A table name is longer than {MaxNameLength} characters.", nameof(input));
        }

        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(name);
        var parsed = parser.ParseSchemaObjectName(reader, out var errors);
        if (parsed is null || errors.Count > 0)
        {
            throw new ArgumentException($"'{name}' is not a table name. Use Table or Schema.Table.", nameof(input));
        }

        if (parsed.ServerIdentifier is not null || parsed.DatabaseIdentifier is not null)
        {
            throw new ArgumentException(
                $"'{name}' names another database or server. Use Table or Schema.Table; only the connected database is inspected.",
                nameof(input));
        }

        return new RequestedTable(name, parsed.SchemaIdentifier?.Value, parsed.BaseIdentifier.Value);
    }
}
