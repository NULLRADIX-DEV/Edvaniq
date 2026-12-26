using System.Net;
using System.Net.Http.Json;

using Edvaniq.Testing;

namespace Edvaniq.Web.IntegrationTests;

// #562: only signed in, and each path with exactly its methods.
public sealed class OutlineRouteTests
{
    private const string Path = "/api/content/outlines";
    private const string Outline = $"{Path}/5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";

    [Theory]
    [InlineData("GET", $"{Path}?learningGoalId=1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d", "/content/outlines?learningGoalId=1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d")]
    [InlineData("POST", Path, "/content/outlines")]
    [InlineData("GET", Outline, "/content/outlines/5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50")]
    [InlineData("PUT", $"{Outline}/confirmation", "/content/outlines/5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50/confirmation")]
    public async Task AfterLogin_TheCallReachesContent_WithTheUsersToken(string method, string path, string arrives)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);

        using var response = await browser.SendAsync(Request(method, path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = (await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken))!;
        Assert.Equal(method, echo.Method);
        Assert.Equal(arrives, echo.Path + echo.Query);
        Assert.Equal("Bearer " + StubService.UserToken, echo.Authorization);
        Assert.Equal("", echo.Cookie);
    }

    [Theory]
    [InlineData("GET", Path)]
    [InlineData("POST", Path)]
    [InlineData("GET", Outline)]
    [InlineData("PUT", $"{Outline}/confirmation")]
    public async Task WithoutLogin_IsRefused_AndNothingIsForwarded(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var nobody = web.CreateBrowser();
        using var guest = web.CreateBrowser();
        using var session = await guest.PostAsync("/session", content: null, TestContext.Current.CancellationToken);

        using var withoutSession = await nobody.SendAsync(Request(method, path), TestContext.Current.CancellationToken);
        using var asGuest = await guest.SendAsync(Request(method, path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asGuest.StatusCode);
        Assert.Equal(0, gateway.Requests);
    }

    [Theory]
    [InlineData("PUT", Path)]
    [InlineData("DELETE", Path)]
    [InlineData("PUT", Outline)]
    [InlineData("DELETE", Outline)]
    [InlineData("GET", $"{Outline}/confirmation")]
    [InlineData("POST", $"{Outline}/confirmation")]
    [InlineData("PUT", $"{Path}/not-a-guid/confirmation")]
    public async Task OtherMethodsAndPaths_AreNotForwarded(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);
        var before = gateway.Requests;

        using var response = await browser.SendAsync(Request(method, path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, gateway.Requests);
    }

    private static HttpRequestMessage Request(string method, string path) =>
        new(new HttpMethod(method), path) { Content = method == "GET" ? null : JsonContent.Create(new { topics = Array.Empty<object>() }) };
}