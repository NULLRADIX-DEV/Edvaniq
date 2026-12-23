namespace Edvaniq.Services.Flashcards.Domain;

// LearningEngine goes by the latest time, so a flag and its release never share one.
public static class ReportTime
{
    // Past the earlier time even if the clock was set back.
    public static DateTime After(DateTime now, DateTime? earlier)
    {
        var time = Microseconds.Of(now);
        return earlier is null || time > earlier ? time : Microseconds.Of(earlier.Value).AddMicroseconds(1);
    }
}