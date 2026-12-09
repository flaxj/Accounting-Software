using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.AuditUi;

/// <summary>
/// Navigation entries of the Financial Audit area. The host discovers this class through <see cref="INavContributor"/>
/// (it is registered in the host's Program.cs) and builds the left navigation from it. Every route is below
/// <c>/audit</c>; the entries without an engagement id show the engagement worked on most recently.
/// </summary>
public sealed class AreaNav : INavContributor
{
    /// <summary>Route prefix owned by this area library.</summary>
    public const string Prefix = "/audit";

    public IEnumerable<NavEntry> GetEntries() => new[]
    {
        new NavEntry("Engagements", Prefix + "/engagements", "shield", "Audit", Order: 500),
        new NavEntry("Audit workspace", Prefix + "/workspace", "check", "Audit", Order: 510),
        new NavEntry("Audit program", Prefix + "/program", "dot", "Audit", Order: 520),
        new NavEntry("Findings", Prefix + "/findings", "warning", "Audit", Order: 530),
        new NavEntry("Misstatements", Prefix + "/misstatements", "calculator", "Audit", Order: 540),
        new NavEntry("Contraventions and registers", Prefix + "/registers", "dot", "Audit", Order: 550),
        new NavEntry("Audit report", Prefix + "/report", "lock", "Audit", Order: 560),
        new NavEntry("Engagement audit trail", Prefix + "/trail", "dot", "Audit", Order: 570),
        new NavEntry("Engagement settings", Prefix + "/settings", "dot", "Audit", Order: 580),
        new NavEntry("About this audit process", Prefix + "/about", "info", "Audit", Order: 590),
    };
}
