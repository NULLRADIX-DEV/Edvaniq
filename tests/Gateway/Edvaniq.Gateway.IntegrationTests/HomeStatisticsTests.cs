using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.Testing;

namespace Edvaniq.Gateway.IntegrationTests;

// #566: active time of Planning and numbers of LearningEngine in one answer, each part on its own
public sealed class HomeStatisticsTests : IAsyncLifetime
{
    private const string Nobody = "http://127.0.0.1:9";

    private StubService planning = null!;
    private StubService learningEngine = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        planning = await StubService.StartAsync("planning-stub");
        learningEngine = await StubService.StartAsync("learningengine-stub");
        planning.Answer("GET", "/active-time", new { todaySeconds = 600, weekSeconds = 4200 });
        learningEngine.Answer("GET", "/statistics", new { answeredQuestions = 10, accuracyPercent = 70 });
    }

    public async ValueTask DisposeAsync()
    {
        await planning.DisposeAsync();
        await learningEngine.DisposeAsync();
    }

    [Fact]
    public async Task BothParts_ArriveAsTheServicesSentThem()
    {
        await using var gateway = Gateway(planning.Address, learningEngine.Address);

        var statistics = await StatisticsAsync(gateway);

        Assert.Equal((600, 4200), (statistics.ActiveTime!.TodaySeconds, statistics.ActiveTime.WeekSeconds));
        Assert.Equal((10, 70), (statistics.Learning!.AnsweredQuestions, statistics.Learning.AccuracyPercent));
        Assert.Equal((1, 1), (planning.Requests, learningEngine.Requests));
    }

    // Q1 without the first call, it also builds the pipeline and the connections
    [Fact]
    public async Task TheAnswer_TakesLessThan500Milliseconds()
    {
        await using var gateway = Gateway(planning.Address, learningEngine.Address);
        await StatisticsAsync(gateway);
        (planning.Delay, learningEngine.Delay) = (TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));

        var times = new List<long>();
        for (var call = 0; call < 5; call++)
        {
            var watch = Stopwatch.StartNew();
            await StatisticsAsync(gateway);
            times.Add(watch.ElapsedMilliseconds);
        }

        // Both services take 250 ms, one after the other would be too late
        Assert.InRange(times.Order().ElementAt(2), 200, 499);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(404)]
    [InlineData(403)]
    public async Task FailingPart_IsNull_TheOtherArrives_WithoutASecondTry(int status)
    {
        learningEngine.Fail("GET", "/statistics", status, "text/plain", "secret-detail");
        await using var gateway = Gateway(planning.Address, learningEngine.Address);

        var statistics = await StatisticsAsync(gateway);

        Assert.Null(statistics.Learning);
        Assert.Equal(600, statistics.ActiveTime!.TodaySeconds);
        Assert.Equal(1, learningEngine.Requests);
        Assert.Contains(gateway.Logs.Entries, entry => entry.Message == $"The statistics lack the part of learningengine: status {status}.");
        gateway.Logs.AssertNone("secret-detail");
    }

    [Fact]
    public async Task PlanningDown_LeavesOnlyItsPartOut()
    {
        await using var gateway = Gateway(Nobody, learningEngine.Address);

        var statistics = await StatisticsAsync(gateway);

        Assert.Null(statistics.ActiveTime);
        Assert.Equal(10, statistics.Learning!.AnsweredQuestions);
        Assert.Contains(gateway.Logs.Entries, entry => entry.Message.StartsWith("The statistics lack the part of planning: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SlowPart_IsLeftOut_AfterOneTry()
    {
        planning.Delay = TimeSpan.FromSeconds(20);
        await using var gateway = Gateway(planning.Address, learningEngine.Address);

        var watch = Stopwatch.StartNew();
        var statistics = await StatisticsAsync(gateway);

        Assert.Null(statistics.ActiveTime);
        Assert.Equal(10, statistics.Learning!.AnsweredQuestions);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10));
        Assert.Equal(1, planning.Requests);
    }

    [Fact]
    public async Task BrokenJson_IsAMissingPart()
    {
        learningEngine.Fail("GET", "/statistics", 200, "application/json", "{ broken");
        await using var gateway = Gateway(planning.Address, learningEngine.Address);

        var statistics = await StatisticsAsync(gateway);

        Assert.Null(statistics.Learning);
        Assert.NotNull(statistics.ActiveTime);
    }

    [Fact]
    public async Task BothDown_IsStillAnAnswer()
    {
        await using var gateway = Gateway(Nobody, Nobody);

        Assert.Equal(new Statistics(null, null), await StatisticsAsync(gateway));
    }

    // Like after deleting the account, empty tiles would hide it
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TokenRefusedByAService_IsUnauthorized(bool byPlanning)
    {
        (byPlanning ? planning : learningEngine).Fail("GET", byPlanning ? "/active-time" : "/statistics", 401);
        await using var gateway = Gateway(planning.Address, learningEngine.Address);
        using var client = RoutingTests.AuthorizedClient(gateway);

        using var response = await client.GetAsync("/statistics", Cancel);

        await RoutingTests.AssertProblemAsync(response, HttpStatusCode.Unauthorized, "This path needs a valid token.");
    }

    [Fact]
    public async Task WithoutToken_NothingIsAsked()
    {
        await using var gateway = Gateway(planning.Address, learningEngine.Address);
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync("/statistics", Cancel);

        await RoutingTests.AssertProblemAsync(response, HttpStatusCode.Unauthorized, "This path needs a valid token.");
        Assert.Equal((0, 0), (planning.Requests, learningEngine.Requests));
    }

    // The services only answer for the user of the token
    [Fact]
    public async Task EachUsersToken_ReachesBothServices_Unchanged()
    {
        await using var planningEcho = await StubService.StartAsync("planning-stub");
        await using var learningEcho = await StubService.StartAsync("learningengine-stub");
        await using var gateway = Gateway(planningEcho.Address, learningEcho.Address);
        var tokens = Enumerable.Range(0, 10).Select(number => TestTokens.Create($"user-{number}")).ToList();

        var answers = await Task.WhenAll(tokens.Select(async token =>
        {
            using var client = gateway.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await client.GetFromJsonAsync<JsonElement>("/statistics?userId=someone-else", Cancel);
        }));

        foreach (var (token, answer) in tokens.Zip(answers))
        {
            Assert.Equal(new Echo("planning-stub", "GET", "/active-time", $"Bearer {token}", ""), EchoOf(answer, "activeTime"));
            Assert.Equal(new Echo("learningengine-stub", "GET", "/statistics", $"Bearer {token}", ""), EchoOf(answer, "learning"));
        }
    }

    [Fact]
    public async Task TheAnswers_CountAsReads()
    {
        await using var gateway = Gateway(planning.Address, learningEngine.Address, readsPerMinute: 1);
        using var client = RoutingTests.AuthorizedClient(gateway);

        using var first = await client.GetAsync("/statistics", Cancel);
        using var second = await client.GetAsync("/statistics", Cancel);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.TooManyRequests), (first.StatusCode, second.StatusCode));
    }

    private static GatewayFactory Gateway(string planningAddress, string learningEngineAddress, int readsPerMinute = 600) =>
        new(
            planningAddress,
            configure: builder => builder.UseSetting("RateLimits:reads:PermitsPerMinute", $"{readsPerMinute}"),
            services: new Dictionary<string, string> { ["learningengine"] = learningEngineAddress });

    private static async Task<Statistics> StatisticsAsync(GatewayFactory gateway)
    {
        using var client = RoutingTests.AuthorizedClient(gateway);
        using var response = await client.GetAsync("/statistics", Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Statistics>(Cancel))!;
    }

    private static Echo EchoOf(JsonElement answer, string part) => answer.GetProperty(part).Deserialize<Echo>(JsonSerializerOptions.Web)!;

    private sealed record Statistics(ActiveTime? ActiveTime, Learning? Learning);

    private sealed record ActiveTime(int TodaySeconds, int WeekSeconds);

    private sealed record Learning(int AnsweredQuestions, int? AccuracyPercent);
}