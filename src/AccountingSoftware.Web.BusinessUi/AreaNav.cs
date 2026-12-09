using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.BusinessUi;

/// <summary>
/// Navigation entries of the Business area. The host discovers this class through <see cref="INavContributor"/>
/// (it is registered in the host's Program.cs) and builds the left navigation from it.
/// </summary>
public sealed class AreaNav : INavContributor
{
    /// <summary>Route prefix owned by this area library.</summary>
    public const string Prefix = "/business";

    public IEnumerable<NavEntry> GetEntries() => new[]
    {
        new NavEntry("Business overview", Prefix + "/overview", "home", "Business", Order: 200),
        new NavEntry("Customers", Prefix + "/customers", "people", "Business", Order: 205),
        new NavEntry("Invoices", Prefix + "/invoices", "invoice", "Business", Order: 210),
        new NavEntry("Vendors", Prefix + "/vendors", "people", "Business", Order: 215),
        new NavEntry("Bills", Prefix + "/bills", "invoice", "Business", Order: 220),
        new NavEntry("Employees", Prefix + "/employees", "user", "Business", Order: 225),
        new NavEntry("Expense vouchers", Prefix + "/vouchers", "invoice", "Business", Order: 230),
        new NavEntry("Credit notes", Prefix + "/credit-notes", "invoice", "Business", Order: 235),
        new NavEntry("Jobs", Prefix + "/jobs", "folder", "Business", Order: 240),
        new NavEntry("Payments", Prefix + "/payments", "bank", "Business", Order: 245),
        new NavEntry("Bills due", Prefix + "/due", "calendar", "Business", Order: 250),
        new NavEntry("Receivable aging", Prefix + "/aging/receivable", "report", "Business", Order: 255),
        new NavEntry("Payable aging", Prefix + "/aging/payable", "report", "Business", Order: 260),
        new NavEntry("Statements", Prefix + "/statements", "report", "Business", Order: 265),
        new NavEntry("Tax tables", Prefix + "/tax-tables", "calculator", "Business setup", Order: 280),
        new NavEntry("Billing terms", Prefix + "/terms", "tag", "Business setup", Order: 285),
        new NavEntry("Company and preferences", Prefix + "/company", "settings", "Business setup", Order: 290),
    };
}
