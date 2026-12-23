using System.Net;
using System.Net.Http.Json;

using Edvaniq.Testing;

namespace Edvaniq.Web.IntegrationTests;

// #451: saving a wrong answer as a card is the only call to Flashcards the web host lets through
public sealed class CardRouteTests
{
    private const string Card = "0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01";

    private const string Save = "/api/flashcards/cards/from-answer";

    [Fact]
    public async Task AfterLogin_TheCallReachesFlashcards_WithTheUsersToken()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);

        using var response = await browser.PostAsync(Save, Body(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = (await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken))!;
        Assert.Equal(("POST", "/flashcards/cards/from-answer"), (echo.Method, echo.Path));
        Assert.Equal("Bearer " + StubService.UserToken, echo.Authorization);
        Assert.Equal("", echo.Cookie);
        Assert.Equal(0, gateway.TokenRequests);
    }

    [Fact]
    public async Task WithoutLogin_IsRefused_AndNothingIsForwarded()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var nobody = web.CreateBrowser();
        using var guest = web.CreateBrowser();
        using var session = await guest.PostAsync("/session", content: null, TestContext.Current.CancellationToken);

        using var withoutSession = await nobody.PostAsync(Save, Body(), TestContext.Current.CancellationToken);
        using var asGuest = await guest.PostAsync(Save, Body(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asGuest.StatusCode);
        Assert.Equal(0, gateway.Requests);
    }

    [Theory]
    [InlineData("GET", Save)]
    [InlineData("PUT", Save)]
    [InlineData("POST", Save + "/more")]
    [InlineData("POST", "/api/flashcards/cards")]
    [InlineData("POST", "/api/flashcards/cards/from-answer%2F..%2Fother")]
    [InlineData("PUT", $"/api/flashcards/cards/{Card}")]
    [InlineData("DELETE", $"/api/flashcards/cards/{Card}")]
    [InlineData("POST", $"/api/flashcards/cards/{Card}/reviews")]
    [InlineData("GET", "/api/flashcards/cards/due")]
    public async Task OtherMethodsAndPaths_AreNotForwarded(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);
        var before = gateway.Requests;

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = Body();
        }

        using var response = await browser.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, gateway.Requests);
    }

    private static JsonContent Body() => JsonContent.Create(new { answerId = Card });
}