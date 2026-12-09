using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using AccountingSoftware.Audit;
using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Reports;
using AccountingSoftware.Scheduling;
using AccountingSoftware.Web.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace AccountingSoftware.Web.Tests;

/// <summary>
/// Requests every routed page of the host and of every area library (found by reflection over
/// <see cref="RouteAttribute"/>), with the demo company open and with no book open.
/// </summary>
public static class Routes
{
    /// <summary>The two pages that are error pages themselves.</summary>
    public static readonly string[] ErrorPages = { "/Error", "/not-found" };

    public static readonly string[] ErrorMarkers =
    {
        "An unhandled exception", "This page ran into a problem", "Something went wrong", "blazor-error-boundary", "error-panel", "Exception:",
    };

    /// <summary>All route templates of the host and the area assemblies, without the error pages.</summary>
    public static IReadOnlyList<string> Templates { get; } =
        HostNav.AreaAssemblies.Append(typeof(Program).Assembly).Distinct()
            .SelectMany(a => a.GetTypes())
            .Where(t => typeof(IComponent).IsAssignableFrom(t))
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>(inherit: false).Select(r => r.Template))
            .Where(t => !ErrorPages.Contains(t, StringComparer.OrdinalIgnoreCase))
            .Distinct().OrderBy(t => t, StringComparer.Ordinal).ToList();

    private static readonly Regex Parameter = new(@"\{(?<name>[A-Za-z]+)(:(?<type>[a-z]+))?\??\}", RegexOptions.Compiled);

    /// <summary>
    /// The URLs of a template: every combination of the values <paramref name="values"/> returns for its parameters
    /// (called with the template, the parameter name and its constraint, "" when there is none).
    /// </summary>
    public static IEnumerable<string> Expand(string template, Func<string, string, string, IEnumerable<string>> values)
    {
        var urls = new List<string> { template };
        foreach (Match m in Parameter.Matches(template))
        {
            var options = values(template, m.Groups["name"].Value, m.Groups["type"].Value).ToList();
            Assert.True(options.Count > 0, $"No value for parameter {m.Value} of route {template}");
            urls = urls.SelectMany(u => options.Select(o => u.Replace(m.Value, Uri.EscapeDataString(o)))).ToList();
        }
        Assert.All(urls, u => Assert.DoesNotContain("{", u));
        return urls;
    }

    /// <summary>Text of the page's main region without tags (the navigation and the top bar are left out).</summary>
    public static string MainText(string body)
    {
        int start = body.IndexOf("<main", StringComparison.Ordinal);
        int end = body.LastIndexOf("</main>", StringComparison.Ordinal);
        string main = start >= 0 && end > start ? body[start..end] : body;
        main = Regex.Replace(main, @"<(script|style)\b.*?</\1>", " ", RegexOptions.Singleline);
        main = Regex.Replace(main, "<!--.*?-->", " ", RegexOptions.Singleline);
        return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(main, "<[^>]+>", " ")), @"\s+", " ").Trim();
    }

    /// <summary>GETs the URL and returns the problems found ("" when the page is fine).</summary>
    public static async Task<(string Problem, string Body)> Check(HttpClient client, string url)
    {
        try
        {
            using var response = await client.GetAsync(url);
            string body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.OK) return ($"{url}: HTTP {(int)response.StatusCode}", body);
            foreach (string marker in ErrorMarkers)
            {
                int at = body.IndexOf(marker, StringComparison.Ordinal);
                if (at >= 0) return ($"{url}: contains \"{marker}\": {MainText(body[Math.Max(0, at - 200)..Math.Min(body.Length, at + 900)])}", body);
            }
            if (!body.Contains("<h1", StringComparison.Ordinal)) return ($"{url}: no page heading", body);
            return ("", body);
        }
        catch (Exception ex)
        {
            return ($"{url}: {ex.GetType().Name}: {ex.Message}", "");
        }
    }

    public sealed class AppFactory : WebApplicationFactory<Program>
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "acct-web-routes-" + Guid.NewGuid().ToString("N"));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("BookHost:DataDirectory", DataDirectory);
            builder.UseSetting("BookHost:ReopenLastBook", "false");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { Directory.Delete(DataDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>Every page with the demo company loaded.</summary>
public sealed class RouteSmokeTests : IClassFixture<RouteSmokeTests.DemoApp>
{
    private const int FY = 2025;

    public sealed class DemoApp : IDisposable
    {
        public Routes.AppFactory Factory { get; } = new();
        public Dictionary<string, string[]> Ids { get; } = new();

        public DemoApp()
        {
            var host = Factory.Services.GetRequiredService<BookHost>();
            Assert.Equal(Path.GetFullPath(Factory.DataDirectory), Path.GetFullPath(host.DataDirectory));
            host.LoadDemoCompany(fiscalYear: FY);

            // things the demo company does not contain: an audit engagement, a loan, an employee and a job
            var created = host.Execute("auditor", book =>
            {
                var engagement = book.Audit().CreateEngagement("Harbor Lane Consulting Ltd", new DateOnly(FY, 1, 1), new DateOnly(FY, 12, 31));
                var loans = new LoanAssistant(book);
                var loan = loans.NewLoan();
                loan.Name = "Vehicle loan";
                loan.Principal = 24000;
                loan.InterestRate = 5;
                loan.NumPeriods = 4;
                loan.StartDate = new DateOnly(FY, 3, 1);
                loan.PrimaryAccountId = book.Accounts.First(a => a.Type == AccountType.Liability && !a.Placeholder).Id;
                loan.RepayFromAccountId = book.FindAccountByFullName("Assets:Current Assets:Checking Account")!.Id;
                loan.RepayInterestAccountId = book.Accounts.First(a => a.Type == AccountType.Expense && !a.Placeholder).Id;
                loans.Save(loan);
                return (Engagement: engagement.Id, Loan: loan.Id);
            });

            host.Read(book =>
            {
                var biz = book.Business();
                var customer = biz.Customers.First();
                var vendor = biz.Vendors.First();
                var invoices = biz.Invoices.ToList();
                var checking = book.FindAccountByFullName("Assets:Current Assets:Checking Account")!;
                var stock = book.Accounts.First(a => a.Type == AccountType.Stock && !a.Placeholder);
                Ids["account"] = new[] { checking.Id.ToString("D") };
                Ids["registerAccounts"] = new[] { checking.Id, stock.Id, book.Accounts.First(a => a.Type == AccountType.Receivable && !a.Placeholder).Id,
                    book.Accounts.First(a => a.Type == AccountType.Income && !a.Placeholder).Id }.Select(g => g.ToString("D")).ToArray();
                Ids["security"] = new[] { stock.Id.ToString("D") };
                Ids["transaction"] = new[] { book.Transactions.First().Id, book.Transactions.Last().Id, stock.Splits.First().Transaction!.Id }.Select(g => g.ToString("D")).Distinct().ToArray();
                // one document of every kind there is: posted and unposted, invoice, bill, credit note
                Ids["document"] = invoices.GroupBy(i => (i.Owner?.Type, i.IsCreditNote, i.IsPosted)).Select(g => g.First().Id.ToString("D")).ToArray();
                Ids["owner:customer"] = new[] { customer.Id.ToString("D") };
                Ids["owner:vendor"] = new[] { vendor.Id.ToString("D") };
                Ids["budget"] = new[] { new BudgetService(book).All.First().Id.ToString("D") };
                Ids["scheduled"] = new ScheduledTransactionService(book).All.Select(s => s.Id.ToString("D")).ToArray();
                Ids["loan"] = new[] { created.Loan.ToString("D") };
                Ids["engagement"] = new[] { created.Engagement.ToString("D") };
                Ids["report"] = ReportRegistry.Default.All.Select(r => r.Id).ToArray();
            });
            Assert.All(Ids, pair => Assert.NotEmpty(pair.Value));
        }

        public void Dispose() => Factory.Dispose();
    }

    private readonly DemoApp _app;

    public RouteSmokeTests(DemoApp app) => _app = app;

    /// <summary>Real ids from the demo book for the parameters of a route.</summary>
    private IEnumerable<string> Real(string template, string name, string type)
    {
        string[] Of(string key) => _app.Ids[key];
        if (template.StartsWith("/audit/engagements/", StringComparison.Ordinal))
            return name == "Number" ? Enumerable.Range(1, 13).Select(n => n.ToString()) : Of("engagement");
        if (template.StartsWith("/business/owner/", StringComparison.Ordinal))
            return name == "TypeName" ? new[] { "customer" } : Of("owner:customer");
        if (template.StartsWith("/business/document/", StringComparison.Ordinal)) return Of("document");
        if (template.StartsWith("/business/aging/", StringComparison.Ordinal) || template.StartsWith("/insights/reports/aging/", StringComparison.Ordinal))
            return new[] { "receivable", "payable" };
        if (template.StartsWith("/banking/budgets/", StringComparison.Ordinal) || template.StartsWith("/insights/budgets/", StringComparison.Ordinal)) return Of("budget");
        if (template.StartsWith("/banking/loans/", StringComparison.Ordinal)) return Of("loan");
        if (template.StartsWith("/banking/scheduled/", StringComparison.Ordinal)) return Of("scheduled");
        if (template.StartsWith("/banking/reconcile/", StringComparison.Ordinal)) return Of("account");
        if (template.StartsWith("/ledger/register/", StringComparison.Ordinal)) return Of("registerAccounts");
        if (template.StartsWith("/ledger/transactions/", StringComparison.Ordinal)) return Of("transaction");
        if (template.StartsWith("/insights/investments/", StringComparison.Ordinal)) return Of("security");
        if (template.StartsWith("/insights/reports/run/", StringComparison.Ordinal)) return Of("report");
        if (template.StartsWith("/insights/charts/", StringComparison.Ordinal))
            return AccountingSoftware.Web.Insights.Ui.ChartReports.Select(c => c.Id);
        if (template.StartsWith("/insights/reports/budget/", StringComparison.Ordinal))
            return new[] { "budget-report", "budget-flow", "budget-barchart", "budget-income-statement", "budget-balance-sheet" };
        if (template.StartsWith("/insights/reports/tax/", StringComparison.Ordinal)) return new[] { "tax-schedule", "income-gst-statement" };
        return Array.Empty<string>();
    }

    /// <summary>Ids that do not exist.</summary>
    private static IEnumerable<string> Missing(string template, string name, string type) => type switch
    {
        "guid" => new[] { "0f0f0f0f-1111-2222-3333-444444444444" },
        "int" => new[] { "99" },
        _ => new[] { "no-such-thing" },
    };

    [Fact]
    public void Routes_are_found_in_every_area()
    {
        foreach (string prefix in new[] { "/ledger", "/business", "/banking", "/insights", "/audit" })
            Assert.True(Routes.Templates.Count(t => t.StartsWith(prefix, StringComparison.Ordinal)) >= 10, prefix);
        Assert.Contains("/", Routes.Templates);
        Assert.Contains("/book", Routes.Templates);
        Assert.True(Routes.Templates.Count >= 100, $"Only {Routes.Templates.Count} routes found");
    }

    [Fact]
    public async Task Every_page_renders_with_the_demo_company()
    {
        using var client = _app.Factory.CreateClient();
        var problems = new List<string>();
        int requests = 0;
        foreach (string template in Routes.Templates)
        {
            foreach (string url in Routes.Expand(template, Real))
            {
                requests++;
                var (problem, body) = await Routes.Check(client, url);
                if (problem.Length > 0) { problems.Add(problem); continue; }
                string text = Routes.MainText(body);
                if (text.Contains("No book is open", StringComparison.Ordinal)) problems.Add($"{url}: shows the no-book state although the demo company is open");
                else if (text.Length < 80) problems.Add($"{url}: hardly any content: \"{text}\"");
                else if (body.IndexOf("alert alert-danger", StringComparison.Ordinal) is var at and >= 0)
                    problems.Add($"{url}: shows an error on first load: {Routes.MainText(body[at..Math.Min(body.Length, at + 600)])}");
                else if (template.Contains('{') && NotFoundTexts.FirstOrDefault(n => text.Contains(n, StringComparison.OrdinalIgnoreCase)) is { } notFound)
                    problems.Add($"{url}: real id, but the page says \"{notFound}\"");
            }
        }
        Assert.True(problems.Count == 0, $"{problems.Count} of {requests} pages failed:\n" + string.Join("\n", problems));
        Assert.True(requests >= Routes.Templates.Count);
    }

    private static readonly string[] NotFoundTexts = { "not found", "no longer exists", "does not exist", "was not found", "unknown report" };

    [Fact]
    public async Task Parameterised_pages_show_a_friendly_state_for_ids_that_do_not_exist()
    {
        using var client = _app.Factory.CreateClient();
        var problems = new List<string>();
        foreach (string template in Routes.Templates.Where(t => t.Contains('{')))
        {
            foreach (string url in Routes.Expand(template, Missing))
            {
                var (problem, body) = await Routes.Check(client, url);
                if (problem.Length > 0) problems.Add(problem);
                else if (Routes.MainText(body).Length < 40) problems.Add($"{url}: hardly any content");
            }
        }
        Assert.True(problems.Count == 0, $"{problems.Count} pages failed:\n" + string.Join("\n", problems));
    }

    /// <summary>Writes the list of requested URLs when ROUTE_SMOKE_LIST names a file (used for the README count).</summary>
    [Fact]
    public void Route_list_can_be_written()
    {
        var urls = Routes.Templates.SelectMany(t => Routes.Expand(t, Real)).ToList();
        Assert.Equal(urls.Count, urls.Distinct().Count());
        if (Environment.GetEnvironmentVariable("ROUTE_SMOKE_LIST") is { Length: > 0 } path)
            File.WriteAllText(path, new StringBuilder().AppendLine($"{Routes.Templates.Count} templates, {urls.Count} urls").AppendJoin('\n', urls).ToString());
    }
}

/// <summary>Every page with no book open: a friendly empty state, never an error.</summary>
public sealed class NoBookRouteTests : IClassFixture<Routes.AppFactory>
{
    /// <summary>Pages that work without a book (book management, the new-book wizard, static help, the calculator).</summary>
    private static readonly string[] WorksWithoutBook = { "/book", "/audit/about", "/banking/calculator", "/ledger/setup" };

    private readonly Routes.AppFactory _factory;

    public NoBookRouteTests(Routes.AppFactory factory) => _factory = factory;

    private static IEnumerable<string> Any(string template, string name, string type) => type switch
    {
        "guid" => new[] { "0f0f0f0f-1111-2222-3333-444444444444" },
        "int" => new[] { "1" },
        _ => new[] { name == "Kind" ? "receivable" : name == "TypeName" ? "customer" : "balance-sheet" },
    };

    [Fact]
    public async Task Every_page_shows_a_friendly_empty_state_without_a_book()
    {
        Assert.False(_factory.Services.GetRequiredService<BookHost>().IsOpen);
        using var client = _factory.CreateClient();
        var problems = new List<string>();
        int requests = 0;
        foreach (string template in Routes.Templates)
        {
            foreach (string url in Routes.Expand(template, Any))
            {
                requests++;
                var (problem, body) = await Routes.Check(client, url);
                if (problem.Length > 0) { problems.Add(problem); continue; }
                string text = Routes.MainText(body);
                bool emptyState = text.Contains("No book is open", StringComparison.Ordinal);
                if (!emptyState && !WorksWithoutBook.Contains(template)) problems.Add($"{url}: no \"No book is open\" empty state: \"{text[..Math.Min(text.Length, 160)]}\"");
                if (!body.Contains("href=\"/book\"", StringComparison.Ordinal)) problems.Add($"{url}: no link to the Book page");
            }
        }
        Assert.False(_factory.Services.GetRequiredService<BookHost>().IsOpen);
        Assert.True(problems.Count == 0, $"{problems.Count} of {requests} pages failed:\n" + string.Join("\n", problems));
    }
}
