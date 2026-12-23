using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.LearningEngine.Application;
using Edvaniq.Services.LearningEngine.Domain;
using Edvaniq.Testing;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.LearningEngine.UnitTests;

// Every rating of a card becomes one learning record that knows it's a card
public sealed class CardReviewedHandlerTests
{
    private const string Event = "Flashcards.CardReviewed";

    private readonly TestLogs logs = new();

    public static TheoryData<string, bool> Samples =>
        [.. EventSamples.For(Event).SelectMany(sample => new[] { (sample.Name, false), (sample.Name, true) })];

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task Sample_BecomesTheRecordItDescribes(string name, bool fromANewerSender)
    {
        var message = JsonNode.Parse(EventSamples.For(Event).Single(sample => sample.Name == name).Json)!.AsObject();
        if (fromANewerSender)
        {
            message["version"] = CardReviewed.CurrentVersion + 1;
            message["addedLater"] = JsonValue.Create("a field this receiver doesn't know");
        }

        var records = new FakeRecords();
        await HandleAsync(records, JsonSerializer.Deserialize<CardReviewed>(message.ToJsonString(), EventJson.Options)!);

        var record = Assert.Single(records.Added);
        Guid? session = message["sessionId"] is { } sent ? Guid.Parse(sent.GetValue<string>()) : null;
        Assert.Equal(
            (Id("answerId"), Text("userId"), Id("topicId"), Id("itemId"), session, message["correct"]!.GetValue<bool>()),
            (record.AnswerId, record.OwnerId, record.TopicId, record.ItemId, record.SessionId, record.Correct));
        Assert.Equal(
            ((int?)null, message["responseTimeMs"]!.GetValue<int>(), (int?)null, Domain.Mode.Practice),
            (record.Difficulty, record.ResponseTimeMs, record.Confidence, record.Source));
        Assert.Equal((Domain.CardRating)message["rating"]!.GetValue<int>(), record.Rating);
        Assert.True(record.IsCard);
        Assert.Equal(DateTime.Parse(Text("answeredAt"), CultureInfo.InvariantCulture).ToUniversalTime(), record.AnsweredAt);

        string Text(string field) => message[field]!.GetValue<string>();
        Guid Id(string field) => Guid.Parse(Text(field));
    }

    [Fact]
    public void Samples_AreAFullAndAMinimalOne() =>
        Assert.Equal([(1, false), (1, true)], EventSamples.For(Event).Select(sample => (sample.Version, sample.Minimal)));

    [Fact]
    public async Task KnownReview_AddsNothing()
    {
        var records = new FakeRecords { Exists = true };

        await HandleAsync(records, Review());

        Assert.Empty(records.Added);
    }

    [Fact]
    public async Task ReviewOnATopicNotKnownYet_IsKept_AndLoggedWithoutTheUser()
    {
        var records = new FakeRecords { TopicKnown = false };
        var review = Review();

        await HandleAsync(records, review);

        Assert.Single(records.Added);
        var line = Assert.Single(logs.Entries).Message;
        Assert.Contains(review.AnswerId.ToString(), line, StringComparison.Ordinal);
        Assert.Contains(review.TopicId.ToString(), line, StringComparison.Ordinal);
        Assert.Empty(logs.Containing(review.UserId));
    }

    [Fact]
    public async Task ReviewOnADeletedTopic_IsDropped()
    {
        var records = new FakeRecords();
        var review = Review();

        await HandleAsync(records, review, review.TopicId);

        Assert.Empty(records.Added);
        Assert.Equal("DeletedTopicSkipped", Assert.Single(logs.Entries).EventName);
    }

    // The numbers go over the broker, both sides must agree on every one
    [Fact]
    public void RatingsAndModes_HaveTheSameNamesAndNumbers()
    {
        static IEnumerable<(string, int)> Values<T>() where T : struct, Enum =>
            Enum.GetValues<T>().Select(value => (value.ToString(), Convert.ToInt32(value, CultureInfo.InvariantCulture)));

        Assert.Equal(Values<Flashcards.Contracts.CardRating>(), Values<Domain.CardRating>());
        Assert.Equal(Values<Flashcards.Contracts.Mode>(), Values<Domain.Mode>());
    }

    private static CardReviewed Review() =>
        new(CardReviewed.CurrentVersion, $"alice-{Guid.NewGuid():N}", Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), true, null, 900, null,
            Flashcards.Contracts.Mode.Practice, new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc), Flashcards.Contracts.CardRating.Good);

    private async Task HandleAsync(FakeRecords records, CardReviewed review, params Guid[] deletedTopics)
    {
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        await new CardReviewedHandler(records, new FakeDeletedTopics(deletedTopics), factory.CreateLogger<CardReviewedHandler>()).HandleAsync(review, TestContext.Current.CancellationToken);
    }

    private sealed class FakeRecords : ILearningRecords
    {
        public bool Exists { get; init; }

        public bool TopicKnown { get; init; } = true;

        public List<LearningRecord> Added { get; } = [];

        public Task<bool> ExistsAsync(Guid answerId, CancellationToken cancellationToken) => Task.FromResult(Exists);

        public Task<bool> IsTopicKnownAsync(string ownerId, Guid topicId, CancellationToken cancellationToken) => Task.FromResult(TopicKnown);

        public void Add(LearningRecord record) => Added.Add(record);
    }
}