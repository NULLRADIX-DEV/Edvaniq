using System.Net;

using Edvaniq.Testing;

using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.BuildingBlocks.AI.UnitTests;

// #618: whether the provider is there, asked without a model and without cost
public sealed class OpenAiCompatibleProbeTests
{
    [Theory]
    [InlineData("""{"tag":"one/fp8","status":0,"uptime_last_5m":100}""", AiProviderState.Reachable)]
    [InlineData("""{"tag":"one","status":0,"uptime_last_5m":null}""", AiProviderState.Reachable)]
    [InlineData("""{"tag":"one","status":-2,"uptime_last_5m":97.5}""", AiProviderState.Reachable)]
    [InlineData("""{"tag":"one/fp8","status":0,"uptime_last_5m":12.5}""", AiProviderState.Unreachable)]
    [InlineData("""{"tag":"one","status":-5,"uptime_last_5m":null}""", AiProviderState.Unreachable)]
    [InlineData("""{"tag":"one/fp4","status":-5},{"tag":"one/fp8","status":0}""", AiProviderState.Reachable)]
    [InlineData("""{"tag":"two","status":0,"uptime_last_5m":100}""", AiProviderState.Unreachable)]
    [InlineData("""{"tag":"onemore","status":0,"uptime_last_5m":100}""", AiProviderState.Unreachable)]
    [InlineData("", AiProviderState.Unreachable)]
    public async Task OnlyTheAllowedProviders_Count(string endpoints, AiProviderState expected) =>
        Assert.Equal(expected, await AskAsync(KeyIsGood().Answer(HttpStatusCode.OK, Endpoints(endpoints))));

    [Fact]
    public async Task WithoutARestriction_AnyoneWillDo() =>
        Assert.Equal(
            AiProviderState.Reachable,
            await AskAsync(
                KeyIsGood().Answer(HttpStatusCode.OK, Endpoints("""{"tag":"two","status":0}""")), overrides: ("Ai:OpenAiCompatible:ExtraBody", null)));

    [Theory]
    [InlineData("""{"provider":{"order":["one"],"allow_fallbacks":false}}""", AiProviderState.Unreachable)]
    [InlineData("""{"provider":{"order":["one"]}}""", AiProviderState.Reachable)]
    public async Task Order_BindsOnlyWithoutFallbacks(string extraBody, AiProviderState expected) =>
        Assert.Equal(
            expected,
            await AskAsync(
                KeyIsGood().Answer(HttpStatusCode.OK, Endpoints("""{"tag":"two","status":0}""")), overrides: ("Ai:OpenAiCompatible:ExtraBody", extraBody)));

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, AiProviderState.Refused)]
    [InlineData(HttpStatusCode.Forbidden, AiProviderState.Refused)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AiProviderState.Unreachable)]
    [InlineData(HttpStatusCode.TooManyRequests, AiProviderState.Unreachable)]
    [InlineData(HttpStatusCode.NotFound, AiProviderState.Unknown)]
    public async Task EitherQuestion_CanFail(HttpStatusCode status, AiProviderState expected)
    {
        Assert.Equal(expected, await AskAsync(new AiStub().Answer(status, "{}")));
        Assert.Equal(expected, await AskAsync(KeyIsGood().Answer(status, "{}")));
    }

    [Theory]
    [InlineData("no json")]
    [InlineData("""{"data":[]}""")]
    [InlineData("""{"data":{"endpoints":7}}""")]
    public async Task AnswerNobodyUnderstands_IsUnknown(string body) =>
        Assert.Equal(AiProviderState.Unknown, await AskAsync(KeyIsGood().Answer(HttpStatusCode.OK, body)));

    [Fact]
    public async Task HangingProvider_IsGivenUp()
    {
        using var host = new AiStub().Hang().Host();
        var asked = host.Services.GetRequiredService<IAiProviderProbe>().AskAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AiProviderState.Unreachable, await asked.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NoModelIsAsked_AndNothingGetsIntoTheLog()
    {
        var logs = new TestLogs(Microsoft.Extensions.Logging.LogLevel.Trace);
        var stub = new AiStub()
            .Answer(HttpStatusCode.OK, """{"data":{"label":"Zitronenfalter","limit_remaining":7}}""")
            .Answer(HttpStatusCode.OK, Endpoints("""{"tag":"one","status":0}"""));

        await AskAsync(stub, logs);

        Assert.Equal(
            [$"{AiStub.Endpoint}/key", $"{AiStub.Endpoint}/models/vendor/model-1/endpoints"], stub.Requests.Select(request => request.Uri!.ToString()));
        Assert.All(stub.Requests, request => Assert.Equal(("Bearer " + AiStub.Key, ""), (request.Authorization, request.Body)));
        logs.AssertNone(AiStub.Key, "Zitronenfalter", "vendor/model-1");
    }

    [Fact]
    public void SimulatedProvider_HasNoProbe()
    {
        using var host = new AiStub().Host(overrides: ("Ai:Provider", SimulatedChatClient.Provider));

        Assert.Null(host.Services.GetService<IAiProviderProbe>());
    }

    private static AiStub KeyIsGood() => new AiStub().Answer(HttpStatusCode.OK, "{}");

    private static string Endpoints(string endpoints) => $$$"""{"data":{"id":"vendor/model-1","endpoints":[{{{endpoints}}}]}}""";

    private static async Task<AiProviderState> AskAsync(AiStub stub, TestLogs? logs = null, params (string Key, string? Value)[] overrides)
    {
        using var host = stub.Host(logs, overrides);
        return await host.Services.GetRequiredService<IAiProviderProbe>().AskAsync(TestContext.Current.CancellationToken);
    }
}