using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace EfSqlGuard.Mcp;

/// <summary>
/// Turns SQL Server errors into messages an agent may see. The connection string is private:
/// connection and login errors are replaced by a generic message, and the configured server,
/// database and login names are masked in every other message.
/// </summary>
internal static class SqlServerErrors
{
    // Login and database-access errors; their text names the configured login or database.
    // Network and other fatal errors are severity 20 or higher.
    private static readonly FrozenSet<int> ConnectionErrorNumbers =
        FrozenSet.Create(916, 4060, 4064, 18452, 18456, 18486, 18487, 18488);

    // failure: what went wrong, e.g. "SQL Server could not compile the query".
    public static string Describe(SqlException exception, string? connectionString, string failure)
    {
        if (exception.Class >= 20 || ConnectionErrorNumbers.Contains(exception.Number))
        {
            return $"Could not connect to the configured database (SQL Server error {exception.Number}). "
                + $"Check {EfSqlGuardOptions.ConnectionVariable}, and that its login can open the database.";
        }

        var messages = exception.Errors.Cast<SqlError>().Select(error => error.Message).ToList();
        if (messages.Count == 0)
        {
            messages.Add(exception.Message);
        }

        return $"{failure}: {Redact(Limit(messages), connectionString)}";
    }

    internal const int MaxMessages = 5;
    internal const int MaxMessageCharacters = 300;

    /// <summary>
    /// Joins SQL Server's messages for a batch, keeping the first few and shortening long ones:
    /// a query with many bad column names would otherwise produce a huge tool response.
    /// </summary>
    internal static string Limit(IReadOnlyList<string> messages)
    {
        var kept = messages
            .Take(MaxMessages)
            .Select(m => m.Length <= MaxMessageCharacters ? m : string.Concat(m.AsSpan(0, MaxMessageCharacters), "..."));
        var text = string.Join(" ", kept);
        return messages.Count > MaxMessages
            ? $"{text} ({messages.Count - MaxMessages} more errors omitted.)"
            : text;
    }

    /// <summary>Masks the server, database and login names of the connection string in a message.</summary>
    public static string Redact(string message, string? connectionString)
    {
        if (string.IsNullOrEmpty(connectionString))
        {
            return message;
        }

        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            return message;
        }

        (string Value, string Placeholder)[] names =
        [
            (builder.DataSource, "<server>"),
            (builder.InitialCatalog, "<database>"),
            (builder.UserID, "<login>"),
        ];

        foreach (var (value, placeholder) in names.OrderByDescending(n => n.Value.Length))
        {
            if (value.Length > 0)
            {
                // Whole names only, so a short login such as "sa" does not mangle ordinary words.
                message = Regex.Replace(
                    message,
                    $@"(?<![\w]){Regex.Escape(value)}(?![\w])",
                    placeholder,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1));
            }
        }

        return message;
    }
}
