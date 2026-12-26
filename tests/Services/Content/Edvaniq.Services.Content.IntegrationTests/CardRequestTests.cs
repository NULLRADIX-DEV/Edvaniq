using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;

using Edvaniq.BuildingBlocks.AI;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Api;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Content.IntegrationTests;

public sealed class CardRequestTests(CardRequestFactory service) : IClassFixture<CardRequestFactory>
{
    private const string Text = """
        # Photosynthese
        Licht spaltet in den Blättern Wasser, dabei entsteht Sauerstoff für die Luft. Aus Kohlendioxid und Wasser baut die Pflanze Zucker.

        # Zellatmung
        In den Mitochondrien wird Zucker mit Sauerstoff zu Energie, Wasser und Kohlendioxid.
        """;

    // As many as the simulated AI writes
    private const int PerRound = 5;

    private static readonly IReadOnlyList<TimeSpan> NoDelays = [.. Document.OutageDelays.Select(_ => TimeSpan.Zero)];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Request_BringsNewCards_AndTheStateSaysHowMany()
    {
        var alice = NewUser();
        var (topic, document, sections) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        using (var none = await client.GetAsync($"/topics/{topic}/cards", Cancel))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        var requested = await RequestAsync(client, topic);
        await WriteAsync();
        var ready = await StateAsync(client, topic);

        Assert.Equal(("pending", (int?)null), (requested.Status, requested.NewCards));
        Assert.Equal(("ready", (int?)PerRound, (string?)null), (ready.Status, ready.NewCards, ready.FailureReason));
        var sent = Assert.Single(await SentAsync(topic));
        Assert.Equal((alice, document, (Guid?)topic), (sent.UserId, sent.DocumentId, sent.TopicId));
        Assert.Equal(PerRound, sent.Items.Count);
        Assert.All(sent.Items, item =>
        {
            Assert.Equal((ItemKind.Card, CardGeneration.PromptVersion, (GeneratedQuestion?)null), (item.Kind, item.PromptVersion, item.Question));
            Assert.False(string.IsNullOrWhiteSpace(item.Card!.Front));
            Assert.Contains(item.SectionId, sections.Select(section => section.Id));
        });
        Assert.Equal([(AiAttempt.Cards, (Guid?)topic)], AttemptsOf(document, AiAttempt.Cards));
        Assert.Equal(1, ChargesOf(topic));
    }

