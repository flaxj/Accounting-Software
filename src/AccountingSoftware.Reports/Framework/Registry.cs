using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Menu groups of the standard reports.</summary>
public static class ReportCategories
{
#pragma warning disable CS1591
    public const string AssetsAndLiabilities = "Assets & Liabilities";
    public const string IncomeAndExpense = "Income & Expense";
    public const string Budget = "Budget";
    public const string Taxes = "Taxes";
    public const string Business = "Business";
    public const string Multicolumn = "Multicolumn";
    public const string General = "General";
    public const string Custom = "Custom";
#pragma warning restore CS1591
}

/// <summary>Everything a report implementation gets when it runs.</summary>
public sealed class ReportContext
{
    internal ReportContext(Book book, ReportDefinition definition, ReportOptions options, ReportRegistry registry)
    {
        Book = book; Definition = definition; Options = options; Registry = registry;
    }

    /// <summary>The book.</summary>
    public Book Book { get; }
    /// <summary>The report being run.</summary>
    public ReportDefinition Definition { get; }
    /// <summary>Option values.</summary>
    public ReportOptions Options { get; }
    /// <summary>The registry the report was started from (container reports run their children through it).</summary>
    public ReportRegistry Registry { get; }
    /// <summary>Today per the book clock.</summary>
    public DateOnly Today => Book.Clock.Today();

    /// <summary>A new, empty result for this report, titled with the "Report name" option.</summary>
    public ReportResult NewResult(string? subtitle = null)
    {
        string title = Options.Has("title") && Options.IsSet("title") ? Options.Text("title") : Options.Text(ReportRegistry.ReportNameOption);
        var settings = ReportSettings.For(Book);
        string company = settings.CompanyName;
        return new ReportResult
        {
            ReportId = Definition.Id,
            Title = title,
            Subtitle = subtitle ?? "",
            GeneratedAt = Book.Clock.Now,
            Header = new ReportHeader(company, settings.Preparer, settings.PreparedFor, settings.Comments),
        };
    }

    /// <summary>A result that only carries a notice (e.g. "No accounts selected").</summary>
    public ReportResult Notice(string message)
    {
        var r = NewResult();
        r.Notices.Add(message);
        return r;
    }
}

/// <summary>A report type: identity, menu placement, options and the function that produces the result.</summary>
public sealed class ReportDefinition
{
    /// <summary>Unique, stable identifier (e.g. <c>balance-sheet</c>). Required.</summary>
    public string Id { get; init; } = "";
    /// <summary>Name and default title.</summary>
    public string Name { get; init; } = "";
    /// <summary>Menu group (<see cref="ReportCategories"/>).</summary>
    public string Category { get; init; } = ReportCategories.General;
    /// <summary>One-line description.</summary>
    public string Description { get; init; } = "";
    /// <summary>Whether the report is offered in menus (helper presets may hide themselves).</summary>
    public bool InMenu { get; init; } = true;
    /// <summary>Adds the report's options to a builder.</summary>
    public Action<OptionSetBuilder>? Options { get; init; }
    /// <summary>Produces the result.</summary>
    public Func<ReportContext, ReportResult>? Run { get; init; }
    /// <summary>Additional export formats (label, e.g. "TXF"); must be given together with <see cref="Export"/>.</summary>
    public IReadOnlyList<string> ExportTypes { get; init; } = Array.Empty<string>();
    /// <summary>Produces an additional export: (result, format) -> file content.</summary>
    public Func<ReportResult, string, string>? Export { get; init; }
}

/// <summary>The catalogue of report types.</summary>
public sealed class ReportRegistry
{
    /// <summary>Key of the "Report name" option every report has.</summary>
    public const string ReportNameOption = "reportName";
    /// <summary>Key of the "Add options summary" option every report has.</summary>
    public const string OptionsSummaryOption = "optionsSummary";
    /// <summary>Built-in export formats available for every report.</summary>
    public static IReadOnlyList<string> StandardExportTypes { get; } = new[] { "html", "csv", "text" };

    private readonly Dictionary<string, ReportDefinition> _byId = new(StringComparer.Ordinal);
    private readonly List<ReportDefinition> _order = new();
    private static readonly Lazy<ReportRegistry> Standard = new(() => StandardReports.CreateRegistry());

    /// <summary>The registry holding every standard report. Hosts may register more.</summary>
    public static ReportRegistry Default => Standard.Value;

