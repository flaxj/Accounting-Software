using AccountingSoftware.Web;
using AccountingSoftware.Web.Components;
using AccountingSoftware.Web.Shared.Services;

var builder = WebApplication.CreateBuilder(args);

// Serve the CSS and scripts of the referenced libraries when run from the build output in any environment
// (by default only Development does); a published application has them in wwwroot and this does nothing.
builder.WebHost.UseStaticWebAssets();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Shared services: BookHost (singleton; data directory from the "BookHost" section, default "data" under the
// content root), UserSession and ToastService (per circuit), download/upload stores.
var bookOptions = builder.Configuration.GetSection("BookHost").Get<BookHostOptions>() ?? new BookHostOptions();
builder.Services.AddAccountingWebShared(bookOptions, builder.Environment.ContentRootPath);

// Navigation: the host's own entries plus one contributor per area library.
builder.Services.AddSingleton<INavContributor, HostNav>();
builder.Services.AddSingleton<INavContributor, AccountingSoftware.Web.Ledger.AreaNav>();
builder.Services.AddSingleton<INavContributor, AccountingSoftware.Web.BusinessUi.AreaNav>();
builder.Services.AddSingleton<INavContributor, AccountingSoftware.Web.Banking.AreaNav>();
builder.Services.AddSingleton<INavContributor, AccountingSoftware.Web.Insights.AreaNav>();
builder.Services.AddSingleton<INavContributor, AccountingSoftware.Web.AuditUi.AreaNav>();

var app = builder.Build();

// "--demo true" (or Demo=true in the configuration): start with the demo company when no book was reopened.
if (app.Configuration.GetValue<bool>("Demo"))
{
    var books = app.Services.GetRequiredService<BookHost>();
    if (!books.IsOpen) books.LoadDemoCompany(overwrite: false);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapAccountingWebShared();       // /api/files/download/{token}, /api/files/upload, /api/book/download, /api/session/user
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(HostNav.AreaAssemblies);

app.Run();

/// <summary>Entry point class, public so that tests can use WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program;
