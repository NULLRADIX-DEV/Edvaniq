using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// New confirmation link from the login page: request and answer.
public sealed class HttpAccountConfirmationsTests
{
    [Fact]
    public async Task Resend_PostsTheAddressAsJson()
    {
        var requests = new List<(HttpRequestMessage Request, string Body)>();

        var outcome = await Confirmations(requests, Accepted("""{"mailDelayed":false}"""))
            .ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Sent), outcome);
        var (request, body) = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/identity/accounts/confirmations/resend"), request.RequestUri);
        Assert.Equal("""{"email":"kim@example.org"}""", body);
    }

    [Fact]
    public async Task MailDelayed_IsPassedOn()
    {
        var outcome = await Confirmations([], Accepted("""{"mailDelayed":true}"""))
            .ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Sent, MailDelayed: true), outcome);
    }

    [Fact]
    public async Task TheHostsNote_IsPassedOn()
    {
        var outcome = await Confirmations([], Accepted("""{"mailDelayed":false,"notice":" Wenn es ein Konto gibt, ist eine Mail unterwegs. "}"""))
            .ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Sent, Note: "Wenn es ein Konto gibt, ist eine Mail unterwegs."), outcome);
    }

    [Theory]
    [InlineData("""{"notice":""}""")]
    [InlineData("""{"notice":"Zeile\neins"}""")]
    public async Task AnUnfitNote_IsDropped(string body)
    {
        var outcome = await Confirmations([], Accepted(body)).ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Sent), outcome);
    }

    // The host took it, an answer the client cannot read only loses the note about a delay.
    [Theory]
    [InlineData("")]
    [InlineData("{kaputt")]
    [InlineData("""{"mailDelayed":"ja"}""")]
    [InlineData("null")]
    public async Task UnreadableAnswer_StillCountsAsSent(string body)
    {
        var outcome = await Confirmations([], Accepted(body)).ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Sent), outcome);
    }

    [Fact]
    public async Task TooManyRequests_IsLimited_WithTheDetail()
    {
        var answer = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent(
                """{"status":429,"title":"Too Many Requests","detail":"Gerade nicht, versuch es später."}""",
                Encoding.UTF8,
                "application/problem+json"),
        };
        answer.Headers.RetryAfter = new(TimeSpan.FromMinutes(7));

        var outcome = await Confirmations([], answer).ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Limited, Note: "Gerade nicht, versuch es später."), outcome);
    }

    [Fact]
    public async Task TooManyRequests_WithoutProblem_HasNoNote()
    {
        var outcome = await Confirmations([], new HttpResponseMessage(HttpStatusCode.TooManyRequests))
            .ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Limited), outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task OtherError_IsUnavailable(HttpStatusCode status)
    {
        var outcome = await Confirmations([], new HttpResponseMessage(status)).ResendAsync("kim@example.org", TestContext.Current.CancellationToken);

        Assert.Equal(new ResendOutcome(ResendResult.Unavailable), outcome);
    }

    [Fact]
    public async Task NoConnection_IsUnavailable()
    {
        var confirmations = new HttpAccountConfirmations(Client((_, _) => throw new HttpRequestException("Connection refused")));

        Assert.Equal(
            new ResendOutcome(ResendResult.Unavailable),
            await confirmations.ResendAsync("kim@example.org", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Timeout_IsUnavailable()
    {
        var confirmations = new HttpAccountConfirmations(Client((_, _) => throw new TaskCanceledException("timeout")));

        Assert.Equal(
            new ResendOutcome(ResendResult.Unavailable),
            await confirmations.ResendAsync("kim@example.org", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Confirm_PostsTheTokenAsJson()
    {
        var requests = new List<(HttpRequestMessage Request, string Body)>();

        var outcome = await Confirmations(requests, new HttpResponseMessage(HttpStatusCode.NoContent))
            .ConfirmAsync("abc-123", TestContext.Current.CancellationToken);

        Assert.Equal(new ConfirmOutcome(ConfirmResult.Confirmed), outcome);
        var (request, body) = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/identity/accounts/confirmations"), request.RequestUri);
        Assert.Equal("""{"token":"abc-123"}""", body);
    }

    [Theory]
    [InlineData("token_expired", ConfirmResult.Expired)]
    [InlineData("token_used", ConfirmResult.Used)]
    [InlineData("token_invalid", ConfirmResult.Invalid)]
    public async Task ARefusedLink_HasItsResult_AndTheHostsTitle(string code, ConfirmResult result)
    {
        var outcome = await Confirmations([], Problem(HttpStatusCode.BadRequest, $$"""{"code":"{{code}}","title":"Dieser Link geht nicht."}"""))
            .ConfirmAsync("abc", TestContext.Current.CancellationToken);

        Assert.Equal(new ConfirmOutcome(result, "Dieser Link geht nicht."), outcome);
    }

    [Fact]
    public async Task AnUnknownCode_IsUnavailable_WithTheTrace()
    {
        var outcome = await Confirmations([], Problem(HttpStatusCode.BadRequest, """{"code":"neu","traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}"""))
            .ConfirmAsync("abc", TestContext.Current.CancellationToken);

        Assert.Equal(new ConfirmOutcome(ConfirmResult.Unavailable, TraceId: "4bf92f3577b34da6a3ce929d0e0e4736"), outcome);
    }

    [Fact]
    public async Task Confirm_TooManyRequests_IsLimited_WithTheDetail()
    {
        var outcome = await Confirmations([], Problem(HttpStatusCode.TooManyRequests, """{"detail":"Gerade zu viele Anfragen."}"""))
            .ConfirmAsync("abc", TestContext.Current.CancellationToken);

        Assert.Equal(new ConfirmOutcome(ConfirmResult.Limited, "Gerade zu viele Anfragen."), outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Confirm_WithoutProblem_IsUnavailable(HttpStatusCode status)
    {
        var outcome = await Confirmations([], new HttpResponseMessage(status)).ConfirmAsync("abc", TestContext.Current.CancellationToken);

        Assert.Equal(new ConfirmOutcome(ConfirmResult.Unavailable), outcome);
    }

    [Fact]
    public async Task Confirm_NoConnection_IsUnavailable()
    {
        var confirmations = new HttpAccountConfirmations(Client((_, _) => throw new HttpRequestException("Connection refused")));

        Assert.Equal(new ConfirmOutcome(ConfirmResult.Unavailable), await confirmations.ConfirmAsync("abc", TestContext.Current.CancellationToken));
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/problem+json") };

    private static HttpResponseMessage Accepted(string body) =>
        new(HttpStatusCode.Accepted) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpAccountConfirmations Confirmations(List<(HttpRequestMessage Request, string Body)> requests, HttpResponseMessage answer) =>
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