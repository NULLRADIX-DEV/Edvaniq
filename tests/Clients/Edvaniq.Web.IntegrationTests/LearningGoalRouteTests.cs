using System.Net;
using System.Net.Http.Json;

using Edvaniq.Testing;

namespace Edvaniq.Web.IntegrationTests;

// Learning goals through the web host, only signed in
public sealed class LearningGoalRouteTests
{
    private const string Path = "/api/planning/learning-goals";

    private const string One = $"{Path}/5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";

    [Theory]
    [InlineData("GET", Path)]
    [InlineData("POST", Path)]
    [InlineData("GET", One)]
    [InlineData("PUT", One)]
    [InlineData("DELETE", One)]
    [InlineData("PUT", $"{One}/completed")]
    public async Task AfterLogin_TheCallReachesPlanning_WithTheUsersToken(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { kind = "FreeLearning", name = "C#" });
        }

        using var response = await browser.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = (await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken))!;
        Assert.Equal(method, echo.Method);
        Assert.Equal(path["/api".Length..], echo.Path);
        Assert.Equal("Bearer " + StubService.UserToken, echo.Authorization);
        Assert.Equal("", echo.Cookie);
        Assert.Equal(0, gateway.TokenRequests);
    }

    [Theory]
    [InlineData("POST", Path)]
    [InlineData("GET", One)]
    [InlineData("PUT", One)]
    [InlineData("DELETE", One)]
    [InlineData("PUT", $"{One}/completed")]
    public async Task WithoutLogin_IsRefused_AndNothingIsForwarded(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var nobody = web.CreateBrowser();
        using var guest = web.CreateBrowser();
        using var session = await guest.PostAsync("/session", content: null, TestContext.Current.CancellationToken);

        using var withoutSession = await SendAsync(nobody);
        using var asGuest = await SendAsync(guest);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asGuest.StatusCode);
        Assert.Equal(0, gateway.Requests);

        async Task<HttpResponseMessage> SendAsync(HttpClient client)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Content = method is "POST" or "PUT" ? JsonContent.Create(new { }) : null;
            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }
    }

    // The default goal and the profile are Content's business.
    [Theory]
    [InlineData("PUT", Path)]
    [InlineData("DELETE", Path)]
    [InlineData("POST", $"{Path}/default")]
    [InlineData("POST", One)]
    [InlineData("GET", $"{One}/profile")]
    [InlineData("GET", $"{One}/completed")]
    [InlineData("DELETE", $"{One}/completed")]
    [InlineData("GET", $"{Path}/keine-id")]
    [InlineData("GET", "/api/planning/learning")]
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
            request.Content = JsonContent.Create(new { });
        }

        using var response = await browser.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, gateway.Requests);
    }
}