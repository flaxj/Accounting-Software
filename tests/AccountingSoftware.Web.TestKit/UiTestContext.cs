using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using AccountingSoftware.Core;
using AccountingSoftware.Web.Shared;
using AccountingSoftware.Web.Shared.Services;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace AccountingSoftware.Web.TestKit;

/// <summary>
/// Base class (or helper object) of an interactive UI test. It is a bUnit <see cref="BunitContext"/> with every
/// service the pages need, registered the way the host's <c>Program.cs</c> does it, but without the host:
/// <list type="bullet">
/// <item>a <see cref="BookHost"/> on its own temporary data directory (deleted on dispose),</item>
/// <item><see cref="UserSession"/>, <see cref="ToastService"/>, <see cref="DownloadService"/>, <see cref="UploadStore"/>,</item>
/// <item>bUnit's navigation manager with query-string parameters supplied, JS interop in loose mode,</item>
/// <item>a <see cref="TestApp"/> root that routes inside the area assembly and wraps the page in the layout's
/// error boundary and toast host.</item>
/// </list>
/// One context is one browser tab (one circuit). See <c>docs/ui/TESTING.md</c>.
/// </summary>
public partial class UiTestContext : BunitContext
{
    private static readonly ConcurrentDictionary<int, Lazy<string>> DemoJson = new();
    private static readonly string DataRoot = Path.Combine(AppContext.BaseDirectory, "ui-test-data");

    private readonly UiTestContext? _parent;
    private readonly string? _ownedDirectory;
    private readonly List<Toast> _toastLog = new();
    private readonly List<Exception> _boundaryErrors = new();
    private readonly List<string> _apiNavigations = new();
    private Assembly? _area;
    private IRenderedComponent<TestApp>? _app;
    private BunitNavigationManager? _nav;
    private ToastService? _toastService;
    private bool _cleaned;

