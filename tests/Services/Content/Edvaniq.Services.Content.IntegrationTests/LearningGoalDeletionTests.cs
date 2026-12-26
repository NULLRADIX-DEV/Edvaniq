using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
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
using Microsoft.Extensions.Hosting;

namespace Edvaniq.Services.Content.IntegrationTests;

// #540: a deleted learning goal takes its documents and outlines along, and nothing new gets into it
public sealed class LearningGoalDeletionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletedGoal_LosesEverything_AndReportsEachDocumentOnce(bool deleteOwnCards)
    {
        var alice = NewUser();
        var goal = service.Planning.AnotherGoalOf(alice);
        var seeded = await SeedAsync(alice, goal, demo: true);
        Assert.DoesNotContain(0, Rows(alice, goal, seeded));

        await DeleteAsync(alice, goal, deleteOwnCards);
        await DeleteAsync(alice, goal, !deleteOwnCards);

        Assert.All(Rows(alice, goal, seeded), rows => Assert.Equal(0, rows));
        Assert.False(File.Exists(PathOf(seeded.File)));
        foreach (var document in seeded.Documents)
        {
            Assert.Equal(new DocumentDeleted(alice, document, goal, deleteOwnCards), Assert.Single(await OutboxAsync(document)));
        }

        // Quota and costs stay, else deleting would reset the limits
        Assert.Equal(1, Query(db => db.PageCharges.IgnoreQueryFilters().Count(charge => charge.OwnerId == alice)));
        Assert.Equal(1, Query(db => db.GenerationCharges.IgnoreQueryFilters().Count(charge => charge.OwnerId == alice)));
        Assert.Equal(1, Query(db => db.AiAttempts.IgnoreQueryFilters().Count(attempt => attempt.OwnerId == alice)));
    }

    [Fact]
    public async Task OtherGoalsAndUsers_KeepTheirs()
    {
        var (alice, bob) = (NewUser(), NewUser());
        var (goal, other) = (service.Planning.AnotherGoalOf(alice), service.Planning.AnotherGoalOf(alice));
        await SeedAsync(alice, goal, demo: false);
        var kept = await SeedAsync(alice, other, demo: true);
        var ofBob = await SeedAsync(bob, service.Planning.AnotherGoalOf(bob), demo: true);
        await StoreAsync(db => db.Documents.IgnoreQueryFilters().Where(document => document.OwnerId == bob)
            .ExecuteUpdateAsync(set => set.SetProperty(document => document.LearningGoalId, goal), Cancel));
        var before = Rows(alice, other, kept);

        await DeleteAsync(alice, goal);

        Assert.Equal(before, Rows(alice, other, kept));
        Assert.True(File.Exists(PathOf(kept.File)));
        Assert.Equal(4, Rows(bob, goal, ofBob)[0]);
        Assert.True(File.Exists(PathOf(ofBob.File)));
    }

    // The process stopped after the marker, the next call finishes with the user's first choice
    [Fact]
    public async Task InterruptedDeletion_GoesOnWhereItStopped()
    {
        var alice = NewUser();
        var goal = service.Planning.AnotherGoalOf(alice);
        var seeded = await SeedAsync(alice, goal, demo: true);
        await MarkAsync(DeletedLearningGoal.Of(alice, goal, DateTime.UtcNow, deleteOwnCards: true));

        await DeleteAsync(alice, goal, deleteOwnCards: false);

        Assert.All(Rows(alice, goal, seeded), rows => Assert.Equal(0, rows));
        foreach (var document in seeded.Documents)
        {
            Assert.True(Assert.Single(await OutboxAsync(document)).DeleteOwnCards);
        }
    }

    // The same choice for a single document, a second delete doesn't change it
    [Theory]
    [InlineData("", null)]
    [InlineData("?deleteOwnCards=true", true)]
    [InlineData("?deleteOwnCards=false", false)]
    public async Task DeletedDocument_CarriesTheChoiceAboutOwnCards(string query, bool? expected)
    {
        using var client = ClientFor(NewUser());
        using var pasted = await client.PostAsJsonAsync("/documents", new { text = TestTexts.Lesson, confirmation = "material-1" }, Cancel);
        var id = (await pasted.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();

        using var deleted = await client.DeleteAsync($"/documents/{id}{query}", Cancel);
        using var again = await client.DeleteAsync($"/documents/{id}?deleteOwnCards={expected is not true}", Cancel);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (deleted.StatusCode, again.StatusCode));
        Assert.Equal(expected, Assert.Single(await OutboxAsync(id)).DeleteOwnCards);
    }

    // Planning still knew the goal when the request asked, the deletion came right after
    [Theory]
    [InlineData("paste")]
    [InlineData("upload")]
    [InlineData("outline")]
    [InlineData("demo")]
    public async Task NothingNew_GetsIntoADeletedGoal(string request)
    {
        var alice = NewUser();
        var goal = service.Planning.AnotherGoalOf(alice);
        using var client = ClientFor(alice, testDouble: true);
        await DeleteAsync(alice, goal);

        using var response = request switch
        {
            "paste" => await client.PostAsJsonAsync("/documents", new { text = TestTexts.Lesson, learningGoalId = goal, confirmation = "material-1" }, Cancel),
            "upload" => await UploadAsync(client, goal),
            "outline" => await client.PostAsJsonAsync("/outlines", new { learningGoalId = goal, subject = "Chemie", weeks = 2 }, Cancel),
            _ => await client.PostAsJsonAsync("/demo", new { learningGoalId = goal }, Cancel),
        };

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        if (request != "outline")
        {
            Assert.Equal(FileUploadEndpoint.GoalNotFound, (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("title").GetString());
        }

        Assert.Equal(0, Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == alice)));
        Assert.Equal(0, Query(db => db.StoredFiles.IgnoreQueryFilters().Count(file => file.OwnerId == alice)));
        Assert.Equal(0, Query(db => db.TopicOutlines.IgnoreQueryFilters().Count(outline => outline.OwnerId == alice)));
        Assert.Equal(0, Query(db => db.DemoGoals.IgnoreQueryFilters().Count(demo => demo.OwnerId == alice)));
    }

    [Fact]
    public async Task AnalysisDuringTheDeletion_LeavesNothing()
    {
        var alice = NewUser();
        var goal = service.Planning.AnotherGoalOf(alice);
        using var client = ClientFor(alice);
        using var pasted = await client.PostAsJsonAsync("/documents", new { text = TestTexts.Lesson, learningGoalId = goal, confirmation = "material-1" }, Cancel);
        var id = (await pasted.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();
        await ActivatorUtilities.CreateInstance<DocumentSplitter>(service.Services).SplitAsync(id, Cancel);
        var asked = false;
        var deleting = new DeletingChatClient(SimulatedAi(), ContentAi.TopicsTask, () =>
        {
            asked = true;
            return DeleteAsync(alice, goal);
        });

        await ActivatorUtilities.CreateInstance<DocumentAnalyzer>(service.Services, (IChatClient)deleting).AnalyzeAsync(id, Cancel);

        Assert.True(asked);
        Assert.Equal(0, Query(db => db.Documents.IgnoreQueryFilters().Count(document => document.OwnerId == alice)));
        Assert.Equal(0, Query(db => db.Sections.IgnoreQueryFilters().Count(section => section.OwnerId == alice)));
        Assert.Equal(0, Query(db => db.AiAnswers.IgnoreQueryFilters().Count(answer => answer.OwnerId == alice)));
        Assert.Single(await OutboxAsync(id));
        Assert.Equal(0, Query(db => db.Set<OutboxMessage>()
            .Count(message => message.Subject == EventRoute.For(typeof(DocumentAnalyzed)).Subject && message.Payload.Contains(id.ToString()))));
    }

    [Fact]
    public async Task OutlineDuringTheDeletion_LeavesNothing_AndTheNextOneGetsReady()
    {
        var (alice, bob) = (NewUser(), NewUser());
        var goal = service.Planning.AnotherGoalOf(alice);
        var gone = await OutlineAsync(alice, goal);
        var next = await OutlineAsync(bob, service.Planning.AnotherGoalOf(bob));
        var deleting = new DeletingChatClient(SimulatedAi(), ContentAi.OutlineTask, () => DeleteAsync(alice, goal));
        var writer = ActivatorUtilities.CreateInstance<OutlineWriter>(service.Services, (IChatClient)deleting);

        await writer.WriteAsync(gone, Cancel);
        await writer.WriteAsync(next, Cancel);

        Assert.Equal([(next, OutlineStatus.Ready)], Query(db => db.TopicOutlines.IgnoreQueryFilters().AsNoTracking()
            .Where(outline => outline.OwnerId == alice || outline.OwnerId == bob).ToList()).Select(outline => (outline.Id, outline.Status)));
        Assert.Contains(service.Logs.Entries, entry => entry.Message == $"Outline {gone} went with its learning goal meanwhile, its topics were not saved");
        Assert.Equal([gone], Query(db => db.GenerationCharges.IgnoreQueryFilters().Where(charge => charge.OwnerId == alice).Select(charge => charge.TopicId).ToList()));
    }

    // An upload that saved right after the deletion looked
    [Fact]
    public async Task Sweep_RemovesWhatCameLater_WithTheUsersChoice_Once()
    {
        var alice = NewUser();
        var (goal, young) = (service.Planning.AnotherGoalOf(alice), service.Planning.AnotherGoalOf(alice));
        var late = await SeedAsync(alice, goal, demo: true);
        var waiting = await SeedAsync(alice, young, demo: false);
        await MarkAsync(
            DeletedLearningGoal.Of(alice, goal, DateTime.UtcNow - DeletedLearningGoalSweep.SweepAfter - TimeSpan.FromSeconds(5), deleteOwnCards: true),
            DeletedLearningGoal.Of(alice, young, DateTime.UtcNow, deleteOwnCards: true));

        await Sweep.RunOnceAsync(Cancel);
        await Sweep.RunOnceAsync(Cancel);

        Assert.All(Rows(alice, goal, late), rows => Assert.Equal(0, rows));
        Assert.False(File.Exists(PathOf(late.File)));
        foreach (var document in late.Documents)
        {
            Assert.True(Assert.Single(await OutboxAsync(document)).DeleteOwnCards);
        }

        Assert.Equal(4, Rows(alice, young, waiting)[0]);
        Assert.Equal((true, false), (MarkerOf(alice, goal)!.Swept, MarkerOf(alice, young)!.Swept));
    }

    [Fact]
    public async Task Sweep_ForgetsAGoal_AfterThirtyDays()
    {
        var alice = NewUser();
        var (old, recent) = (Guid.NewGuid(), Guid.NewGuid());
        await MarkAsync(
            DeletedLearningGoal.Of(alice, old, DateTime.UtcNow.AddDays(-31), deleteOwnCards: false),
            DeletedLearningGoal.Of(alice, recent, DateTime.UtcNow.AddDays(-29), deleteOwnCards: false));

        await Sweep.RunOnceAsync(Cancel);

        Assert.Null(MarkerOf(alice, old));
        Assert.NotNull(MarkerOf(alice, recent));
    }

    private DeletedLearningGoalSweep Sweep => service.Services.GetServices<IHostedService>().OfType<DeletedLearningGoalSweep>().Single();

    private sealed record Seeded(IReadOnlyList<Guid> Documents, Guid File);

    // A file and two texts that share a topic, with everything made from them
    private async Task<Seeded> SeedAsync(string user, Guid goal, bool demo)
    {
        using var client = ClientFor(user);
        using var uploaded = await UploadAsync(client, goal);
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var fromFile = (await uploaded.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetGuid();
        var file = Query(db => db.Documents.IgnoreQueryFilters().Single(document => document.Id == fromFile).FileId!.Value);

        var now = DateTime.UtcNow;
        var first = Document.Paste(user, goal, null, TestTexts.Lesson, now);
        var second = Document.Paste(user, goal, null, TestTexts.Note("Notiz"), now.AddSeconds(1));
        var (sections, others) = (first.Split(), second.Split());
        var topic = Guid.NewGuid();
        var pool = QuestionPool.For(first, topic, now, [QuestionGeneration.KeyOf("Was spaltet Licht?")]);
        await StoreAsync(async db =>
        {
            db.Documents.AddRange(first, second);
            db.Sections.AddRange(sections);
            db.Sections.AddRange(others);
            db.QuestionPools.Add(pool);
            db.PoolMaterials.Add(PoolMaterial.Added(pool, others[0].Id, [QuestionGeneration.KeyOf("Was entsteht dabei?")]));
            db.PoolQuestions.Add(PoolQuestion.Of(pool, QuestionGeneration.KeyOf("Was spaltet Licht?"), sections[0].Id, "Was spaltet Licht?"));
            db.AiAnswers.Add(AiAnswer.Of(first, $"{Guid.NewGuid():N}{Guid.NewGuid():N}", AiAttempt.Topics, "topics-5", "Simulated", "{}", now));
            db.TopicSummaries.Add(TopicSummary.Request(user, topic, goal, SummaryLength.Short, [(first.Id, sections[0].Id)], now));

            // Asked for while its document went
            db.TopicSummaries.Add(TopicSummary.Request(user, topic, goal, SummaryLength.Standard, [(Guid.NewGuid(), Guid.NewGuid())], now));
            db.CardRequests.Add(CardRequest.Create(user, topic, goal, [(first.Id, sections[0].Id)], now));
            db.CardRequests.Add(CardRequest.Create(user, Guid.NewGuid(), goal, [(Guid.NewGuid(), Guid.NewGuid())], now));
            var outline = TopicOutline.Request(user, goal, "Chemie", "Abitur", 4, false, now);
            var learningText = Document.Paste(user, goal, "Zelle", "", now, origin: DocumentOrigin.Synthetic);
            db.TopicOutlines.Add(outline);
            db.Documents.Add(learningText);
            db.Lessons.Add(Lesson.For(outline, 0, new OutlineTopic("Zelle", []), learningText));
            db.PageCharges.Add(PageCharge.For(first, 1, now));
            db.GenerationCharges.Add(GenerationCharge.For(first, topic, now));
            db.AiAttempts.Add(AiAttempt.Of(
                Guid.NewGuid(), 1, first, AiAttempt.Topics, "Simulated", "topics-5", now,
                TimeSpan.FromSeconds(1), 100, 20, 0.1m, AiAttemptOutcome.Answered));
            if (demo)
            {
                db.DemoGoals.Add(DemoGoal.Of(user, goal, now));
            }

            await db.SaveChangesAsync(Cancel);
        });
        return new([fromFile, first.Id, second.Id], file);
    }

    // Documents first, then what hangs on them or on the goal
    private int[] Rows(string user, Guid goal, Seeded seeded)
    {
        var documents = seeded.Documents;
        return Query(db => new[]
        {
            db.Documents.IgnoreQueryFilters().Count(item => item.OwnerId == user && item.LearningGoalId == goal),
            db.StoredFiles.IgnoreQueryFilters().Count(item => item.Id == seeded.File),
            db.Sections.IgnoreQueryFilters().Count(item => documents.Contains(item.DocumentId)),
            db.QuestionPools.IgnoreQueryFilters().Count(item => documents.Contains(item.DocumentId)),
            db.PoolMaterials.IgnoreQueryFilters().Count(item => db.QuestionPools.Any(pool => pool.TopicId == item.TopicId && documents.Contains(pool.DocumentId))),
            db.AiAnswers.IgnoreQueryFilters().Count(item => documents.Contains(item.DocumentId)),
            db.TopicSummaries.IgnoreQueryFilters().Count(item => item.OwnerId == user && item.LearningGoalId == goal),
            db.CardRequests.IgnoreQueryFilters().Count(item => item.OwnerId == user && item.LearningGoalId == goal),
            db.TopicOutlines.IgnoreQueryFilters().Count(item => item.OwnerId == user && item.LearningGoalId == goal),
            db.DemoGoals.IgnoreQueryFilters().Count(item => item.OwnerId == user && item.LearningGoalId == goal),
            db.Lessons.IgnoreQueryFilters().Count(item => item.OwnerId == user && item.LearningGoalId == goal),
        });
    }

    // Like the poll of Planning: no request, so no user
    private async Task DeleteAsync(string user, Guid goal, bool deleteOwnCards = false)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>().DeleteAsync(user, goal, deleteOwnCards, Cancel);
    }

    private Task MarkAsync(params DeletedLearningGoal[] goals) => StoreAsync(async db =>
    {
        db.DeletedLearningGoals.AddRange(goals);
        await db.SaveChangesAsync(Cancel);
    });

    private DeletedLearningGoal? MarkerOf(string user, Guid goal) =>
        Query(db => db.DeletedLearningGoals.IgnoreQueryFilters().AsNoTracking().SingleOrDefault(item => item.OwnerId == user && item.LearningGoalId == goal));

    private async Task<Guid> OutlineAsync(string user, Guid goal)
    {
        var outline = TopicOutline.Request(user, goal, "Chemie", null, 2, usesTestDouble: false, DateTime.UtcNow);
        await StoreAsync(async db =>
        {
            db.TopicOutlines.Add(outline);
            await db.SaveChangesAsync(Cancel);
        });
        return outline.Id;
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid goal) =>
        client.PostAsync(
            $"/documents/files?learningGoalId={goal}&confirmation=material-1",
            new MultipartFormDataContent { { new ByteArrayContent("Licht spaltet Wasser, dabei entsteht Sauerstoff."u8.ToArray()), "file", "Notizen.txt" } },
            Cancel);

    private async Task<List<DocumentDeleted>> OutboxAsync(Guid documentId)
    {
        using var scope = service.Services.CreateScope();
        var subject = EventRoute.For(typeof(DocumentDeleted)).Subject;
        var payloads = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Set<OutboxMessage>()
            .Where(message => message.Subject == subject && message.Payload.Contains(documentId.ToString()))
            .Select(message => message.Payload)
            .ToListAsync(Cancel);
        return [.. payloads.Select(payload => JsonSerializer.Deserialize<DocumentDeleted>(payload, JsonSerializerOptions.Web)!)];
    }

    private async Task StoreAsync(Func<ContentDbContext, Task> change)
    {
        using var scope = service.Services.CreateScope();
        await change(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private IChatClient SimulatedAi() => service.Services.GetRequiredService<TestDoubleAi>().Client;

    private string PathOf(Guid file) => Path.Combine(service.FilesDirectory, file.ToString("N"));

    private HttpClient ClientFor(string user, bool testDouble = false)
    {
        var client = service.CreateClient();
        Claim[] claims = testDouble ? [new Claim("test_double", "true", ClaimValueTypes.Boolean)] : [];
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user, claims: claims));
        return client;
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";
}