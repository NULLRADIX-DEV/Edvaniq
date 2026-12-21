using System.Net;
using System.Text.RegularExpressions;

using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

using Yarp.ReverseProxy;

namespace Edvaniq.Web.IntegrationTests;

// #313: no route of the web host shows a user's data without a login, so nobody has a public profile or page.
public sealed partial class PrivateRouteTests
{
    // every route that a visitor reaches without an account, with the reason it may
    private static readonly Dictionary<string, string> OpenRoutes = new()
    {
        ["status"] = "says only whether the backend answers",
        ["registration"] = "creating an account comes before any login",
        ["confirmation"] = "the link from the mail confirms an account before its first login",
        ["confirmation-resend"] = "asks for that mail again, the answer is the same for every address",
        ["legal-versions"] = "the versions of terms and privacy notice, the same for everyone",
        ["password-reset"] = "someone who forgot the password can't sign in",
        ["password-reset-complete"] = "the link from the reset mail sets a new password",
        ["ping"] = "the smoke test's guest session writes the time of a check, nothing of a user",
    };

    [Fact]
    public void EveryRoute_WantsALogin_OrIsKnownToBeOpen()
    {
        using var web = new WebFactory("http://127.0.0.1:9");

        var open = Routes(web)
            .Where(route => route.Config.AuthorizationPolicy != "user")
            .Select(route => route.Config.RouteId);

        Assert.Equal(OpenRoutes.Keys.Order(), open.Order());
    }

    [Fact]
    public async Task EveryPrivateRoute_RefusesVisitorAndGuest_AndForwardsNothing()
    {
        await using var gateway = await StubService.StartAsync("gateway-stub");
        await using var web = new WebFactory(gateway.Address);
        using var nobody = web.CreateBrowser();
        using var guest = web.CreateBrowser();
        using var session = await guest.PostAsync("/session", content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);

        var calls = Routes(web)
            .Where(route => route.Config.AuthorizationPolicy == "user")
            .SelectMany(route => (route.Config.Match.Methods ?? ["GET"]).Select(method => (method, Path(route.Config.Match.Path!))))
            .ToList();
        Assert.NotEmpty(calls);

        var answers = new List<string>();
        foreach (var (method, path) in calls)
        {
            using var withoutSession = await nobody.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);
            using var asGuest = await guest.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);
            answers.Add($"{method} {path}: {(int)withoutSession.StatusCode} {withoutSession.Content.Headers.ContentType?.MediaType}, guest {(int)asGuest.StatusCode}");
        }

        Assert.All(answers, answer => Assert.EndsWith(": 401 application/problem+json, guest 403", answer));
        Assert.Equal(0, gateway.Requests);
    }

    private static IEnumerable<IReadOnlyRoute> Routes(WebFactory web) =>
        web.Services.GetRequiredService<IProxyStateLookup>().GetRoutes();

    // a real path for each template, so the route matches and only the login can stop it
    private static string Path(string template) =>
        Parameter().Replace(template, match => match.Value.Contains(":guid", StringComparison.Ordinal)
            ? "5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50"
            : match.Value.StartsWith("{action", StringComparison.Ordinal) ? "advance" : "short");

    [GeneratedRegex(@"\{[^{}]*(\{[^{}]*\}[^{}]*)*\}")]
    private static partial Regex Parameter();
}