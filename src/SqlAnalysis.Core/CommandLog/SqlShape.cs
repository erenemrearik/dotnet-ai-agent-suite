using System.Text;
using System.Text.RegularExpressions;

namespace SqlAnalysis.Core.CommandLog;

internal enum StatementKind
{
    Other,
    Read,
    Write,
    Procedure,
}

/// <summary>
/// A statement without what changes between runs: literals become <c>?</c>, whitespace collapses,
/// comments go and lists after <c>IN</c> shrink to one entry. A small scanner instead of a T-SQL
/// parser, because a log may be cut off or come from another provider.
/// </summary>
/// <param name="Key">The normalised statement, to group by. It may hold text that must not be shown.</param>
/// <param name="Shown">
/// The statement for the result. It is built from what is known to be harmless: SQL words, parameters
/// and names in places where only a name can be. Every other word is <c>?</c>, so text that is no SQL
/// after all, or a literal in a syntax this scanner does not know, stays hidden.
/// </param>
/// <param name="Literals">The removed literals and the parameters used, only to compare two runs.</param>
/// <param name="Tag">
/// The comment in front of the statement, where <c>TagWith</c> puts it, or null. Later comments may
/// be commented-out SQL, and one that a single-line log joined with the SQL has no certain end.
/// </param>
/// <param name="Kind">What the statement does.</param>
internal sealed partial record SqlShape(string Key, string Shown, string Literals, string? Tag, StatementKind Kind)
{
    private const string Withheld = "(not shown: the end of a comment or text in it is not certain)";

    // Words that can only be followed by a table, an alias, a type or a procedure.
    private static readonly HashSet<string> NameLeads = new(StringComparer.OrdinalIgnoreCase)
    {
        "FROM", "JOIN", "INTO", "UPDATE", "AS", "EXEC", "EXECUTE",
    };

    private static readonly HashSet<string> SqlWords = new(
        """
        SELECT DISTINCT TOP PERCENT TIES FROM WHERE AND OR NOT NULL IS IN LIKE ESCAPE BETWEEN EXISTS ANY ALL SOME
        INNER LEFT RIGHT FULL OUTER CROSS APPLY JOIN ON AS UNION EXCEPT INTERSECT WITH RECURSIVE LATERAL
        GROUP ORDER BY HAVING ASC DESC OFFSET FETCH NEXT FIRST ROW ROWS ONLY LIMIT OVER PARTITION RANGE
        UNBOUNDED PRECEDING FOLLOWING CURRENT CASE WHEN THEN ELSE END INSERT INTO VALUES DEFAULT UPDATE SET
        DELETE MERGE USING MATCHED TARGET SOURCE OUTPUT INSERTED DELETED RETURNING EXEC EXECUTE DECLARE BEGIN
        NOCOUNT IMPLICIT_TRANSACTIONS OFF COLLATE AT TIME ZONE FOR JSON PATH AUTO WITHOUT_ARRAY_WRAPPER
        TEMPORAL SYSTEM_TIME OF TO CONTAINED OPTION RECOMPILE NOLOCK READPAST UPDLOCK HOLDLOCK ROWLOCK
        READCOMMITTED SERIALIZABLE VALUE MAX YEAR QUARTER MONTH DAY DAYOFYEAR WEEK WEEKDAY HOUR MINUTE SECOND
        MILLISECOND MICROSECOND NANOSECOND BIT TINYINT SMALLINT INT BIGINT DECIMAL NUMERIC MONEY FLOAT REAL
        DATE DATETIME DATETIME2 DATETIMEOFFSET CHAR VARCHAR NCHAR NVARCHAR TEXT BINARY VARBINARY
        UNIQUEIDENTIFIER XML TRUE FALSE
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Functions = new(
        """
        COUNT COUNT_BIG SUM AVG MIN MAX COALESCE ISNULL NULLIF CAST CONVERT ROW_NUMBER DATEPART DATEADD DATEDIFF
        GETDATE GETUTCDATE LEN LOWER UPPER SUBSTRING REPLACE CHARINDEX TRIM LTRIM RTRIM CONCAT ABS ROUND FLOOR
        CEILING OPENJSON JSON_VALUE JSON_QUERY STRING_AGG
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
        StringComparer.OrdinalIgnoreCase);

