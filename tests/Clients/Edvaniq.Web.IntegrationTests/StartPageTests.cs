using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Edvaniq.Client.UI.Shell;
using Edvaniq.Testing;

namespace Edvaniq.Web.IntegrationTests;

// #494: the start page is complete before any script runs
public sealed partial class StartPageTests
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
        Assert.Equal(4, html.Split("<details").Length - 1);
        Assert.Contains("Welches Material kann ich nutzen?", html);
        Assert.Contains("Nimm nur Material, das von dir ist", html);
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

        Assert.Matches("<h1[^>]*>Start</h1>", html);
        Assert.Contains("<title>Start – Edvaniq</title>", html);
        Assert.DoesNotContain(Heading, html);
        Assert.DoesNotContain("Einladungscode", html);
    }

    // The note in the page has to agree with /session/user for every kind of visitor.
    [Theory]
    [InlineData("nobody", true)]
    [InlineData("user", false)]
    [InlineData("ended", true)]
    [InlineData("guest", true)]
    public async Task Note_SaysTheSameAsTheSession(string who, bool nobody)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser(handleCookies: false);
        var cookie = who switch
        {
            "user" or "ended" => await LoginTests.LoginCookieAsync(browser),
            "guest" => await GuestCookieAsync(browser),
            _ => null,
        };
        if (who == "ended")
        {
            using var logout = await SendAsync(browser, HttpMethod.Delete, "/session", cookie);
            Assert.True(logout.IsSuccessStatusCode);
        }

        var html = await PageAsync(browser, cookie);
        using var user = await SendAsync(browser, HttpMethod.Get, "/session/user", cookie);

        Assert.Equal(nobody ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, user.StatusCode);
        Assert.Equal(nobody, Note(html));
    }

    private static bool Note(string html)
    {
        var state = ClientState().Match(html);
        return state.Success
            && Encoding.UTF8.GetString(Convert.FromBase64String(state.Groups[1].Value)).Contains(SessionAuthenticationState.NobodySignedIn, StringComparison.Ordinal);
    }

    [GeneratedRegex("<!--Blazor-WebAssembly-Component-State:([^-]+)-->")]
    private static partial Regex ClientState();

    private static async Task<string> GuestCookieAsync(HttpClient browser)
    {
        using var response = await browser.PostAsync("/session", content: null, TestContext.Current.CancellationToken);
        return response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
    }

    // Umlauts arrive as character references.
    private static async Task<string> PageAsync(HttpClient browser, string? cookie = null)
    {
        using var response = await SendAsync(browser, HttpMethod.Get, "/", cookie);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient browser, HttpMethod method, string path, string? cookie)
    {
        using var request = new HttpRequestMessage(method, path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await browser.SendAsync(request, TestContext.Current.CancellationToken);
    }
}