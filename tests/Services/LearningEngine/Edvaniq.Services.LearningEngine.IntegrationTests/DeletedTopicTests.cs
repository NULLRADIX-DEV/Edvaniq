using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Services.Planning.Contracts;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using DeletedTopic = Edvaniq.Services.LearningEngine.Domain.DeletedTopic;
using Mode = Edvaniq.Services.LearningEngine.Domain.Mode;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// #543: the learning state goes with a topic Knowledge names as deleted, and with nothing less
public sealed class DeletedTopicTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly DateTime First = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private readonly string alice = NewUser("alice");

    private readonly Guid goal = Guid.NewGuid();

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DeletedTopic_LosesItsLearningState_OthersKeepTheirs()
    {
        var (gone, kept, ofBob) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var bob = NewUser("bob");
        await LearnAsync(alice, gone);
        await LearnAsync(alice, kept);
        await LearnAsync(bob, ofBob);

        await DeliverAsync(State(First, [kept], deleted: [gone]));

        Assert.Equal(Nothing, StateOf(alice, gone));
        Assert.Equal(Everything, StateOf(alice, kept));
        Assert.Equal(Everything, StateOf(bob, ofBob));
        Assert.Equal(HttpStatusCode.NotFound, await MasteryAsync(gone));
        Assert.Equal(HttpStatusCode.OK, await MasteryAsync(kept));
        Assert.Equal([gone], Remembered(alice));
    }

    [Fact]
    public async Task DeletedGoal_TakesTheStateOfAllItsTopics()
    {
        var (first, second, elsewhere) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await LearnAsync(alice, first);
        await LearnAsync(alice, second);
        await LearnAsync(alice, elsewhere, Guid.NewGuid());

        await DeliverAsync(State(First, [], deleted: [first, second]));

        Assert.Equal(Nothing, StateOf(alice, first));
        Assert.Equal(Nothing, StateOf(alice, second));
        Assert.Equal(Everything, StateOf(alice, elsewhere));
    }

    [Fact]
    public async Task OutdatedState_StillDeletes_ButItsListsDoNotCount()
    {
        var (gone, kept) = (Guid.NewGuid(), Guid.NewGuid());
        await LearnAsync(alice, gone);
        await LearnAsync(alice, kept);
        await DeliverAsync(State(First, [kept]));

        await DeliverAsync(State(First.AddSeconds(-1), [], deleted: [gone]));

        Assert.Equal(Nothing, StateOf(alice, gone));
        Assert.Equal(Everything, StateOf(alice, kept));
    }

    [Fact]
    public async Task DeletionDeliveredTwice_OrSentTwice_ChangesNothingMore()
    {
        var (gone, kept) = (Guid.NewGuid(), Guid.NewGuid());
        await LearnAsync(alice, gone);
        await LearnAsync(alice, kept);
        var deletion = State(First, [kept], deleted: [gone]);
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = await DeliverAsync(deletion);
            var remembered = Query(db => db.DeletedTopics.IgnoreQueryFilters().Single(topic => topic.OwnerId == alice).DeletedAt);
            await PublishAsync(deletion, messageId);
            await DeliverAsync(deletion);

            Assert.Equal(1, InboxEntries(messageId));
            Assert.Equal(Nothing, StateOf(alice, gone));
            Assert.Equal(Everything, StateOf(alice, kept));
            Assert.Equal(remembered, Query(db => db.DeletedTopics.IgnoreQueryFilters().Single(topic => topic.OwnerId == alice).DeletedAt));
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    [Fact]
    public async Task DeletionNamingAnotherUsersTopic_LeavesItAlone()
    {
        var topic = Guid.NewGuid();
        await LearnAsync(alice, topic);

        await DeliverAsync(State(First, [], deleted: [topic]) with { UserId = NewUser("bob") });

        Assert.Equal(Everything, StateOf(alice, topic));
        Assert.Empty(Remembered(alice));
    }

    // Knowledge restored to an older state, or a sender from before the field
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TopicOnlyMissing_KeepsItsState(bool emptyList)
    {
        var topic = Guid.NewGuid();
        await LearnAsync(alice, topic);
        await DeliverAsync(State(First, [topic]));

        await DeliverAsync(State(First.AddSeconds(1), []) with { DeletedTopics = emptyList ? [] : null });

        Assert.Equal(Everything with { Known = 0 }, StateOf(alice, topic));
        await DeliverAsync(State(First.AddSeconds(2), [topic]));
        Assert.Equal(Everything, StateOf(alice, topic));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovedTopic_KeepsItsState_WhicheverGoalComesFirst(bool oldGoalFirst)
    {
        var topic = Guid.NewGuid();
        await LearnAsync(alice, topic);
        await DeliverAsync(State(First, [topic]));
        var left = State(First.AddSeconds(1), [], deleted: []);
        var joined = State(First.AddSeconds(1), [topic], deleted: []) with { LearningGoalId = Guid.NewGuid() };

        await DeliverAsync(oldGoalFirst ? left : joined);
        await DeliverAsync(oldGoalFirst ? joined : left);

        Assert.Equal(Everything, StateOf(alice, topic));
    }

    [Fact]
    public async Task HiddenTopic_KeepsItsState()
    {
        var topic = Guid.NewGuid();
        await LearnAsync(alice, topic);

        await DeliverAsync(State(First, [], deleted: []) with { HiddenTopicIds = [topic] });

        Assert.Equal(Everything, StateOf(alice, topic));
    }

    [Fact]
    public async Task LateEvents_OfADeletedTopic_CreateNothing()
    {
        var topic = Guid.NewGuid();
        await DeliverAsync(State(First, [], deleted: [topic]));

        await DeliverAsync(Answer(topic, Guid.NewGuid()));
        await DeliverAsync(Review(topic, Guid.NewGuid()));
        await DeliverAsync(new SessionCompleted(alice, Guid.NewGuid(), First, true, [topic]));
        await DeliverAsync(new Assessment.Contracts.ItemFlagged(alice, Guid.NewGuid(), topic, First));
        await DeliverAsync(new Flashcards.Contracts.ItemFlagged(alice, Guid.NewGuid(), topic, First));
        await ReleaseAsync(Guid.NewGuid(), topic);
        await DeliverAsync(State(First, [topic]) with { LearningGoalId = Guid.NewGuid() });

        Assert.Equal(Nothing, StateOf(alice, topic));
    }

    // The card was reported on one topic and still has answers on the other
    [Fact]
    public async Task FlagOfACardWithAnswersOnAnotherTopic_StaysUntilThatOneGoesToo()
    {
        var (first, second, card) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await DeliverAsync(State(First, [first, second]));
        await DeliverAsync(Review(second, card));
        await DeliverAsync(new Flashcards.Contracts.ItemFlagged(alice, card, first, First));

        await DeliverAsync(State(First.AddSeconds(1), [second], deleted: [first]));

        Assert.Equal(second, Assert.Single(FlagsOf(alice)).TopicId);
        Assert.Equal((50, "new"), await StandingAsync(second));

        await DeliverAsync(State(First.AddSeconds(2), [], deleted: [second]));

        Assert.Empty(FlagsOf(alice));
    }

    [Fact]
    public async Task BothTopicsOfACardDeletedAtOnce_TakeItsFlagAlong()
    {
        var (first, second, card) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await DeliverAsync(Review(second, card));
        await DeliverAsync(new Flashcards.Contracts.ItemFlagged(alice, card, first, First));

        await DeliverAsync(State(First, [], deleted: [first, second]));

        Assert.Empty(FlagsOf(alice));
    }

    [Fact]
    public async Task LateFlagAndRelease_OfACardWithAnswersOnAnotherTopic_StillCount()
    {
        var (gone, kept, card) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await DeliverAsync(State(First, [kept], deleted: [gone]));
        await DeliverAsync(Review(kept, card));
        var counted = await StandingAsync(kept);

        await DeliverAsync(new Flashcards.Contracts.ItemFlagged(alice, card, gone, First));
        Assert.Equal((50, "new"), await StandingAsync(kept));

        await ReleaseAsync(card, gone);
        Assert.Equal(counted, await StandingAsync(kept));
        Assert.Equal(kept, Assert.Single(FlagsOf(alice)).TopicId);
    }

    // Saved after the deletion by a handler that had looked before it
    [Fact]
    public async Task Sweep_RemovesWhatCameAfterwards_Once()
    {
        var (old, young) = (Guid.NewGuid(), Guid.NewGuid());
        await LearnAsync(alice, old);
        await LearnAsync(alice, young);
        await RememberAsync(old, DateTime.UtcNow - DeletedTopicSweep.SweepAfter - TimeSpan.FromSeconds(5));
        await RememberAsync(young, DateTime.UtcNow);

        await Sweep.RunOnceAsync(Cancel);

        Assert.Equal(Nothing, StateOf(alice, old));
        Assert.Equal(Everything, StateOf(alice, young));
        Assert.Equal([old], Query(db => db.DeletedTopics.IgnoreQueryFilters()
            .Where(topic => topic.OwnerId == alice && topic.Swept).Select(topic => topic.TopicId).ToList()));
    }

    [Fact]
    public async Task Sweep_ForgetsATopic_AfterThirtyDays()
    {
        var (old, recent) = (Guid.NewGuid(), Guid.NewGuid());
        await RememberAsync(old, DateTime.UtcNow.AddDays(-31));
        await RememberAsync(recent, DateTime.UtcNow.AddDays(-29));

        await Sweep.RunOnceAsync(Cancel);

        Assert.Equal([recent], Remembered(alice));
    }

    private static readonly Stored Nothing = new(0, 0, 0, 0, 0, 0);

    private static readonly Stored Everything = new(1, 1, 1, 1, 1, 1);

    private DeletedTopicSweep Sweep => service.Services.GetServices<IHostedService>().OfType<DeletedTopicSweep>().Single();

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private TopicsChanged State(DateTime changedAt, Guid[] topics, Guid[]? deleted = null) =>
        new(alice, goal, changedAt, topics, [],
            DeletedTopics: deleted?.Select(topic => new Knowledge.Contracts.DeletedTopic(topic, false)).ToList());

    private AnswerRecorded Answer(Guid topic, Guid item) =>
        new(AnswerRecorded.CurrentVersion, alice, topic, item, null, Guid.NewGuid(), true, 2, 4200, null,
            Assessment.Contracts.Mode.Practice, DateTime.UtcNow.AddMinutes(-1));

    private CardReviewed Review(Guid topic, Guid card) =>
        new(CardReviewed.CurrentVersion, alice, topic, card, null, Guid.NewGuid(), true, null, 3200, null,
            Flashcards.Contracts.Mode.Practice, DateTime.UtcNow.AddMinutes(-1), Flashcards.Contracts.CardRating.Good);

    // One row about the topic in every table that has any
    private async Task LearnAsync(string user, Guid topic, Guid? learningGoalId = null)
    {
        using var scope = service.Services.CreateScope();
        var db = DbIn(scope);
        var now = DateTime.UtcNow;
        var expired = LearningRecord.Create(
            Guid.NewGuid(), user, topic, Guid.NewGuid(), null, true, 2, 4200, null, Mode.Practice, now.AddMonths(-13));
        var record = LearningRecord.Create(
            Guid.NewGuid(), user, topic, Guid.NewGuid(), null, true, 2, 4200, null, Mode.Practice, now.AddMinutes(-1));
        db.LearningRecords.Add(record);
        db.MasteryCarries.Add(MasteryCarry.Fold(null, user, topic, [expired], null));
        db.TopicIntroductions.Add(TopicIntroduction.Create(user, topic, Guid.NewGuid(), now));
        db.KnownTopics.Add(KnownTopic.Create(user, topic, learningGoalId ?? goal, hidden: false));
        db.FlaggedItems.Add(FlaggedItem.Create(user, record.ItemId, topic, now));
        db.SelfAssessments.Add(SelfAssessment.Create(user, topic, 4, now));
        await db.SaveChangesAsync(Cancel);
    }

    private Stored StateOf(string user, Guid topic) => Query(db => new Stored(
        db.LearningRecords.IgnoreQueryFilters().Count(row => row.OwnerId == user && row.TopicId == topic),
        db.MasteryCarries.IgnoreQueryFilters().Count(row => row.OwnerId == user && row.TopicId == topic),
        db.TopicIntroductions.IgnoreQueryFilters().Count(row => row.OwnerId == user && row.TopicId == topic),
        db.KnownTopics.IgnoreQueryFilters().Count(row => row.OwnerId == user && row.TopicId == topic),
        db.FlaggedItems.IgnoreQueryFilters().Count(row => row.OwnerId == user && row.TopicId == topic),
        db.SelfAssessments.IgnoreQueryFilters().Count(row => row.OwnerId == user && row.TopicId == topic)));

    private List<FlaggedItem> FlagsOf(string user) => Query(db => db.FlaggedItems.IgnoreQueryFilters().Where(item => item.OwnerId == user).ToList());

    private List<Guid> Remembered(string user) =>
        Query(db => db.DeletedTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).Select(topic => topic.TopicId).ToList());

    private async Task RememberAsync(Guid topic, DateTime deletedAt)
    {
        using var scope = service.Services.CreateScope();
        DbIn(scope).DeletedTopics.Add(DeletedTopic.Of(alice, topic, deletedAt));
        await DbIn(scope).SaveChangesAsync(Cancel);
    }

    private Task ReleaseAsync(Guid item, Guid topic) =>
        DeliverAsync(new Flashcards.Contracts.ItemFlagged(alice, item, topic, First, First.AddHours(1)));

    private async Task<HttpStatusCode> MasteryAsync(Guid topic)
    {
        using var response = await GetAsync(topic);
        return response.StatusCode;
    }

    private async Task<(int Mastery, string? State)> StandingAsync(Guid topic)
    {
        using var response = await GetAsync(topic);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancel));
        return (json.RootElement.GetProperty("mastery").GetInt32(), json.RootElement.GetProperty("state").GetString());
    }

    private async Task<HttpResponseMessage> GetAsync(Guid topic)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(alice));
        return await client.GetAsync($"/mastery/{topic}", Cancel);
    }

    private async Task<Guid> DeliverAsync<TEvent>(TEvent integrationEvent)
        where TEvent : notnull
    {
        var messageId = await PublishAsync(integrationEvent);
        var deadline = DateTime.UtcNow + Timeout;
        while (InboxEntries(messageId) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, $"{typeof(TEvent)} was not handled.");
            await Task.Delay(100, Cancel);
        }

        return messageId;
    }

    private async Task<Guid> PublishAsync<TEvent>(TEvent integrationEvent, Guid? messageId = null)
        where TEvent : notnull
    {
        var id = messageId ?? Guid.NewGuid();
        await Broker.PublishAsync(
            new OutgoingMessage(
                EventRoute.For(typeof(TEvent)).Subject, id, JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web), null),
            Cancel);
        return id;
    }

    private int InboxEntries(Guid messageId) => Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId));

    private T Query<T>(Func<LearningEngineDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(DbIn(scope));
    }

    private static LearningEngineDbContext DbIn(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();

    private sealed record Stored(int Records, int Carries, int Introductions, int Known, int Flags, int Assessments);
}