using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Content.Contracts;
using Edvaniq.Services.Knowledge.Contracts;
using Edvaniq.Services.Knowledge.Infrastructure;
using Edvaniq.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Knowledge.IntegrationTests;

// DocumentDeleted takes the document's sections away, and the topics left without any. A topic another document brought
// too stays with that document's sections. Other users keep everything, a second delivery changes nothing, and an
// analysis of the deleted document that comes late brings nothing back.
public sealed class DocumentDeletionTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-DocumentDeletedHandler";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly string Changed = EventRoute.For(typeof(TopicsChanged)).Subject;

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    [Fact]
    public async Task DeletedDocument_TakesItsSectionsAndItsOwnTopics_TheSharedTopicStays()
    {
        var alice = NewUser("alice");
        var goal = Guid.NewGuid();
        var deleted = Analysis(alice, goal, ("Photosynthese", null), ("Lichtreaktion", 0), ("Zellatmung", null));
        var kept = Analysis(alice, goal, ("Zellatmung", null), ("Genetik", null));
        await DeliverAsync(deleted);
        await DeliverAsync(kept);
        var before = Events(alice).Count;
        var gone = new[] { IdOf(alice, "Photosynthese"), IdOf(alice, "Lichtreaktion") };

        await DeliverAsync(new DocumentDeleted(alice, deleted.DocumentId, goal));

        Assert.Equal(["Genetik", "Zellatmung"], Query(db => db.Topics.IgnoreQueryFilters().Where(topic => topic.OwnerId == alice).Select(topic => topic.Name).OrderBy(name => name).ToList()));
        Assert.Equal(0, Query(db => db.TopicSections.IgnoreQueryFilters().Count(section => section.DocumentId == deleted.DocumentId)));
        Assert.Equal(0, Query(db => db.Topics.IgnoreQueryFilters().Count(topic =>
            topic.DocumentId == deleted.DocumentId && !db.TopicSections.IgnoreQueryFilters().Any(section => section.TopicId == topic.Id))));
        Assert.Equal(2, Query(db => db.TopicSections.IgnoreQueryFilters().Count(section => section.DocumentId == kept.DocumentId)));
        var changes = Events(alice);
        Assert.Equal(before + 1, changes.Count);
        Assert.Equal(goal, changes[^1].LearningGoalId);
        Assert.Equal(2, changes[^1].TopicIds.Count);

        // #541: only what is gone for good, so not the shared topic. Own cards stay.
        Assert.Equal(gone.Order(), changes[^1].DeletedTopics!.Select(topic => topic.TopicId).Order());
        Assert.All(changes[^1].DeletedTopics!, topic => Assert.False(topic.DeleteOwnCards));
        Assert.All(changes[..^1], changed => Assert.Empty(changed.DeletedTopics!));

        // #380: Zellatmung had a section in both documents, now only that of the one kept.
        var zellatmung = IdOf(alice, "Zellatmung");
        Assert.Equal(2, changes[before - 1].Topics!.Single(facts => facts.TopicId == zellatmung).Sections);
        Assert.Equal([1, 1], changes[^1].Topics!.Select(facts => facts.Sections));
    }

    // #540: Knowledge names the topics, so it passes the user's choice on
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public async Task OwnCards_GoOnlyOnRequest(bool? choice, bool expected)
    {
        var alice = NewUser("alice");
        var analysis = Analysis(alice, Guid.NewGuid(), ("Photosynthese", null));
        await DeliverAsync(analysis);

        await DeliverAsync(new DocumentDeleted(alice, analysis.DocumentId, analysis.LearningGoalId, choice));

        Assert.Equal(expected, Assert.Single(Events(alice)[^1].DeletedTopics!).DeleteOwnCards);

        // The first choice stands
        var announced = Events(alice).Count;
        await DeliverAsync(new DocumentDeleted(alice, analysis.DocumentId, analysis.LearningGoalId, !expected));
        Assert.Equal(announced, Events(alice).Count);
    }

    // Sent before #540, the field isn't there at all
    [Fact]
    public async Task OldMessageWithoutTheChoice_KeepsOwnCards()
    {
        var alice = NewUser("alice");
        var analysis = Analysis(alice, Guid.NewGuid(), ("Photosynthese", null));
        await DeliverAsync(analysis);
        var messageId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { userId = alice, documentId = analysis.DocumentId, learningGoalId = analysis.LearningGoalId });

        await Broker.PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(DocumentDeleted)).Subject, messageId, payload, null), TestContext.Current.CancellationToken);

        await WaitForAsync(() => InboxEntries(messageId) == 1, "The deletion was not handled.");
        Assert.False(Assert.Single(Events(alice)[^1].DeletedTopics!).DeleteOwnCards);
    }

    private Guid IdOf(string user, string name) =>
        Query(db => db.Topics.IgnoreQueryFilters().Single(topic => topic.OwnerId == user && topic.Name == name).Id);

    [Fact]
    public async Task OtherUsersAndDocuments_KeepTheirTopics()
    {
        var alice = NewUser("alice");
        var bob = NewUser("bob");
        var deleted = Analysis(alice, Guid.NewGuid(), ("Photosynthese", null));
        var other = Analysis(alice, Guid.NewGuid(), ("Algebra", null));
        var ofBob = Analysis(bob, Guid.NewGuid(), ("Photosynthese", null)) with { DocumentId = deleted.DocumentId };
        await DeliverAsync(deleted);
        await DeliverAsync(other);
        await DeliverAsync(ofBob);

        await DeliverAsync(new DocumentDeleted(alice, deleted.DocumentId, deleted.LearningGoalId));

        Assert.Equal((1, 1), Rows(alice));
        Assert.Equal((1, 1), Rows(bob));
    }

    // The same message twice, and the same event under a new id: the state and the topics announced stay as after the first.
    [Fact]
    public async Task DeletionDeliveredTwice_OrSentTwice_ChangesNothingMore()
    {
        var alice = NewUser("alice");
        var analysis = Analysis(alice, Guid.NewGuid(), ("Photosynthese", null), ("Lichtreaktion", 0));
        await DeliverAsync(analysis);
        var deletion = new DocumentDeleted(alice, analysis.DocumentId, analysis.LearningGoalId);
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await PublishAsync(deletion, messageId);
            await WaitForAsync(() => InboxEntries(messageId) == 1, "The deletion was not handled.");
            var announced = Events(alice).Count;
            await PublishAsync(deletion, messageId);
            var again = await PublishAsync(deletion);

            await WaitForAsync(() => InboxEntries(again) == 1, "The second deletion was not handled.");
            Assert.Equal(1, InboxEntries(messageId));
            Assert.Equal((0, 0), Rows(alice));
            Assert.Equal(announced, Events(alice).Count);
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    // DocumentDeleted overtook the analysis on its own consumer.
    [Fact]
    public async Task AnalysisAfterTheDeletion_BringsNothingBack()
    {
        var alice = NewUser("alice");
        var analysis = Analysis(alice, Guid.NewGuid(), ("Photosynthese", null));

        await DeliverAsync(new DocumentDeleted(alice, analysis.DocumentId, analysis.LearningGoalId));
        await DeliverAsync(analysis);

        Assert.Equal((0, 0), Rows(alice));
        Assert.Empty(Events(alice));
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    // One section per topic, a parent is the index of an earlier topic.
    private static DocumentAnalyzed Analysis(string user, Guid goal, params (string Name, int? Parent)[] topics) =>
        new(user, Guid.NewGuid(), [.. topics.Select(topic => new TopicSuggestion(topic.Name, topic.Parent, [Guid.NewGuid()]))], goal);

    private async Task DeliverAsync<T>(T integrationEvent)
    {
        var messageId = await PublishAsync(integrationEvent);
        await WaitForAsync(() => Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId)) == 1, $"The {typeof(T).Name} was not handled.");
    }

    // Like Content's dispatcher would.
    private async Task<Guid> PublishAsync<T>(T integrationEvent, Guid? messageId = null)
    {
        var id = messageId ?? Guid.NewGuid();
        var payload = JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web);
        await Broker.PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(T)).Subject, id, payload, null),
            TestContext.Current.CancellationToken);
        return id;
    }

    private List<TopicsChanged> Events(string user) =>
        [.. Query(db => db.Set<OutboxMessage>().Where(message => message.Subject == Changed).OrderBy(message => message.Id).ToList())
            .Select(message => JsonSerializer.Deserialize<TopicsChanged>(message.Payload, JsonSerializerOptions.Web)!)
            .Where(changed => changed.UserId == user)];

    private (int Topics, int Sections) Rows(string user) =>
        (Query(db => db.Topics.IgnoreQueryFilters().Count(topic => topic.OwnerId == user)),
         Query(db => db.TopicSections.IgnoreQueryFilters().Count(section => section.OwnerId == user)));

    private int InboxEntries(Guid messageId) =>
        Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId && entry.Consumer == Consumer));

    private T Query<T>(Func<KnowledgeDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>());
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