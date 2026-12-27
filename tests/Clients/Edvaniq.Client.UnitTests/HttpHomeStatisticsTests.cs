using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// #567: the numbers on Home through the web host
public sealed class HttpHomeStatisticsTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string Topic = "5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";
    private const string Time = """{"todaySeconds":1500,"weekSeconds":7800}""";

    private static readonly string Learning =
        $$"""{"answeredQuestions":10,"accuracyPercent":70,"strongest":[{"topicId":"{{Topic}}","mastery":85,"state":"secure"}],"weakest":[{"topicId":"{{Topic}}","mastery":85,"state":"brandNew"}]}""";

    [Fact]
    public async Task Get_ReadsBothParts()
    {
        var requests = new List<HttpRequestMessage>();

        var outcome = await Statistics(Answer($$"""{"activeTime":{{Time}},"learning":{{Learning}}}"""), requests).GetAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(requests);
        Assert.Equal((HttpMethod.Get, new Uri("https://edvaniq.test/api/statistics")), (request.Method, request.RequestUri));
        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal(new StudyTime(1500, 7800), outcome.Value!.Time);
        var learning = outcome.Value.Learning!;
        Assert.Equal((10, 70), (learning.AnsweredQuestions, learning.AccuracyPercent));
        Assert.Equal([new TopicProgress(Guid.Parse(Topic), 85, TopicState.Secure, null)], learning.Strongest);
        Assert.Equal([new TopicProgress(Guid.Parse(Topic), 85, null, null)], learning.Weakest);
    }

    // A54: a service that is away leaves its part null
    [Fact]
    public async Task Get_ReadsAnAnswerWithAPartMissing()
    {
        var withoutLearning = await Statistics(Answer($$"""{"activeTime":{{Time}},"learning":null}""")).GetAsync(TestContext.Current.CancellationToken);
        var withoutTime = await Statistics(Answer($$"""{"activeTime":null,"learning":{{Learning}}}""")).GetAsync(TestContext.Current.CancellationToken);
        var withoutBoth = await Statistics(Answer("""{"activeTime":null,"learning":null}""")).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal((new StudyTime(1500, 7800), null), (withoutLearning.Value!.Time, withoutLearning.Value.Learning));
        Assert.Equal((null, 10), (withoutTime.Value!.Time, withoutTime.Value.Learning!.AnsweredQuestions));
        Assert.Equal(new HomeStatistics(null, null), withoutBoth.Value);
    }

    [Fact]
    public async Task Get_WithoutAnswers_HasNoAccuracy()
    {
        var outcome = await Statistics(Answer("""{"activeTime":null,"learning":{"answeredQuestions":0,"accuracyPercent":null,"strongest":[],"weakest":[]}}"""))
            .GetAsync(TestContext.Current.CancellationToken);

        Assert.Null(outcome.Value!.Learning!.AccuracyPercent);
    }

    [Fact]
    public async Task Get_Unauthorized_IsSignedOut() =>
        Assert.Equal(CallResult.SignedOut, (await Statistics(Problem(HttpStatusCode.Unauthorized)).GetAsync(TestContext.Current.CancellationToken)).Result);

    [Fact]
    public async Task Get_Error_FailsWithTheTrace()
    {
        var outcome = await Statistics(Problem(HttpStatusCode.BadGateway)).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal((CallResult.Failed, TraceId), (outcome.Result, outcome.TraceId));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"activeTime":null}""")]
    [InlineData("<html>Bad Gateway</html>")]
    [InlineData("null")]
    public async Task Get_AnswerThatIsNoStatistics_Fails(string body) =>
        Assert.Equal(CallResult.Failed, (await Statistics(Answer(body)).GetAsync(TestContext.Current.CancellationToken)).Result);

    private static HttpHomeStatistics Statistics(HttpResponseMessage answer, List<HttpRequestMessage>? requests = null) =>
        new(new HttpClient(new Handler(request =>
        {
            requests?.Add(request);
            return answer;
        }))
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
        });

    private static HttpResponseMessage Answer(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status) =>
        new(status)
        {
            Content = new StringContent($$"""{"status":{{(int)status}},"traceId":"{{TraceId}}"}""", Encoding.UTF8, "application/problem+json"),
        };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}