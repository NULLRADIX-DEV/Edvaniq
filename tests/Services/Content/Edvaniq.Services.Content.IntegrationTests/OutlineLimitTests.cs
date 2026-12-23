using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.Services.Content.Api;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.IntegrationTests;

// #561: the limits of an outline, with 2 generations a day
public sealed class OutlineLimitTests(GenerationQuotaFactory service) : IClassFixture<GenerationQuotaFactory>, IAsyncLifetime
{
    private readonly IHost ai = SimulatedAi();

    private readonly List<string> asked = [];

    // Makes the AI name a topic the check flags
    private bool marking;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private SimulatedChatClient Simulated => ai.Services.GetRequiredService<SimulatedChatClient>();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    // Every test leaves the AI running and without a budget
    public async ValueTask DisposeAsync()
    {
        await PauseAsync(false);
        await SetBudgetAsync(null);
        ai.Dispose();
    }

    [Fact]
    public async Task UsedUpQuota_TurnsTheRequestAway_UntilTheReset()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        await WrittenAsync(client, alice, "Chemie");
        await WrittenAsync(client, alice, "Physik");

        using var refused = await PostAsync(client, alice, "Biologie");

        var now = service.Time.GetUtcNow().UtcDateTime;
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal(GenerationQuota.UsedUp(now), problem.GetProperty("title").GetString());
        Assert.Equal(StudyDay.NextStartUtc(now), problem.GetProperty("resetsAt").GetDateTime().ToUniversalTime());
        Assert.Equal(2, OutlinesOf(alice));

