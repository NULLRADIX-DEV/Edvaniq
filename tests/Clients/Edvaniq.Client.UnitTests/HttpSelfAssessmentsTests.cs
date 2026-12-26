using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// The self assessment through the web host: what goes out, how answers and errors come back.
public sealed class HttpSelfAssessmentsTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    private static readonly Guid Goal = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");
    private static readonly Guid Cell = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid Genetics = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    [Fact]
    public async Task List_AsksForTheGoal()
    {
        var (assessments, requests) = Create(HttpStatusCode.OK,
            $$"""{"topics":[{"topicId":"{{Cell}}","rating":4,"locked":true},{"topicId":"{{Genetics}}","rating":null,"locked":false}]}""");

        var outcome = await assessments.ListAsync(Goal, TestContext.Current.CancellationToken);

        Assert.Equal(("GET", $"/api/learningengine/self-assessments?learningGoalId={Goal}", null), Assert.Single(requests));
        Assert.Equal([new(Cell, 4, true), new(Genetics, null, false)], outcome.Value!);
    }

    [Fact]
    public async Task Save_SendsTheRatings_AndNamesUnknownTopics()
    {
        var (assessments, requests) = Create(HttpStatusCode.OK,
            $$"""{"topics":[{"topicId":"{{Cell}}","rating":5,"locked":false}],"unknownTopicIds":["{{Genetics}}"]}""");

        var outcome = await assessments.SaveAsync(new Dictionary<Guid, int> { [Cell] = 5 }, TestContext.Current.CancellationToken);

        Assert.Equal(
            ("PUT", "/api/learningengine/self-assessments", $$"""{"ratings":[{"topicId":"{{Cell}}","rating":5}]}"""),
            Assert.Single(requests));
        Assert.Equal(new TopicRating(Cell, 5, false), Assert.Single(outcome.Value!.Topics));
        Assert.Equal(Genetics, Assert.Single(outcome.Value.Unknown));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task ARatingOffTheScale_CountsAsNone(int rating)
    {
        var (assessments, _) = Create(HttpStatusCode.OK, $$"""{"topics":[{"topicId":"{{Cell}}","rating":{{rating}},"locked":false}]}""");

        Assert.Null(Assert.Single((await assessments.ListAsync(Goal, TestContext.Current.CancellationToken)).Value!).Rating);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut)]
    [InlineData(HttpStatusCode.TooManyRequests, CallResult.Limited)]
    [InlineData(HttpStatusCode.BadRequest, CallResult.Failed)]
    [InlineData(HttpStatusCode.NotFound, CallResult.Failed)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CallResult.Failed)]
    public async Task ErrorAnswers_AreToldApart(HttpStatusCode status, CallResult expected)
    {
        var (assessments, _) = Create(status, $$"""{"title":"Nicht jetzt.","traceId":"{{TraceId}}"}""", "application/problem+json");

        var saved = await assessments.SaveAsync(new Dictionary<Guid, int> { [Cell] = 5 }, TestContext.Current.CancellationToken);
        var listed = await assessments.ListAsync(Goal, TestContext.Current.CancellationToken);

        Assert.Equal((expected, expected), (saved.Result, listed.Result));
        Assert.Equal(expected == CallResult.Failed ? TraceId : null, saved.Problem?.TraceId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"topics":null,"unknownTopicIds":[]}""")]
    [InlineData("kein JSON")]
    public async Task AnUnreadableAnswer_IsAFailure(string json)
    {
        var (assessments, _) = Create(HttpStatusCode.OK, json);

        Assert.Equal(CallResult.Failed, (await assessments.SaveAsync(new Dictionary<Guid, int> { [Cell] = 5 }, TestContext.Current.CancellationToken)).Result);
        Assert.Equal(CallResult.Failed, (await assessments.ListAsync(Goal, TestContext.Current.CancellationToken)).Result);
    }

    private static (HttpSelfAssessments Assessments, List<(string Method, string Path, string? Body)> Requests) Create(
        HttpStatusCode status, string body, string type = "application/json")
    {
        var requests = new List<(string, string, string?)>();
        var http = new HttpClient(new Stub(async request =>
        {
            requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery, request.Content is null ? null : await request.Content.ReadAsStringAsync()));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) };
        }))
        {
            BaseAddress = new Uri("https://edvaniq.test"),
        };
        return (new HttpSelfAssessments(http), requests);
    }

    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}