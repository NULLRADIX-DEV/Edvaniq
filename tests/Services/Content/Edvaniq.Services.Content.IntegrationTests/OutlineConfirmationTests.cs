using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Api;
using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Content.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Content.Infrastructure.Ai;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Content.IntegrationTests;

// #562: only a confirmed outline becomes topics and learning texts, with 2 generations a day
public sealed class OutlineConfirmationTests(GenerationQuotaFactory service) : IClassFixture<GenerationQuotaFactory>, IAsyncLifetime
{
    private static readonly object Edited = new
    {
        topics = new object[] { new { name = "Die Zelle", subtopics = new[] { "Zellkern", "Membran" } }, new { name = "Genetik", subtopics = Array.Empty<string>() } },
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await PauseAsync(false);
        await SetBudgetAsync(null);
    }

    [Fact]
    public async Task Confirmed_EveryMainTopicGetsALearningText_AndIsAnnouncedOnce()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await ReadyAsync(alice);
        var before = await ReadAsync(client, id);

        var confirmed = await ConfirmAsync(client, id, Edited);

        Assert.Null(before.ConfirmedAt);
        Assert.All(before.Topics, topic => Assert.Null(topic.Lesson));
        Assert.NotNull(confirmed.ConfirmedAt);
        Assert.Equal([("Die Zelle", 4), ("Genetik", 2)], confirmed.Topics.Select(topic => (topic.Name, topic.Generations)));
        Assert.All(confirmed.Topics, topic => Assert.Equal(("waiting", "turn", null), (topic.Lesson!.Status, topic.Lesson.WaitsFor, topic.Lesson.FailureReason)));
        Assert.Equal(JsonSerializer.Serialize(confirmed), JsonSerializer.Serialize(await ReadAsync(client, id)));

