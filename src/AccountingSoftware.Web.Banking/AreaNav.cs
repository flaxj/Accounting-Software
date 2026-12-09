using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Banking;

/// <summary>
/// Navigation entries of the Banking area. The host discovers this class through <see cref="INavContributor"/>
/// (it is registered in the host's Program.cs) and builds the left navigation from it. Every route of the area is
/// below <c>/banking</c>; see <c>docs/ui/Banking.md</c> for the complete list.
/// </summary>
public sealed class AreaNav : INavContributor
{
    /// <summary>Route prefix owned by this area library.</summary>
    public const string Prefix = "/banking";

    public const string Reconcile = Prefix + "/reconcile";
    public const string Import = Prefix + "/import";
    public const string ImportPrices = Prefix + "/import-prices";
    public const string ImportAccounts = Prefix + "/import-accounts";
    public const string ImportMappings = Prefix + "/import-mappings";
    public const string Export = Prefix + "/export";
    public const string Scheduled = Prefix + "/scheduled";
    public const string SinceLastRun = Prefix + "/since-last-run";
    public const string Calendar = Prefix + "/calendar";
    public const string Budgets = Prefix + "/budgets";
    public const string Loans = Prefix + "/loans";
    public const string Calculator = Prefix + "/calculator";

    public IEnumerable<NavEntry> GetEntries() => new[]
    {
        new NavEntry("Banking overview", Prefix + "/overview", "bank", "Banking", Order: 300),
        new NavEntry("Reconcile", Reconcile, "reconcile", "Banking", Order: 310),
        new NavEntry("Import", Import, "import", "Banking", Order: 320),
        new NavEntry("Export", Export, "export", "Banking", Order: 330),
        new NavEntry("Scheduled transactions", Scheduled, "schedule", "Planning", Order: 340),
        new NavEntry("Since last run", SinceLastRun, "refresh", "Planning", Order: 345),
        new NavEntry("Upcoming calendar", Calendar, "calendar", "Planning", Order: 350),
        new NavEntry("Budgets", Budgets, "budget", "Planning", Order: 360),
        new NavEntry("Loans and mortgages", Loans, "home", "Planning", Order: 370),
        new NavEntry("Financial calculator", Calculator, "calculator", "Planning", Order: 380),
    };
}
