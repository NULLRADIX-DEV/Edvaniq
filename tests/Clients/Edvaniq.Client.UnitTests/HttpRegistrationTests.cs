using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Registration through the web host: the legal versions, the request and each answer.
public sealed class HttpRegistrationTests
{
    private static readonly NewAccount Kim = new("kim@example.org", "richtig-langes-passwort", "EINLADUNG", "Kim", 2010);

    private static readonly LegalVersions Versions = new("2026-12-01", "2026-12-21");

    [Fact]
    public async Task LegalVersions_AreRead()
    {
        var requests = new List<(HttpRequestMessage Request, string Body)>();

        var outcome = await Registration(requests, Json(HttpStatusCode.OK, """{"termsVersion":"2026-12-01","privacyVersion":"2026-12-21"}"""))
            .LegalVersionsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal(Versions, outcome.Value);
        var (request, _) = Assert.Single(requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/identity/legal-versions"), request.RequestUri);
    }

    [Theory]
    [InlineData("""{"termsVersion":"","privacyVersion":"1"}""")]
    [InlineData("""{"termsVersion":"1"}""")]
    [InlineData("{kaputt")]
    public async Task UnusableVersions_Fail(string body)
    {
        var outcome = await Registration([], Json(HttpStatusCode.OK, body)).LegalVersionsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    [Fact]
    public async Task Register_PostsTheAccountAndTheAcceptedVersions()
    {
        var requests = new List<(HttpRequestMessage Request, string Body)>();

        var outcome = await Registration(requests, Json(HttpStatusCode.Accepted, """{"mailDelayed":false}"""))
            .RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal(new MailSent(), outcome.Value);
        var (request, body) = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/identity/accounts"), request.RequestUri);
        Assert.Equal(
            """{"email":"kim@example.org","password":"richtig-langes-passwort","inviteCode":"EINLADUNG","pseudonym":"Kim","birthYear":2010,"acceptedTermsVersion":"2026-12-01","acceptedPrivacyVersion":"2026-12-21"}""",
            body);
    }

    [Fact]
    public async Task Register_PassesOnTheHostsNote_AndTheDelay()
    {
        var outcome = await Registration([], Json(HttpStatusCode.Accepted, """{"mailDelayed":true,"notice":"Schau in dein Postfach."}"""))
            .RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken);

        Assert.Equal(new MailSent(true, "Schau in dein Postfach."), outcome.Value);
    }

    [Theory]
    [InlineData("email_invalid", RegistrationFields.Email)]
    [InlineData("password_rules", RegistrationFields.Password)]
    [InlineData("invite_missing", RegistrationFields.InviteCode)]
    [InlineData("invite_invalid", RegistrationFields.InviteCode)]
    [InlineData("invite_redeemed", RegistrationFields.InviteCode)]
    [InlineData("invite_revoked", RegistrationFields.InviteCode)]
    [InlineData("pseudonym_invalid", RegistrationFields.Pseudonym)]
    [InlineData("birth_year_invalid", RegistrationFields.BirthYear)]
    [InlineData("consent_missing", RegistrationFields.Consent)]
    [InlineData("consent_outdated", RegistrationFields.Consent)]
    public async Task ARefusal_LandsAtItsField_WithTheHostsTitle(string code, string field)
    {
        var outcome = await Registration([], Problem(HttpStatusCode.BadRequest, $$"""{"code":"{{code}}","title":"So nicht."}"""))
            .RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Rejected, outcome.Result);
        Assert.Equal("So nicht.", Assert.Single(outcome.FieldErrors!, error => error.Key == field).Value);
    }

    [Fact]
    public async Task ARefusalWithAnUnfitTitle_GetsOurSentence()
    {
        var outcome = await Registration([], Problem(HttpStatusCode.BadRequest, """{"code":"invite_invalid","title":"  "}"""))
            .RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken);

        Assert.Equal("Diesen Einladungscode gibt es nicht.", outcome.FieldErrors![RegistrationFields.InviteCode]);
    }

    [Fact]
    public async Task AnUnknownCode_Fails_WithTheTrace()
    {
        var outcome = await Registration([], Problem(HttpStatusCode.BadRequest, """{"code":"neu","traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}"""))
            .RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", outcome.TraceId);
    }

    [Fact]
    public async Task TooManyRequests_IsLimited_WithTheDetail()
    {
        var outcome = await Registration([], Problem(HttpStatusCode.TooManyRequests, """{"detail":"Gerade zu viele Anfragen."}"""))
            .RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Limited, outcome.Result);
        Assert.Equal(["Gerade zu viele Anfragen."], outcome.Messages);
    }

    [Fact]
    public async Task TooManyRequests_WithoutProblem_HasNoMessage()
    {
        var outcome = await Registration([], new HttpResponseMessage(HttpStatusCode.TooManyRequests))
            .RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Limited, outcome.Result);
        Assert.Empty(outcome.Messages!);
    }

    [Fact]
    public async Task NoConnection_Fails()
    {
        var registration = new HttpRegistration(Client((_, _) => throw new HttpRequestException("Connection refused")));

        Assert.Equal(CallResult.Failed, (await registration.RegisterAsync(Kim, Versions, TestContext.Current.CancellationToken)).Result);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/problem+json") };

    private static HttpRegistration Registration(List<(HttpRequestMessage Request, string Body)> requests, HttpResponseMessage answer) =>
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