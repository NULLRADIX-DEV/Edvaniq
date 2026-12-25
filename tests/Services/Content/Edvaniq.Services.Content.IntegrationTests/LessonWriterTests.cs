using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.SharedKernel;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.IntegrationTests;

// #563: the worker writes the texts of a confirmed outline, 6 of 10 generations a day are for them
public sealed class LessonWriterTests(LessonFactory service) : IClassFixture<LessonFactory>, IAsyncLifetime
{
    private static readonly OutlineTopic Cell = new("Die Zelle", ["Zellkern", "Membran"]);

    private static readonly OutlineTopic Genetics = new("Genetik", []);

    private static readonly OutlineTopic Evolution = new("Evolution", []);

    private readonly IHost ai = SimulatedAi();

    private readonly List<(string Task, string Prompt)> asked = [];

    // Makes the AI write a text the check flags
    private bool marking;

    // Runs while the AI is at the text
    private Func<Task>? whileWriting;

    public enum Deletion
    {
        Document,
        Goal,
        Account,
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private SimulatedChatClient Simulated => ai.Services.GetRequiredService<SimulatedChatClient>();

    private IEnumerable<string> Tasks => asked.Select(request => request.Task);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await PauseAsync(false);
        await SetBudgetAsync(null);
        ai.Dispose();
    }