    static UiTestContext()
    {
        // leftovers of runs that were killed: remove what is older than an hour
        try
        {
            if (Directory.Exists(DataRoot))
                foreach (var dir in Directory.EnumerateDirectories(DataRoot))
                    if (Directory.GetCreationTimeUtc(dir) < DateTime.UtcNow.AddHours(-1))
                        TryDelete(dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Creates the context. Pass the area assembly (<c>typeof(AreaNav).Assembly</c>) so that navigation
    /// works before the first <see cref="RenderPage{TPage}(string?)"/>; otherwise it is taken from the first page rendered.</summary>
    public UiTestContext(Assembly? areaAssembly = null) : this(null, areaAssembly) { }

    private UiTestContext(UiTestContext? parent, Assembly? areaAssembly)
    {
        _parent = parent;
        _area = areaAssembly ?? parent?._area;
        if (DefaultWaitTimeout < TimeSpan.FromSeconds(5)) DefaultWaitTimeout = TimeSpan.FromSeconds(5);
        JSInterop.Mode = JSRuntimeMode.Loose;

        if (parent is null)
        {
            _ownedDirectory = Path.Combine(DataRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_ownedDirectory);
            DataDirectory = Path.Combine(_ownedDirectory, "data");
            var options = new BookHostOptions { DataDirectory = DataDirectory, ReopenLastBook = false, AutoSave = false };
            Services.AddAccountingWebShared(options, _ownedDirectory);          // exactly what Program.cs calls
        }
        else
        {
            // a second circuit on the same application: shares the singletons, has its own scoped services
            DataDirectory = parent.DataDirectory;
            Services.AddSingleton(parent.Host);
            Services.AddSingleton(parent.Services.GetRequiredService<DownloadService>());
            Services.AddSingleton(parent.Services.GetRequiredService<UploadStore>());
            Services.AddScoped<UserSession>();
            Services.AddScoped<ToastService>();
        }

        if (_area is not null)
            foreach (var type in _area.GetTypes().Where(t => typeof(INavContributor).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false }))
                Services.AddSingleton(typeof(INavContributor), type);

        Services.AddSupplyValueFromQueryProvider();                             // [SupplyParameterFromQuery] on pages
        Services.AddSingleton<IErrorBoundaryLogger>(new RecordingBoundaryLogger(_boundaryErrors));
    }

    // ------------------------------------------------------------------ services

    /// <summary>The data directory of this test's <see cref="BookHost"/> (unique per test, deleted on dispose).</summary>
    public string DataDirectory { get; }

    /// <summary>The application's book host (singleton).</summary>
    public BookHost Host => Services.GetRequiredService<BookHost>();

    /// <summary>The signed-in user of this circuit.</summary>
    public UserSession User => Services.GetRequiredService<UserSession>();

    /// <summary>The toast queue of this circuit. Prefer <see cref="Toasts"/>, which also remembers dismissed toasts.</summary>
    public ToastService ToastService
    {
        get
        {
            if (_toastService is null)
            {
                _toastService = Services.GetRequiredService<ToastService>();
                _toastService.Changed += RecordToasts;
            }
            return _toastService;
        }
    }

    /// <summary>bUnit's navigation manager; <c>Nav.Uri</c> is the current URL, <c>Nav.History</c> every navigation.</summary>
    public BunitNavigationManager Nav
    {
        get
        {
            if (_nav is null)
            {
                _nav = Services.GetRequiredService<BunitNavigationManager>();
                // a browser leaves the page in place when it follows a download or endpoint link: so do we
                _nav.RegisterLocationChangingHandler(context =>
                {
                    string path = new Uri(new Uri(_nav.BaseUri), context.TargetLocation).PathAndQuery;
                    if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                    {
                        lock (_apiNavigations) _apiNavigations.Add(path);
                        context.PreventNavigation();
                    }
                    return ValueTask.CompletedTask;
                });
            }
            return _nav;
        }
    }

    /// <summary>The current URL relative to the site root, with a leading slash (<c>/ledger/accounts?x=1</c>).</summary>
    public string Url => "/" + Nav.ToBaseRelativePath(Nav.Uri);

    // ------------------------------------------------------------------ book and user

    /// <summary>
    /// Opens the demo company (see <c>docs/ui/demo-data.md</c>) in this test's data directory. The demo book is
    /// built once per test process and copied, so this is cheap. Optionally signs in <paramref name="user"/>.
    /// </summary>
    public UiTestContext LoadDemoCompany(string? user = null, int? fiscalYear = null)
    {
        int year = fiscalYear ?? 0;
        string json = DemoJson.GetOrAdd(year, y => new Lazy<string>(() => BookSerializer.Serialize(DemoData.Build(y == 0 ? null : y)))).Value;
        Host.Close(save: false);
        File.WriteAllText(Host.PathOf(BookHost.DemoFileName), json);
        Host.LoadDemoCompany(overwrite: false);
        if (user is not null) SignIn(user);
        return this;
    }

    /// <summary>Creates and opens an empty book (no accounts unless <paramref name="templateIds"/> are given).</summary>
    public UiTestContext NewBook(string name = "test-book", string currency = "USD", params string[] templateIds)
    {
        Host.NewBook(new NewBookRequest { Name = name, Currency = currency, TemplateIds = templateIds, Overwrite = true }, "admin");
        return this;
    }

    /// <summary>
    /// Makes <paramref name="userName"/> (a user of the open book: admin, clerk, cashier, manager, controller,
    /// auditor, partner) the signed-in user, as the top bar's user switcher does. Works before and after rendering.
    /// </summary>
    public UiTestContext SignIn(string userName)
    {
        bool ok = false;
        if (_app is null) ok = User.SwitchTo(userName);
        else _app.InvokeAsync(() => ok = User.SwitchTo(userName)).GetAwaiter().GetResult();
        if (!ok) throw new UiTestException($"There is no user '{userName}'. Users: {string.Join(", ", User.Users.Select(u => u.Name))}.");
        return this;
    }

    /// <summary>Reads from the open book inside the gate (for assertions on the engine state).</summary>
    public T Read<T>(Func<Book, T> query) => Host.Read(query);

    /// <summary>
    /// Changes the book behind the page's back, as another browser would (attributed to <paramref name="user"/>),
    /// then waits until the rendered page has processed the change notification.
    /// </summary>
    public void ExecuteElsewhere(Action<Book> work, string user = "admin")
    {
        Host.Execute(user, work);
        Settle();
    }

    /// <summary>A second browser tab on the same application: same book host, own user, toasts and navigation.
    /// Dispose it before this context.</summary>
    public UiTestContext NewCircuit(string? user = null)
    {
        var circuit = new UiTestContext(this, _area);
        if (user is not null || Host.IsOpen) circuit.User.Initialize(user ?? User.Name);
        return circuit;
    }

    /// <summary>
    /// What the server does before the circuit starts: renders the page once in a throw-away circuit and disposes
    /// it. Returns the prerendered markup. Call it before <see cref="RenderPage{TPage}(string?)"/> to prove that
    /// initialising a page twice has no side effects, and that a disposed page leaves no subscription behind.
    /// </summary>
    public string Prerender<TPage>(string? url = null) where TPage : IComponent
    {
        _area ??= typeof(TPage).Assembly;
        using var circuit = NewCircuit();
        circuit.RenderPage<TPage>(url);
        return circuit.Markup;
    }

    // ------------------------------------------------------------------ rendering and navigation

    /// <summary>The rendered root (<see cref="TestApp"/>): page, error boundary and toast host.</summary>
    public IRenderedComponent<TestApp> App => _app ?? throw new UiTestException("Nothing is rendered yet. Call RenderPage<TPage>() or Navigate(url) first.");

    /// <summary>True once a page has been rendered.</summary>
    public bool IsRendered => _app is not null;

    /// <summary>The markup of everything rendered (page and toasts).</summary>
    public string Markup => App.Markup;

    /// <summary>
    /// Renders the routed page <typeparamref name="TPage"/> through the router and returns it. <paramref name="url"/>
    /// is the address to open (<c>"/ledger/register/3f2a...?txn=..."</c>): route parameters and query-string
    /// parameters are bound exactly as in the application. Without a URL the page's parameterless route is used.
    /// Fails when the URL routes to another page or the page crashed.
    /// </summary>
    public IRenderedComponent<TPage> RenderPage<TPage>(string? url = null) where TPage : IComponent
    {
        _area ??= typeof(TPage).Assembly;
        Navigate(url ?? PageRoutes.UrlOf(typeof(TPage)));
        return Page<TPage>();
    }

    /// <summary>
    /// Renders the routed page with route values taken from an anonymous object, e.g.
    /// <c>RenderPageWith&lt;Register&gt;(new { AccountId = id }, "?txn=" + txn)</c>.
    /// </summary>
    public IRenderedComponent<TPage> RenderPageWith<TPage>(object routeValues, string? query = null) where TPage : IComponent
    {
        string url = PageRoutes.UrlOf(typeof(TPage), routeValues);
        if (!string.IsNullOrEmpty(query)) url += query.StartsWith('?') ? query : "?" + query;
        return RenderPage<TPage>(url);
    }

    /// <summary>
    /// Goes to <paramref name="url"/> as if the user had followed a link: the first call renders the application,
    /// later calls navigate inside it (the old page is disposed, the new one initialised).
    /// </summary>
    public void Navigate(string url)
    {
        if (_area is null) throw new UiTestException("Pass the area assembly to the UiTestContext constructor, or call RenderPage<TPage>() first.");
        _ = ToastService;                                                       // start recording toasts
        if (_app is null)
        {
            Nav.NavigateTo(url);
            var area = _area;
            _app = Render<TestApp>(ps => ps.Add(a => a.AppAssembly, area));
        }
        else
        {
            var nav = Nav;
            _app.InvokeAsync(() => nav.NavigateTo(url)).GetAwaiter().GetResult();
        }
        Settle();
    }

    /// <summary>The page currently shown, when it is a <typeparamref name="TPage"/>; fails with the reason otherwise.</summary>
    public IRenderedComponent<TPage> Page<TPage>() where TPage : IComponent
    {
        var pages = App.FindComponents<TPage>();
        if (pages.Count > 0) return pages[0];
        AssertNoErrorPanel();
        if (App.FindAll("." + TestApp.NotFoundClass).Count > 0)
            throw new UiTestException($"'{Url}' is not a route of {_area!.GetName().Name}; expected the page {typeof(TPage).Name}.");
        throw new UiTestException($"'{Url}' does not show the page {typeof(TPage).Name}. Markup:\n{Clip(Markup)}");
    }

    /// <summary>The first rendered component of a type (a shared component or a component of the area), for access to its <c>Instance</c>.</summary>
    public IRenderedComponent<TComponent> FindComponent<TComponent>() where TComponent : IComponent => App.FindComponent<TComponent>();

    /// <summary>All rendered components of a type, in document order.</summary>
    public IReadOnlyList<IRenderedComponent<TComponent>> FindComponents<TComponent>() where TComponent : IComponent => App.FindComponents<TComponent>();

    /// <summary>True when the current URL is not a page of the area under test (for example a link into another area).</summary>
    public bool IsNotFound => App.FindAll("." + TestApp.NotFoundClass).Count > 0;

    // ------------------------------------------------------------------ waiting

    /// <summary>Waits until <paramref name="condition"/> holds, re-checking after every render (default timeout five seconds).</summary>
    public void WaitFor(Func<bool> condition, TimeSpan? timeout = null) => App.WaitForState(condition, timeout);

    /// <summary>Waits until the assertion passes, re-running it after every render.</summary>
    public void WaitForAssertion(Action assertion, TimeSpan? timeout = null) => App.WaitForAssertion(assertion, timeout);

    /// <summary>Waits until the page shows <paramref name="text"/>.</summary>
    public void WaitForText(string text, TimeSpan? timeout = null)
    {
        try { App.WaitForState(() => Text.Contains(text, StringComparison.OrdinalIgnoreCase), timeout); }
        catch (Exception ex) when (ex.GetType().Name.StartsWith("WaitFor", StringComparison.Ordinal))
        {
            throw new UiTestException($"The page never showed '{text}'. Text:\n{Clip(Text)}");
        }
    }

    /// <summary>
    /// Lets queued work of the renderer finish: change notifications of the book host (they are posted to the
    /// renderer with InvokeAsync) and the renders they cause. Called by every helper that acts on the page.
    /// </summary>
    public void Settle()
    {
        if (_app is null) return;
        _app.InvokeAsync(() => { }).GetAwaiter().GetResult();
    }

    // ------------------------------------------------------------------ downloads

    /// <summary>
    /// The files the page offered for download so far (a click on a <c>DownloadButton</c>, or a navigation to
    /// <c>/api/files/download/...</c>), oldest first. The page stays where it is, as in a browser.
    /// </summary>
    public IReadOnlyList<DownloadedFile> Downloads
    {
        get
        {
            string[] urls;
            lock (_apiNavigations) urls = _apiNavigations.ToArray();
            var service = Services.GetRequiredService<DownloadService>();
            var tryGet = typeof(DownloadService).GetMethod("TryGet", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                         ?? throw new UiTestException("DownloadService.TryGet was not found; update the TestKit.");
            var list = new List<DownloadedFile>();
            foreach (var url in urls)
            {
                const string prefix = "/api/files/download/";
                if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                object?[] args = { url[prefix.Length..].Split('?')[0], null, null, null };
                if ((bool)tryGet.Invoke(service, args)!) list.Add(new DownloadedFile(url, (string)args[1]!, (string)args[2]!, (byte[])args[3]!));
            }
            return list;
        }
    }

    /// <summary>Every navigation to an <c>/api/...</c> endpoint the page asked for (downloads, user switch, book download).</summary>
    public IReadOnlyList<string> EndpointNavigations { get { lock (_apiNavigations) return _apiNavigations.ToArray(); } }

    // ------------------------------------------------------------------ cleanup

    protected override void Dispose(bool disposing)
    {
        if (_toastService is not null) _toastService.Changed -= RecordToasts;
        base.Dispose(disposing);
        Cleanup();
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        if (_toastService is not null) _toastService.Changed -= RecordToasts;
        await base.DisposeAsyncCore();
        Cleanup();
    }

    private void Cleanup()
    {
        if (_cleaned) return;
        _cleaned = true;
        if (_parent is not null || _ownedDirectory is null) return;
        // the container disposes the BookHost it created (releasing the file lock); make sure before deleting
        try { Host.Dispose(); } catch (Exception) { /* provider already disposed */ }
        TryDelete(_ownedDirectory);
    }

    private static void TryDelete(string directory)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    private void RecordToasts()
    {
        var current = _toastService!.Toasts;
        lock (_toastLog)
            foreach (var toast in current)
                if (!_toastLog.Any(t => t.Id == toast.Id)) _toastLog.Add(toast);
    }

    private static string Clip(string text, int max = 6000) => text.Length <= max ? text : text[..max] + "\n... (" + (text.Length - max).ToString(CultureInfo.InvariantCulture) + " more characters)";

    private sealed class RecordingBoundaryLogger : IErrorBoundaryLogger
    {
        private readonly List<Exception> _errors;
        public RecordingBoundaryLogger(List<Exception> errors) => _errors = errors;
        public ValueTask LogErrorAsync(Exception exception)
        {
            lock (_errors) _errors.Add(exception);
            return ValueTask.CompletedTask;
        }
    }
}
