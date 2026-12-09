using System.Net;
using AccountingSoftware.Web.Shared.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AccountingSoftware.Web.Tests;

/// <summary>Boots the real host against a temporary data directory and requests the prerendered pages.</summary>
public sealed class SmokeTests : IClassFixture<SmokeTests.AppFactory>
{
    public sealed class AppFactory : WebApplicationFactory<Program>
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "acct-web-smoke-" + Guid.NewGuid().ToString("N"));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("BookHost:DataDirectory", DataDirectory);
            builder.UseSetting("BookHost:ReopenLastBook", "false");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BookHost:DataDirectory"] = DataDirectory,
                ["BookHost:ReopenLastBook"] = "false",
            }));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { Directory.Delete(DataDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static readonly string[] ErrorMarkers =
    {
        "An unhandled exception", "This page ran into a problem", "Something went wrong", "blazor-error-boundary", "error-panel", "Exception:",
    };

    private readonly AppFactory _factory;

    public SmokeTests(AppFactory factory)
    {
        _factory = factory;
        var host = factory.Services.GetRequiredService<BookHost>();
        Assert.Equal(Path.GetFullPath(factory.DataDirectory), Path.GetFullPath(host.DataDirectory));
        if (!host.IsOpen) host.LoadDemoCompany(fiscalYear: 2025);
    }

    private async Task<string> Get(string url)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url} returned {(int)response.StatusCode}:\n{body[..Math.Min(body.Length, 2000)]}");
        foreach (string marker in ErrorMarkers) Assert.DoesNotContain(marker, body);
        return body;
    }

    [Fact]
    public async Task Dashboard_renders_with_the_demo_company()
    {
        string body = await Get("/");
        Assert.Contains("Dashboard", body);
        Assert.Contains("Harbor Lane Consulting Ltd", body);
        Assert.Contains("Net worth", body);
        Assert.Contains("Financial Audit", body);
        Assert.Contains("Recent transactions", body);
        Assert.Contains("demo-company", body);
        Assert.Contains("_content/AccountingSoftware.Web.Shared/css/app.css", body);
    }

    [Fact]
    public async Task Book_page_renders()
    {
        string body = await Get("/book");
        Assert.Contains("Book management", body);
        Assert.Contains("Load demo company", body);
        Assert.Contains("demo-company", body);
    }

    [Theory]
    [InlineData("/ledger", "Ledger")]
    [InlineData("/business", "Business")]
    [InlineData("/banking", "Banking")]
    [InlineData("/insights", "Insights")]
    [InlineData("/audit", "Audit")]
    public async Task Area_landing_pages_render_and_the_area_appears_in_the_navigation(string url, string text)
    {
        string body = await Get(url);
        Assert.Contains(text, body);
        Assert.Contains($"href=\"{url}/", body);
    }

    [Fact]
    public async Task Every_navigation_entry_leads_to_a_page()
    {
        var entries = _factory.Services.GetServices<INavContributor>().SelectMany(c => c.GetEntries()).ToList();
        Assert.True(entries.Count > 60, $"Only {entries.Count} navigation entries");
        Assert.Equal(entries.Count, entries.Select(e => e.Href).Distinct().Count());
        string home = await Get("/");
        foreach (var entry in entries)
        {
            Assert.Contains($"href=\"{entry.Href}\"", home);
            string body = await Get(entry.Href);
            Assert.Contains("<h1", body);
        }
    }

    [Fact]
    public async Task Stylesheets_and_scripts_referenced_by_the_page_are_served_and_local()
    {
        string body = await Get("/");
        var assets = System.Text.RegularExpressions.Regex.Matches(body, """(?:src|href)="([^"]+\.(?:css|js))" """.Trim()).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains(assets, a => a.EndsWith("app.css"));
        Assert.Contains(assets, a => a.Contains("blazor.web"));
        using var client = _factory.CreateClient();
        foreach (string asset in assets)
        {
            Assert.DoesNotContain("://", asset);                      // no CDN, no external assets
            using var response = await client.GetAsync("/" + asset.TrimStart('/'));
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {asset} returned {(int)response.StatusCode}");
            Assert.True((await response.Content.ReadAsByteArrayAsync()).Length > 200, asset);
        }
        Assert.DoesNotContain("https://", body.Replace("https://en.wikipedia.org", ""));
    }

    [Fact]
    public async Task Endpoints_download_the_book_and_switch_the_user()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var book = await client.GetAsync("/api/book/download");
        Assert.Equal(HttpStatusCode.OK, book.StatusCode);
        Assert.True((await book.Content.ReadAsByteArrayAsync()).Length > 10_000);

        using var user = await client.GetAsync("/api/session/user?name=manager&returnUrl=%2Fbook");
        Assert.Equal(HttpStatusCode.Redirect, user.StatusCode);
        Assert.Equal("/book", user.Headers.Location?.OriginalString);
        Assert.Contains(user.Headers.GetValues("Set-Cookie"), c => c.StartsWith(UserSession.CookieName + "=manager"));

        using var evil = await client.GetAsync("/api/session/user?name=manager&returnUrl=https%3A%2F%2Fexample.com");
        Assert.Equal("/", evil.Headers.Location?.OriginalString);

        using var missing = await client.GetAsync("/api/files/download/nope");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var downloads = _factory.Services.GetRequiredService<DownloadService>();
        string url = downloads.RegisterText("a,b\n1,2\n", "export.csv", "text/csv");
        using var file = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("a,b\n1,2\n", await file.Content.ReadAsStringAsync());

        using var notFound = await client.GetAsync("/no-such-page");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }
}
