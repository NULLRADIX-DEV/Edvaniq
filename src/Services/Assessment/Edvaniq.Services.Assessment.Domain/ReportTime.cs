namespace Edvaniq.Services.Assessment.Domain;

// LearningEngine goes by the latest time, so a flag and its release never share one
public static class ReportTime
{
    // In microseconds like the column, and past the earlier time even if the clock was set back
    public static DateTime After(DateTime now, DateTime? earlier)
    {
        var time = new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerMicrosecond), DateTimeKind.Utc);
        return time > earlier || earlier is null
            ? time
            : new DateTime(earlier.Value.Ticks + TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
    }
}