using System.Net;
using System.Net.Http.Json;

using Edvaniq.Testing;

namespace Edvaniq.Web.IntegrationTests;

// #566: the numbers on Home come through one route, only signed in and only to read
public sealed class StatisticsRouteTests
{
    private const string Path = "/api/statistics";

    [Fact]
    public async Task AfterLogin_TheCallReachesTheGateway_WithTheUsersToken()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);

        var echo = await browser.GetFromJsonAsync<Echo>(Path, TestContext.Current.CancellationToken);

        Assert.Equal(new Echo("gateway-stub", "GET", "/statistics", "Bearer " + StubService.UserToken, Cookie: ""), echo);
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

        using var withoutSession = await nobody.GetAsync(Path, TestContext.Current.CancellationToken);
        using var asGuest = await guest.GetAsync(Path, TestContext.Current.CancellationToken);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden), (withoutSession.StatusCode, asGuest.StatusCode));
        Assert.Equal(0, gateway.Requests);
    }

    [Theory]
    [InlineData("POST", Path)]
    [InlineData("DELETE", Path)]
    [InlineData("GET", $"{Path}/more")]
    [InlineData("GET", "/api/learningengine/statistics")]
    [InlineData("GET", "/api/planning/active-time")]
    public async Task OtherMethodsAndPaths_AreNotForwarded(string method, string path)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);
        var before = gateway.Requests;

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await browser.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, gateway.Requests);
    }
}