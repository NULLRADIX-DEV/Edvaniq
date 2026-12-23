using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Services.LearningEngine.Infrastructure;
using Edvaniq.Testing;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using CardRating = Edvaniq.Services.Flashcards.Contracts.CardRating;

namespace Edvaniq.Services.LearningEngine.IntegrationTests;

// CardReviewed from Flashcards leaves one learning record and moves the mastery a little (#444)
public sealed class CardReviewedTests(ServiceFactory service) : IClassFixture<ServiceFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly DateTime Now = DateTime.UtcNow;

    // A42 word for word: a card rated Gut against the easiest question answered right
    [Fact]
    public async Task GoodCard_RaisesTheMastery_LessThanTheEasiestQuestion()
    {
        var alice = NewUser("alice");
        var (withCard, withQuestion) = (Guid.NewGuid(), Guid.NewGuid());
        await IntroduceAsync(alice, withCard, withQuestion);
        Assert.Equal((50, "building"), await StandingAsync(alice, withCard));
        Assert.Equal((50, "building"), await StandingAsync(alice, withQuestion));

        await DeliverAsync(Payload(Review(alice, withCard, CardRating.Good)));
        await DeliverAsync(Payload(new AnswerRecorded(
            AnswerRecorded.CurrentVersion, alice, withQuestion, Guid.NewGuid(), null, Guid.NewGuid(), true, 1, 4200, null,
            Assessment.Contracts.Mode.Practice, Now.AddMinutes(-1))), typeof(AnswerRecorded));

        // 52.5 and 57.5 a minute later
        Assert.Equal((52, "building"), await StandingAsync(alice, withCard));
        Assert.Equal((57, "building"), await StandingAsync(alice, withQuestion));
    }

    [Theory]
    [InlineData(CardRating.Again, 47, "weakness")]
    [InlineData(CardRating.Hard, 52, "building")]
    [InlineData(CardRating.Easy, 52, "building")]
    public async Task Rating_IsStored_AndMovesTheMastery(CardRating rating, int mastery, string state)
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        await IntroduceAsync(alice, topic);
        var review = Review(alice, topic, rating);

        await DeliverAsync(Payload(review));

        var record = Assert.Single(RecordsOf(alice));
        Assert.Equal((review.AnswerId, (int?)rating), (record.AnswerId, (int?)record.Rating));
        Assert.Equal((mastery, state), await StandingAsync(alice, topic));
    }

    [Fact]
    public async Task ReviewDeliveredTwice_OrSentTwice_MovesItOnce()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        await IntroduceAsync(alice, topic);
        var payload = Payload(Review(alice, topic, CardRating.Good));
        var broker = Broker(service);
        broker.DropsDuplicates = false;
        try
        {
            var messageId = Guid.NewGuid();
            await PublishAsync(broker, payload, messageId);
            await PublishAsync(broker, payload, messageId);
            var again = await PublishAsync(broker, payload);

            // One consumer, in order: once the second event is through, so is the duplicate
            await WaitForAsync(() => InboxEntries(again) == 1, "The second event was not handled.");
            Assert.Equal(1, InboxEntries(messageId));
            Assert.Single(RecordsOf(alice));
            Assert.Equal((52, "building"), await StandingAsync(alice, topic));
        }
        finally
        {
            broker.DropsDuplicates = true;
        }
    }

    // While saving fails the message keeps coming back, nothing of it is half stored
    [Fact]
    public async Task FailingSave_LosesNoReview()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        await IntroduceAsync(alice, topic);
        var fault = new SaveFault(alice) { Active = true };
        await using var host = service.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.ConfigureDbContext<LearningEngineDbContext>(options => options.AddInterceptors(fault))));

        var messageId = await PublishAsync(Broker(host), Payload(Review(alice, topic, CardRating.Good)));
        await WaitForAsync(() => fault.Failures >= 3, "The review was not delivered again.");
        Assert.Empty(RecordsOf(alice));
        Assert.Equal(0, InboxEntries(messageId));

        fault.Active = false;

        await WaitForAsync(() => InboxEntries(messageId) == 1, "The review was lost.");
        Assert.Single(RecordsOf(alice));
        Assert.Equal((52, "building"), await StandingAsync(alice, topic));
    }

    // A newer Flashcards may send more, right or wrong is all the mastery needs
    [Fact]
    public async Task HigherVersion_WithAnUnknownFieldAndRating_IsStoredAnyway()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        await IntroduceAsync(alice, topic);
        var payload = JsonNode.Parse(Payload(Review(alice, topic, CardRating.Good)))!.AsObject();
        payload["version"] = CardReviewed.CurrentVersion + 1;
        payload["hintsUsed"] = 2;
        payload["rating"] = 9;

        await DeliverAsync(payload.ToJsonString());

        Assert.Equal(9, (int?)Assert.Single(RecordsOf(alice)).Rating);
        Assert.Equal((52, "building"), await StandingAsync(alice, topic));
    }

    // Own cards before the unit must not take "Neues Thema" out of the plan
    [Fact]
    public async Task ReviewBeforeTheUnit_LeavesTheTopicNew()
    {
        var alice = NewUser("alice");
        var topic = Guid.NewGuid();
        await DeliverAsync(Payload(Review(alice, topic, CardRating.Again)));
        Query(db =>
        {
            db.KnownTopics.Add(KnownTopic.Create(alice, topic, Guid.NewGuid(), hidden: false));
            return db.SaveChanges();
        });

        Assert.Equal((50, "new"), await StandingAsync(alice, topic));
        Assert.Single(RecordsOf(alice));
    }

    private static string NewUser(string name) => $"{name}-{Guid.NewGuid():N}";

    private static CardReviewed Review(string user, Guid topic, CardRating rating) =>
        new(CardReviewed.CurrentVersion, user, topic, Guid.NewGuid(), null, Guid.NewGuid(), rating != CardRating.Again, null, 3200, null,
            Flashcards.Contracts.Mode.Practice, Now.AddMinutes(-1), rating);

    private static string Payload<TEvent>(TEvent integrationEvent) => JsonSerializer.Serialize(integrationEvent, JsonSerializerOptions.Web);

    private static InMemoryTransport Broker(WebApplicationFactory<Program> host) => host.Services.GetRequiredService<InMemoryTransport>();

    // Topics whose unit ended an hour ago
    private async Task IntroduceAsync(string user, params Guid[] topics)
    {
        using var scope = service.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>();
        db.KnownTopics.AddRange(topics.Select(topic => KnownTopic.Create(user, topic, Guid.NewGuid(), hidden: false)));
        db.TopicIntroductions.AddRange(topics.Select(topic => TopicIntroduction.Create(user, topic, Guid.NewGuid(), Now.AddHours(-1))));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<(int Mastery, string? State)> StandingAsync(string user, Guid topic)
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(user));
        using var response = await client.GetAsync($"/mastery/{topic}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (json.RootElement.GetProperty("mastery").GetInt32(), json.RootElement.GetProperty("state").GetString());
    }

    private async Task DeliverAsync(string payload, Type? type = null)
    {
        var messageId = await PublishAsync(Broker(service), payload, type: type);
        await WaitForAsync(() => InboxEntries(messageId) == 1, "The event was not handled.");
    }

    private static async Task<Guid> PublishAsync(InMemoryTransport broker, string payload, Guid? messageId = null, Type? type = null)
    {
        var id = messageId ?? Guid.NewGuid();
        await broker.PublishAsync(
            new OutgoingMessage(EventRoute.For(type ?? typeof(CardReviewed)).Subject, id, payload, null), TestContext.Current.CancellationToken);
        return id;
    }

    private List<LearningRecord> RecordsOf(string user) =>
        Query(db => db.LearningRecords.IgnoreQueryFilters().AsNoTracking().Where(record => record.OwnerId == user).ToList());

    private int InboxEntries(Guid messageId) => Query(db => db.Set<InboxMessage>().Count(entry => entry.MessageId == messageId));

    private T Query<T>(Func<LearningEngineDbContext, T> query)
    {
        using var scope = service.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<LearningEngineDbContext>());
    }

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because);
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    // Throws on every save that would store a record of the user
    private sealed class SaveFault(string user) : SaveChangesInterceptor
    {
        private volatile bool active;
        private int failures;

        public bool Active
        {
            get => active;
            set => active = value;
        }

        public int Failures => Volatile.Read(ref failures);

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            ThrowIfActive(eventData.Context);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            ThrowIfActive(eventData.Context);
            return ValueTask.FromResult(result);
        }

        private void ThrowIfActive(DbContext? context)
        {
            if (active && context!.ChangeTracker.Entries<LearningRecord>().Any(entry => entry.Entity.OwnerId == user))
            {
                Interlocked.Increment(ref failures);
                throw new InvalidOperationException("Saving fails in this test.");
            }
        }
    }
}