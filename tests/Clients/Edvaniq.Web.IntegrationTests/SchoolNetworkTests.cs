using System.Net;
using System.Net.Http.Json;

using Edvaniq.Testing;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Web.IntegrationTests;

// #485: a class starts its lesson behind one address, with the limits of appsettings.json.
public sealed class SchoolNetworkTests
{
    private const int ClassSize = 30;

    [Theory]
    [InlineData("POST", "/session/login", "Login:PerClientPerMinute")]
    [InlineData("POST", "/api/identity/accounts", "Login:RegistrationsPerClientPerHour")]
    [InlineData("POST", "/api/identity/accounts/confirmations", "Login:ConfirmationsPerClientPerMinute")]
    [InlineData("POST", "/api/identity/accounts/confirmations/resend", "Login:ResendsPerClientPer10Minutes")]
    [InlineData("GET", "/api/identity/legal-versions", "Login:LegalVersionsPerClientPerMinute")]
    [InlineData("POST", "/api/identity/accounts/password-resets", "Login:ResetsPerClientPer10Minutes")]
    [InlineData("POST", "/api/identity/accounts/password-resets/complete", "Login:ResetCompletionsPerClientPerMinute")]
    public async Task WholeClass_GetsThrough_AndTheLimitStillHolds(string method, string path, string setting)
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var browser = web.CreateBrowser(handleCookies: false);
        var limit = web.Services.GetRequiredService<IConfiguration>().GetValue<int>(setting);

        var statuses = new List<HttpStatusCode>();
        for (var call = 0; call <= limit; call++)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method == "POST")
            {
                request.Content = JsonContent.Create(new { name = StubService.UserName, password = StubService.Password });
            }

            using var response = await browser.SendAsync(request, TestContext.Current.CancellationToken);
            statuses.Add(response.StatusCode);
        }

        Assert.True(limit > ClassSize, $"{setting} is {limit}, a class has {ClassSize}.");
        Assert.All(statuses.SkipLast(1), status => Assert.True(status is HttpStatusCode.OK or HttpStatusCode.NoContent, $"{status}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }
}