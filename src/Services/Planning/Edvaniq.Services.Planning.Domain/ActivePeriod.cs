using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.Domain;

// the active time of a session on the study day and in the week of its last signal
public readonly record struct ActivePeriod(long DayMilliseconds, long WeekMilliseconds)
{
    // a gap across 04:00 is split there
    public ActivePeriod Next(DateTime last, DateTime now)
    {
        var (lastDay, day) = (StudyDay.Of(last), StudyDay.Of(now));
        var gap = ActiveTime.Between(last, now);
        if (day == lastDay)
        {
            return new ActivePeriod(DayMilliseconds + Whole(gap), WeekMilliseconds + Whole(gap));
        }

        var sinceStart = gap == TimeSpan.Zero ? 0 : Whole(now - StudyDay.NextStartUtc(last));
        return new ActivePeriod(sinceStart, WeekStart(day) == WeekStart(lastDay) ? WeekMilliseconds + Whole(gap) : sinceStart);
    }

    // the Monday of the week
    public static DateOnly WeekStart(DateOnly studyDay) => studyDay.AddDays(-(((int)studyDay.DayOfWeek + 6) % 7));

    private static long Whole(TimeSpan time) => (long)time.TotalMilliseconds;
}