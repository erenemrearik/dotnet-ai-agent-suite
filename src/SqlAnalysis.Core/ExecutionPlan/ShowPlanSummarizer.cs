using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.ExecutionPlan;

/// <summary>Turns a SHOWPLAN_XML document into a short list of the problems that matter.</summary>
public interface IShowPlanSummarizer
{
    PlanSummary Summarize(string showPlanXml, ShowPlanSummaryOptions? options = null);
}

/// <summary>Caps that keep a plan summary small enough for an agent's context.</summary>
public sealed record ShowPlanSummaryOptions
{
    public static ShowPlanSummaryOptions Default { get; } = new();

    /// <summary>Most findings to return; the rest are dropped and <see cref="PlanSummary.Truncated"/> is set.</summary>
    public int MaxFindings { get; init; } = 10;

    /// <summary>Most missing-index suggestions to return.</summary>
    public int MaxMissingIndexes { get; init; } = 5;

    /// <summary>Most column names listed in one finding or one suggestion's key or include list.</summary>
    public int MaxColumns { get; init; } = 10;

    /// <summary>Largest plan accepted, in characters. Real plans rarely exceed a few megabytes.</summary>
    public int MaxPlanCharacters { get; init; } = 20_000_000;
}

/// <summary>
/// Reads an estimated or actual SHOWPLAN_XML document and reports filtered scans, lookups, plan
/// warnings and the optimizer's missing-index suggestions. Pure and thread-safe.
/// </summary>
public sealed partial class ShowPlanSummarizer : IShowPlanSummarizer
{
    /// <summary>The showplan schema namespace every element lives in.</summary>
    public const string ShowPlanNamespace = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    private static readonly XNamespace Ns = ShowPlanNamespace;

    private const int MaxExpressionLength = 200;

