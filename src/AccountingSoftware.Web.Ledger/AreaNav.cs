using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Ledger;

/// <summary>
/// Navigation entries of the Ledger area. The host discovers this class through <see cref="INavContributor"/>
/// (it is registered in the host's Program.cs) and builds the left navigation from it.
/// </summary>
public sealed class AreaNav : INavContributor
{
    /// <summary>Route prefix owned by this area library.</summary>
    public const string Prefix = "/ledger";

    public IEnumerable<NavEntry> GetEntries() => new[]
    {
        new NavEntry("Chart of accounts", Prefix + "/accounts", "accounts", "Bookkeeping", Order: 100),
        new NavEntry("General journal", Prefix + "/journal", "ledger", "Bookkeeping", Order: 110),
        new NavEntry("Find transactions", Prefix + "/find", "search", "Bookkeeping", Order: 120),
        new NavEntry("Commodities", Prefix + "/commodities", "tag", "Bookkeeping", Order: 130),
        new NavEntry("Price database", Prefix + "/prices", "line", "Bookkeeping", Order: 135),
        new NavEntry("Period close", Prefix + "/close", "lock", "Bookkeeping", Order: 150),
        new NavEntry("Integrity check", Prefix + "/integrity", "check", "Bookkeeping", Order: 160),
        new NavEntry("Transaction journal", Prefix + "/trail", "trail", "Bookkeeping", Order: 170),
        new NavEntry("Book setup wizard", Prefix + "/setup", "settings", "Bookkeeping", Order: 180),
    };
}
