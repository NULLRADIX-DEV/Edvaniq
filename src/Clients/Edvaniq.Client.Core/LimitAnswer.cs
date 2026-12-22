namespace Edvaniq.Client.Core;

// A 429 with the sentence for the user and the time until the next try.
internal static class LimitAnswer
{
    private static readonly TimeSpan Unnamed = TimeSpan.FromSeconds(10);

    // The limits count per minute, a longer wait would only stall a page.
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);

    public static async Task<CallOutcome<T>> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        new(
            CallResult.Limited,
            Messages: await ProblemTitle.ReadAsync(response, cancellationToken) is { } sentence ? [sentence] : [],
            RetryAfter: response.Headers.RetryAfter?.Delta is { } wait && wait > TimeSpan.Zero ? TimeSpan.FromTicks(Math.Min(wait.Ticks, Longest.Ticks)) : Unnamed);
}