    public PlanSummary Summarize(string showPlanXml, ShowPlanSummaryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(showPlanXml);
        options ??= ShowPlanSummaryOptions.Default;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxFindings);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxMissingIndexes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxColumns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxPlanCharacters);

        var root = Load(showPlanXml, options.MaxPlanCharacters);
        var collector = new Collector(options.MaxColumns);
        double cost = 0;

        foreach (var statement in root.Descendants(Ns + "StmtSimple"))
        {
            cost += Number(statement, "StatementSubTreeCost") ?? 0;
            var plan = statement.Element(Ns + "QueryPlan");
            if (plan is null)
            {
                continue; // DECLARE, SET and EXEC statements carry no plan of their own.
            }

            collector.StatementId = (int?)statement.Attribute("StatementId") ?? 0;
            foreach (var relOp in plan.Descendants(Ns + "RelOp"))
            {
                collector.AddOperator(relOp);
            }

            foreach (var warnings in plan.Descendants(Ns + "Warnings"))
            {
                collector.AddWarnings(warnings);
            }

            foreach (var group in plan.Descendants(Ns + "MissingIndexGroup"))
            {
                collector.AddMissingIndexes(group);
            }
        }

        var orderedFindings = collector.Findings
            .Distinct()
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.StatementId)
            .ToList();
        var orderedIndexes = collector.MissingIndexes
            .OrderByDescending(m => m.ImpactPercent)
            .ThenBy(m => m.StatementId)
            .ToList();

        var severity = orderedFindings.Select(f => f.Severity)
            .Concat(orderedIndexes.Select(m => MissingIndexSeverity(m.ImpactPercent)))
            .DefaultIfEmpty(Severity.Low)
            .Max();
        var truncated = collector.ColumnsCapped
            || orderedFindings.Count > options.MaxFindings
            || orderedIndexes.Count > options.MaxMissingIndexes;

        return new PlanSummary(
            severity,
            cost,
            orderedFindings.Take(options.MaxFindings).ToList(),
            orderedIndexes.Take(options.MaxMissingIndexes).ToList(),
            truncated);
    }

    private static XElement Load(string xml, int maxCharacters)
    {
        if (xml.Length > maxCharacters)
        {
            throw new ArgumentException(
                $"The plan is {xml.Length:N0} characters; the limit is {maxCharacters:N0}.", nameof(xml));
        }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = maxCharacters,
            IgnoreWhitespace = true,
        };

        XDocument document;
        try
        {
            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException e)
        {
            throw new ArgumentException($"The plan is not valid XML: {e.Message}", nameof(xml), e);
        }

        if (document.Root is not { } root || root.Name != Ns + "ShowPlanXML")
        {
            throw new ArgumentException(
                "Not a SHOWPLAN_XML document: the root must be ShowPlanXML in the showplan namespace.", nameof(xml));
        }

        return root;
    }

    /// <summary>Collects findings for one plan and remembers whether any column list was cut.</summary>
    private sealed class Collector(int maxColumns)
    {
        public List<PlanFinding> Findings { get; } = [];

        public List<MissingIndexSuggestion> MissingIndexes { get; } = [];

        public bool ColumnsCapped { get; private set; }

        public int StatementId { get; set; }

        public void AddOperator(XElement relOp)
        {
            var physicalOp = (string?)relOp.Attribute("PhysicalOp") ?? string.Empty;
            // An operator on the inner side of a loop join runs once per outer row.
            var executions = 1 + (Number(relOp, "EstimateRebinds") ?? 0) + (Number(relOp, "EstimateRewinds") ?? 0);
            var access = relOp.Element(Ns + "IndexScan") ?? relOp.Element(Ns + "TableScan");
            var target = access?.Element(Ns + "Object");

            if (access is not null && IsTrue(access.Attribute("Lookup")))
            {
                // Each execution is one lookup. EstimateRows is what survives a residual predicate,
                // so it would undercount the work.
                var isHeap = physicalOp == "RID Lookup" || (string?)target?.Attribute("IndexKind") == "Heap";
                // A covering index needs the returned columns and the ones a residual predicate
                // reads; the latter are not in the OutputList.
                var returned = relOp.Element(Ns + "OutputList")?.Elements(Ns + "ColumnReference") ?? [];
                var filtered = access.Element(Ns + "Predicate")?.Descendants(Ns + "ColumnReference") ?? [];
                // Parameters (@status) and computed expressions are ColumnReferences too, but carry
                // no Table: they are not columns an index could include.
                var columns = returned.Concat(filtered)
                    .Where(c => c.Attribute("Table") is not null)
                    .Select(c => (string?)c.Attribute("Column"))
                    .OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var fetched = columns.Count > 0 ? JoinColumns(columns) : "its columns";
                Add(
                    isHeap ? PlanFindingKind.RidLookup : PlanFindingKind.KeyLookup,
                    ByCount(executions, medium: 100, high: 10_000),
                    $"{(isHeap ? "RID" : "Key")} Lookup into {TableName(target)} runs ~{Format(executions)} times "
                    + $"to fetch {fetched}; add them as INCLUDE columns to the index that finds the rows.");
                return;
            }

            if (physicalOp is not ("Table Scan" or "Clustered Index Scan" or "Index Scan")
                || access?.Element(Ns + "Predicate") is null)
            {
                return; // Scans without a filter read everything on purpose (COUNT(*), full exports).
            }

            var rowsRead = (Number(relOp, "EstimatedRowsRead") ?? Number(relOp, "TableCardinality") ?? 0) * executions;
            var rowsReturned = (Number(relOp, "EstimateRows") ?? 0) * executions;
            var index = (string?)target?.Attribute("Index");
            var on = index is null ? TableName(target) : $"{TableName(target)} index {index}";
            Add(
                physicalOp == "Table Scan" ? PlanFindingKind.TableScan : PlanFindingKind.IndexScan,
                ByCount(rowsRead, medium: 1_000, high: 100_000),
                $"{physicalOp} on {on} reads ~{Format(rowsRead)} rows to return ~{Format(rowsReturned)}; "
                + "the filter is applied row by row instead of with a seek.");
        }

        public void AddWarnings(XElement warnings)
        {
            if (IsTrue(warnings.Attribute("NoJoinPredicate")))
            {
                Add(
                    PlanFindingKind.NoJoinPredicate,
                    Severity.High,
                    "A join has no predicate, so every row is matched with every row (Cartesian product).");
            }

            foreach (var convert in warnings.Elements(Ns + "PlanAffectingConvert"))
            {
                var seekBlocked = (string?)convert.Attribute("ConvertIssue") == "Seek Plan";
                var expression = Shorten((string?)convert.Attribute("Expression") ?? string.Empty);
                Add(
                    PlanFindingKind.ImplicitConversion,
                    seekBlocked ? Severity.High : Severity.Low,
                    seekBlocked
                        ? $"Implicit conversion prevents an index seek: {expression}. Match the parameter type to the column."
                        : $"Type conversion may hurt cardinality estimates: {expression}.");
            }

            foreach (var noStats in warnings.Elements(Ns + "ColumnsWithNoStatistics"))
            {
                var columns = noStats.Elements(Ns + "ColumnReference")
                    .Select(c => $"{TableName(c)}.{(string?)c.Attribute("Column")}")
                    .ToList();
                Add(
                    PlanFindingKind.ColumnsWithNoStatistics,
                    Severity.Low,
                    $"No statistics on {JoinColumns(columns)}; row estimates are guesses.");
            }
        }

        public void AddMissingIndexes(XElement group)
        {
            var impact = Number(group, "Impact") ?? 0;
            foreach (var index in group.Elements(Ns + "MissingIndex"))
            {
                List<string> Columns(string usage) => index.Elements(Ns + "ColumnGroup")
                    .Where(g => (string?)g.Attribute("Usage") == usage)
                    .SelectMany(g => g.Elements(Ns + "Column"))
                    .Select(c => (string?)c.Attribute("Name"))
                    .OfType<string>()
                    .ToList();

                MissingIndexes.Add(new MissingIndexSuggestion(
                    TableName(index),
                    Math.Round(impact, 1),
                    Cap([.. Columns("EQUALITY"), .. Columns("INEQUALITY")]),
                    Cap(Columns("INCLUDE")),
                    StatementId));
            }
        }

        private void Add(PlanFindingKind kind, Severity severity, string message) =>
            Findings.Add(new PlanFinding(kind, severity, StatementId, message));

        private List<string> Cap(List<string> columns)
        {
            if (columns.Count <= maxColumns)
            {
                return columns;
            }

            ColumnsCapped = true;
            return columns.Take(maxColumns).ToList();
        }

        private string JoinColumns(List<string> columns)
        {
            var shown = Cap(columns);
            var rest = columns.Count - shown.Count;
            return rest == 0
                ? string.Join(", ", shown)
                : $"{string.Join(", ", shown)} and {rest.ToString(CultureInfo.InvariantCulture)} more";
        }
    }

    private static Severity MissingIndexSeverity(double impactPercent) => impactPercent switch
    {
        >= 80 => Severity.High,
        >= 30 => Severity.Medium,
        _ => Severity.Low,
    };

    private static Severity ByCount(double count, double medium, double high) =>
        count >= high ? Severity.High : count >= medium ? Severity.Medium : Severity.Low;

    /// <summary><c>[schema].[table]</c>; the database name is left out because it differs per environment.</summary>
    private static string TableName(XElement? element)
    {
        var schema = (string?)element?.Attribute("Schema");
        var table = (string?)element?.Attribute("Table") ?? "(unknown table)";
        return schema is null ? table : $"{schema}.{table}";
    }

    private static string Shorten(string expression)
    {
        var withoutDatabase = DatabaseQualifier().Replace(expression, string.Empty);
        return withoutDatabase.Length <= MaxExpressionLength
            ? withoutDatabase
            : string.Concat(withoutDatabase.AsSpan(0, MaxExpressionLength), "...");
    }

    private static double? Number(XElement element, string attribute) =>
        element.Attribute(attribute) is { } value
        && double.TryParse(value.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    private static bool IsTrue(XAttribute? attribute) => attribute?.Value is "1" or "true";

    private static string Format(double value) => Math.Round(value).ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>The <c>[db].</c> part of a four-part <c>[db].[schema].[table].[column]</c> name.</summary>
    [GeneratedRegex(@"\[[^\]]+\]\.(?=\[[^\]]+\]\.\[[^\]]+\]\.\[[^\]]+\])")]
    private static partial Regex DatabaseQualifier();
}
