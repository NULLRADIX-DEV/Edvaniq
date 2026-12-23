using System.Text.Json;
using System.Text.Json.Nodes;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Testing;

namespace Edvaniq.Services.Flashcards.UnitTests;

// The card review goes out exactly like the samples in tests/EventSamples
public sealed class CardReviewedContractTests
{
    private const string Event = "Flashcards.CardReviewed";

    public static TheoryData<string> Samples => [.. EventSamples.For(Event).Select(sample => sample.Name)];

    [Fact]
    public void EveryVersion_HasOneFullAndOneMinimalSample()
    {
        var samples = EventSamples.For(Event);

        Assert.Equal(
            Enumerable.Range(1, CardReviewed.CurrentVersion).SelectMany(version => new[] { (version, false), (version, true) }),
            samples.Select(sample => (sample.Version, sample.Minimal)));
        Assert.All(samples, sample => Assert.Equal(sample.Version, JsonNode.Parse(sample.Json)!["version"]!.GetValue<int>()));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Sample_IsWrittenBackUnchanged(string name)
    {
        var sample = EventSamples.For(Event).Single(candidate => candidate.Name == name);
        var shipped = JsonNode.Parse(sample.Json)!.AsObject();

        var written = Write(JsonSerializer.Deserialize<CardReviewed>(sample.Json, EventJson.Options)!);

        if (sample.Version == CardReviewed.CurrentVersion)
        {
            AssertSame(shipped, written);
            return;
        }

        // Older messages lack newer optional fields
        Assert.All(shipped, field => Assert.True(JsonNode.DeepEquals(field.Value, written[field.Key]), $"{field.Key} changed"));
        Assert.All(written.Where(field => !shipped.ContainsKey(field.Key)), field => Assert.Null(field.Value));
    }

    [Fact]
    public void ReviewBuiltInCode_IsWrittenLikeTheSample()
    {
        var review = new CardReviewed(
            CardReviewed.CurrentVersion,
            "alice",
            Guid.Parse("6f1c2a3b-0d4e-4f5a-8b6c-7d8e9f0a1b2c"),
            Guid.Parse("7a8b9c0d-1e2f-4a3b-8c4d-5e6f7a8b9c0d"),
            Guid.Parse("9e8d7c6b-5a4f-4e3d-ac2b-1a0f9e8d7c6b"),
            Guid.Parse("b1c2d3e4-f5a6-4b7c-8d9e-0f1a2b3c4d5e"),
            Correct: true,
            Difficulty: null,
            ResponseTimeMs: 3200,
            Confidence: null,
            Mode.Practice,
            new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc),
            CardRating.Good);

        var sample = EventSamples.For(Event).Single(candidate => candidate.Version == CardReviewed.CurrentVersion && !candidate.Minimal);

        AssertSame(JsonNode.Parse(sample.Json)!, Write(review));
    }

    private static JsonObject Write(CardReviewed review) =>
        JsonNode.Parse(JsonSerializer.Serialize(review, review.GetType(), EventJson.Options))!.AsObject();

    private static void AssertSame(JsonNode expected, JsonNode actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected {expected.ToJsonString()}, wrote {actual.ToJsonString()}");
}