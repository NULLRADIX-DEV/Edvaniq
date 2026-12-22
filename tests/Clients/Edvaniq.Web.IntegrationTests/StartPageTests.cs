using System.Net;

using Edvaniq.Testing;

namespace Edvaniq.Web.IntegrationTests;

// #494: the start page is complete before any script runs
public sealed class StartPageTests
{
    private const string Heading = ">Lernen mit deinem eigenen Material</h1>";

    [Fact]
    public async Task Visitor_GetsTheWholePageFromTheServer()
    {
        await using var web = new WebFactory("http://127.0.0.1:9");
        using var browser = web.CreateBrowser(handleCookies: false);

        var html = await PageAsync(browser);

        Assert.Contains(Heading, html);
        Assert.Contains("<title>Lernen mit deinem eigenen Material – Edvaniq</title>", html);
        Assert.Contains("brauchst du einen Einladungscode", html);
        Assert.Matches("<a class=\"button\" href=\"registrieren\"[^>]*>Registrieren</a>", html);
        Assert.Matches("<a class=\"button button-secondary\" href=\"login\"[^>]*>Anmelden</a>", html);
    }

    [Fact]
    public async Task SignedIn_GetsHome_AndNothingOfTheStartPage()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser(handleCookies: false);
        var cookie = await LoginTests.LoginCookieAsync(browser);

        var html = await PageAsync(browser, cookie);

        Assert.Contains("<h1>Start</h1>", html);
        Assert.Contains("<title>Start – Edvaniq</title>", html);
        Assert.DoesNotContain(Heading, html);
        Assert.DoesNotContain("Einladungscode", html);
    }

    // Umlauts arrive as character references.
    private static async Task<string> PageAsync(HttpClient browser, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        using var response = await browser.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}