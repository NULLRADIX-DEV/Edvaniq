namespace Edvaniq.Client.UI.Pages;

// How often and how long the topics page asks while a text is analyzed, tests set shorter times
public sealed record MaterialPolling(TimeSpan Interval, TimeSpan SlowInterval, TimeSpan SlowAfter, TimeSpan AnalysisLimit)
{
    public static readonly MaterialPolling Default = new(
        Interval: TimeSpan.FromSeconds(2),
        SlowInterval: TimeSpan.FromSeconds(5),
        SlowAfter: TimeSpan.FromMinutes(1),
        AnalysisLimit: TimeSpan.FromMinutes(10));

    public TimeSpan Wait(TimeSpan waited) => waited < SlowAfter ? Interval : SlowInterval;
}