    /// <param name="sql">The command text.</param>
    /// <param name="parameters">The logged parameter list; a parameter is shown only when it is in it.</param>
    public static SqlShape Of(string sql, string parameters) => new Scanner(sql.Trim(), ParameterNames(parameters)).Scan();

    /// <summary>
    /// True when a line holds nothing but SQL words, known functions, logged parameters, quoted names,
    /// literals and the short aliases EF Core makes. A keyword in front does not make a line SQL.
    /// </summary>
    public static bool IsCertainlySql(string line, HashSet<string> parameters) =>
        Word().Matches(QuotedToken().Replace(line, " ")).All(word =>
            char.IsAsciiDigit(word.Value[0])
            || SqlWords.Contains(word.Value)
            || Functions.Contains(word.Value)
            || IsParameter(word.Value, parameters)
            || ShortAlias().IsMatch(word.Value));

    /// <summary>The names in a logged parameter list.</summary>
    public static HashSet<string> ParameterNames(string parameters) =>
        [.. ParameterName().Matches(parameters).Select(m => m.Groups[1].Value)];

    // EF Core's own names are harmless even when a cut-off list lacks them.
    private static bool IsParameter(string word, HashSet<string> names) =>
        word[0] == '@' && (names.Contains(word) || GeneratedParameter().IsMatch(word));

    // EF Core puts SET statements in front of the statements of SaveChanges.
    private static StatementKind KindOf(string key)
    {
        var first = FirstKeyword().Match(key).Groups[1];
        return first.Value.ToUpperInvariant() switch
        {
            "SELECT" => StatementKind.Read,
            "INSERT" or "UPDATE" or "DELETE" or "MERGE" => StatementKind.Write,
            "EXEC" or "EXECUTE" => StatementKind.Procedure,
            "WITH" => WritesAfterCte(key, first.Index) ? StatementKind.Write : StatementKind.Read,
            _ => StatementKind.Other,
        };
    }