    [Fact]
    public async Task ClicksWhileARoundRuns_GiveTheRunningOne()
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);

        var states = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RequestAsync(client, topic)));
        await RequestAsync(client, topic);
        await WriteAsync();
        await WriteAsync();

        Assert.All(states, state => Assert.Equal("pending", state.Status));
        Assert.Equal(1, Stored(topic).Round);
        Assert.Single(await SentAsync(topic));
        Assert.Single(AttemptsOf(document, AiAttempt.Cards));
        Assert.Equal(1, ChargesOf(topic));
    }

    // The row is there already, here the concurrency token decides
    [Fact]
    public async Task ClicksAtOnce_OnAFinishedRequest_StartOneMoreRound()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        await WriteAsync();
        service.Flashcards.Give(topic, [.. await FrontsAsync(topic)]);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RequestAsync(client, topic)));
        await WriteAsync();
        await WriteAsync();

        Assert.Equal(2, Stored(topic).Round);
        Assert.Equal(2, (await SentAsync(topic)).Count);
        Assert.Equal(2, ChargesOf(topic));
    }

    // #1386: a single backslash in JSON breaks the formula, the log only counts it
    [Fact]
    public async Task CardWithADamagedFormula_IsLeftOut_AndTheLogOnlyCountsIt()
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);

        await WriteAsync(new ScriptedCards(
            """{"cards":[{"front":"Was ist $\\frac{4}{2}$?","back":"2","section":1},{"front":"Kaputte Karte","back":"$\frac{6}{2}$","section":1}]}"""));

        Assert.Equal([@"Was ist $\frac{4}{2}$?"], await FrontsAsync(topic));
        Assert.Contains(service.Logs.Entries, entry =>
            entry.Message == $"The AI answer with the {AiAttempt.Cards} of document {document} has 1 texts with a damaged formula");
        Assert.Empty(service.Logs.Containing("Kaputte Karte", "{6}{2}"));
    }

    // Two workers on one round: only one of them saves, and with it sends
    [Fact]
    public async Task TwoWorkersOnOneRound_SendItOnce()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        var id = Stored(topic).Id;
        var other = Writer();
        var chat = new ScriptedCards(async _ =>
        {
            await other.WriteAsync(id, Cancel);
            return null;
        }, Simulated);

        await Record.ExceptionAsync(() => Writer(chat).WriteAsync(id, Cancel));

        Assert.Equal(CardRequestStatus.Ready, Stored(topic).Status);
        Assert.Single(await SentAsync(topic));
    }

    [Fact]
    public async Task NextRound_NamesTheKnownFronts_AndRepeatsNone()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        service.Flashcards.Give(topic, "Was ist ATP?");
        var chat = new ScriptedCards(
            Cards("was ist atp", "Was spaltet Licht?"),
            Cards("Was spaltet Licht?", "Wo entsteht Sauerstoff?"));
        await RequestAsync(client, topic);
        await WriteAsync(chat);
        Assert.Equal(["Was spaltet Licht?"], await FrontsAsync(topic));

        // The user threw the first round's card away, Flashcards no longer names it
        service.Time.Advance(CardRequest.DeliveryTime);
        await RequestAsync(client, topic);
        await WriteAsync(chat);

        Assert.Equal(["Was spaltet Licht?", "Wo entsteht Sauerstoff?"], await FrontsAsync(topic));
        Assert.Equal(1, (await StateAsync(client, topic)).NewCards);
        Assert.All(chat.Prompts, prompt => Assert.Contains("<known>\nWas ist ATP?\n</known>", prompt, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"cards":[]}""")]
    [InlineData("""{"cards":[{"front":"Was ist ATP?","back":"Der Energieträger.","section":1}]}""")]
    public async Task NothingNew_IsReadyWithZeroCards_AndSendsNothing(string answer)
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        service.Flashcards.Give(topic, "Was ist ATP?");
        await RequestAsync(client, topic);

        await WriteAsync(new ScriptedCards(answer));

        Assert.Equal(("ready", (int?)0, (string?)null), Outcome(await StateAsync(client, topic)));
        Assert.Empty(await SentAsync(topic));
        Assert.Empty(AttemptsOf(document, AiAttempt.Moderation));
    }

    // Same material and same known cards: the stored answer comes back, and with it no new card
    [Fact]
    public async Task SamePromptAgain_CostsNothing()
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        service.Flashcards.Give(topic, "Was ist ATP?");
        var chat = new ScriptedCards("""{"cards":[]}""");
        await RequestAsync(client, topic);
        await WriteAsync(chat);

        await RequestAsync(client, topic);
        await WriteAsync(chat);

        Assert.Equal(("ready", (int?)0, (string?)null), Outcome(await StateAsync(client, topic)));
        Assert.Single(chat.Prompts);
        Assert.Equal(1, ChargesOf(topic));
        Assert.Single(AttemptsOf(document, AiAttempt.Cards));
    }

    [Fact]
    public async Task NextRound_WaitsUntilFlashcardsHasTheLastCards()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        await WriteAsync();
        await RequestAsync(client, topic);

        await WriteAsync();
        var waiting = Stored(topic);
        service.Flashcards.Give(topic, [.. await FrontsAsync(topic)]);
        service.Time.Advance(TimeSpan.FromSeconds(5));
        await WriteAsync();

        Assert.Equal((CardRequestStatus.Pending, 0), (waiting.Status, waiting.Outages));
        Assert.Equal(CardRequestStatus.Ready, Stored(topic).Status);
        var fronts = await FrontsAsync(topic);
        Assert.Equal((2 * PerRound, 2 * PerRound), (fronts.Count, fronts.Distinct().Count()));
    }

    // An event names one document, material of two makes two events
    [Fact]
    public async Task MaterialOfTwoDocuments_SendsTheCardsOfEach()
    {
        var alice = NewUser();
        var (topic, first, sections) = await TopicAsync(alice, usesTestDouble: false);
        service.Time.Advance(TimeSpan.FromSeconds(1));
        var (_, second, others) = await TopicAsync(alice, usesTestDouble: false);
        service.Material.Give(alice, topic, [(first, sections[0].Id), (second, others[0].Id)]);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);

        await WriteAsync(new ScriptedCards(JsonSerializer.Serialize(new
        {
            cards = new[]
            {
                new { front = "Aus dem ersten", back = "Eins.", section = 1 },
                new { front = "Aus dem zweiten", back = "Zwei.", section = 2 },
                new { front = "Noch eine aus dem ersten", back = "Drei.", section = 1 },
            },
        })));

        var sent = await SentAsync(topic);
        Assert.Equal([(first, 2), (second, 1)], sent.Select(generated => (generated.DocumentId, generated.Items.Count)));
        Assert.All(sent, generated => Assert.All(generated.Items, item => Assert.Equal(generated.DocumentId, item.DocumentId)));
        Assert.Equal(3, (await StateAsync(client, topic)).NewCards);
    }

    [Fact]
    public async Task OtherUser_NeitherReadsNorRequestsCards()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        using var bob = ClientFor(NewUser());
        await RequestAsync(client, topic);
        await WriteAsync();

        using var read = await bob.GetAsync($"/topics/{topic}/cards", Cancel);
        using var request = await bob.PostAsync($"/topics/{topic}/cards", null, Cancel);
        using var unknown = await bob.PostAsync($"/topics/{Guid.NewGuid()}/cards", null, Cancel);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (read.StatusCode, request.StatusCode, unknown.StatusCode));
        await IsolationCheck.LooksUnknownAsync(bob, "GET", id => $"/topics/{id}/cards", topic);
        await IsolationCheck.LooksUnknownAsync(bob, "POST", id => $"/topics/{id}/cards", topic);
        Assert.Equal((alice, 1), (Stored(topic).OwnerId, Stored(topic).Round));
    }

    // Nothing stored means no charge and no AI call
    [Fact]
    public async Task TopicWithoutMaterial_IsAConflict_AndKnowledgeAway_IsUnavailable()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        var empty = Guid.NewGuid();
        service.Material.Give(alice, empty, []);
        var foreign = Guid.NewGuid();
        service.Material.Give(alice, foreign, [(Guid.NewGuid(), Guid.NewGuid())]);
        var away = Guid.NewGuid();
        service.Material.Down(away);

        await AssertRefusedAsync(client, empty, HttpStatusCode.Conflict, CardRequest.NoMaterial);
        await AssertRefusedAsync(client, foreign, HttpStatusCode.Conflict, CardRequest.NoMaterial);
        await AssertRefusedAsync(client, away, HttpStatusCode.ServiceUnavailable, SummaryEndpoints.KnowledgeUnavailable);
    }

    [Fact]
    public async Task UsedUpDay_TurnsTheRequestAway_UntilTheReset()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        for (var generation = 0; generation < CardRequestFactory.GenerationsPerDay; generation++)
        {
            await RequestAsync(client, (await TopicAsync(alice)).Topic);
        }

        await WriteAsync();
        var (topic, _, _) = await TopicAsync(alice);
        var now = service.Time.GetUtcNow().UtcDateTime;

        var problem = await AssertRefusedAsync(client, topic, HttpStatusCode.TooManyRequests, GenerationQuota.UsedUp(now));
        Assert.Equal(StudyDay.NextStartUtc(now), problem.GetProperty("resetsAt").GetDateTime());

        service.Time.Advance(StudyDay.NextStartUtc(now) - now);
        await RequestAsync(client, topic);
        await WriteAsync();
        Assert.Equal(CardRequestStatus.Ready, Stored(topic).Status);
    }

    // The Api let more rounds in than the day has left, the worker stops before the AI
    [Fact]
    public async Task MoreRequestsThanGenerations_FailInTheWorker_WithoutAnAiCall()
    {
        var alice = NewUser();
        using var client = ClientFor(alice);
        List<(Guid Topic, Guid Document)> topics = [];
        for (var number = 0; number <= CardRequestFactory.GenerationsPerDay; number++)
        {
            var (topic, document, _) = await TopicAsync(alice);
            topics.Add((topic, document));
            await RequestAsync(client, topic);
            service.Time.Advance(TimeSpan.FromMilliseconds(5));
        }

        await WriteAsync();

        var last = topics[^1];
        var state = await StateAsync(client, last.Topic);
        Assert.Equal(("failed", nameof(FailureCode.LimitReached), GenerationQuota.UsedUp(service.Time.GetUtcNow().UtcDateTime)),
            (state.Status, state.FailureCode, state.FailureReason));
        Assert.Empty(AttemptsOf(last.Document, AiAttempt.Cards));
        Assert.Equal(0, ChargesOf(last.Topic));
        Assert.All(topics.SkipLast(1), item => Assert.Equal(CardRequestStatus.Ready, Stored(item.Topic).Status));
    }

    [Fact]
    public async Task PausedAi_TurnsTheRequestAway_ExceptOfTheDemo()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice);
        var (demo, _, _) = await TopicAsync(alice, origin: DocumentOrigin.Demo);
        using var client = ClientFor(alice);
        await SetPausedAsync(true);
        try
        {
            await AssertRefusedAsync(client, topic, HttpStatusCode.ServiceUnavailable, CardRequestEndpoints.AiPaused);
            await RequestAsync(client, demo);
        }
        finally
        {
            await SetPausedAsync(false);
        }
    }

    [Fact]
    public async Task UsedUpBudget_TurnsTheRequestAway_ExceptOfTheDemo()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice);
        var (demo, _, _) = await TopicAsync(alice, origin: DocumentOrigin.Demo);
        using var client = ClientFor(alice);
        await AiUsageSeed.AddAsync(service.Services, alice, DateOnly.FromDateTime(service.Time.GetUtcNow().UtcDateTime), (1, 0.5m));
        await SetBudgetAsync(0.000001m);
        try
        {
            var problem = await AssertRefusedAsync(client, topic, HttpStatusCode.TooManyRequests, Document.AiBudgetReached);
            Assert.False(problem.TryGetProperty("resetsAt", out _));
            await RequestAsync(client, demo);
        }
        finally
        {
            await SetBudgetAsync(null);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PauseOrBudget_WhileARoundWaits_FailsIt_WithItsOwnReason(bool paused)
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);

        await WriteAsync(new ThrowingChat(
            ContentAi.CardsTask, () => paused ? new AiPausedException() : new AiBudgetExhaustedException(), Simulated));

        var state = await StateAsync(client, topic);
        Assert.Equal(("failed", paused ? Document.AiPaused : Document.AiBudgetReached), (state.Status, state.FailureReason));
        Assert.Equal(0, ChargesOf(topic));
        Assert.Empty(await SentAsync(topic));
    }

    [Fact]
    public async Task FlaggedCards_AreNotSent()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);

        await WriteAsync(new ScriptedCards(Cards("Was spaltet Licht?", $"Unpassend {SimulatedModeration.Marker("S12")}")));

        var state = await StateAsync(client, topic);
        Assert.Equal(("failed", nameof(FailureCode.Inappropriate), CardRequest.Inappropriate), (state.Status, state.FailureCode, state.FailureReason));
        Assert.Empty(await SentAsync(topic));
        Assert.Null(Stored(topic).SentKeys);

        // The AI did its work, it counts
        Assert.Equal(1, ChargesOf(topic));
    }

    // The answer is there and paid, only its check waits
    [Fact]
    public async Task ModerationOutage_WaitsWithTheAnswer_AndChargesOnce()
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        var scripted = new ScriptedCards(Cards("Was spaltet Licht?")).Over(Simulated);

        await WriteAsync(new ThrowingChat(task: null, () => new AiProviderException(HttpStatusCode.ServiceUnavailable, null), scripted), NoDelays);
        var waiting = Stored(topic);
        await WriteAsync(scripted, NoDelays);

        Assert.Equal((CardRequestStatus.Pending, 1, true), (waiting.Status, waiting.Outages, waiting.Charged));
        Assert.Equal(CardRequestStatus.Ready, Stored(topic).Status);
        Assert.Single(scripted.Prompts);
        Assert.Equal(1, ChargesOf(topic));
        Assert.Single(AttemptsOf(document, AiAttempt.Cards));
        Assert.Single(await SentAsync(topic));
    }

    [Fact]
    public async Task UnusableAnswer_FailsWithItsReason()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);

        await WriteAsync(new ScriptedCards("Kein JSON."));

        var state = await StateAsync(client, topic);
        Assert.Equal(("failed", CardRequest.Unusable), (state.Status, state.FailureReason));
        Assert.Empty(await SentAsync(topic));
    }

    [Fact]
    public async Task AiOutage_WaitsThenFails_AndAnotherClickWorks()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        var broken = new ThrowingChat(ContentAi.CardsTask, () => new AiProviderException(HttpStatusCode.ServiceUnavailable, null), Simulated);
        await RequestAsync(client, topic);
        var before = service.Time.GetUtcNow().UtcDateTime;

        await WriteAsync(broken);
        var waiting = Stored(topic);
        service.Time.Advance(Document.OutageDelays[0]);
        for (var round = 0; round < Document.OutageDelays.Count; round++)
        {
            await WriteAsync(broken, NoDelays);
        }

        Assert.Equal((CardRequestStatus.Pending, 1, true), (waiting.Status, waiting.Outages, waiting.NextAttemptAt > before + Document.OutageDelays[0] / 2));
        var failed = await StateAsync(client, topic);
        Assert.Equal(("failed", Document.AiUnavailable), (failed.Status, failed.FailureReason));
        Assert.Equal(0, ChargesOf(topic));

        var again = await RequestAsync(client, topic);
        Assert.Equal(("pending", (string?)null), (again.Status, again.FailureReason));
        await WriteAsync();
        Assert.Equal("ready", (await StateAsync(client, topic)).Status);
    }

    // Never generated blind
    [Fact]
    public async Task FlashcardsAway_WaitsThenFails_WithoutAnAiCall()
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        service.Flashcards.Down(topic);
        await RequestAsync(client, topic);

        for (var round = 0; round <= Document.OutageDelays.Count; round++)
        {
            await WriteAsync(delays: NoDelays);
        }

        var state = await StateAsync(client, topic);
        Assert.Equal(("failed", CardRequest.KnownCardsUnavailable), (state.Status, state.FailureReason));
        Assert.Empty(AttemptsOf(document, AiAttempt.Cards));
        Assert.Equal(0, ChargesOf(topic));

        service.Flashcards.Up(topic);
        await RequestAsync(client, topic);
        await WriteAsync();
        Assert.Equal("ready", (await StateAsync(client, topic)).Status);
    }

    [Fact]
    public async Task GoalGone_FailsTheRound()
    {
        var alice = NewUser();
        var (topic, _, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        service.Planning.Forget(service.Planning.GoalOf(alice));

        await WriteAsync();

        var state = await StateAsync(client, topic);
        Assert.Equal(("failed", DocumentFailures.GoalGone.Text), (state.Status, state.FailureReason));
    }

    [Fact]
    public async Task Prompt_FollowsTheProfileOfTheGoal()
    {
        var alice = NewUser();
        service.Planning.Profile(alice, nameof(LearnerLevel.University), LearnerProfile.English);
        var (topic, _, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        var chat = new ScriptedCards(Cards("What does light split?"));

        await WriteAsync(chat);

        Assert.Contains("auf Englisch", Assert.Single(chat.Systems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("document")]
    [InlineData("goal")]
    [InlineData("account")]
    public async Task DeletedWhileTheCardsAreWritten_SendsNothing(string what)
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice, usesTestDouble: false);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        var id = Stored(topic).Id;
        var chat = new ScriptedCards(async _ =>
        {
            await DeleteAsync(client, alice, document, what);
            return Cards("Was spaltet Licht?");
        }, Simulated);

        await Writer(chat).WriteAsync(id, Cancel);

        Assert.Single(chat.Prompts);
        Assert.Empty(await SentAsync(topic));
        Assert.False(Query(db => db.CardRequests.IgnoreQueryFilters().Any(request => request.OwnerId == alice)));
        Assert.False(Query(db => db.CardRequestSections.IgnoreQueryFilters().Any(section => section.OwnerId == alice)));
        Assert.Contains(service.Logs.Entries, entry => entry.Level == LogLevel.Information
            && entry.Message == $"Card request {id} went with its material while it was written, no card was sent");

        // The generation counts all the same, unless the whole account is gone
        Assert.Equal(what == "account" ? 0 : 1, ChargesOf(topic));
    }

    [Fact]
    public async Task DeletedDocument_TakesTheRequest_OthersStay()
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice);
        var (otherTopic, _, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        await RequestAsync(client, otherTopic);
        await WriteAsync();

        using var deleted = await client.DeleteAsync($"/documents/{document}", Cancel);
        using var gone = await client.GetAsync($"/topics/{topic}/cards", Cancel);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (deleted.StatusCode, gone.StatusCode));
        Assert.Equal("ready", (await StateAsync(client, otherTopic)).Status);
    }

    // The sections went while the request waited, say after a restore
    [Fact]
    public async Task MaterialGoneBeforeTheRound_FailsWithoutAnAiCall()
    {
        var alice = NewUser();
        var (topic, document, _) = await TopicAsync(alice);
        using var client = ClientFor(alice);
        await RequestAsync(client, topic);
        await StoreAsync(db => db.Sections.IgnoreQueryFilters().Where(section => section.DocumentId == document).ExecuteDelete());

        await WriteAsync();

        Assert.Equal(CardRequest.NoMaterial, (await StateAsync(client, topic)).FailureReason);
        Assert.Empty(AttemptsOf(document, AiAttempt.Cards));
    }

    private async Task DeleteAsync(HttpClient client, string user, Guid document, string what)
    {
        if (what == "document")
        {
            using var deleted = await client.DeleteAsync($"/documents/{document}", Cancel);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            return;
        }

        using var scope = service.Services.CreateScope();
        if (what == "goal")
        {
            await scope.ServiceProvider.GetRequiredService<IDeletedLearningGoals>().DeleteAsync(user, service.Planning.GoalOf(user), false, Cancel);
            return;
        }

        await ActivatorUtilities.CreateInstance<UserDeletedHandler>(scope.ServiceProvider).DeleteAsync(user, Cancel);
        await scope.ServiceProvider.GetRequiredService<ContentDbContext>().SaveChangesAsync(Cancel);
    }

    private async Task<(Guid Topic, Guid Document, IReadOnlyList<Section> Sections)> TopicAsync(
        string owner, bool usesTestDouble = true, DocumentOrigin origin = DocumentOrigin.Material)
    {
        var document = Document.Paste(
            owner, service.Planning.GoalOf(owner), "Photosynthese", TestTexts.Unique(Text), service.Time.GetUtcNow().UtcDateTime, usesTestDouble, origin);
        var sections = document.Split();
        await StoreAsync(db =>
        {
            db.Documents.Add(document);
            db.Sections.AddRange(sections);
        });
        var topic = Guid.NewGuid();
        service.Material.Give(owner, topic, [.. sections.Select(section => (document.Id, section.Id))]);
        return (topic, document.Id, sections);
    }

    private static async Task<StateDto> RequestAsync(HttpClient client, Guid topic)
    {
        using var response = await client.PostAsync($"/topics/{topic}/cards", null, Cancel);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StateDto>(Cancel))!;
    }

    private static async Task<StateDto> StateAsync(HttpClient client, Guid topic) =>
        (await client.GetFromJsonAsync<StateDto>($"/topics/{topic}/cards", Cancel))!;

    private static (string, int?, string?) Outcome(StateDto state) => (state.Status, state.NewCards, state.FailureReason);

    private async Task<JsonElement> AssertRefusedAsync(HttpClient client, Guid topic, HttpStatusCode status, string title)
    {
        using var response = await client.PostAsync($"/topics/{topic}/cards", null, Cancel);
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal(title, problem.GetProperty("title").GetString());
        Assert.False(Query(db => db.CardRequests.IgnoreQueryFilters().Any(request => request.TopicId == topic)));
        return problem;
    }

    private IChatClient Simulated => service.Services.GetRequiredService<TestDoubleAi>().Client;

    private CardWriter Writer(IChatClient? chat = null, IReadOnlyList<TimeSpan>? delays = null)
    {
        var writer = ActivatorUtilities.CreateInstance<CardWriter>(service.Services, chat ?? Simulated);
        writer.OutageDelays = delays ?? writer.OutageDelays;
        return writer;
    }

    private Task<int> WriteAsync(IChatClient? chat = null, IReadOnlyList<TimeSpan>? delays = null) =>
        Writer(chat is ScriptedCards { Inner: null } scripted ? scripted.Over(Simulated) : chat, delays).WriteWaitingAsync(Cancel);

    private CardRequest Stored(Guid topic) => Query(db => db.CardRequests.IgnoreQueryFilters().AsNoTracking().Single(request => request.TopicId == topic));

    private int ChargesOf(Guid topic) => Query(db => db.GenerationCharges.IgnoreQueryFilters().Count(charge => charge.TopicId == topic));

    private List<(string Purpose, Guid? TopicId)> AttemptsOf(Guid document, string purpose) =>
        Query(db => db.AiAttempts.IgnoreQueryFilters().Where(attempt => attempt.DocumentId == document && attempt.Purpose == purpose)
            .Select(attempt => new { attempt.Purpose, attempt.TopicId }).ToList())
            .ConvertAll(attempt => (attempt.Purpose, attempt.TopicId));

    private async Task<List<string>> FrontsAsync(Guid topic) =>
        [.. (await SentAsync(topic)).SelectMany(generated => generated.Items).Select(item => item.Card!.Front)];

    private async Task<List<ItemsGenerated>> SentAsync(Guid topic)
    {
        using var scope = service.Services.CreateScope();
        var subject = EventRoute.For(typeof(ItemsGenerated)).Subject;
        var payloads = await scope.ServiceProvider.GetRequiredService<ContentDbContext>().Set<OutboxMessage>()
            .Where(message => message.Subject == subject && message.Payload.Contains(topic.ToString()))
            .OrderBy(message => message.Id).Select(message => message.Payload).ToListAsync(Cancel);
        return [.. payloads.Select(payload => JsonSerializer.Deserialize<ItemsGenerated>(payload, JsonSerializerOptions.Web)!)];
    }

    private static string Cards(params string[] fronts) =>
        JsonSerializer.Serialize(new { cards = fronts.Select(front => new { front, back = $"Antwort auf {front}", section = 1 }) });

    private async Task SetPausedAsync(bool paused)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAiSwitch>().SetAsync(paused, CancellationToken.None);
    }

    private async Task SetBudgetAsync(decimal? budget)
    {
        using var scope = service.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAiBudget>().SetAsync(budget, CancellationToken.None);
    }

    private async Task StoreAsync(Action<ContentDbContext> change)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
        change(db);
        await db.SaveChangesAsync(Cancel);
    }

    private T Query<T>(Func<ContentDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ContentDbContext>());
    }

    private HttpClient ClientFor(string userId)
    {
        var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestTokens.Create(userId, claims: [new Claim("test_double", "true", ClaimValueTypes.Boolean)]));
        return client;
    }

    private static string NewUser() => $"alice-{Guid.NewGuid():N}";

    private sealed record StateDto(Guid TopicId, string Status, int? NewCards, string? FailureCode, string? FailureReason);

    // Answers the card prompts in turn, null hands on to the simulated AI
    private sealed class ScriptedCards : IChatClient
    {
        private readonly Func<int, Task<string?>> answer;

        public ScriptedCards(params string[] answers) => answer = round => Task.FromResult<string?>(answers[Math.Min(round, answers.Length - 1)]);

        public ScriptedCards(Func<int, Task<string?>> answer, IChatClient inner) => (this.answer, Inner) = (answer, inner);

        public IChatClient? Inner { get; private set; }

        public List<string> Systems { get; } = [];

        public List<string> Prompts { get; } = [];

        public ScriptedCards Over(IChatClient inner)
        {
            Inner = inner;
            return this;
        }

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            if (list[0].Text.StartsWith(ContentAi.CardsTask, StringComparison.Ordinal))
            {
                Systems.Add(list[0].Text);
                Prompts.Add(list[^1].Text);
                if (await answer(Prompts.Count - 1) is { } text)
                {
                    return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
                }
            }

            return await Inner!.GetResponseAsync(list, options, cancellationToken);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => Inner?.GetService(serviceType, serviceKey);

        public void Dispose()
        {
        }
    }

    // Fails the calls of a task, or without one everything but the cards
    private sealed class ThrowingChat(string? task, Func<Exception> error, IChatClient inner) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var cards = list[0].Text.StartsWith(ContentAi.CardsTask, StringComparison.Ordinal);
            return cards == (task is not null) ? throw error() : base.GetResponseAsync(list, options, cancellationToken);
        }
    }
}

public sealed class CardRequestFactory(MySqlTestServer mysql) : ServiceFactory(mysql)
{
    public const int GenerationsPerDay = 3;

    public TestTime Time { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Content:GenerationsPerDay", GenerationsPerDay.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Time));
    }
}