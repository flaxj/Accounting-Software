using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Investments;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Reports;

/// <summary>Entry point of the Reports module: registration and constants.</summary>
public static class ReportsModule
{
    /// <summary>Module name.</summary>
    public const string Name = "Reports";
    /// <summary>Prefix of the module's slots, discriminators and journal categories.</summary>
    public const string Key = "reports";
    /// <summary>Discriminator of <see cref="SavedReportConfiguration"/>.</summary>
    public const string SavedConfigurationDiscriminator = "reports.savedConfig";

    private static readonly object Gate = new();
    private static bool _registered;

    /// <summary>
    /// Registers the module's entity types (and those of the modules it reads: Business, Investments, Scheduling).
    /// Idempotent; the host and the tests call it once at start-up.
    /// </summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (_registered) return;
            BusinessModule.Register();
            InvestmentsModule.Register();
            SchedulingModule.Register();
            BookSerializer.RegisterModule<SavedReportConfiguration>(SavedConfigurationDiscriminator);
            _registered = true;
        }
    }
}

/// <summary>A saved set of report options: a named variant of a report type, stored in the book file.</summary>
public sealed class SavedReportConfiguration : ModuleEntity
{
    /// <summary>Unique display name.</summary>
    public string Name { get; set; } = "";
    /// <summary>Id of the report type this is a variant of.</summary>
    public string ReportId { get; set; } = "";
    /// <summary>The non-default option values as text (<see cref="ReportOptions.ToStorage"/>).</summary>
    public Dictionary<string, string> Options { get; set; } = new();
}

/// <summary>Saved report configurations of a book.</summary>
public sealed class SavedReportStore
{
    private readonly Book _book;
    private readonly ReportRegistry _registry;

    /// <summary>Creates the store for a book.</summary>
    public SavedReportStore(Book book, ReportRegistry? registry = null)
    {
        ReportsModule.Register();
        _book = book ?? throw new ArgumentNullException(nameof(book));
        _registry = registry ?? ReportRegistry.Default;
    }

    private EntityCollection<SavedReportConfiguration> Collection => _book.Collection<SavedReportConfiguration>();

    /// <summary>All saved configurations, by name.</summary>
    public IReadOnlyList<SavedReportConfiguration> List() => Collection.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A configuration by id; null when unknown.</summary>
    public SavedReportConfiguration? Find(Guid id) => Collection.Find(id);

    /// <summary>A configuration by name; null when unknown.</summary>
    public SavedReportConfiguration? FindByName(string name) => Collection.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    /// <summary>The name itself when free, else the name with the first free numeric suffix ("Name 2").</summary>
    public string MakeUniqueName(string name, Guid? except = null)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Report" : name.Trim();
        bool Taken(string n) => Collection.Any(c => c.Id != except && string.Equals(c.Name, n, StringComparison.Ordinal));
        if (!Taken(name)) return name;
        for (int i = 2; ; i++) if (!Taken($"{name} {i}")) return $"{name} {i}";
    }

    /// <summary>Saves the options as a new configuration; the name is made unique.</summary>
    public SavedReportConfiguration Save(string name, string reportId, ReportOptions options)
    {
        _book.EnsureWritable();
        _registry.Get(reportId);
        return Collection.Add(new SavedReportConfiguration { Name = MakeUniqueName(name), ReportId = reportId, Options = options.ToStorage() });
    }

    /// <summary>Replaces the stored options of a configuration.</summary>
    public void Update(SavedReportConfiguration configuration, ReportOptions options)
    {
        _book.EnsureWritable();
        configuration.Options = options.ToStorage();
        Collection.Update(configuration);
    }

    /// <summary>Renames a configuration; throws <see cref="ErrorCode.Duplicate"/> when the name is taken.</summary>
    public void Rename(SavedReportConfiguration configuration, string name)
    {
        _book.EnsureWritable();
        name = name.Trim();
        if (name.Length == 0) throw new AccountingException(ErrorCode.InvalidArgument, "A saved report configuration needs a name.");
        if (MakeUniqueName(name, configuration.Id) != name) throw new AccountingException(ErrorCode.Duplicate, $"A saved report configuration named '{name}' already exists.");
        configuration.Name = name;
        Collection.Update(configuration);
    }

    /// <summary>Deletes a configuration.</summary>
    public bool Delete(SavedReportConfiguration configuration)
    {
        _book.EnsureWritable();
        return Collection.Remove(configuration.Id);
    }

    /// <summary>The option set of a configuration (defaults overlaid with the stored values).</summary>
    public ReportOptions LoadOptions(SavedReportConfiguration configuration)
    {
        var options = _registry.CreateOptions(configuration.ReportId);
        if (!configuration.Options.ContainsKey(ReportRegistry.ReportNameOption)) options.Set(ReportRegistry.ReportNameOption, configuration.Name);
        return options.Load(configuration.Options);
    }

    /// <summary>Runs a saved configuration.</summary>
    public ReportResult Run(SavedReportConfiguration configuration) => _registry.Run(_book, configuration.ReportId, LoadOptions(configuration));
}

/// <summary>Book-level report settings (book slots <c>reports.*</c>): header details and the accounting period.</summary>
public sealed class ReportSettings
{
    private readonly Book _book;
    private ReportSettings(Book book) => _book = book;

    /// <summary>The settings of a book.</summary>
    public static ReportSettings For(Book book) => new(book ?? throw new ArgumentNullException(nameof(book)));

    private string Str(string key) => _book.Slots.Get<string>("reports." + key) ?? "";
    private void Str(string key, string? value) => _book.Slots.Set("reports." + key, string.IsNullOrEmpty(value) ? null : value);

    /// <summary>Who prepared the reports (printed in the header).</summary>
    public string Preparer { get => Str("preparer"); set => Str("preparer", value); }
    /// <summary>For whom the reports are prepared.</summary>
    public string PreparedFor { get => Str("preparedFor"); set => Str("preparedFor", value); }
    /// <summary>Additional comments printed with every report.</summary>
    public string Comments { get => Str("comments"); set => Str("comments", value); }

    /// <summary>Company name used in titles: the Business module's company name.</summary>
    public string CompanyName => _book.Slots.Get<string>("business.company.name") ?? "";

    /// <summary>Month (1-12) the accounting period starts in; default January.</summary>
    public int PeriodStartMonth
    {
        get => _book.Slots.TryGet<int>("reports.period.startMonth", out var m) && m is >= 1 and <= 12 ? m : 1;
        set => _book.Slots.Set("reports.period.startMonth", Math.Clamp(value, 1, 12));
    }

    /// <summary>Day of the month the accounting period starts on; default 1.</summary>
    public int PeriodStartDay
    {
        get => _book.Slots.TryGet<int>("reports.period.startDay", out var d) && d is >= 1 and <= 31 ? d : 1;
        set => _book.Slots.Set("reports.period.startDay", Math.Clamp(value, 1, 31));
    }
}
