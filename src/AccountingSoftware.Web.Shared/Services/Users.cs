using AccountingSoftware.Core;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>Roles of the simple, password-less user model. They gate nothing in the engine; the UI uses them to
/// offer or hide actions, and the audit feature reads the user names from the attribution of every change.</summary>
public enum UserRole
{
    Bookkeeper,
    Approver,
    Auditor,
    AuditReviewer,
    Admin,
}

/// <summary>A user of the book. <see cref="Name"/> is the attribution key passed to <c>Book.Execute</c>.</summary>
public sealed class AppUser
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public UserRole Role { get; set; }

    public AppUser() { }
    public AppUser(string name, string displayName, UserRole role) { Name = name; DisplayName = displayName; Role = role; }

    [System.Text.Json.Serialization.JsonIgnore] public string RoleLabel => UserDirectory.RoleLabel(Role);
    public override string ToString() => $"{DisplayName} ({RoleLabel})";
}

/// <summary>The user list of a book, kept in the book slot <see cref="Slot"/> so that it travels with the file.</summary>
public static class UserDirectory
{
    /// <summary>Book slot holding the list of <see cref="AppUser"/>.</summary>
    public const string Slot = "web.users";

    /// <summary>The users every new book starts with (also used while a book has no list of its own).</summary>
    public static IReadOnlyList<AppUser> Defaults { get; } = new[]
    {
        new AppUser("admin", "Ada Admin", UserRole.Admin),
        new AppUser("clerk", "Carl Clerk", UserRole.Bookkeeper),
        new AppUser("cashier", "Cora Cashier", UserRole.Bookkeeper),
        new AppUser("manager", "Mia Manager", UserRole.Approver),
        new AppUser("controller", "Connor Controller", UserRole.Approver),
        new AppUser("auditor", "Sam Senior", UserRole.Auditor),
        new AppUser("partner", "Pat Partner", UserRole.AuditReviewer),
    };

    public static string RoleLabel(UserRole role) => role switch
    {
        UserRole.AuditReviewer => "Audit reviewer",
        _ => role.ToString(),
    };

    /// <summary>Reads the user list. Call inside the book gate (<c>BookHost.Read</c>).</summary>
    public static IReadOnlyList<AppUser> Read(Book book)
    {
        var stored = book.Slots.Get<List<AppUser>>(Slot);
        return stored is { Count: > 0 } ? stored.Where(u => !string.IsNullOrWhiteSpace(u.Name)).ToList() : Defaults;
    }

    /// <summary>Stores the user list. Call inside <c>BookHost.Execute</c>.</summary>
    public static void Save(Book book, IEnumerable<AppUser> users)
    {
        var list = users.Where(u => !string.IsNullOrWhiteSpace(u.Name))
            .GroupBy(u => u.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new AppUser(g.Key, string.IsNullOrWhiteSpace(g.First().DisplayName) ? g.Key : g.First().DisplayName.Trim(), g.First().Role)).ToList();
        if (list.Count == 0) throw new AccountingException(ErrorCode.InvalidArgument, "A book needs at least one user.");
        book.Slots.Set(Slot, list);
        book.MarkDirty();
    }
}

/// <summary>
/// The signed-in user of one circuit (scoped service). There are no passwords: the user is chosen with the user
/// switcher in the top bar and remembered in a cookie. Everything that changes the book goes through
/// <see cref="Execute(Action{Book})"/>, which attributes the change to <see cref="Name"/>.
/// </summary>
public sealed class UserSession
{
    /// <summary>Cookie that remembers the chosen user between page loads.</summary>
    public const string CookieName = "acct.user";

    private readonly BookHost _host;
    private string? _name;

    public UserSession(BookHost host) => _host = host;

    /// <summary>Raised when the current user changes.</summary>
    public event Action? Changed;

    /// <summary>Users of the open book (the default users when no book is open).</summary>
    public IReadOnlyList<AppUser> Users => _host.Users;

    /// <summary>The current user: the chosen one when the open book knows it, else the first user of the book.</summary>
    public AppUser Current
    {
        get
        {
            var users = Users;
            return users.FirstOrDefault(u => string.Equals(u.Name, _name, StringComparison.OrdinalIgnoreCase)) ?? users[0];
        }
    }

    /// <summary>Attribution key of the current user.</summary>
    public string Name => Current.Name;
    public string DisplayName => Current.DisplayName;
    public UserRole Role => Current.Role;
    public string RoleLabel => Current.RoleLabel;

    public bool IsInRole(params UserRole[] roles) => roles.Contains(Role);
    /// <summary>Approvers and admins may approve transactions.</summary>
    public bool CanApprove => IsInRole(UserRole.Approver, UserRole.Admin);
    /// <summary>Bookkeepers, approvers and admins may enter and change ledger data.</summary>
    public bool CanEditLedger => IsInRole(UserRole.Bookkeeper, UserRole.Approver, UserRole.Admin);
    /// <summary>Auditors, audit reviewers and admins work on audit engagements.</summary>
    public bool CanAudit => IsInRole(UserRole.Auditor, UserRole.AuditReviewer, UserRole.Admin);
    public bool IsAdmin => Role == UserRole.Admin;

    /// <summary>Sets the user chosen earlier (from the cookie). Unknown names fall back to the first user.</summary>
    public void Initialize(string? name)
    {
        if (!string.IsNullOrWhiteSpace(name)) _name = name.Trim();
    }

    /// <summary>Switches the current user of this circuit. Returns false when the book has no such user.</summary>
    public bool SwitchTo(string name)
    {
        var user = Users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));
        if (user is null) return false;
        _name = user.Name;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Runs a mutation on the open book, attributed to the current user.</summary>
    public void Execute(Action<Book> work) => _host.Execute(Name, work);
    /// <summary>Runs a mutation on the open book, attributed to the current user, and returns its result.</summary>
    public T Execute<T>(Func<Book, T> work) => _host.Execute(Name, work);
    /// <summary>Runs a read-only query on the open book.</summary>
    public T Read<T>(Func<Book, T> query) => _host.Read(query);
}
