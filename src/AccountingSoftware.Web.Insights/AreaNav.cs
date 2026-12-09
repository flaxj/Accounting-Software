using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Insights;

/// <summary>
/// Navigation entries of the Insights area. The host discovers this class through <see cref="INavContributor"/>
/// (it is registered in the host's Program.cs) and builds the left navigation from it. Every route is below
/// <c>/insights</c>; orders 400-499 belong to this area. Pages that are not listed here (single reports, tax setup,
/// security detail ...) are reached from the listed hubs.
/// </summary>
public sealed class AreaNav : INavContributor
{
    /// <summary>Route prefix owned by this area library.</summary>
    public const string Prefix = "/insights";

    private const string ReportsGroup = "Reports";
    private const string PlanningGroup = "Planning";
    private const string InvestGroup = "Investments";

    public IEnumerable<NavEntry> GetEntries() => new[]
    {
        new NavEntry("Reports centre", Ui.Reports, "report", ReportsGroup, Order: 400, Prominent: true),
        new NavEntry("Balance sheet", Ui.Reports + "/balance-sheet", "dot", ReportsGroup, Order: 410),
        new NavEntry("Income statement", Ui.Reports + "/income-statement", "dot", ReportsGroup, Order: 411),
        new NavEntry("Trial balance", Ui.Reports + "/trial-balance", "dot", ReportsGroup, Order: 412),
        new NavEntry("Cash flow", Ui.Reports + "/cash-flow", "dot", ReportsGroup, Order: 413),
        new NavEntry("Equity statement", Ui.Reports + "/equity-statement", "dot", ReportsGroup, Order: 414),
        new NavEntry("General ledger", Ui.Reports + "/general-ledger", "ledger", ReportsGroup, Order: 420),
        new NavEntry("Transaction report", Ui.Reports + "/transactions", "dot", ReportsGroup, Order: 421),
        new NavEntry("Aging", Ui.Reports + "/aging", "calendar", ReportsGroup, Order: 422),
        new NavEntry("Tax reports", Ui.Reports + "/tax", "calculator", ReportsGroup, Order: 424),
        new NavEntry("Charts", Ui.Charts, "chart", ReportsGroup, Order: 430),
        new NavEntry("Report settings", Ui.Reports + "/settings", "settings", ReportsGroup, Order: 438),
        new NavEntry("Tax setup", Ui.Reports + "/tax-setup", "tag", ReportsGroup, Order: 439),

        new NavEntry("Budgets", Prefix + "/budgets", "budget", PlanningGroup, Order: 440),
        new NavEntry("Budget reports", Ui.Reports + "/budget", "dot", PlanningGroup, Order: 441),

        // "/insights/investments/portfolio" would be nicer for highlighting, but the portfolio is the area's landing page
        new NavEntry("Portfolio", Ui.Invest, "invest", InvestGroup, Order: 460),
        new NavEntry("Advanced portfolio", Ui.Invest + "/advanced", "dot", InvestGroup, Order: 461),
        new NavEntry("Capital gains", Ui.Invest + "/gains", "dot", InvestGroup, Order: 462),
        new NavEntry("Stock transaction", Ui.Invest + "/trade", "plus", InvestGroup, Order: 463),
        new NavEntry("Lots", Ui.Invest + "/lots", "dot", InvestGroup, Order: 464),
        new NavEntry("Prices", Ui.Invest + "/prices", "line", InvestGroup, Order: 465),
        new NavEntry("Quote update", Ui.Invest + "/quotes", "refresh", InvestGroup, Order: 466),
    };
}