        var goal = service.Planning.GoalOf(alice);
        var lessons = LessonsOf(alice);
        Assert.Equal(2, lessons.Count);
        foreach (var (lesson, topic) in lessons.Zip(confirmed.Topics))
        {
            var document = Query(db => db.Documents.IgnoreQueryFilters().AsNoTracking().Single(item => item.Id == lesson.DocumentId));
            Assert.Equal(topic.Lesson!.DocumentId, document.Id);
            Assert.Equal((topic.Name, "", DocumentOrigin.Synthetic, goal), (document.Title, document.Text, document.Origin, document.LearningGoalId));
            var announced = Assert.Single(await AnnouncedAsync(document.Id));
            Assert.Equal((alice, goal), (announced.UserId, announced.LearningGoalId));
            Assert.Equal(topic.Subtopics.Prepend(topic.Name), announced.Topics.Select(item => item.Name));
            Assert.Equal(topic.Subtopics.Select(_ => (int?)0).Prepend(null), announced.Topics.Select(item => item.Parent));
            Assert.Equal(lesson.Sections().Select(section => section.SectionId), announced.Topics.SelectMany(item => item.SectionIds));
        }
    }

    // Paused and without a budget, a repeat starts nothing
    [Fact]
    public async Task SameTopicsAgain_ChangeNothing_OtherTopicsAreRefused()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await ReadyAsync(alice);
        var first = await ConfirmAsync(client, id, Edited);
        await PauseAsync(true);
        await SetBudgetAsync(0m);

        var second = await ConfirmAsync(client, id, Edited);
        using var other = await PutAsync(client, id, One("Zelle"));

        Assert.All(second.Topics, topic => Assert.Equal(("waiting", "ai"), (topic.Lesson!.Status, topic.Lesson.WaitsFor)));
        await AssertConflictAsync(other, "alreadyConfirmed");
        await PauseAsync(false);
        await SetBudgetAsync(null);
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(await ReadAsync(client, id)));
        Assert.Equal(2, LessonsOf(alice).Count);
        Assert.All(first.Topics, topic => Assert.Single(AnnouncedAsync(topic.Lesson!.DocumentId).GetAwaiter().GetResult()));
    }

    // Where the requests meet is up to chance, so it takes a few rounds
    [Fact]
    public async Task ConfirmedTwiceAtOnce_CreatesTheTextsOnce()
    {
        for (var round = 0; round < 10; round++)
        {
            var alice = NewUser();
            using var client = ClientFor(alice);
            var id = await ReadyAsync(alice);

            var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PutAsync(client, id, Edited)));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(2, LessonsOf(alice).Count);
            Assert.Equal(2, DocumentsOf(alice));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutlineWithoutTopics_CantBeConfirmed(bool failed)
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await StoreAsync(alice, service.Planning.GoalOf(alice), outline =>
        {
            if (failed)
            {
                outline.Fail(DocumentFailures.AnalysisFailed);
            }
        });

        using var response = await PutAsync(client, id, Edited);

        await AssertConflictAsync(response, "notReady");
        Assert.Equal(0, DocumentsOf(alice));

        // Nobody else picks it up
        await StoreAsync(db => db.TopicOutlines.IgnoreQueryFilters().Where(outline => outline.Id == id).ExecuteDelete());
    }

    [Fact]
    public async Task SecondOutline_WaitsUntilTheTextsOfTheFirstAreDeleted()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var first = await ReadyAsync(alice);
        var second = await ReadyAsync(alice);
        var elsewhere = await ReadyAsync(alice, service.Planning.AnotherGoalOf(alice));
        var confirmed = await ConfirmAsync(client, first, Edited);

        using (var refused = await PutAsync(client, second, One("Evolution")))
        {
            await AssertConflictAsync(refused, "goalHasLessons");
        }

        await ConfirmAsync(client, elsewhere, One("Evolution"));
        await DeleteDocumentAsync(client, confirmed.Topics[0].Lesson!.DocumentId);
        var halfway = await ReadAsync(client, first);
        using (var refused = await PutAsync(client, second, One("Evolution")))
        {
            await AssertConflictAsync(refused, "goalHasLessons");
        }

        await DeleteDocumentAsync(client, confirmed.Topics[1].Lesson!.DocumentId);
        await ConfirmAsync(client, second, One("Evolution"));

        Assert.Null(halfway.Topics[0].Lesson);
        Assert.NotNull(halfway.Topics[1].Lesson);

        // Deleted texts don't come back with a repeat
        await ConfirmAsync(client, first, Edited);
        Assert.Equal(2, LessonsOf(alice).Count);
    }

    [Fact]
    public async Task ForeignUnknownOrDeletedGoal_IsNotFound()
    {
        var alice = NewUser();
        var bob = NewUser();
        using var aliceClient = ClientFor(alice);
        using var bobClient = ClientFor(bob);
        var id = await ReadyAsync(alice);

        var before = await aliceClient.GetStringAsync($"/outlines/{id}", Cancel);

        await IsolationCheck.LooksUnknownAsync(bobClient, "PUT", outline => $"/outlines/{outline}/confirmation", id, _ => Edited);
        Assert.Equal(before, await aliceClient.GetStringAsync($"/outlines/{id}", Cancel));

        using var unknown = await PutAsync(aliceClient, Guid.NewGuid(), Edited);
        await StoreAsync(db =>
        {
            db.DeletedLearningGoals.Add(DeletedLearningGoal.Of(alice, service.Planning.GoalOf(alice), DateTime.UtcNow, deleteOwnCards: false));
            db.SaveChanges();
        });
        using var deleted = await PutAsync(aliceClient, id, Edited);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (unknown.StatusCode, deleted.StatusCode));
        Assert.Equal((0, 0), (DocumentsOf(alice), DocumentsOf(bob)));
    }

    [Fact]
    public async Task PausedOrOutOfBudget_ConfirmsNothing()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await ReadyAsync(alice);

        await PauseAsync(true);
        using var paused = await PutAsync(client, id, Edited);
        await PauseAsync(false);
        await SetBudgetAsync(0m);
        using var outOfBudget = await PutAsync(client, id, Edited);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, OutlineEndpoints.LessonsPaused), (paused.StatusCode, await TitleAsync(paused)));
        Assert.Equal((HttpStatusCode.TooManyRequests, Document.AiBudgetReached), (outOfBudget.StatusCode, await TitleAsync(outOfBudget)));
        Assert.Equal(0, DocumentsOf(alice));
        Assert.Null((await ReadAsync(client, id)).ConfirmedAt);
    }

    [Fact]
    public async Task UsedUpDay_StillTakesTheTopics_AndChargesNothing()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await ReadyAsync(alice);
        var now = service.Time.GetUtcNow().UtcDateTime;
        await StoreAsync(db =>
        {
            var document = Document.Paste(alice, Guid.NewGuid(), null, "Licht spaltet Wasser.", now);
            db.GenerationCharges.AddRange(GenerationCharge.For(document, Guid.NewGuid(), now), GenerationCharge.For(document, Guid.NewGuid(), now));
            db.SaveChanges();
        });

        var confirmed = await ConfirmAsync(client, id, Edited);

        Assert.Equal(2, confirmed.Topics.Length);
        Assert.Equal(2, Query(db => db.GenerationCharges.IgnoreQueryFilters().Count(charge => charge.OwnerId == alice)));
    }

    [Fact]
    public async Task WrongNames_AreNamedByTheirPath_AndNothingIsStored()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await ReadyAsync(alice);

        using var names = await PutAsync(client, id, new
        {
            topics = new object[] { new { name = "Zelle", subtopics = new[] { "Kern", "zelle" } }, new { name = "", subtopics = new[] { "Wichser" } } },
        });
        using var tooMany = await PutAsync(client, id, new { topics = Enumerable.Range(0, 21).Select(number => new { name = $"Thema {number}" }) });
        using var empty = await PutAsync(client, id, new { });

        var errors = await ProblemAsync(names);
        Assert.Equal(HttpStatusCode.BadRequest, names.StatusCode);
        Assert.Equal(
            ["topics[0].subtopics[1]", "topics[1].name", "topics[1].subtopics[0]"],
            errors.GetProperty("errors").EnumerateObject().Select(error => error.Name).Order(StringComparer.Ordinal));
        Assert.False(errors.TryGetProperty("code", out _));
        Assert.Equal((HttpStatusCode.BadRequest, "tooManyTopics"), (tooMany.StatusCode, (await ProblemAsync(tooMany)).GetProperty("code").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(0, DocumentsOf(alice));
    }

    [Fact]
    public async Task NewestOutlineOfAGoal_IsFoundWithoutItsId()
    {
        var alice = NewUser();
        var bob = NewUser();
        using var aliceClient = ClientFor(alice);
        using var bobClient = ClientFor(bob);
        var goal = service.Planning.GoalOf(alice);
        await ReadyAsync(alice);
        service.Time.Advance(TimeSpan.FromMinutes(1));
        var newest = await ReadyAsync(alice);
        await ReadyAsync(alice, service.Planning.AnotherGoalOf(alice));

        var found = await aliceClient.GetFromJsonAsync<OutlineDto>($"/outlines?learningGoalId={goal}", Cancel);
        using var foreign = await bobClient.GetAsync($"/outlines?learningGoalId={goal}", Cancel);
        using var without = await aliceClient.GetAsync("/outlines", Cancel);

        Assert.Equal(newest, found!.Id);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.BadRequest), (foreign.StatusCode, without.StatusCode));
    }

    [Fact]
    public async Task WaitingText_IsLeftAloneByTheAnalysis()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var lesson = (await ConfirmAsync(client, await ReadyAsync(alice), One("Zelle"))).Topics[0].Lesson!.DocumentId;
        var splitter = ActivatorUtilities.CreateInstance<DocumentSplitter>(service.Services);
        var chat = service.Services.GetRequiredService<TestDoubleAi>().Client;

        Assert.DoesNotContain(lesson, await splitter.WaitingAsync(Cancel));
        await splitter.SplitAsync(lesson, Cancel);
        await ActivatorUtilities.CreateInstance<DocumentAnalyzer>(service.Services, chat).AnalyzeAsync(lesson, Cancel);
        await ActivatorUtilities.CreateInstance<QuestionPools>(service.Services, chat).FinishAsync(lesson, Cancel);

        Assert.Equal(DocumentStatus.Uploaded, StatusOf(lesson));
        Assert.Single(await AnnouncedAsync(lesson));
        Assert.Equal(0, Query(db => db.Sections.IgnoreQueryFilters().Count(section => section.DocumentId == lesson)));
        Assert.Equal(0, Query(db => db.PageCharges.IgnoreQueryFilters().Count(charge => charge.OwnerId == alice)));
    }

    // Knowledge knows the sections already, Content has no text for them yet
    [Fact]
    public async Task SectionsWithoutText_DisturbNeitherSourcesNorSummary()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        await ConfirmAsync(client, await ReadyAsync(alice), One("Zelle"));
        var lesson = Assert.Single(LessonsOf(alice));
        var section = Assert.Single(lesson.Sections()).SectionId;
        var topic = Guid.NewGuid();
        service.Material.Give(alice, topic, [(lesson.DocumentId, section)]);

        var places = await client.GetFromJsonAsync<JsonElement>($"/documents/{lesson.DocumentId}/sections", Cancel);
        using var source = await client.GetAsync($"/sections/{section}", Cancel);
        using var original = await client.GetAsync($"/sections/{section}/original", Cancel);
        using var summary = await client.PostAsync($"/topics/{topic}/summaries/short", null, Cancel);

        Assert.Equal(0, places.GetArrayLength());
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (source.StatusCode, original.StatusCode));
        Assert.Equal((HttpStatusCode.Conflict, TopicSummary.NoMaterial), (summary.StatusCode, await TitleAsync(summary)));
    }

    [Fact]
    public async Task FailedText_StartsAgain_WithTheSameSectionsAndNoSecondEvent()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await ReadyAsync(alice);
        await ConfirmAsync(client, id, One("Zelle"));
        var before = Assert.Single(LessonsOf(alice));
        await StoreAsync(db =>
        {
            db.Documents.IgnoreQueryFilters().Single(document => document.Id == before.DocumentId).Fail(DocumentFailures.AiUnavailable);
            db.SaveChanges();
        });
        var failed = (await ReadAsync(client, id)).Topics[0].Lesson!;

        using var retried = await client.PostAsync($"/documents/{before.DocumentId}/retry", null, Cancel);

        Assert.Equal(("failed", null, "AiUnavailable", Document.AiUnavailable), (failed.Status, failed.WaitsFor, failed.FailureCode, failed.FailureReason));
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        Assert.Equal("waiting", (await ReadAsync(client, id)).Topics[0].Lesson!.Status);
        Assert.Equal(before.SectionsJson, Assert.Single(LessonsOf(alice)).SectionsJson);
        Assert.Single(await AnnouncedAsync(before.DocumentId));
    }

    [Fact]
    public async Task Names_NeverReachTheLog()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var id = await ReadyAsync(alice);

        await ConfirmAsync(client, id, One("Quarkthemaxyz"));
        using var refused = await PutAsync(client, id, One("Quarkthemaqrs"));

        Assert.DoesNotContain(service.Logs.Entries, entry => entry.Message.Contains("Quarkthema", StringComparison.Ordinal));
    }

    private static object One(string name) => new { topics = new[] { new { name, subtopics = Array.Empty<string>() } } };

    private Task<Guid> ReadyAsync(string user, Guid? goal = null) =>
        StoreAsync(user, goal ?? service.Planning.GoalOf(user), outline => outline.Finish(
            [new("Zellen", ["Zellkern"]), new("Genetik", []), new("Evolution", [])], "Simulated", TopicOutlineGeneration.PromptVersion,
            new string('a', MaterialHash.Length), service.Time.GetUtcNow().UtcDateTime));

    private async Task<Guid> StoreAsync(string user, Guid goal, Action<TopicOutline> change)
    {
        var outline = TopicOutline.Request(user, goal, "Biologie", null, 4, usesTestDouble: false, service.Time.GetUtcNow().UtcDateTime);
        change(outline);
        await StoreAsync(db =>
        {
            db.TopicOutlines.Add(outline);
            db.SaveChanges();
        });
        return outline.Id;
    }

    private Task StoreAsync(Action<ContentDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        change(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
        return Task.CompletedTask;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid id, object body) =>
        client.PutAsJsonAsync($"/outlines/{id}/confirmation", body, Cancel);

    private static async Task<OutlineDto> ConfirmAsync(HttpClient client, Guid id, object body)
    {
        using var response = await PutAsync(client, id, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OutlineDto>(Cancel))!;
    }

    private static async Task<OutlineDto> ReadAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<OutlineDto>($"/outlines/{id}", Cancel))!;

    private static async Task DeleteDocumentAsync(HttpClient client, Guid id)
    {
        using var response = await client.DeleteAsync($"/documents/{id}", Cancel);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task AssertConflictAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(code, (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    private static Task<JsonElement> ProblemAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>(Cancel);

    private static async Task<string?> TitleAsync(HttpResponseMessage response) => (await ProblemAsync(response)).GetProperty("title").GetString();

    private async Task<List<DocumentAnalyzed>> AnnouncedAsync(Guid documentId)
    {
        using var scope = service.Services.CreateScope();
        var subject = EventRoute.For(typeof(DocumentAnalyzed)).Subject;
        var payloads = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Set<OutboxMessage>()
            .Where(message => message.Subject == subject && message.Payload.Contains(documentId.ToString()))
            .Select(message => message.Payload)
            .ToListAsync(Cancel);
        return [.. payloads.Select(payload => JsonSerializer.Deserialize<DocumentAnalyzed>(payload, JsonSerializerOptions.Web)!)];
    }

    private List<Lesson> LessonsOf(string user) =>
        Query(db => db.Lessons.IgnoreQueryFilters().AsNoTracking().Where(lesson => lesson.OwnerId == user).OrderBy(lesson => lesson.Position).ToList());

    private int DocumentsOf(string user) => Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == user));

    private DocumentStatus StatusOf(Guid id) =>
        Query(db => db.Documents.IgnoreQueryFilters().Where(document => document.Id == id).Select(document => document.Status).Single());

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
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

    private HttpClient ClientFor(string userId)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(userId));
        return client;
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private sealed record OutlineDto(Guid Id, string Status, OutlineTopicDto[] Topics, DateTime? ConfirmedAt);

    private sealed record OutlineTopicDto(string Name, string[] Subtopics, int Generations, LessonDto? Lesson);

    private sealed record LessonDto(Guid DocumentId, string Status, string? WaitsFor, DateTime? StartsAt, string? FailureCode, string? FailureReason);
}