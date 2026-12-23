using System.Net;
using System.Net.Http.Json;

using Edvaniq.Testing;

namespace Edvaniq.Web.IntegrationTests;

// #434, #435, #451, #1218: only these calls to Flashcards get through the web host
public sealed class CardRouteTests
{
    private const string Card = "0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01";

    private const string Cards = "/api/flashcards/cards";

    public static TheoryData<string, string> Calls => new()
    {
        { "GET", Cards },
        { "POST", Cards },
        { "GET", Cards + "/counts" },
        { "GET", Cards + "/without-topic" },
        { "PUT", Cards + "/without-topic/topic" },
        { "PUT", $"{Cards}/{Card}" },
        { "DELETE", $"{Cards}/{Card}" },
        { "PUT", $"{Cards}/{Card}/suspended" },
        { "DELETE", $"{Cards}/{Card}/suspended" },
        { "POST", $"{Cards}/{Card}/flag" },
        { "GET", Cards + "/today" },
        { "GET", Cards + "/own-counts" },
        { "POST", $"{Cards}/{Card}/reviews" },
        { "POST", Cards + "/from-answer" },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task AfterLogin_TheCallReachesFlashcards_WithTheUsersToken(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);

        using var response = await SendAsync(browser, method, path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = (await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken))!;
        Assert.Equal((method, path["/api".Length..]), (echo.Method, echo.Path));
        Assert.Equal("Bearer " + StubService.UserToken, echo.Authorization);
        Assert.Equal("", echo.Cookie);
        Assert.Equal(0, gateway.TokenRequests);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task WithoutLogin_IsRefused_AndNothingIsForwarded(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var nobody = web.CreateBrowser();
        using var guest = web.CreateBrowser();
        using var session = await guest.PostAsync("/session", content: null, TestContext.Current.CancellationToken);

        using var withoutSession = await SendAsync(nobody, method, path);
        using var asGuest = await SendAsync(guest, method, path);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asGuest.StatusCode);
        Assert.Equal(0, gateway.Requests);
    }

    [Theory]
    [InlineData("PUT", Cards)]
    [InlineData("POST", Cards + "/counts")]
    [InlineData("GET", $"{Cards}/{Card}/flag")]
    [InlineData("POST", Cards + "/not-a-guid/flag")]
    [InlineData("GET", $"{Cards}/{Card}")]
    [InlineData("POST", $"{Cards}/{Card}")]
    [InlineData("PUT", Cards + "/not-a-guid")]
    [InlineData("GET", $"{Cards}/{Card}/suspended")]
    [InlineData("DELETE", Cards + "/not-a-guid")]
    [InlineData("DELETE", Cards)]
    [InlineData("PUT", Cards + "/without-topic")]
    [InlineData("GET", Cards + "/without-topic/topic")]
    [InlineData("DELETE", Cards + "/without-topic")]
    [InlineData("GET", Cards + "/due")]
    [InlineData("POST", Cards + "/today")]
    [InlineData("DELETE", Cards + "/own-counts")]
    [InlineData("GET", $"{Cards}/{Card}/reviews")]
    [InlineData("POST", Cards + "/not-a-guid/reviews")]
    [InlineData("GET", Cards + "/from-answer")]
    [InlineData("PUT", Cards + "/from-answer")]
    [InlineData("POST", Cards + "/from-answer/more")]
    [InlineData("POST", Cards + "/from-answer%2F..%2Fother")]
    [InlineData("GET", Cards + "/counts%2F..%2Fdue")]
    public async Task OtherMethodsAndPaths_AreNotForwarded(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);
        var before = gateway.Requests;

        using var response = await SendAsync(browser, method, path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, gateway.Requests);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient browser, string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { reason = "wrong" });
        }

        return browser.SendAsync(request, TestContext.Current.CancellationToken);
    }
}