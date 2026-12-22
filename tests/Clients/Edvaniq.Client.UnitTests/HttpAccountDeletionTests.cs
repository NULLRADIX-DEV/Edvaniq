using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #536: what each answer proves about the account.
public sealed class HttpAccountDeletionTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Password = "mein geheimes passwort";

    [Fact]
    public async Task Delete_PostsThePasswordInTheBody_NeverInTheAddress()
    {
        HttpRequestMessage? sent = null;
        string? body = null;
        var deletion = Deletion(async request =>
        {
            sent = request;
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        var outcome = await deletion.DeleteAsync(Password);

        Assert.Equal(new AccountDeletionOutcome(AccountDeletionResult.Deleted), outcome);
        Assert.Equal((HttpMethod.Post, "https://edvaniq.test/api/identity/accounts/deletion"), (sent!.Method, sent.RequestUri!.AbsoluteUri));
        Assert.Equal($$"""{"currentPassword":"{{Password}}"}""", body);
    }

    [Theory]
    [InlineData(400, "current_password_invalid", AccountDeletionResult.PasswordInvalid)]
    [InlineData(403, "team_account", AccountDeletionResult.TeamAccount)]
    [InlineData(429, "locked", AccountDeletionResult.Locked)]
    public async Task IdentitysRefusal_CarriesItsSentence(int status, string code, AccountDeletionResult expected)
    {
        var outcome = await AnswerAsync(status, $$"""{"title":"Ein Satz.","code":"{{code}}","traceId":"{{TraceId}}"}""");

        Assert.Equal(new AccountDeletionOutcome(expected, "Ein Satz.", TraceId), outcome);
    }

    // The gateway's limit has no code and says nothing about the account.
    [Theory]
    [InlineData(429, """{"title":"Zu viele Anfragen."}""")]
    [InlineData(400, """{"title":"Bad Request"}""")]
    [InlineData(403, """{"title":"Forbidden","code":"locked"}""")]
    [InlineData(404, "{")]
    public async Task OtherRefusal_IsNotIdentitys(int status, string body)
    {
        var outcome = await AnswerAsync(status, body);

        Assert.Equal(new AccountDeletionOutcome(AccountDeletionResult.Refused), outcome);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(202)]
    [InlineData(302)]
    [InlineData(408)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task AnyOtherAnswer_IsUnknown_WithTheTrace(int status)
    {
        var outcome = await AnswerAsync(status, $$"""{"title":"x","traceId":"{{TraceId}}"}""");

        Assert.Equal(new AccountDeletionOutcome(AccountDeletionResult.Unknown, TraceId: TraceId), outcome);
    }

    [Fact]
    public async Task Unauthorized_IsSignedOut() =>
        Assert.Equal(AccountDeletionResult.SignedOut, (await AnswerAsync(401, "{}")).Result);

    [Fact]
    public async Task NoAnswer_IsUnknown()
    {
        var down = await Deletion(_ => throw new HttpRequestException("down")).DeleteAsync(Password);
        var timeout = await Deletion(_ => throw new TaskCanceledException()).DeleteAsync(Password);

        Assert.Equal((AccountDeletionResult.Unknown, AccountDeletionResult.Unknown), (down.Result, timeout.Result));
    }

    private static Task<AccountDeletionOutcome> AnswerAsync(int status, string body) =>
        Deletion(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/problem+json"),
        })).DeleteAsync(Password);

    private static HttpAccountDeletion Deletion(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) =>
        new(new HttpClient(new Handler(answer)) { BaseAddress = new Uri("https://edvaniq.test/") });

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}