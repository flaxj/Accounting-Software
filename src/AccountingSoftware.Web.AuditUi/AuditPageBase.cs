using AccountingSoftware.Core;
using AccountingSoftware.Web.Shared.Services;
using Microsoft.AspNetCore.Components;

namespace AccountingSoftware.Web.AuditUi;

/// <summary>
/// Base class of the pages that show one engagement. The engagement comes from the route (<see cref="Id"/>) or, on
/// the menu-level routes without an id, is the one worked on most recently. The page keeps a detached snapshot
/// (<see cref="EngagementView"/>) that is rebuilt inside the read gate whenever the book changes, and hands an
/// <see cref="AuditContext"/> to its parts.
/// </summary>
public abstract class AuditPageBase : BookComponentBase
{
    [Parameter] public Guid? Id { get; set; }
    [Inject] protected NavigationManager Nav { get; set; } = default!;

    protected AuditContext? Ctx { get; private set; }
    protected List<EngagementSummary> Engagements { get; private set; } = new();
    private Guid? _loadedId;
    private long _loadedVersion = -1;
    private string? _loadedUser;
    private string? _route;

    protected override void OnParametersSet()
    {
        // the message of a refused action belongs to the page (step) it happened on: drop it when the route changes
        string route = Nav.Uri;
        if (route != _route)
        {
            _route = route;
            if (Ctx is not null) Ctx.Error = null;
        }
        Reload();
    }

    protected override void OnBookChanged() => Reload();

    private void Reload()
    {
        if (!Host.IsOpen) { Ctx = null; Engagements = new(); _loadedId = null; _loadedVersion = -1; return; }
        long version = Host.Version;
        if (Ctx is not null && _loadedVersion == version && _loadedId == (Id ?? _loadedId) && _loadedUser == User.Name) return;
        Engagements = ReadOr(new List<EngagementSummary>(), EngagementView.List);
        var id = Id ?? (Ctx is not null && Engagements.Any(x => x.Id == Ctx.Id) ? Ctx.Id : Engagements.FirstOrDefault()?.Id);
        var view = id is { } g ? ReadOr<EngagementView?>(null, book => EngagementView.Load(book, g, version)) : null;
        Ctx = view is null ? null : new AuditContext(view, User.Name, Host.IsReadOnly, User.CanAudit, TryAct, ReadAny);
        _loadedId = view?.E.Id; _loadedVersion = version; _loadedUser = User.Name;
        OnEngagementLoaded();
    }

    /// <summary>Called after the snapshot was rebuilt.</summary>
    protected virtual void OnEngagementLoaded() { }

    /// <summary>
    /// The gate behind <see cref="AuditContext.Act"/>: runs the change as the signed-in user and returns the engine's
    /// message when it was refused, null on success. The book notifies every page during the call (also after a
    /// failure), which replaces <see cref="Ctx"/>; the message is therefore returned to the caller and only shown at
    /// the top of this page until its next reload or route change, never carried over to later snapshots.
    /// </summary>
    private string? TryAct(Action<Book> work, string? success)
    {
        string? error = Try(work, success) ? null : L.Issue(Error ?? "The change was refused.");
        Reload();
        if (Ctx is not null) Ctx.Error = error;
        StateHasChanged();
        return error;
    }

    private object? ReadAny(Func<Book, object?> query) => Read(query);

    /// <summary>Switches to another engagement, staying on the same kind of page.</summary>
    protected void SelectEngagement(Guid id, string sub) =>
        Nav.NavigateTo($"/audit/engagements/{id:D}" + (sub.Length > 0 ? "/" + sub : ""));
}
