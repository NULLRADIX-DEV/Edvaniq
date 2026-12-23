using System.Text.Json;
using System.Text.Json.Nodes;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Testing;

namespace Edvaniq.Services.Flashcards.UnitTests;

// The flag and the release go out exactly like the samples in tests/EventSamples
public sealed class ItemFlaggedContractTests
{
    private const string Event = "Flashcards.ItemFlagged";

    private static readonly DateTime FlaggedAt = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime ReleasedAt = new DateTime(2026, 12, 24, 10, 15, 30, DateTimeKind.Utc).AddMilliseconds(250);

    [Fact]
    public void Flag_IsWrittenLikeTheSample() => AssertWritten($"{Event}.v2.minimal.json", Flagged(null));

    [Fact]
    public void Release_IsWrittenLikeTheSample() => AssertWritten($"{Event}.v2.json", Flagged(ReleasedAt));

    [Fact]
    public void MessageFromBeforeReleases_IsAFlag() =>
        Assert.Equal(Flagged(null), JsonSerializer.Deserialize<ItemFlagged>(Sample($"{Event}.v1.json"), EventJson.Options));

    private static ItemFlagged Flagged(DateTime? releasedAt) => new(
        "alice",
        Guid.Parse("6a7b8c9d-0e1f-4a2b-9c3d-4e5f6a7b8c9d"),
        Guid.Parse("7b8c9d0e-1f2a-4b3c-8d4e-5f6a7b8c9d0e"),
        FlaggedAt,
        releasedAt);

    private static string Sample(string name) => EventSamples.For(Event).Single(sample => sample.Name == name).Json;

    private static void AssertWritten(string name, ItemFlagged flagged)
    {
        var written = JsonSerializer.Serialize(flagged, EventJson.Options);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Sample(name)), JsonNode.Parse(written)), $"Wrote {written}");
    }
}