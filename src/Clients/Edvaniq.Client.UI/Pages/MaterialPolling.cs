namespace Edvaniq.Client.UI.Pages;

// How often and how long the topics page asks while a text is analyzed, tests set shorter times
public sealed record MaterialPolling(TimeSpan Interval, TimeSpan SlowInterval, TimeSpan SlowAfter, TimeSpan AnalysisLimit)
{
    public static readonly MaterialPolling Default = new(
        Interval: TimeSpan.FromSeconds(2),
        SlowInterval: TimeSpan.FromSeconds(5),
        SlowAfter: TimeSpan.FromMinutes(1),
        AnalysisLimit: TimeSpan.FromMinutes(10));

    // longest wait between polls while offline
    public TimeSpan RetryCap { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan Wait(TimeSpan waited) => waited < SlowAfter ? Interval : SlowInterval;

    // doubles after each failed poll, up to the cap
    public TimeSpan Retry(TimeSpan last) =>
        last <= TimeSpan.Zero ? Interval : TimeSpan.FromTicks(Math.Min(last.Ticks * 2, RetryCap.Ticks));
}