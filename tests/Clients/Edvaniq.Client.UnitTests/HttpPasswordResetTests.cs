using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Forgotten password through the web host: request a link, set the new password.
public sealed class HttpPasswordResetTests
{
    [Fact]
    public async Task Request_PostsTheAddress_AndPassesOnTheNotice()
    {
        var requests = new List<(HttpRequestMessage Request, string Body)>();

        var outcome = await Resets(requests, Json(HttpStatusCode.Accepted, """{"mailDelayed":false,"notice":"Wenn es ein Konto gibt, ist eine Mail unterwegs."}"""))
            .RequestAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Sent, Note: "Wenn es ein Konto gibt, ist eine Mail unterwegs."), outcome);
        var (request, body) = Assert.Single(requests);
        Assert.Equal(new Uri("https://edvaniq.test/api/identity/accounts/password-resets"), request.RequestUri);
        Assert.Equal("""{"email":"kim@example.org"}""", body);
    }

    [Fact]
    public async Task Request_TooManyRequests_IsLimited_WithTheDetail()
    {
        var outcome = await Resets([], Problem(HttpStatusCode.TooManyRequests, """{"detail":"Gerade zu viele Anfragen."}"""))
            .RequestAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Limited, Note: "Gerade zu viele Anfragen."), outcome);
    }

    [Fact]
    public async Task Request_OtherError_IsUnavailable()
    {
        var outcome = await Resets([], new HttpResponseMessage(HttpStatusCode.BadGateway))
            .RequestAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Unavailable), outcome);
    }

    [Fact]
    public async Task Complete_PostsTokenAndPassword()
    {
        var requests = new List<(HttpRequestMessage Request, string Body)>();

        var outcome = await Resets(requests, new HttpResponseMessage(HttpStatusCode.NoContent))
            .CompleteAsync("abc", "richtig-langes-passwort", TestContext.Current.CancellationToken);

        Assert.Equal(new ResetOutcome(ResetResult.Done), outcome);
        var (request, body) = Assert.Single(requests);
        Assert.Equal(new Uri("https://edvaniq.test/api/identity/accounts/password-resets/complete"), request.RequestUri);
        Assert.Equal("""{"token":"abc","password":"richtig-langes-passwort"}""", body);
    }

    [Theory]
    [InlineData("password_rules", ResetResult.PasswordRules)]
    [InlineData("token_expired", ResetResult.Expired)]
    [InlineData("token_used", ResetResult.Used)]
    [InlineData("token_invalid", ResetResult.Invalid)]
    public async Task ARefusal_HasItsResult_AndTheTitle(string code, ResetResult result)
    {
        var outcome = await Resets([], Problem(HttpStatusCode.BadRequest, $$"""{"code":"{{code}}","title":"So nicht.","detail":"Anders."}"""))
            .CompleteAsync("abc", "x", TestContext.Current.CancellationToken);

        Assert.Equal(new ResetOutcome(result, "So nicht."), outcome);
    }

    [Fact]
    public async Task Complete_TooManyRequests_IsLimited_WithoutText()
    {
        var outcome = await Resets([], new HttpResponseMessage(HttpStatusCode.TooManyRequests))
            .CompleteAsync("abc", "x", TestContext.Current.CancellationToken);

        Assert.Equal(new ResetOutcome(ResetResult.Limited), outcome);
    }

    [Fact]
    public async Task Complete_UnknownCode_IsUnavailable_WithTheTrace()
    {
        var outcome = await Resets([], Problem(HttpStatusCode.BadRequest, """{"code":"neu","traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}"""))
            .CompleteAsync("abc", "x", TestContext.Current.CancellationToken);

        Assert.Equal(new ResetOutcome(ResetResult.Unavailable, TraceId: "4bf92f3577b34da6a3ce929d0e0e4736"), outcome);
    }

    [Fact]
    public async Task Complete_NoConnection_IsUnavailable()
    {
        var resets = new HttpPasswordReset(Client((_, _) => throw new HttpRequestException("Connection refused")));

        Assert.Equal(new ResetOutcome(ResetResult.Unavailable), await resets.CompleteAsync("abc", "x", TestContext.Current.CancellationToken));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/problem+json") };

    private static HttpPasswordReset Resets(List<(HttpRequestMessage Request, string Body)> requests, HttpResponseMessage answer) =>
        new(Client(async (request, cancellationToken) =>
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            requests.Add((request, body));
            return answer;
        }));

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) =>
        new(new Handler(answer)) { BaseAddress = new Uri("https://edvaniq.test/") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, cancellationToken);
    }
}