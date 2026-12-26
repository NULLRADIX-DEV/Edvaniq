namespace Edvaniq.Client.UI.Pages;

// How often and how long a page asks again, tests set shorter times
public sealed record RetryTiming(TimeSpan Interval, TimeSpan SlowInterval, TimeSpan SlowAfter, TimeSpan AnalysisLimit)
{
    public static readonly RetryTiming Default = new(
        Interval: TimeSpan.FromSeconds(2),
        SlowInterval: TimeSpan.FromSeconds(5),
        SlowAfter: TimeSpan.FromMinutes(1),
        AnalysisLimit: TimeSpan.FromMinutes(10));

    // longest wait between polls while offline
    public TimeSpan RetryCap { get; init; } = TimeSpan.FromSeconds(30);

    // #397: after this long without an answer a page stops asking by itself, the button stays
    public TimeSpan GiveUpAfter { get; init; } = TimeSpan.FromMinutes(2);

    // #402: Planning hears of a deleted topic a moment after the question pool
    public TimeSpan GoneFor { get; init; } = TimeSpan.FromSeconds(6);

    // #533: how long a page asks for the topics after a document is gone
    public TimeSpan TopicsFollowFor { get; init; } = TimeSpan.FromSeconds(15);

    // #1220: how long a deletion waits to learn whether own cards are affected
    public TimeSpan OwnCardsWithin { get; init; } = TimeSpan.FromSeconds(5);

    // #552: how long the page waits for the short test, a later answer offers nothing anymore
    public TimeSpan OfferWait { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan Wait(TimeSpan waited) => waited < SlowAfter ? Interval : SlowInterval;

    // doubles after each failed poll, up to the cap
    public TimeSpan Retry(TimeSpan last) =>
        last <= TimeSpan.Zero ? Interval : TimeSpan.FromTicks(Math.Min(last.Ticks * 2, RetryCap.Ticks));
}