    [Fact]
    public async Task WrittenText_FillsTheAnnouncedSections_AndGetsItsQuestions()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Cell);
        var announced = Assert.Single(await SentAsync<DocumentAnalyzed>(lessons[0]));
        var topics = service.Knowledge.TakeOver(announced);

        await Writer().WriteAsync(lessons[0], Cancel);
        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.Equal(("questions", null), await StatusAsync(client, id));
        Assert.Equal([ModerationCheck.Task, ContentAi.LessonTask, ModerationCheck.Task], Tasks);
        var document = DocumentOf(lessons[0]);
        var sections = SectionsOf(lessons[0]);
        Assert.Equal(announced.Topics.SelectMany(topic => topic.SectionIds), sections.Select(section => section.Id));
        Assert.Equal(["# Zellkern", "# Membran"], sections.Select(section => document.Text.Substring(section.Start, section.Length).Split('\n')[0]));
        var lesson = Query(db => db.Lessons.IgnoreQueryFilters().Single(item => item.DocumentId == lessons[0]));
        Assert.Equal((null, LessonGeneration.PromptVersion), (lesson.StartedAt, lesson.PromptVersion));
        Assert.False(string.IsNullOrEmpty(lesson.Model));
        Assert.Equal((lessons[0], 0, true), Assert.Single(ChargesOf(alice)));

        await ActivatorUtilities.CreateInstance<QuestionPools>(service.Services, Chat()).FinishAsync(lessons[0], Cancel);

        Assert.Equal(("ready", null), await StatusAsync(client, id));
        Assert.Equal(topics.Select(topic => (Guid?)topic.Id).Order(), (await SentAsync<ItemsGenerated>(lessons[0])).Select(items => items.TopicId).Order());
        Assert.Single(await SentAsync<DocumentAnalyzed>(lessons[0]));
        Assert.Equal(topics.Select(topic => topic.Id).Append(lessons[0]).Order(), ChargesOf(alice).Select(charge => charge.TopicId).Order());
        Assert.All(ChargesOf(alice), charge => Assert.True(charge.ForLesson));
    }

    [Fact]
    public async Task WrittenText_IsMaterialForASummary_MarkedAsSynthetic()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (_, lessons) = await ConfirmedAsync(client, alice, Genetics);
        await Writer().WriteAsync(lessons[0], Cancel);
        var topic = Guid.NewGuid();
        service.Material.Give(alice, topic, [.. SectionsOf(lessons[0]).Select(section => (lessons[0], section.Id))]);

        using var requested = await client.PostAsync($"/topics/{topic}/summaries/short", null, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        await ActivatorUtilities.CreateInstance<SummaryWriter>(service.Services, Chat()).WriteWaitingAsync(Cancel);

        var summary = await client.GetFromJsonAsync<JsonElement>($"/topics/{topic}/summaries/short", Cancel);
        Assert.Equal("ready", summary.GetProperty("status").GetString());
        Assert.Equal("synthetic", Assert.Single(summary.GetProperty("sources").EnumerateArray()).GetProperty("origin").GetString());
    }

    [Fact]
    public async Task Prompt_HoldsOnlySubjectAndItsOwnTopic()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Cell, Genetics);

        await Writer().WriteAsync(lessons[0], Cancel);

        var prompt = Assert.Single(asked, request => request.Task == ContentAi.LessonTask).Prompt;
        Assert.All(new[] { "Biologie", "Die Zelle", "Zellkern", "Membran" }, name => Assert.Contains(name, prompt, StringComparison.Ordinal));
        Assert.All(
            new[] { "Genetik", "Abitur im Mai", alice, $"{id}", $"{lessons[0]}", $"{service.Planning.GoalOf(alice)}" },
            hidden => Assert.DoesNotContain(hidden, prompt, StringComparison.OrdinalIgnoreCase));
    }

    // The questions of the first two take the rest of the 6
    [Fact]
    public async Task UsedUpShare_WaitsForTheNextDay_AndOwnMaterialStillHasRoom()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Cell, Genetics, Evolution);
        await Writer().WriteAsync(lessons[0], Cancel);
        await Writer().WriteAsync(lessons[1], Cancel);
        asked.Clear();

        await Writer().WriteAsync(lessons[2], Cancel);

        var reset = StudyDay.NextStartUtc(service.Time.GetUtcNow().UtcDateTime);
        var waiting = (await ReadAsync(client, id)).Topics[2].Lesson!;
        Assert.Equal(("waiting", "quota", (DateTime?)reset), (waiting.Status, waiting.WaitsFor, waiting.StartsAt?.ToUniversalTime()));
        Assert.Empty(asked);
        Assert.Equal(2, ChargesOf(alice).Count);
        Assert.Equal(8, await LeftAsync(client));
        Assert.DoesNotContain(lessons[2], await WaitingAsync());

        service.Time.Advance(reset - service.Time.GetUtcNow().UtcDateTime);
        Assert.Contains(lessons[2], await WaitingAsync());
        await Writer().WriteAsync(lessons[2], Cancel);
        Assert.Equal("questions", (await StatusAsync(client, id, 2)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoppedAi_LetsItWait_AndItGoesOnAfterwards(bool paused)
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Genetics);
        await AiUsageSeed.AddAsync(service.Services, alice, DateOnly.FromDateTime(service.Time.GetUtcNow().UtcDateTime), (1, 0.5m));
        await (paused ? PauseAsync(true) : SetBudgetAsync(0.1m));

        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.DoesNotContain(lessons[0], await WaitingAsync());
        Assert.Equal(("waiting", "ai"), await StatusAsync(client, id));
        Assert.Empty(asked);
        Assert.Empty(ChargesOf(alice));

        await (paused ? PauseAsync(false) : SetBudgetAsync(null));
        Assert.Equal(("waiting", "turn"), await StatusAsync(client, id));
        Assert.Contains(lessons[0], await WaitingAsync());
        await Writer().WriteAsync(lessons[0], Cancel);
        Assert.Equal(("questions", null), await StatusAsync(client, id));
    }

    [Fact]
    public async Task Outage_WaitsFirst_ThenFailsAndCostsNothing()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Genetics);
        Fail(SimulatedFault.Outage, ContentAi.LessonTask);

        await Writer(TimeSpan.Zero).WriteAsync(lessons[0], Cancel);
        Assert.Equal(("waiting", "ai"), await StatusAsync(client, id));
        await Writer(TimeSpan.Zero).WriteAsync(lessons[0], Cancel);

        var failed = (await ReadAsync(client, id)).Topics[0].Lesson!;
        Assert.Equal(("failed", "AiUnavailable", Document.AiUnavailable), (failed.Status, failed.FailureCode, failed.FailureReason));
        Assert.Empty(ChargesOf(alice));
    }

    [Fact]
    public async Task CheckDownAfterTheText_AsksOnlyForTheCheckAgain_AndTakesOneGeneration()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Genetics);
        Fail(SimulatedFault.Outage, ModerationCheck.Task);

        await Writer(TimeSpan.Zero).WriteAsync(lessons[0], Cancel);
        Assert.Equal(("waiting", "ai"), await StatusAsync(client, id));
        Assert.Equal("", DocumentOf(lessons[0]).Text);
        Simulated.Fault = SimulatedFault.None;
        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.Equal(("questions", null), await StatusAsync(client, id));
        Assert.Single(Tasks, task => task == ContentAi.LessonTask);
        Assert.Single(ChargesOf(alice));
    }

    [Fact]
    public async Task UnusableText_FailsAndCosts_ARetryFillsTheSameSections()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Genetics);
        Fail(SimulatedFault.InvalidOutput, ContentAi.LessonTask);

        await Writer().WriteAsync(lessons[0], Cancel);

        var failed = (await ReadAsync(client, id)).Topics[0].Lesson!;
        Assert.Equal(("failed", Document.LessonUnusable), (failed.Status, failed.FailureReason));
        Assert.Single(ChargesOf(alice));

        Simulated.Fault = SimulatedFault.None;
        using var retried = await client.PostAsync($"/documents/{lessons[0]}/retry", null, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.Equal(("questions", null), await StatusAsync(client, id));
        Assert.Equal([0, 1], ChargesOf(alice).Select(charge => charge.Round).Order());
        var announced = Assert.Single(await SentAsync<DocumentAnalyzed>(lessons[0]));
        Assert.Equal(announced.Topics.SelectMany(topic => topic.SectionIds), SectionsOf(lessons[0]).Select(section => section.Id));
    }

    // Only the text fails, nothing tells Knowledge to drop the topic
    [Fact]
    public async Task FlaggedOwnName_Fails_BeforeAnythingIsWritten()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, new OutlineTopic($"Chemie {SimulatedModeration.Marker("S9")}", []));

        await Writer().WriteAsync(lessons[0], Cancel);

        var failed = (await ReadAsync(client, id)).Topics[0].Lesson!;
        Assert.Equal(("failed", "Inappropriate", Document.LessonInappropriate), (failed.Status, failed.FailureCode, failed.FailureReason));
        Assert.Equal([ModerationCheck.Task], Tasks);
        Assert.Single(ChargesOf(alice));
        Assert.Single(await SentAsync<DocumentAnalyzed>(lessons[0]));
        Assert.Empty(await SentAsync<DocumentDeleted>(lessons[0]));
    }

    [Fact]
    public async Task FlaggedText_IsNotKept()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Genetics);
        marking = true;

        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.Equal(Document.LessonInappropriate, (await ReadAsync(client, id)).Topics[0].Lesson!.FailureReason);
        Assert.Equal("", DocumentOf(lessons[0]).Text);
        Assert.Empty(SectionsOf(lessons[0]));
        Assert.Single(ChargesOf(alice));
    }

    // Nothing is written for it any more, and what is being written is dropped
    [Theory]
    [InlineData(Deletion.Document, false)]
    [InlineData(Deletion.Document, true)]
    [InlineData(Deletion.Goal, false)]
    [InlineData(Deletion.Goal, true)]
    [InlineData(Deletion.Account, false)]
    [InlineData(Deletion.Account, true)]
    public async Task Deleted_LeavesNoText_WaitingOrBeingWritten(Deletion deletion, bool writing)
    {
        var (alice, bob) = (NewUser(), NewUser());
        using var client = ClientFor(alice);
        using var bobsClient = ClientFor(bob);
        var (outline, lessons) = await ConfirmedAsync(client, alice, Genetics);
        var (bobsOutline, _) = await ConfirmedAsync(bobsClient, bob, Genetics);
        if (writing)
        {
            whileWriting = () => DeleteAsync(deletion, client, alice, lessons[0]);
        }
        else
        {
            await DeleteAsync(deletion, client, alice, lessons[0]);
            Assert.DoesNotContain(lessons[0], await WaitingAsync());
        }

        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.Equal(writing ? 1 : 0, Tasks.Count(task => task == ContentAi.LessonTask));
        Assert.Equal(0, Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == alice)));
        Assert.Equal(0, Query(db => db.Lessons.IgnoreQueryFilters().Count(lesson => lesson.OwnerId == alice)));
        Assert.Equal(0, Query(db => db.AiAnswers.IgnoreQueryFilters().Count(answer => answer.OwnerId == alice)));
        Assert.Empty(SectionsOf(lessons[0]));
        Assert.Equal(
            deletion == Deletion.Document ? 1 : 0,
            Query(db => db.TopicOutlines.IgnoreQueryFilters().Count(item => item.Id == outline)));
        Assert.Equal(writing && deletion != Deletion.Account ? 1 : 0, ChargesOf(alice).Count);
        Assert.Equal(("waiting", "turn"), await StatusAsync(bobsClient, bobsOutline));
    }

    [Fact]
    public async Task AiPausedWhileItWrites_IsNotAskedForTheCheck()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Genetics);
        whileWriting = () => PauseAsync(true);

        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.Equal([ContentAi.LessonTask], Tasks);
        Assert.Equal(("waiting", "ai"), await StatusAsync(client, id));
        Assert.Equal("", DocumentOf(lessons[0]).Text);

        whileWriting = null;
        await PauseAsync(false);
        await Writer().WriteAsync(lessons[0], Cancel);
        Assert.Equal([ContentAi.LessonTask, ModerationCheck.Task], Tasks);
        Assert.Equal(("questions", null), await StatusAsync(client, id));
    }

    [Fact]
    public async Task TextLeftByACrash_IsShownAsWriting_AndTakenAgain()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (id, lessons) = await ConfirmedAsync(client, alice, Genetics);
        await StoreAsync(db => db.Lessons.IgnoreQueryFilters().Single(lesson => lesson.DocumentId == lessons[0]).Start(service.Time.GetUtcNow().UtcDateTime));

        Assert.Equal(("writing", null), await StatusAsync(client, id));
        Assert.Contains(lessons[0], await WaitingAsync());
        await Writer().WriteAsync(lessons[0], Cancel);

        Assert.Equal(("questions", null), await StatusAsync(client, id));
    }

    [Fact]
    public async Task NamesAndText_NeverReachTheLog()
    {
        const string name = "Zitronenfalterxylophon";
        var alice = NewUser();
        using var client = ClientFor(alice);
        var (_, lessons) = await ConfirmedAsync(client, alice, new OutlineTopic(name, []), Genetics);
        Fail(SimulatedFault.InvalidOutput, ContentAi.LessonTask);
        await Writer().WriteAsync(lessons[0], Cancel);
        Simulated.Fault = SimulatedFault.None;

        await Writer().WriteAsync(lessons[1], Cancel);

        Assert.Contains(service.Logs.Entries, entry => entry.Text.Contains($"{lessons[1]}", StringComparison.Ordinal));
        Assert.All(new[] { name, "nur zum Schein" }, hidden =>
            Assert.DoesNotContain(service.Logs.Entries, entry => entry.Text.Contains(hidden, StringComparison.OrdinalIgnoreCase)));
    }

    // Confirms these topics of an outline the AI named Zellen, Genetik and Evolution
    private async Task<(Guid Outline, Guid[] Lessons)> ConfirmedAsync(HttpClient client, string user, params OutlineTopic[] topics)
    {
        var now = service.Time.GetUtcNow().UtcDateTime;
        var outline = TopicOutline.Request(user, service.Planning.GoalOf(user), "Biologie", "Abitur im Mai", 4, usesTestDouble: false, now);
        outline.Finish(
            [new("Zellen", ["Zellkern"]), Genetics, Evolution], "Simulated", TopicOutlineGeneration.PromptVersion, new string('a', MaterialHash.Length), now);
        await StoreAsync(db => db.TopicOutlines.Add(outline));
        using var response = await client.PutAsJsonAsync(
            $"/outlines/{outline.Id}/confirmation", new { topics = topics.Select(topic => new { topic.Name, topic.Subtopics }) }, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var confirmed = (await response.Content.ReadFromJsonAsync<OutlineDto>(Cancel))!;
        return (outline.Id, [.. confirmed.Topics.Select(topic => topic.Lesson!.DocumentId)]);
    }

    private static async Task<OutlineDto> ReadAsync(HttpClient client, Guid id) => (await client.GetFromJsonAsync<OutlineDto>($"/outlines/{id}", Cancel))!;

    private static async Task<(string Status, string? WaitsFor)> StatusAsync(HttpClient client, Guid id, int position = 0)
    {
        var lesson = (await ReadAsync(client, id)).Topics[position].Lesson!;
        return (lesson.Status, lesson.WaitsFor);
    }

    private static async Task<int> LeftAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/quota", Cancel)).GetProperty("generationsLeftToday").GetInt32();

    private AiGate Chat() => new(
        new Provider(ai.Services.GetRequiredService<IChatClient>(), this),
        service.Services.GetRequiredService<IServiceScopeFactory>(),
        service.Services.GetRequiredService<ILogger<AiGate>>());

    private LessonWriter Writer(params TimeSpan[] outageDelays)
    {
        var writer = ActivatorUtilities.CreateInstance<LessonWriter>(service.Services, Chat());
        writer.OutageDelays = outageDelays;
        return writer;
    }

    // Other tests leave texts waiting too
    private Task<IReadOnlyList<Guid>> WaitingAsync()
    {
        var writer = Writer();
        writer.Batch = 1000;
        return writer.WaitingAsync(Cancel);
    }

    private void Fail(SimulatedFault fault, string task)
    {
        Simulated.Fault = fault;
        Simulated.FaultWhen = prompt => prompt.Task == task || prompt.System.StartsWith(task, StringComparison.Ordinal);
    }

    private Document DocumentOf(Guid id) => Query(db => db.Documents.IgnoreQueryFilters().AsNoTracking().Single(document => document.Id == id));

    private List<Section> SectionsOf(Guid document) => Query(db =>
        db.Sections.IgnoreQueryFilters().AsNoTracking().Where(section => section.DocumentId == document).OrderBy(section => section.Ordinal).ToList());

    private List<(Guid TopicId, int Round, bool ForLesson)> ChargesOf(string user) =>
        [.. Query(db => db.GenerationCharges.IgnoreQueryFilters().AsNoTracking().Where(charge => charge.OwnerId == user).ToList())
            .Select(charge => (charge.TopicId, charge.Round, charge.ForLesson))];

    private async Task<List<T>> SentAsync<T>(Guid document)
    {
        using var scope = service.Services.CreateScope();
        var subject = EventRoute.For(typeof(T)).Subject;
        var payloads = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Set<OutboxMessage>()
            .Where(message => message.Subject == subject && message.Payload.Contains(document.ToString()))
            .Select(message => message.Payload)
            .ToListAsync(Cancel);
        return [.. payloads.Select(payload => JsonSerializer.Deserialize<T>(payload, JsonSerializerOptions.Web)!)];
    }

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private async Task StoreAsync(Action<ContentDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        change(db);
        await db.SaveChangesAsync(Cancel);
    }

    private async Task DeleteAsync(Deletion deletion, HttpClient client, string user, Guid document)
    {
        if (deletion == Deletion.Document)
        {
            using var deleted = await client.DeleteAsync($"/documents/{document}", Cancel);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            return;
        }

        using var scope = service.Services.CreateScope();
        if (deletion == Deletion.Goal)
        {
            await scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>()
                .DeleteAsync(user, service.Planning.GoalOf(user), deleteOwnCards: false, Cancel);
            return;
        }

        // The consumer saves after the handler
        await ActivatorUtilities.CreateInstance<UserDeletedHandler>(scope.ServiceProvider).DeleteAsync(user, Cancel);
        await scope.ServiceProvider.GetRequiredService<ContentDbContext>().SaveChangesAsync(Cancel);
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

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    // Notes what reaches the provider
    private sealed class Provider(IChatClient inner, LessonWriterTests test) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var prompt = string.Join('\n', list.Select(message => message.Text));
            var task = new[] { ContentAi.LessonTask, ContentAi.QuestionsTask }
                .FirstOrDefault(task => prompt.StartsWith(task, StringComparison.Ordinal)) ?? ModerationCheck.Task;
            test.asked.Add((task, prompt));
            if (task == ContentAi.LessonTask && test.whileWriting is { } act)
            {
                await act();
            }

            var flagged = string.Join(' ', Enumerable.Repeat("Wort", LessonGeneration.MinWords)) + SimulatedModeration.Marker("S9");
            return task == ContentAi.LessonTask && test.marking
                ? new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { texts = new[] { flagged } })))
                : await base.GetResponseAsync(list, options, cancellationToken);
        }
    }

    private sealed record OutlineDto(OutlineTopicDto[] Topics);

    private sealed record OutlineTopicDto(LessonDto? Lesson);

    private sealed record LessonDto(Guid DocumentId, string Status, string? WaitsFor, DateTime? StartsAt, string? FailureCode, string? FailureReason);
}

public sealed class LessonFactory(MySqlTestServer mysql) : ServiceFactory(mysql)
{
    public TestTime Time { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Content:GenerationsPerDay", "10")
            .UseSetting("Content:LessonGenerationsPerDay", "6")
            .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Time));
    }
}