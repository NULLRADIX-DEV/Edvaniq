using System.Net;
using System.Net.Http.Json;

using Edvaniq.Testing;

using Microsoft.AspNetCore.Http;

namespace Edvaniq.Web.IntegrationTests;

// #534: once Identity says the account is gone, all its logins end here, on other devices too.
public sealed class AccountDeletionRouteTests
{
    private const string Path = "/api/identity/accounts/deletion";
    private const string BackendPath = "/identity/accounts/deletion";

    [Fact]
    public async Task AfterLogin_TheCallReachesIdentity_WithTheUsersToken_AndWithoutCookie()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);

        using var response = await DeleteAsync(browser);

        var echo = (await response.Content.ReadFromJsonAsync<Echo>(TestContext.Current.CancellationToken))!;
        Assert.Equal(("POST", BackendPath, "Bearer " + StubService.UserToken, ""), (echo.Method, echo.Path, echo.Authorization, echo.Cookie));
    }

    [Fact]
    public async Task WithoutLogin_IsRefused_AndNothingIsForwarded()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var nobody = web.CreateBrowser();
        using var guest = web.CreateBrowser();
        using var session = await guest.PostAsync("/session", content: null, TestContext.Current.CancellationToken);

        using var withoutSession = await DeleteAsync(nobody);
        using var asGuest = await DeleteAsync(guest);

        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asGuest.StatusCode);
        Assert.Equal(0, gateway.Requests);
    }

    [Theory]
    [InlineData("GET", Path)]
    [InlineData("DELETE", Path)]
    [InlineData("POST", $"{Path}/more")]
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

    // The other login began later and would outlive the one that deletes.
    [Fact]
    public async Task Deleted_EndsEveryLoginOfTheAccount_AlsoOneThatBeganLater()
    {
        var time = new TestTime();
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address, time);
        using var browser = web.CreateBrowser(handleCookies: false);
        var deleting = await LoginTests.LoginCookieAsync(browser);
        time.Advance(TimeSpan.FromMinutes(50));
        var other = await LoginTests.LoginCookieAsync(browser);
        gateway.Fail("POST", BackendPath, StatusCodes.Status204NoContent);
        Assert.Equal(HttpStatusCode.OK, await UserStatusAsync(browser, other));

        using var deleted = await DeleteAsync(browser, deleting);
        var forwarded = gateway.Requests;

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Contains(deleted.Headers.GetValues("Set-Cookie"), value => value.StartsWith(WebSession.CookieName + "=;", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, await UserStatusAsync(browser, deleting));
        Assert.Equal(HttpStatusCode.Unauthorized, await UserStatusAsync(browser, other));
        using var call = await DeleteAsync(browser, other);
        Assert.Equal(HttpStatusCode.Unauthorized, call.StatusCode);
        Assert.Equal(forwarded, gateway.Requests);

        // The deleting login would be over by now, the other one not yet.
        time.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(HttpStatusCode.Unauthorized, await UserStatusAsync(browser, other));
    }

    // #536: Back or a bookmark after the deletion ends at the login.
    [Fact]
    public async Task Deleted_AProtectedPageLeadsToTheLogin()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser();
        await LoginTests.LoginCookieAsync(browser);
        gateway.Fail("POST", BackendPath, StatusCodes.Status204NoContent);
        using var before = await browser.GetAsync("/einstellungen", TestContext.Current.CancellationToken);

        using var deleted = await DeleteAsync(browser);
        using var after = await browser.GetAsync("/einstellungen", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        Assert.Equal(HttpStatusCode.Found, after.StatusCode);
        Assert.Contains("/login?returnUrl=", after.Headers.Location!.OriginalString);
    }

    // Nothing was deleted, so nobody is signed out.
    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status403Forbidden)]
    [InlineData(StatusCodes.Status429TooManyRequests)]
    [InlineData(StatusCodes.Status503ServiceUnavailable)]
    public async Task Refused_KeepsTheLogin(int status)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser(handleCookies: false);
        var cookie = await LoginTests.LoginCookieAsync(browser);
        gateway.Fail("POST", BackendPath, status);

        using var refused = await DeleteAsync(browser, cookie);

        Assert.Equal(status, (int)refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await UserStatusAsync(browser, cookie));
    }

    private static async Task<HttpResponseMessage> DeleteAsync(HttpClient browser, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = JsonContent.Create(new { currentPassword = "a" }) };
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await browser.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<HttpStatusCode> UserStatusAsync(HttpClient browser, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/session/user");
        request.Headers.Add("Cookie", cookie);
        using var response = await browser.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }
}