using System.Reflection;
using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web;

/// <summary>Navigation entries of the host itself, and the list of area assemblies that contribute routed pages.</summary>
public sealed class HostNav : INavContributor
{
    /// <summary>Assemblies (besides the host) whose @page components are routable.</summary>
    public static Assembly[] AreaAssemblies { get; } =
    {
        typeof(BookHost).Assembly,
        typeof(Ledger.AreaNav).Assembly,
        typeof(BusinessUi.AreaNav).Assembly,
        typeof(Banking.AreaNav).Assembly,
        typeof(Insights.AreaNav).Assembly,
        typeof(AuditUi.AreaNav).Assembly,
    };

    public IEnumerable<NavEntry> GetEntries() => new[]
    {
        new NavEntry("Dashboard", "/", "home", "", Order: 0),
        new NavEntry("Book", "/book", "book", "", Order: 10),
    };
}
