using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Content.Contracts;

namespace Edvaniq.Services.Flashcards.UnitTests;

// #503: the transport logs the exception of an unreadable event as it is.
public class UnreadableItemsTests
{
    private const string Marker = "Marke4711";

    [Theory]
    [InlineData("""{"userId":"alice","items":[{"itemId":"MARKER","card":{"front":"MARKER","back":"MARKER"}}]}""")]
    [InlineData("""{"userId":"alice","items":[{"card":{"front":"MARKER"MARKER""")]
    [InlineData("""{"userId":"alice","items":[{"card":{"front":["MARKER"]}}]}""")]
    [InlineData("""{"userId":"alice","items":[{"kind":"MARKER"}]}""")]
    public void UnreadableEvent_FailsWithoutItsText(string payload)
    {
        var exception = Assert.ThrowsAny<JsonException>(
            () => JsonSerializer.Deserialize<ItemsGenerated>(payload.Replace("MARKER", Marker, StringComparison.Ordinal), EventJson.Options));

        Assert.DoesNotContain(Marker, exception.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}