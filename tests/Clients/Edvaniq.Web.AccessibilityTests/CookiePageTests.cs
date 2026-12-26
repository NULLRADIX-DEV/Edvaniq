using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// #313: only the needed cookies on every page, and no user data for a visitor
public sealed class CookiePageTests(WebShell shell)
{
    // the only cookies there are, both end with the browser
    private static readonly Dictionary<string, string> Needed = new()
    {
        ["__Host-edvaniq-session"] = "holds the login",
        ["__Host-edvaniq-antiforgery"] = "protects forms against other sites",
    };

    // what a visitor's page may ask the web host for
    private static readonly string[] OpenApi = ["/api/status", "/api/identity/legal-versions"];

    private static readonly string[] SignedInPages =
    [
        "/", "/systemstatus", "/themen", "/themen/verzeichnis", "/karten", "/karten/neu", "/lernziele", "/lernziele/neu", "/lernziele/1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d/bearbeiten", "/lernziele/1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d/themengeruest", "/lernziele/1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d/einschaetzung", "/lernziele/1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d/kurztest", "/lernziele/1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d/start", "/plan", "/einstellungen", "/einstellungen/konto-loeschen",
    ];

    [Fact]
    public async Task Visitor_GetsOnlyNeededCookies_AndAsksForNoUserData()
    {
        var pages = ThirdPartyTests.PublicPages;
        await using var page = await shell.OpenAsync(shell.Address, pages.First(), WebShell.DesktopWidth);
        foreach (var path in pages.Skip(1))
        {
            await page.LoadAsync(shell.Address + path);
        }

        var cookies = await page.Page.Context.CookiesAsync();
        Assert.Contains(cookies, cookie => cookie.Name == "__Host-edvaniq-antiforgery");
        Assert.Empty(Unneeded(cookies));
        var asked = page.Requests
            .Select(url => new Uri(url).AbsolutePath)
            .Where(path => path.StartsWith("/api/", StringComparison.Ordinal))
            .Distinct();
        Assert.All(asked, path => Assert.Contains(path, OpenApi));
    }

    [Fact]
    public async Task SignedIn_GetsOnlyNeededCookies_AndTheLoginEndsWithTheLogout()
    {
        await using var page = await shell.OpenSignedInAsync(SignedInPages[0], WebShell.DesktopWidth);
        foreach (var path in SignedInPages.Skip(1))
        {
            await page.LoadAsync(shell.Address + path);
        }

        var cookies = await page.Page.Context.CookiesAsync();
        Assert.Contains(cookies, cookie => cookie.Name == "__Host-edvaniq-session");
        Assert.Empty(Unneeded(cookies));

        await page.LoadAsync(shell.Address + "/");
        await page.Page.Locator(".shell-menu-button").ClickAsync();
        await page.Page.GetByRole(AriaRole.Button, new() { Name = "Abmelden" }).ClickAsync();
        await Assertions.Expect(page.Page.Locator("h1")).ToHaveTextAsync("Lernen mit deinem eigenen Material");

        Assert.DoesNotContain(await page.Page.Context.CookiesAsync(), cookie => cookie.Name == "__Host-edvaniq-session");
    }

    [Fact]
    public async Task AnyOtherCookie_IsReported()
    {
        await using var page = await shell.OpenAsync(shell.Address, "/", WebShell.DesktopWidth);
        await page.Page.EvaluateAsync("document.cookie = 'tracker=1; path=/'");

        Assert.Equal(["tracker: not needed"], Unneeded(await page.Page.Context.CookiesAsync()));
    }

    private static IEnumerable<string> Unneeded(IEnumerable<BrowserContextCookiesResult> cookies) =>
        cookies.SelectMany(cookie => Check(cookie).Select(problem => $"{cookie.Name}: {problem}")).ToList();

    private static IEnumerable<string> Check(BrowserContextCookiesResult cookie)
    {
        if (!Needed.ContainsKey(cookie.Name))
        {
            yield return "not needed";
            yield break;
        }

        if (!cookie.HttpOnly)
        {
            yield return "readable by script";
        }

        if (!cookie.Secure)
        {
            yield return "not secure";
        }

        if (cookie.SameSite != SameSiteAttribute.Strict)
        {
            yield return $"SameSite {cookie.SameSite}";
        }

        if (cookie.Path != "/")
        {
            yield return $"path {cookie.Path}";
        }

        // -1 is a cookie that ends with the browser
        if (cookie.Expires != -1)
        {
            yield return "outlives the browser";
        }
    }
}