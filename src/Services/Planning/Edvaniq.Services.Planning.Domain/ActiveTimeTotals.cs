using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Planning.Domain;

// the active time of a user over all sessions, docs/spec/glossary.md#aktive-lernzeit
public sealed record ActiveTimeTotals(int TodaySeconds, int WeekSeconds)
{
    // a week can last an hour longer than seven days
    public static readonly TimeSpan LongestWeek = TimeSpan.FromDays(8);

    public static ActiveTimeTotals Of(IEnumerable<ActiveTimeShare> shares, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(shares);

        var today = StudyDay.Of(utcNow);
        var week = ActivePeriod.WeekStart(today);
        long todayMilliseconds = 0;
        long weekMilliseconds = 0;
        foreach (var share in shares)
        {
            var day = StudyDay.Of(share.LastActivityAt);
            todayMilliseconds += day == today ? share.Active.DayMilliseconds : 0;
            weekMilliseconds += ActivePeriod.WeekStart(day) == week ? share.Active.WeekMilliseconds : 0;
        }

        return new ActiveTimeTotals((int)(todayMilliseconds / 1000), (int)(weekMilliseconds / 1000));
    }
}

public sealed record ActiveTimeShare(DateTime LastActivityAt, ActivePeriod Active);