        service.Time.Advance(StudyDay.NextStartUtc(now) - now);
        Assert.Equal("ready", (await WrittenAsync(client, alice, "Biologie")).Status);
    }

    [Fact]
    public async Task Outline_TakesOneGeneration_AnUnusableOneToo()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        Simulated.Fault = SimulatedFault.InvalidOutput;
        Simulated.FaultWhen = prompt => IsFor(prompt, TopicOutlineGeneration.Task);

        var failed = await WrittenAsync(client, alice, "Chemie");

        Assert.Equal(("failed", TopicOutline.Unusable), (failed.Status, failed.FailureReason));
        Assert.True(asked.Count(task => task == TopicOutlineGeneration.Task) > 1);
        Assert.Equal(1, await LeftAsync(client));

        Simulated.Fault = SimulatedFault.None;
        var ready = await WrittenAsync(client, alice, "Chemie");

        Assert.Equal(0, await LeftAsync(client));
        var charges = Query(db => db.GenerationCharges.IgnoreQueryFilters().Where(item => item.OwnerId == alice).ToList());
        Assert.Equal(new[] { failed.Id, ready.Id }.Order(), charges.Select(charge => charge.TopicId).Order());
        Assert.All(charges, charge => Assert.Equal((Guid.Empty, 0), (charge.DocumentId, charge.Round)));
    }

    // The check of the topics is down at first, then the worker takes the outline again
    [Fact]
    public async Task OutlineWrittenTwice_TakesOneGeneration()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var requested = await RequestAsync(client, alice, "Chemie");
        Simulated.Fault = SimulatedFault.Outage;
        Simulated.FaultWhen = prompt => IsFor(prompt, ModerationCheck.Task) && asked.Contains(TopicOutlineGeneration.Task);

        await WriteAsync(TimeSpan.Zero);
        Assert.Equal("pending", (await ReadAsync(client, requested.Id)).Status);
        Assert.Equal(2, await LeftAsync(client));
        Simulated.Fault = SimulatedFault.None;
        await WriteAsync(TimeSpan.Zero);
        await WriteAsync(TimeSpan.Zero);
        await Writer().WriteAsync(requested.Id, Cancel);

        Assert.Equal("ready", (await ReadAsync(client, requested.Id)).Status);
        Assert.Equal(2, asked.Count(task => task == TopicOutlineGeneration.Task));
        Assert.Equal(1, await LeftAsync(client));
    }

    // Free at the request, used up by other jobs until the worker takes it
    [Fact]
    public async Task QuotaUsedUpMeanwhile_FailsWithoutAskingTheAi()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var requested = await RequestAsync(client, alice, "Chemie");
        await UseUpAsync(alice);

        await WriteAsync();

        var outline = await ReadAsync(client, requested.Id);
        Assert.Equal(
            ("failed", "LimitReached", GenerationQuota.UsedUp(service.Time.GetUtcNow().UtcDateTime)),
            (outline.Status, outline.FailureCode, outline.FailureReason));
        Assert.Empty(asked);
        Assert.Equal(2, Query(db => db.GenerationCharges.IgnoreQueryFilters().Count(charge => charge.OwnerId == alice)));
    }

    [Fact]
    public async Task Paused_TurnsTheRequestAway_AndFailsAWaitingOne()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var waiting = await RequestAsync(client, alice, "Chemie");
        await PauseAsync(true);

        using var refused = await PostAsync(client, alice, "Physik");
        await WriteAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal(OutlineEndpoints.AiPaused, await TitleAsync(refused));
        var outline = await ReadAsync(client, waiting.Id);
        Assert.Equal(("failed", "AiUnavailable", Document.AiPaused), (outline.Status, outline.FailureCode, outline.FailureReason));
        Assert.Empty(asked);
        Assert.Equal(2, await LeftAsync(client));
    }

    [Fact]
    public async Task UsedUpBudget_TurnsTheRequestAway_AndFailsAWaitingOne()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var waiting = await RequestAsync(client, alice, "Chemie");
        await AiUsageSeed.AddAsync(service.Services, alice, DateOnly.FromDateTime(service.Time.GetUtcNow().UtcDateTime), (1, 0.5m));
        await SetBudgetAsync(0.1m);

        using var refused = await PostAsync(client, alice, "Physik");
        await WriteAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(Document.AiBudgetReached, await TitleAsync(refused));
        var outline = await ReadAsync(client, waiting.Id);
        Assert.Equal(("failed", "LimitReached", Document.AiBudgetReached), (outline.Status, outline.FailureCode, outline.FailureReason));
        Assert.Empty(asked);
    }

    // Down for good with the check or only with the outline, both wait first and then say so
    [Theory]
    [InlineData(ModerationCheck.Task)]
    [InlineData(TopicOutlineGeneration.Task)]
    public async Task Outage_WaitsAndThenFailsWithItsReason(string task)
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var requested = await RequestAsync(client, alice, "Chemie");
        Simulated.Fault = SimulatedFault.Outage;
        Simulated.FaultWhen = prompt => IsFor(prompt, task);

        await WriteAsync(TimeSpan.Zero);
        Assert.Equal("pending", (await ReadAsync(client, requested.Id)).Status);
        await WriteAsync(TimeSpan.Zero);

        var outline = await ReadAsync(client, requested.Id);
        Assert.Equal(("failed", "AiUnavailable", Document.AiUnavailable), (outline.Status, outline.FailureCode, outline.FailureReason));
        Assert.Equal(2, await LeftAsync(client));
        Assert.Equal(task == TopicOutlineGeneration.Task, asked.Contains(TopicOutlineGeneration.Task));
    }

    [Theory]
    [InlineData("Wichser", null, "subject")]
    [InlineData("Chemie", "Alles über den Wichser", "goal")]
    public async Task InsultInTheRequest_IsBadRequestAtItsField(string subject, string? goal, string field)
    {
        var alice = NewUser();
        using var client = ClientFor(alice);

        using var response = await PostAsync(client, alice, subject, goal);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("errors");
        Assert.Equal(TopicOutline.RequestInappropriate, errors.GetProperty(field)[0].GetString());
        Assert.Equal(0, OutlinesOf(alice));
    }

    [Theory]
    [InlineData("Chemie [moderation:S9]", null)]
    [InlineData("Chemie", "Prüfung [moderation:S9]")]
    public async Task FlaggedRequest_Fails_AndTheAiWritesNoOutline(string subject, string? goal)
    {
        var alice = NewUser();
        using var client = ClientFor(alice);

        var outline = await WrittenAsync(client, alice, subject, goal);

        Assert.Equal(("failed", "Inappropriate", TopicOutline.RequestInappropriate), (outline.Status, outline.FailureCode, outline.FailureReason));
        Assert.Equal([ModerationCheck.Task], asked);
        Assert.Equal(1, await LeftAsync(client));
        var attempt = Assert.Single(AttemptsOf(outline.Id));
        Assert.Equal((AiAttempt.Moderation, Guid.Empty, alice), (attempt.Purpose, attempt.DocumentId, attempt.OwnerId));
    }

    // The check of the request, then the one of the topics
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadableCheck_Fails_AndTakesOneGeneration(bool afterTheOutline)
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        Simulated.Fault = SimulatedFault.InvalidOutput;
        Simulated.FaultWhen = prompt => IsFor(prompt, ModerationCheck.Task) && asked.Contains(TopicOutlineGeneration.Task) == afterTheOutline;

        var outline = await WrittenAsync(client, alice, "Chemie");
        await WriteAsync();

        Assert.Equal(("failed", "AiUnavailable"), (outline.Status, outline.FailureCode));
        Assert.Equal(afterTheOutline ? 1 : 0, asked.Count(task => task == TopicOutlineGeneration.Task));
        Assert.Equal(1, await LeftAsync(client));
    }

    [Fact]
    public async Task FlaggedTopics_AreNotKept()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        marking = true;

        var outline = await WrittenAsync(client, alice, "Chemie");

        Assert.Equal(("failed", "Inappropriate", TopicOutline.TopicsInappropriate), (outline.Status, outline.FailureCode, outline.FailureReason));
        Assert.Empty(outline.Topics);
        Assert.Null(Query(db => db.TopicOutlines.IgnoreQueryFilters().Single(item => item.Id == outline.Id).TopicsJson));
        Assert.Equal(1, await LeftAsync(client));
    }

    [Fact]
    public async Task SameRequestAgain_GetsTheSameTopics_WithoutTheAiAndACharge()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var first = await WrittenAsync(client, alice, "Chemie", "Abitur");
        asked.Clear();

        var again = await WrittenAsync(client, alice, " Chemie ", "Abitur");

        Assert.NotEqual(first.Id, again.Id);
        Assert.Equal("ready", again.Status);
        Assert.Equal(JsonSerializer.Serialize(first.Topics), JsonSerializer.Serialize(again.Topics));
        Assert.Equal((first.Model, first.PromptVersion), (again.Model, again.PromptVersion));
        Assert.Empty(asked);
        Assert.Empty(AttemptsOf(again.Id));
        Assert.Equal(1, await LeftAsync(client));
    }

    [Fact]
    public async Task ChangedRequest_OrAnotherUser_AsksTheAi()
    {
        var alice = NewUser();
        var bob = NewUser();
        using var aliceClient = ClientFor(alice);
        using var bobClient = ClientFor(bob);
        await WrittenAsync(aliceClient, alice, "Chemie");
        asked.Clear();

        await WrittenAsync(aliceClient, alice, "Chemie", "Abitur");
        await WrittenAsync(bobClient, bob, "Chemie");

        Assert.Equal(2, asked.Count(task => task == TopicOutlineGeneration.Task));
        Assert.Equal((0, 1), (await LeftAsync(aliceClient), await LeftAsync(bobClient)));
    }

    // Request, one round of the worker, the result
    private async Task<OutlineDto> WrittenAsync(HttpClient client, string user, string subject, string? goal = null)
    {
        var requested = await RequestAsync(client, user, subject, goal);
        await WriteAsync();
        return await ReadAsync(client, requested.Id);
    }

    private async Task<OutlineDto> RequestAsync(HttpClient client, string user, string subject, string? goal = null)
    {
        using var response = await PostAsync(client, user, subject, goal);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OutlineDto>(Cancel))!;
    }

    private Task<HttpResponseMessage> PostAsync(HttpClient client, string user, string subject, string? goal = null) =>
        client.PostAsJsonAsync("/outlines", new { learningGoalId = service.Planning.GoalOf(user), subject, goal, weeks = 2 }, Cancel);

    private static async Task<OutlineDto> ReadAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<OutlineDto>($"/outlines/{id}", Cancel))!;

    private static async Task<string?> TitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("title").GetString();

    private static async Task<int> LeftAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/quota", Cancel)).GetProperty("generationsLeftToday").GetInt32();

    private Task WriteAsync(params TimeSpan[] outageDelays) => Writer(outageDelays).WriteWaitingAsync(Cancel);

    private OutlineWriter Writer(params TimeSpan[] outageDelays)
    {
        var chat = new AiGate(
            new Provider(ai.Services.GetRequiredService<IChatClient>(), this),
            service.Services.GetRequiredService<IServiceScopeFactory>(),
            service.Services.GetRequiredService<ILogger<AiGate>>());
        var writer = ActivatorUtilities.CreateInstance<OutlineWriter>(service.Services, chat);
        writer.OutageDelays = outageDelays;
        return writer;
    }

    private async Task UseUpAsync(string user)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        var now = service.Time.GetUtcNow().UtcDateTime;
        var document = Document.Paste(user, Guid.NewGuid(), null, "Licht spaltet Wasser.", now);
        db.GenerationCharges.AddRange(GenerationCharge.For(document, Guid.NewGuid(), now), GenerationCharge.For(document, Guid.NewGuid(), now));
        await db.SaveChangesAsync(Cancel);
    }

    private async Task PauseAsync(bool paused)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAiSwitch>().SetAsync(paused, CancellationToken.None);
    }

    private async Task SetBudgetAsync(decimal? budget)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAiBudget>().SetAsync(budget, CancellationToken.None);
    }

    private int OutlinesOf(string user) => Query(db => db.TopicOutlines.IgnoreQueryFilters().Count(outline => outline.OwnerId == user));

    private List<AiAttempt> AttemptsOf(Guid outlineId) =>
        Query(db => db.AiAttempts.IgnoreQueryFilters().Where(attempt => attempt.OutlineId == outlineId).ToList());

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private static IHost SimulatedAi()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create("Ai:Provider", (string?)SimulatedChatClient.Provider)]);
        builder.AddContentAi();
        return builder.Build();
    }

    private HttpClient ClientFor(string userId)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(userId));
        return client;
    }

    // The check names its task in the request, the outline in its prompt
    private static bool IsFor(SimulatedPrompt prompt, string task) =>
        prompt.Task == task || prompt.System.StartsWith(task, StringComparison.Ordinal);

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    // Notes which task reaches the provider
    private sealed class Provider(IChatClient inner, OutlineLimitTests test) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var outline = list[0].Text.StartsWith(TopicOutlineGeneration.Task, StringComparison.Ordinal);
            test.asked.Add(outline ? TopicOutlineGeneration.Task : ModerationCheck.Task);
            return outline && test.marking
                ? Task.FromResult(new ChatResponse(new ChatMessage(
                    ChatRole.Assistant,
                    """{"topics":[{"name":"Eins [moderation:S9]","subtopics":[]},{"name":"Zwei","subtopics":[]},{"name":"Drei","subtopics":[]}]}""")))
                : base.GetResponseAsync(list, options, cancellationToken);
        }
    }

    private sealed record OutlineDto(
        Guid Id, string Status, OutlineTopicDto[] Topics, string? FailureCode, string? FailureReason, string? Model, string? PromptVersion);

    private sealed record OutlineTopicDto(string Name, string[] Subtopics);
}