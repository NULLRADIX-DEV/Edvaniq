using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #451: a wrong answer goes to Flashcards by its id only
public sealed class HttpSaveCardTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Answer = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");

    [Theory]
    [InlineData(HttpStatusCode.Created, false)]
    [InlineData(HttpStatusCode.OK, true)]
    public async Task Save_SendsTheAnswer_AndSaysWhetherTheCardWasThere(HttpStatusCode status, bool alreadySaved)
    {
        var requests = new List<string>();
        var body = $$$"""{"card":{"id":"{{{Guid.NewGuid()}}}","front":"Frage"},"alreadySaved":{{{(alreadySaved ? "true" : "false")}}}}""";

        var outcome = await SaveAsync(status, body, "application/json", requests);

        Assert.Equal([$$"""POST /api/flashcards/cards/from-answer {"answerId":"{{Answer}}"}"""], requests);
        Assert.Equal(CallOutcome<SavedCard>.Ok(new SavedCard(alreadySaved)), outcome);
    }

    [Theory]
    [InlineData("notWrong", CardRefusal.NotWrong)]
    [InlineData("flagged", CardRefusal.Flagged)]
    [InlineData("tooLong", CardRefusal.TooLong)]
    [InlineData("removed", CardRefusal.Removed)]
    [InlineData("somethingNew", CardRefusal.Other)]
    public async Task Refusal_IsToldByItsCode(string code, CardRefusal refusal)
    {
        var outcome = await SaveAsync(HttpStatusCode.Conflict, $$"""{"status":409,"title":"Text","code":"{{code}}"}""", "application/problem+json");

        Assert.Equal((CallResult.Rejected, refusal), (outcome.Result, outcome.Value!.Refusal));
    }

    [Theory]
    [InlineData("<html></html>", "text/html")]
    [InlineData("not json", "application/problem+json")]
    public async Task RefusalNobodyCanRead_IsOther(string body, string type)
    {
        var outcome = await SaveAsync(HttpStatusCode.Conflict, body, type);

        Assert.Equal((CallResult.Rejected, CardRefusal.Other), (outcome.Result, outcome.Value!.Refusal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut, null)]
    [InlineData(HttpStatusCode.NotFound, CallResult.NotFound, null)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed, TraceId)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Failed, TraceId)]
    public async Task OtherAnswers(HttpStatusCode status, CallResult result, string? traceId)
    {
        var outcome = await SaveAsync(status, $$"""{"status":{{(int)status}},"traceId":"{{TraceId}}"}""", "application/problem+json");

        Assert.Equal((result, traceId), (outcome.Result, outcome.TraceId));
    }

    // A proxy's page or an answer without the field must not look like a saved card
    [Theory]
    [InlineData("<html></html>", "text/html")]
    [InlineData("{}", "application/json")]
    public async Task OkWithoutAReadableAnswer_Fails(string body, string type) =>
        Assert.Equal(CallResult.Failed, (await SaveAsync(HttpStatusCode.OK, body, type)).Result);

    [Fact]
    public async Task WithoutConnection_Fails()
    {
        using var http = new HttpClient(new Handler(_ => throw new HttpRequestException("gone"))) { BaseAddress = new Uri("https://edvaniq.test/") };

        Assert.Equal(CallResult.Failed, (await new HttpCards(http).SaveAnswerAsync(Answer, TestContext.Current.CancellationToken)).Result);
    }

    private static async Task<CallOutcome<SavedCard>> SaveAsync(HttpStatusCode status, string body, string type, List<string>? requests = null)
    {
        using var http = new HttpClient(new Handler(async request =>
        {
            requests?.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {await request.Content!.ReadAsStringAsync()}");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) };
        }))
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
        };
        return await new HttpCards(http).SaveAnswerAsync(Answer, TestContext.Current.CancellationToken);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}