    /// <summary>
    /// Registers a report type. Throws <see cref="ErrorCode.InvalidArgument"/> for a missing id or run function or for
    /// export types without an export function (or the reverse), <see cref="ErrorCode.Duplicate"/> for a duplicate id.
    /// </summary>
    public ReportRegistry Register(ReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.Id)) throw new AccountingException(ErrorCode.InvalidArgument, "A report definition needs an id.");
        if (definition.Run is null) throw new AccountingException(ErrorCode.InvalidArgument, $"Report '{definition.Id}' has no run function.");
        if ((definition.ExportTypes.Count > 0) != (definition.Export is not null))
            throw new AccountingException(ErrorCode.InvalidArgument, $"Report '{definition.Id}': export types and the export function must be supplied together.");
        if (_byId.ContainsKey(definition.Id)) throw new AccountingException(ErrorCode.Duplicate, $"A report with id '{definition.Id}' is already registered.");
        _byId[definition.Id] = definition;
        _order.Add(definition);
        return this;
    }

    /// <summary>All report types in registration order.</summary>
    public IReadOnlyList<ReportDefinition> All => _order;

    /// <summary>Menu reports grouped by category.</summary>
    public IReadOnlyList<IGrouping<string, ReportDefinition>> ByCategory => _order.Where(d => d.InMenu).GroupBy(d => d.Category).ToList();

    /// <summary>A report type by id; null when unknown.</summary>
    public ReportDefinition? Find(string id) => _byId.TryGetValue(id, out var d) ? d : null;

    /// <summary>A report type by id; throws <see cref="ErrorCode.NotFound"/> when unknown.</summary>
    public ReportDefinition Get(string id) => Find(id) ?? throw new AccountingException(ErrorCode.NotFound, $"Unknown report '{id}'.");

    /// <summary>A fresh option set for a report, all values at their defaults.</summary>
    public ReportOptions CreateOptions(string id)
    {
        var d = Get(id);
        var b = new OptionSetBuilder();
        b.Text(ReportNameOption, "Report name", "General", d.Name);
        b.Flag(OptionsSummaryOption, "Add options summary", "General", false);
        d.Options?.Invoke(b);
        return new ReportOptions(b.Definitions);
    }

    /// <summary>Runs a report. <paramref name="configure"/> may change options before the run.</summary>
    public ReportResult Run(Book book, string id, Action<ReportOptions>? configure = null)
    {
        var options = CreateOptions(id);
        configure?.Invoke(options);
        return Run(book, id, options);
    }

    /// <summary>Runs a report with the given options (created by <see cref="CreateOptions"/>).</summary>
    public ReportResult Run(Book book, string id, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(options);
        var d = Get(id);
        var result = d.Run!(new ReportContext(book, d, options, this));
        if (options.Has(OptionsSummaryOption) && options.Flag(OptionsSummaryOption)) result.OptionSummary = options.Describe();
        return result;
    }

    /// <summary>Export formats of a report: the standard ones plus its own.</summary>
    public IReadOnlyList<string> ExportTypesOf(string id) => StandardExportTypes.Concat(Get(id).ExportTypes).ToList();

    /// <summary>
    /// Renders a result in one of the formats of <see cref="ExportTypesOf"/> ("html", "csv", "text" or a
    /// report-specific one, case-insensitive).
    /// </summary>
    public string Export(ReportResult result, string format, ReportFormat? formatting = null)
    {
        switch (format.ToLowerInvariant())
        {
            case "html": return HtmlReportRenderer.Render(result, formatting);
            case "csv": return CsvReportRenderer.Render(result, formatting);
            case "text": return TextReportRenderer.Render(result, formatting);
        }
        var d = Get(result.ReportId);
        var type = d.ExportTypes.FirstOrDefault(t => string.Equals(t, format, StringComparison.OrdinalIgnoreCase))
            ?? throw new AccountingException(ErrorCode.InvalidArgument, $"Report '{d.Id}' cannot be exported as '{format}'.");
        return d.Export!(result, type);
    }

    /// <summary>
    /// Tells whether <see cref="Export"/> can produce a file for a result right now, without the caller having to
    /// try and catch: null when it can, otherwise the reason to show the user. The standard formats are always
    /// available. A report-specific format is not available when the result carries no figures (the report showed
    /// a notice instead), when the format does not support the current layout (e.g. the totals CSV with
    /// debit/credit columns) or when the file would be empty (e.g. a TXF export without any coded account).
    /// </summary>
    public string? ExportUnavailableReason(ReportResult result, string format)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (StandardExportTypes.Contains(format.ToLowerInvariant())) return null;
        var d = Get(result.ReportId);
        if (!d.ExportTypes.Any(t => string.Equals(t, format, StringComparison.OrdinalIgnoreCase)))
            return $"Report '{d.Id}' cannot be exported as '{format}'.";
        if (result.Data is null) return "The report has no figures to export yet.";
        try
        {
            return string.IsNullOrWhiteSpace(Export(result, format))
                ? "The file would be empty: the report has nothing for this format with the current options."
                : null;
        }
        catch (AccountingException ex) { return ex.Message; }
    }
}
