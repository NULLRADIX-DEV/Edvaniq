using System.Text.Json;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Infrastructure;
using Edvaniq.Services.Knowledge.Contracts;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Services.Flashcards.IntegrationTests;

// The newest state of TopicsChanged wins, whatever arrives twice or late.
public sealed class KnownTopicTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private const string Consumer = $"{InfrastructureExtensions.ServiceKey}-TopicsChangedHandler";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTime First = new(2026, 12, 22, 9, 0, 0, 123, 456, DateTimeKind.Utc);

    private InMemoryTransport Broker => service.Services.GetRequiredService<InMemoryTransport>();

    [Fact]
    public async Task ChangedTopics_AreKnown_WithTheirStateStored()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var (shown, hidden) = (Guid.NewGuid(), Guid.NewGuid());

        var messageId = await PublishAsync(new TopicsChanged(alice, Guid.NewGuid(), First, [shown], [hidden]));

        await WaitForAsync(() => InboxEntries(messageId) == 1, "The state was not handled.");
        Assert.Equal(new[] { (shown, false), (hidden, true) }.Order(), Known(alice).Order());
        Assert.Equal(First, StateOf(alice));
    }

    [Fact]
    public async Task StateDeliveredTwice_SentTwice_OrOlder_ChangesNothing()
    {
        var alice = $"alice-{Guid.NewGuid():N}";
        var goal = Guid.NewGuid();
        var (kept, added) = (Guid.NewGuid(), Guid.NewGuid());
        await PublishAsync(new TopicsChanged(alice, goal, First, [kept], []));
        var newer = new TopicsChanged(alice, goal, First.AddSeconds(1), [kept, added], []);
        Broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await PublishAsync(newer, messageId);
            await PublishAsync(newer, messageId);
            await PublishAsync(newer);
            var older = await PublishAsync(new TopicsChanged(alice, goal, First, [Guid.NewGuid()], []));

            // One consumer handles them in order, the older state comes last.
            await WaitForAsync(() => InboxEntries(older) == 1, "The older state was not handled.");
            Assert.Equal(1, InboxEntries(messageId));
            Assert.Equal(new[] { (kept, false), (added, false) }.Order(), Known(alice).Order());
            Assert.Equal(First.AddSeconds(1), StateOf(alice));
        }
        finally
        {
            Broker.DropsDuplicates = true;
        }
    }

    private async Task<Guid> PublishAsync(TopicsChanged changed, Guid? messageId = null)
    {
        var id = messageId ?? Guid.NewGuid();
        await Broker.PublishAsync(
            new OutgoingMessage(EventRoute.For(typeof(TopicsChanged)).Subject, id, JsonSerializer.Serialize(changed, JsonSerializerOptions.Web), null),
            TestContext.Current.CancellationToken);
        return id;
    }

    private List<(Guid TopicId, bool Hidden)> Known(string user) =>
        [.. Query(db => db.KnownTopics.IgnoreQueryFilters().Where(topic => topic.OwnerId == user).ToList()).Select(topic => (topic.TopicId, topic.Hidden))];

    private DateTime StateOf(string user) =>
        Query(db => db.TopicsSnapshots.IgnoreQueryFilters().Single(snapshot => snapshot.OwnerId == user).ChangedAt);

    private int InboxEntries(Guid messageId) =>
        Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId && entry.Consumer == Consumer));

    private T Query<T>(Func<FlashcardsDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<FlashcardsDbContext>());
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