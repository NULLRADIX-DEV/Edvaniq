using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Identity.Contracts;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// UserDeleted removes all of the user's learning records and nobody else's.
public sealed class UserDeletionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-UserDeletedHandler";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    [Fact]
    public async Task DeletedUser_LosesAllTheirData_OthersKeepTheirs()
    {
        var alice = NewUser("alice");
        var bob = NewUser("bob");
        await service.AddRecordAsync(alice);
        await service.AddRecordAsync(alice);
        await service.AddRecordAsync(bob);

        var messageId = await DeleteAsync(alice);

        await WaitForAsync(() => InboxEntries(messageId) == 1, "The deletion was not handled.");
        Assert.Equal(0, ItemsOf(alice));
        Assert.Equal(1, ItemsOf(bob));
    }

    // Every table with an owner holds rows of both users. A new table without a seed here fails before the deletion.
    [Fact]
    public async Task DeletedUser_HasNoRowInAnyTable_OthersKeepTheirs()
    {
        var alice = NewUser("alice");
        var bob = NewUser("bob");
        await SeedEveryTableAsync(alice);
        await SeedEveryTableAsync(bob);
        Assert.Empty(OwnedRows.Unseeded(Query(db => OwnedRows.Of(db, alice))));
        var ofBob = Query(db => OwnedRows.Of(db, bob));

        var messageId = await DeleteAsync(alice);

        await WaitForAsync(() => InboxEntries(messageId) == 1, "The deletion was not handled.");
        Assert.All(Query(db => OwnedRows.Of(db, alice)), table => Assert.Equal(0, table.Value));
        Assert.Equal(ofBob, Query(db => OwnedRows.Of(db, bob)));
    }

    // #573: the export holds every row of the user and none of anybody else.
    [Fact]
    public async Task Export_HoldsEveryTableOfTheUser_AndNothingOfOthers()
    {
        var alice = NewUser("alice");
        var bob = NewUser("bob");
        await SeedEveryTableAsync(alice);
        await SeedEveryTableAsync(bob);

        var export = UserExport.Of(service.Services, alice);

        var ofAlice = Query(db => OwnedRows.Of(db, alice));
        Assert.Empty(OwnedRows.Unseeded(ofAlice));
        Assert.Equal(ofAlice, export.Rows);
        Assert.Equal([alice], export.Owners);
        Assert.DoesNotContain(bob, export.Json + export.Html, StringComparison.OrdinalIgnoreCase);
    }

    private async Task SeedEveryTableAsync(string user)
    {
        var record = await service.AddRecordAsync(user);
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.KnownTopics.Add(KnownTopic.Create(user, record.TopicId, Guid.Empty, hidden: false));
        db.TopicsSnapshots.Add(TopicsSnapshot.Create(user, Guid.Empty, Seed.Now));
        db.TopicIntroductions.Add(TopicIntroduction.Create(user, record.TopicId, Guid.NewGuid(), Seed.Now));
        db.MasteryCarries.Add(MasteryCarry.Fold(null, user, record.TopicId, [record], null));
        db.FlaggedItems.Add(FlaggedItem.Create(user, record.ItemId, record.TopicId, Seed.Now));
        db.DeletedTopics.Add(DeletedTopic.Of(user, Guid.NewGuid(), DateTime.UtcNow));
        db.SelfAssessments.Add(SelfAssessment.Create(user, record.TopicId, 4, Seed.Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // Every other event this service listens to, once the user is gone
    [Fact]
    public async Task LateEvents_OfADeletedUser_CreateNothing()
    {
        var alice = NewUser("alice");
        var (goal, topic, item, at) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);
        var deletion = await DeleteAsync(alice);
        await WaitForAsync(() => InboxEntries(deletion) == 1, "The deletion was not handled.");

        List<Guid> late =
        [
            await PublishAsync(new Knowledge.Contracts.TopicsChanged(
                alice, goal, at, [topic], [], DeletedTopics: [new Knowledge.Contracts.DeletedTopic(Guid.NewGuid(), false)])),
            await PublishAsync(new Assessment.Contracts.AnswerRecorded(
                1, alice, topic, item, null, Guid.NewGuid(), true, 2, 900, null, Assessment.Contracts.Mode.Practice, at)),
            await PublishAsync(new Flashcards.Contracts.CardReviewed(
                1, alice, topic, item, null, Guid.NewGuid(), true, null, 900, null,
                Flashcards.Contracts.Mode.Practice, at, Flashcards.Contracts.CardRating.Good)),
            await PublishAsync(new Assessment.Contracts.ItemFlagged(alice, item, topic, at)),
            await PublishAsync(new Flashcards.Contracts.ItemFlagged(alice, item, topic, at)),
            await PublishAsync(new Planning.Contracts.SessionCompleted(alice, Guid.NewGuid(), at, true, [topic])),
        ];

        await WaitForAsync(
            () => Query(db => db.Set<InboxMessage>().Count(entry => late.Contains(entry.MessageId))) == late.Count,
            "Not every late event was confirmed.");
        Assert.All(Query(db => OwnedRows.Of(db, alice)), table => Assert.Equal(0, table.Value));
    }

    // "Alice" and "alice" are two users, deleting one keeps the data of the other.
    [Fact]
    public async Task DeletedUser_KeepsTheDataOfTheSameNameInOtherCase()
    {
        var id = Guid.NewGuid().ToString("N");
        var lower = $"alice-{id}";
        var upper = $"Alice-{id}";
        await service.AddRecordAsync(lower);
        await service.AddRecordAsync(upper);

        var messageId = await DeleteAsync(upper);

        await WaitForAsync(() => InboxEntries(messageId) == 1, "The deletion was not handled.");
        Assert.Equal(0, ItemsOf(upper));
        Assert.Equal(1, ItemsOf(lower));
    }

    // A redelivery and a second deletion of the same user both do nothing.
    [Fact]
    public async Task DeletionDeliveredTwice_OrSentTwice_DoesNoHarm()
    {
        var alice = NewUser("alice");
        var bob = NewUser("bob");
        await service.AddRecordAsync(alice);
        await service.AddRecordAsync(bob);
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await DeleteAsync(alice, messageId);
            await DeleteAsync(alice, messageId);
            var again = await DeleteAsync(alice);

            // One consumer, in order: once the second deletion is through, so is the duplicate.
            await WaitForAsync(() => InboxEntries(again) == 1, "The second deletion was not handled.");
            Assert.Equal(1, InboxEntries(messageId));
            Assert.Equal(0, ItemsOf(alice));
            Assert.Equal(1, ItemsOf(bob));
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    // Proof per service: the inbox entry and a log line after the commit with the deleting request's TraceId.
    [Fact]
    public async Task Deletion_IsTraceable_ByItsInboxEntryAndALogLineWithTheTraceIdOfTheRequest()
    {
        var alice = NewUser("alice");
        await service.AddRecordAsync(alice);
        var traceId = ActivityTraceId.CreateRandom().ToHexString();

        var messageId = await DeleteAsync(alice, traceParent: $"00-{traceId}-{ActivitySpanId.CreateRandom().ToHexString()}-01");

        await WaitForAsync(
            () => service.Logs.Entries.Any(entry => entry.Message == $"Consumer {Consumer} has handled message {messageId}" && entry.TraceId == traceId),
            "No log line says with the TraceId of the request that the deletion was handled.");
        Assert.Equal(1, InboxEntries(messageId));
        Assert.Contains(service.Logs.Entries, entry => entry.Message == "Rows of a deleted user to remove: 1" && entry.TraceId == traceId);
    }

    // #953: once the deletion is through, a token issued before it is turned away like an invalid one. Others still work.
    [Fact]
    public async Task TokenOfADeletedUser_IsRejected_OthersStillWork()
    {
        var alice = NewUser("alice");
        var bob = NewUser("bob");
        Assert.Equal(HttpStatusCode.OK, await MeAsync(alice));

        var messageId = await DeleteAsync(alice);

        await WaitForAsync(() => InboxEntries(messageId) == 1, "The deletion was not handled.");
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(alice));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(bob));
    }

    private async Task<HttpStatusCode> MeAsync(string user)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.GetAsync("/me", TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    // Like Identity's dispatcher would.
    private async Task<Guid> DeleteAsync(string user, Guid? messageId = null, string? traceParent = null)
    {
        var id = messageId ?? Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new UserDeleted(user), JsonSerializerOptions.Web);
        await Broker.PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(UserDeleted)).Subject, id, payload, traceParent),
            TestContext.Current.CancellationToken);
        return id;
    }

    private async Task<Guid> PublishAsync<TEvent>(TEvent integrationEvent) where TEvent : notnull
    {
        var id = Guid.NewGuid();
        await Broker.PublishAsync(
            new OutgoingMessage(
                EventRoute.For(typeof(TEvent)).Subject, id, JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web), null),
            TestContext.Current.CancellationToken);
        return id;
    }

    private int ItemsOf(string user) =>
        Query(db => db.LearningRecords.IgnoreQueryFilters().Count(item => item.OwnerId == user));

    private int InboxEntries(Guid messageId) =>
        Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId && entry.Consumer == Consumer));

    private T Query<T>(Func<LearningEngineDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>());
    }

    // The consumer runs in the background.
    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because);
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}