    // The CTE bodies are in parentheses, so the first verb outside them is the statement's own.
    private static bool WritesAfterCte(string key, int start)
    {
        var depth = 0;
        foreach (var token in CteToken().EnumerateMatches(key, start))
        {
            var text = key.AsSpan(token.Index, token.Length);
            if (text is "(" or ")")
            {
                depth += text is "(" ? 1 : -1;
            }
            else if (depth == 0 && text[0] is not ('[' or '"'))
            {
                return !text.Equals("SELECT", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    private sealed class Scanner(string sql, HashSet<string> parameters)
    {
        private readonly StringBuilder _key = new(sql.Length);
        private readonly StringBuilder _shown = new(sql.Length);
        private readonly StringBuilder _literals = new();
        private readonly HashSet<string> _aliases = [.. Alias().Matches(sql).Select(m => m.Groups[1].Value)];
        private readonly int _lastNewLine = sql.LastIndexOf('\n');
        private readonly int _lastQuote = sql.AsSpan().LastIndexOfAny('\'', '"', '$');
        private string? _tag;
        private string _lead = string.Empty; // The word before, when it leads to a name.
        private string _word = string.Empty; // The word before, when nothing but space or a comment follows it.
        private (int Key, int Shown)? _list; // Where the values after IN ( start, while there are only values.
        private bool _isInName; // The token before was a shown name, so a dot continues it.
        private bool _continuesName; // The token before was that dot.
        private int _arrayDepth; // Inside the brackets of a PostgreSQL array, which hold values.

        // MySQL and PostgreSQL can escape a quote with a backslash, and Oracle has quotes of its own,
        // so it is not certain where text ends. LIKE ... ESCAPE '\' is no such case.
        private bool _isWithheld = UncertainQuote().IsMatch(EscapeClause().Replace(sql, " "));

        public SqlShape Scan()
        {
            var i = 0;
            while (i < sql.Length)
            {
                i = Next(i);
            }

            var key = _key.ToString().Trim();
            var shown = _isWithheld ? Withheld : _shown.ToString().Trim();
            return new SqlShape(key, shown, _literals.ToString(), _tag, KindOf(key));
        }

        // Handles the token at i and returns where the next one starts.
        private int Next(int i)
        {
            var c = sql[i];

            // SELECT[O'Brien] is a name in T-SQL, so a quote in what looks like an array may not start text.
            _isWithheld |= _arrayDepth > 0 && (c is '\'' or '"' or '`' or '$' || At(i, "--") || At(i, "/*"));
            if (char.IsWhiteSpace(c))
            {
                Space();
                return i + 1;
            }

            if (At(i, "--") || At(i, "/*"))
            {
                return Comment(i);
            }

            if (c == '\'' || (c is 'N' or 'n' && At(i + 1, "'")))
            {
                return Literal(i, QuotedEnd(c == '\'' ? i : i + 1, '\''));
            }

            if (c == '$' && DollarQuote(i) is { } quote)
            {
                var close = sql.IndexOf(quote, i + quote.Length, StringComparison.Ordinal);
                return Literal(i, close < 0 ? sql.Length : close + quote.Length);
            }

            if (c is '[' or ']' && (_arrayDepth > 0 || (c == '[' && StartsArray(i))))
            {
                _arrayDepth += c == '[' ? 1 : -1;
            }
            else if (c is '[' or '"' or '`')
            {
                var end = QuotedEnd(i, c == '[' ? ']' : c);
                _isWithheld |= c == '[' && sql.AsSpan(i, end - i).Contains('\'');
                return c == '"' && !IsQuotedName(end) ? TextOrName(i, end) : Name(i, end);
            }

            if (char.IsAsciiDigit(c))
            {
                var end = i + 1;
                while (end < sql.Length && (char.IsAsciiLetterOrDigit(sql[end]) || sql[end] == '.'))
                {
                    end++;
                }

                return Literal(i, end);
            }

            if (IsNamePart(c))
            {
                return Word(i);
            }

            if (c is '(' or ')' or '?')
            {
                _literals.Append(c); // IN (1, 2) ... IN (3) and IN (1) ... IN (2, 3) have the same key.
            }

            if (c == ')' && _list is { } list && _key.Length > list.Key)
            {
                _key.Length = list.Key;
                _shown.Length = list.Shown;
                _key.Append("...");
                _shown.Append("...");
            }

            _key.Append(c);
            _shown.Append(c);
            _list = c == '(' && _word.Equals("IN", StringComparison.OrdinalIgnoreCase) ? (_key.Length, _shown.Length)
                : c is ',' or '?' ? _list
                : null;
            _continuesName = c == '.' && _isInName;
            _isInName = false;
            _word = string.Empty;
            _lead = string.Empty;
            return i + 1;
        }

        private int Word(int i)
        {
            var end = i + 1;
            while (end < sql.Length && IsNamePart(sql[end]))
            {
                end++;
            }

            var word = sql[i..end];

            // A temporary table in T-SQL, but a comment in MySQL, where a quote starts no text.
            _isWithheld |= word[0] == '#' && (_lead.Length == 0 || word.Length == 1);
            if (_lead.Length > 0 || _continuesName || (_aliases.Contains(word) && At(end, ".")))
            {
                return Name(i, end);
            }

            var isKnown = IsParameter(word, parameters) || SqlWords.Contains(word) || Functions.Contains(word);
            _key.Append(word);
            _shown.Append(isKnown ? word : "?");
            _isInName = false;
            _lead = NameLeads.Contains(word) && !_word.Equals("DISTINCT", StringComparison.OrdinalIgnoreCase) ? word : string.Empty;
            _word = word; // IS DISTINCT FROM compares; it names no table.
            var isParameter = IsParameterSyntax().IsMatch(word);
            _list = isParameter ? _list : null;
            if (isParameter)
            {
                _literals.Append(word).Append('\n'); // IN (@a) and IN (@b) have the same key.
            }

            return end;
        }

        private int Name(int i, int end)
        {
            _key.Append(sql, i, end - i);
            if (UnusualName().IsMatch(sql.AsSpan(i, end - i)))
            {
                _shown.Append('?'); // Such as [Password=x]: brackets do not make it a name.
            }
            else
            {
                _shown.Append(sql, i, end - i);
            }

            _lead = string.Empty;
            _word = string.Empty;
            _list = null;
            _continuesName = false;
            _isInName = true;
            return end;
        }

        private int Literal(int i, int end)
        {
            _key.Append('?');
            _shown.Append('?');
            _literals.Append(sql, i, end - i).Append('\n');
            _word = _lead = string.Empty;
            _continuesName = _isInName = false;
            return end;
        }

        // Hidden because it may be text, but part of the key because it may be a name.
        private int TextOrName(int i, int end)
        {
            _key.Append(sql, i, end - i);
            _shown.Append('?');
            _word = _lead = string.Empty;
            _list = null;
            _continuesName = _isInName = false;
            return end;
        }

        private int Comment(int i)
        {
            var isLine = sql[i] == '-';
            var end = !isLine ? BlockCommentEnd(i) : i < _lastNewLine ? sql.IndexOf('\n', i) : -1;
            if (end < 0)
            {
                // A single-line log formatter joined the comment and what follows it with a space, so
                // the statement starts at the next keyword at best. A quote in either would be
                // read as the start of a text that is really its end.
                var statement = StatementStart().Match(sql, i);
                _isWithheld |= _lastQuote > i;
                end = statement.Success ? statement.Index : sql.Length;
            }
            else if (_key.Length == 0 && _tag is null)
            {
                var comment = sql[(i + 2)..end].TrimEnd('/', '*').Trim();
                var tag = QuotedText().Replace(comment, "?");
                _tag = tag.Length > 0 && SafeTag().IsMatch(tag) && !MayHoldSecret().IsMatch(comment) ? tag : null;
            }

            Space();
            return end;
        }

        private void Space()
        {
            _isInName = false;
            if (_key.Length > 0 && _key[^1] != ' ')
            {
                _key.Append(' ');
                _shown.Append(' ');
            }
        }

        // Double quotes hold names in most databases but text in SQL Server with QUOTED_IDENTIFIER
        // OFF. IS DISTINCT FROM "text" and TRIM(... FROM "text") name no table, and EF Core gives
        // every table an alias.
        private bool IsQuotedName(int end) =>
            _continuesName
            || At(end, ".")
            || _lead.ToUpperInvariant() is "INTO" or "UPDATE" or "AS"
            || (_lead.Length > 0 && At(end, " AS "));

        // ARRAY[...], column[1] and their nested brackets; EF Core writes a space or a dot before a name.
        private bool StartsArray(int i)
        {
            if (i > 0 && (IsNamePart(sql[i - 1]) || sql[i - 1] is ']' or ')'))
            {
                return true;
            }

            var end = i;
            while (end > 0 && char.IsWhiteSpace(sql[end - 1]))
            {
                end--;
            }

            return end >= 5 && sql.AsSpan(end - 5, 5).Equals("ARRAY", StringComparison.OrdinalIgnoreCase);
        }

        // The opening $$ or $tag$ at i, or null for a parameter such as $1.
        private string? DollarQuote(int i)
        {
            var end = i + 1;
            while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] == '_'))
            {
                end++;
            }

            return At(end, "$") && !(end > i + 1 && char.IsDigit(sql[i + 1])) ? sql[i..(end + 1)] : null;
        }

        private bool At(int index, string value) => string.CompareOrdinal(sql, index, value, 0, value.Length) == 0;

        // T-SQL nests block comments.
        private int BlockCommentEnd(int start)
        {
            var depth = 1;
            var i = start + 2;
            while (i < sql.Length && depth > 0)
            {
                var step = At(i, "/*") ? 1 : At(i, "*/") ? -1 : 0;
                depth += step;
                i += step == 0 ? 1 : 2;
            }

            return Math.Min(i, sql.Length);
        }

        // A doubled closing quote is an escaped one.
        private int QuotedEnd(int start, char close)
        {
            var i = start + 1;
            while (i < sql.Length)
            {
                if (sql[i] == close)
                {
                    if (i + 1 >= sql.Length || sql[i + 1] != close)
                    {
                        return i + 1;
                    }

                    i++;
                }

                i++;
            }

            _isWithheld = true; // Cut off, or an earlier quote was not what it looked like.
            return sql.Length;
        }

        private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';
    }

    [GeneratedRegex(@"\b(?:SELECT|WITH|INSERT|UPDATE|DELETE|MERGE|EXEC|SET)\b", RegexOptions.NonBacktracking)]
    private static partial Regex StatementStart();

    [GeneratedRegex(@"\[[^\]]*\]|""[^""]*""|[()]|\b(?:SELECT|INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex CteToken();

    [GeneratedRegex(@"\bAS\s+(\w+)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Alias();

    [GeneratedRegex(@"\\['""]|\bn?q'", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex UncertainQuote();

    [GeneratedRegex(@"\bESCAPE N?'\\{1,2}'", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex EscapeClause();

    // Words without digits or a colon, which "user:password" would need, or what TagWithCallSite
    // writes, "File: C:\Shop\Orders.cs:21".
    [GeneratedRegex(@"^(?:[\p{L}\s.,()?_-]*|File: (?:[A-Za-z]:)?[\w\s.()/\\-]*\.(?:cs|vb|fs|razor|cshtml):\d+)$", RegexOptions.NonBacktracking)]
    private static partial Regex SafeTag();

    // A web address, or a word that announces a credential.
    [GeneratedRegex(@"//|passw|pwd|secret|token|api.?key|credential|bearer|authoriz|private|signature", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex MayHoldSecret();

    // @name or $1, but not @@SPID or $IDENTITY.
    [GeneratedRegex(@"^(?:@[^@].*|\$\d+)$", RegexOptions.NonBacktracking)]
    private static partial Regex IsParameterSyntax();

    [GeneratedRegex(@"[^\w\s.$#\[\]""`-]", RegexOptions.NonBacktracking)]
    private static partial Regex UnusualName();

    [GeneratedRegex(@"(@\w+)=(?:'|NULL)", RegexOptions.NonBacktracking)]
    private static partial Regex ParameterName();

    [GeneratedRegex(@"^@(?:p\d*|inserted\d+|@ROWCOUNT)$", RegexOptions.NonBacktracking)]
    private static partial Regex GeneratedParameter();

    [GeneratedRegex(@"\[[^\]]*\]|""[^""]*""|`[^`]*`|N?'[^']*'", RegexOptions.NonBacktracking)]
    private static partial Regex QuotedToken();

    [GeneratedRegex(@"[\w@#$]+", RegexOptions.NonBacktracking)]
    private static partial Regex Word();

    [GeneratedRegex(@"^[a-z]\d{0,2}$", RegexOptions.NonBacktracking)]
    private static partial Regex ShortAlias();

    [GeneratedRegex(@"'[^']*'?|""[^""]*""?", RegexOptions.NonBacktracking)]
    private static partial Regex QuotedText();

    [GeneratedRegex(@"^(?:; ?|SET [^;]*; ?)*(\w+)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex FirstKeyword();
}
