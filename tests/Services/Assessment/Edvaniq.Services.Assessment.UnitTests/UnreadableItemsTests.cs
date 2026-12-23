using System.Text.Json;

using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Content.Contracts;

namespace Edvaniq.Services.Assessment.UnitTests;

// #503: the transport logs the exception of an unreadable event as it is.
public class UnreadableItemsTests
{
    private const string Marker = "Marke4711";

    [Theory]
    [InlineData("""{"userId":"alice","items":[{"itemId":"MARKER","question":{"text":"MARKER","options":["MARKER"]}}]}""")]
    [InlineData("""{"userId":"alice","items":[{"question":{"text":"MARKER"MARKER""")]
    [InlineData("""{"userId":"alice","items":[{"question":{"text":"MARKER","options":"MARKER"}}]}""")]
    [InlineData("""{"userId":"alice","items":[{"question":{"text":"MARKER","answer":"MARKER"}}]}""")]
    public void UnreadableEvent_FailsWithoutItsText(string payload)
    {
        var exception = Assert.ThrowsAny<JsonException>(
            () => JsonSerializer.Deserialize<ItemsGenerated>(payload.Replace("MARKER", Marker, StringComparison.Ordinal), EventJson.Options));

        Assert.DoesNotContain(Marker, exception.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}