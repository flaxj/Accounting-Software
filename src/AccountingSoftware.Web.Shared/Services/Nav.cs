namespace AccountingSoftware.Web.Shared.Services;

/// <summary>
/// One entry of the left navigation. <paramref name="Icon"/> is a name known to the <c>Icon</c> component
/// (see <see cref="Icons"/>); <paramref name="Group"/> is the heading the entry is listed under; entries are ordered
/// by <paramref name="Order"/> inside their group, groups by the smallest order they contain.
/// </summary>
public sealed record NavEntry(string Title, string Href, string Icon = "dot", string Group = "", int Order = 0, bool Prominent = false);

/// <summary>
/// Implemented once per area library (<c>AreaNav.cs</c>). The host registers every contributor in DI and builds the
/// navigation from all of them, so an area adds menu entries without touching the host.
/// </summary>
public interface INavContributor
{
    IEnumerable<NavEntry> GetEntries();
}

/// <summary>A breadcrumb of the page header; the last one normally has no link.</summary>
public sealed record Crumb(string Title, string? Href = null);

/// <summary>Which commodities a <c>CommodityPicker</c> offers.</summary>
public enum CommodityKind { All, Currencies, Securities }
