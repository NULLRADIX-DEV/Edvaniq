using System.Net;

using Edvaniq.Testing;
using Edvaniq.Web.IntegrationTests;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

[assembly: AssemblyFixture(typeof(Edvaniq.Web.AccessibilityTests.WebShell))]

namespace Edvaniq.Web.AccessibilityTests;

// The web shell as a visitor gets it: the real web host on Kestrel serves the WebAssembly client and Chromium runs it.
// The gateway behind the host is a stub, once one that answers like the real one and once an address nobody listens on.
// Started once for all tests.
public sealed class WebShell : IAsyncLifetime
{
    public const int PhoneWidth = 375;
    public const int TabletWidth = 768;
    public const int DesktopWidth = 1280;

    private StubService? gateway;
    private WebFactory? healthyHost;
    private WebFactory? downHost;
    private IPlaywright? playwright;
    private IBrowser? browser;

    // The web host with a gateway that answers, and the one whose gateway is gone.
    public string Address { get; private set; } = "";

    public string AddressWithoutGateway { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        gateway = await StubService.StartAsync("gateway-stub");
        gateway.Answer("POST", "/planning/ping", new { id = 42, pingedAt = new DateTimeOffset(2026, 10, 21, 8, 30, 0, TimeSpan.Zero) });
        gateway.Answer("GET", "/content/documents", new[] { Material.Document("Ready") });
        gateway.Answer("GET", "/knowledge/topics", Material.Topics);
        gateway.Answer("GET", "/planning/plan/today", Material.Plan());
        gateway.Answer("GET", "/learningengine/mastery", new { ruleVersion = 2, topics = Array.Empty<object>() });
        gateway.Answer("GET", "/statistics", HomeNumbersPageTests.Numbers());
        gateway.Answer("GET", "/learningengine/self-assessments", new { topics = Array.Empty<object>() });
        gateway.Answer("GET", "/assessment/quizzes/placement", new { learningGoalId = Material.GoalId, status = "unavailable", questions = Array.Empty<object>() });
        gateway.Answer("GET", "/flashcards/cards/today", DueCardsPageTests.Today(cards: 1, remaining: 3));
        gateway.Answer("GET", "/flashcards/cards/counts", new { topics = Array.Empty<object>() });
        gateway.Answer("GET", "/planning/plan/week", Material.Week());
        gateway.Answer("GET", "/planning/learning-goals", Material.Goals);
        gateway.Answer("GET", "/identity/legal-versions", new { termsVersion = "t1", privacyVersion = "p1" });
        gateway.Answer("GET", "/planning/daily-budget", new { monday = 60, tuesday = 60, wednesday = 60, thursday = 60, friday = 60, saturday = 60, sunday = 60, isDefault = true });
        gateway.Answer("GET", "/identity/accounts/me", new { name = "Lernfuchs" });

        (healthyHost, Address) = Start(gateway.Address);
        (downHost, AddressWithoutGateway) = Start("http://127.0.0.1:9");

        // A start on a slow runner takes its time.
        Assertions.SetDefaultExpectTimeout(15_000);
        playwright = await Playwright.CreateAsync();
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Timeout = 60_000 });
        }
        catch (PlaywrightException exception) when (exception.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Chromium is not installed for Playwright. Install it once with: pwsh "
                + Path.Combine(AppContext.BaseDirectory, "playwright.ps1") + " install --only-shell chromium",
                exception);
        }
    }

    public async Task<ShellPage> OpenAsync(string address, string path, int width)
    {
        var page = await NewPageAsync(width);
        try
        {
            await page.LoadAsync(address + path);
            return page;
        }
        catch
        {
            await page.DisposeAsync();
            throw;
        }
    }

    // only the prerendered page, the browser runs no script
    public async Task<IPage> OpenWithoutScriptAsync(string path, int width)
    {
        var context = await browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = 800 },
            Locale = "de-DE",
            JavaScriptEnabled = false,
            ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Forwarded-Proto"] = "https" },
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync(Address + path);
        return page;
    }

    // A page that wants a login, opened by a team member who has signed in. The login goes to the web host from the
    // page's own browser context, so the context keeps the session cookie for the page.
    // A prepare step runs before the page loads, to intercept what the page asks for.
    // A reloading step runs before a load that broke off gets another go.
    public async Task<ShellPage> OpenSignedInAsync(
        string path, int width, Func<IPage, Task>? prepare = null, Action? reloading = null, string locale = "de-DE")
    {
        var page = await NewPageAsync(width, locale);
        page.Reloading += reloading;
        try
        {
            var login = await page.Page.Context.APIRequest.PostAsync(Address + "/session/login", new APIRequestContextOptions
            {
                DataObject = new { name = StubService.UserName, password = StubService.Password },
            });
            if (login.Status != (int)HttpStatusCode.NoContent)
            {
                throw new InvalidOperationException($"The login answered {login.Status}.");
            }

            if (prepare is not null)
            {
                await prepare(page.Page);
            }

            await page.LoadAsync(Address + path);
            return page;
        }
        catch
        {
            await page.DisposeAsync();
            throw;
        }
    }

    // A page that does not belong to the shell, to try the scan on.
    public async Task<ShellPage> OpenHtmlAsync(string html, int width = DesktopWidth)
    {
        var page = await NewPageAsync(width);
        await page.Page.SetContentAsync(html);
        return page;
    }

    // gateway answers GET on this path with the raw body
    public void ServeAsIs(string gatewayPath, string contentType, string body) =>
        gateway!.Fail("GET", gatewayPath, 200, contentType, body);

    public async ValueTask DisposeAsync()
    {
        if (browser is not null)
        {
            await browser.DisposeAsync();
        }

        playwright?.Dispose();

        if (healthyHost is not null)
        {
            await healthyHost.DisposeAsync();
        }

        if (downHost is not null)
        {
            await downHost.DisposeAsync();
        }

        if (gateway is not null)
        {
            await gateway.DisposeAsync();
        }
    }

    // Every page gets a context of its own, so no cookie or cache carries over from one test to the next.
    private async Task<ShellPage> NewPageAsync(int width, string locale = "de-DE")
    {
        var context = await browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = 800 },
            Locale = locale,

            // a scan must not catch a color halfway, tests of motion turn it on
            ReducedMotion = ReducedMotion.Reduce,

            // the proxy's header, the web host trusts it from loopback and sees HTTPS like on the server
            ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Forwarded-Proto"] = "https" },
        });
        var page = new ShellPage(context, await context.NewPageAsync());
        await page.WatchPolicyAsync();
        return page;
    }

    // The host logs every retry against the missing gateway with a stack trace, which only buries the test results. All
    // signed-in pages log in from the same address within a minute, more than the login limit lets through.
    // The host runs as on the server, so the pages load under the policy of Production (#352). Only the shell's files
    // come from the build output, as in Development.
    private static (WebFactory Host, string Address) Start(string gatewayAddress)
    {
        var host = new WebFactory(gatewayAddress, configure: builder =>
        {
            builder.UseEnvironment("Production").UseStaticWebAssets();
            builder.UseSetting("Logging:LogLevel:Default", "None");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "None");
            builder.UseSetting("Login:PerClientPerMinute", "1000");
        });
        host.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        host.StartServer();
        var address = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return (host, address);
    }
}