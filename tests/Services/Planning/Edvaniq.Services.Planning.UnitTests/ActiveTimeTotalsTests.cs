using System.Globalization;

using Edvaniq.Services.Planning.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

// #565: today and this week, the day starts at 04:00 in Berlin and the week on Monday
public class ActiveTimeTotalsTests
{
    private static readonly Guid Goal = new("00000000-0000-0000-0000-0000000000a0");

    [Fact]
    public void NoSessions_GiveZero() => Assert.Equal(new ActiveTimeTotals(0, 0), ActiveTimeTotals.Of([], Utc("2026-11-18T10:00:00Z")));

    // 03:59 in Berlin is 02:59 UTC in winter and 01:59 UTC in summer
    [Theory]
    [InlineData("2026-11-18T02:50:00Z", "2026-11-18T02:59:00Z", 120, 120)]
    [InlineData("2026-11-18T02:50:00Z", "2026-11-18T03:00:00Z", 0, 120)]
    [InlineData("2027-06-16T01:50:00Z", "2027-06-16T01:59:00Z", 120, 120)]
    [InlineData("2027-06-16T01:50:00Z", "2027-06-16T02:00:00Z", 0, 120)]
    public void Today_EndsAt0400(string start, string now, int today, int week)
    {
        var session = Learned(start, 2);

        Assert.Equal(new ActiveTimeTotals(today, week), Totals(now, session));
    }

    // the last cases are the Mondays after the clock changes
    [Theory]
    [InlineData("2026-11-23T02:50:00Z", "2026-11-23T02:59:00Z", 120)]
    [InlineData("2026-11-23T02:50:00Z", "2026-11-23T03:00:00Z", 0)]
    [InlineData("2027-03-29T01:50:00Z", "2027-03-29T01:59:00Z", 120)]
    [InlineData("2027-03-29T01:50:00Z", "2027-03-29T02:00:00Z", 0)]
    [InlineData("2027-11-01T02:50:00Z", "2027-11-01T02:59:00Z", 120)]
    [InlineData("2027-11-01T02:50:00Z", "2027-11-01T03:00:00Z", 0)]
    public void Week_EndsOnMondayAt0400(string start, string now, int seconds)
    {
        var session = Learned(start, 2);

        Assert.Equal(new ActiveTimeTotals(seconds, seconds), Totals(now, session));
    }

    // Monday 04:00 is still in the week on Sunday night
    [Theory]
    [InlineData("2026-11-16T03:00:00Z", "2026-11-23T02:59:00Z")]
    [InlineData("2027-03-22T03:00:00Z", "2027-03-29T01:59:00Z")]
    [InlineData("2027-10-25T02:00:00Z", "2027-11-01T02:59:00Z")]
    public void Week_GoesBackToMondayAt0400(string start, string now)
    {
        var session = Learned(start, 2);

        Assert.Equal(new ActiveTimeTotals(0, 120), Totals(now, session));
        Assert.True(Utc(now) - session.LastActivityAt < ActiveTimeTotals.LongestWeek);
    }

    // 01:00 UTC is the change itself on both days
    [Theory]
    [InlineData("2027-03-28T00:58:00Z")]
    [InlineData("2027-10-31T00:58:00Z")]
    public void ClockChangeDuringASession_CountsTheRealMinutes(string start)
    {
        var session = Learned(start, 4);

        Assert.Equal(new ActiveTimeTotals(240, 240), Totals("2027-" + start[5..10] + "T01:05:00Z", session));
    }

    [Theory]
    [InlineData("2026-11-18T02:58:00Z")]
    [InlineData("2027-06-16T01:58:00Z")]
    [InlineData("2027-03-28T01:58:00Z")]
    [InlineData("2027-10-31T02:58:00Z")]
    public void GapAcross0400_IsSplitThere(string start)
    {
        var session = Start(start);
        session.RecordActivity(Utc(start).AddMinutes(5));

        Assert.Equal(300, session.ActiveSeconds);
        Assert.Equal(new ActiveTimeTotals(180, 300), Of(session, session.LastActivityAt));
    }

    [Fact]
    public void GapAcrossMonday0400_IsSplitForTheWeekToo()
    {
        var session = Start("2026-11-23T02:58:00Z");
        session.RecordActivity(Utc("2026-11-23T03:03:00Z"));

        Assert.Equal(new ActiveTimeTotals(180, 180), Of(session, session.LastActivityAt));
    }

    // learned on Monday, went on on Tuesday, asked on both days and on Wednesday
    [Fact]
    public void SessionGoneOnTheNextDay_CountsOnEachDay()
    {
        var session = Learned("2026-11-16T17:00:00Z", 10);
        var monday = Totals("2026-11-16T18:00:00Z", session);
        session.RecordActivity(Utc("2026-11-17T17:00:00Z"));
        session.RecordActivity(Utc("2026-11-17T17:03:00Z"));

        Assert.Equal(new ActiveTimeTotals(600, 600), monday);
        Assert.Equal(new ActiveTimeTotals(180, 780), Totals("2026-11-17T18:00:00Z", session));
        Assert.Equal(new ActiveTimeTotals(0, 780), Totals("2026-11-18T18:00:00Z", session));
        Assert.Equal(780, session.ActiveSeconds);
    }

    [Fact]
    public void SessionGoneOnInTheNextWeek_StartsTheWeekAnew()
    {
        var session = Learned("2026-11-22T17:00:00Z", 10);
        session.RecordActivity(Utc("2026-11-23T17:00:00Z"));
        session.RecordActivity(Utc("2026-11-23T17:03:00Z"));

        Assert.Equal(new ActiveTimeTotals(180, 180), Totals("2026-11-23T18:00:00Z", session));
    }

    // ending is a signal, the time from the day before must not move with it
    [Theory]
    [InlineData(true, "2026-11-17T17:00:00Z", "2026-11-18T06:00:00Z", 600)]
    [InlineData(false, "2026-11-17T17:00:00Z", "2026-11-18T06:00:00Z", 600)]
    [InlineData(true, "2026-11-22T17:00:00Z", "2026-11-23T06:00:00Z", 0)]
    [InlineData(false, "2026-11-22T17:00:00Z", "2026-11-23T06:00:00Z", 0)]
    public void SessionOnlyEndedOnTheNextDay_AddsNothingToToday(bool abort, string start, string end, int week)
    {
        var session = Learned(start, 10);

        Assert.True(abort ? session.Abort(Utc(end)) : session.Complete(Utc(end)));

        Assert.Equal(new ActiveTimeTotals(0, week), Totals(end, session));
    }

    [Fact]
    public void RunningBrokenOffAndFinishedSessions_AllCount()
    {
        var running = Learned("2026-11-18T10:00:00Z", 2);
        var abortedSession = Learned("2026-11-18T11:00:00Z", 3);
        abortedSession.Abort(Utc("2026-11-18T11:04:00Z"));
        var completed = Learned("2026-11-16T10:00:00Z", 5);
        completed.Complete(Utc("2026-11-16T10:06:00Z"));

        Assert.Equal(new ActiveTimeTotals(360, 720), Totals("2026-11-18T12:00:00Z", running, abortedSession, completed));
    }

    // two times 1.6 s are 3 s, not 2
    [Fact]
    public void PartsOfASecond_AddUpOverTheSessions()
    {
        var sessions = Enumerable.Range(0, 2).Select(_ => Start("2026-11-18T10:00:00Z")).ToArray();
        Assert.All(sessions, session => session.RecordActivity(Utc("2026-11-18T10:00:01.6Z")));

        Assert.Equal(new ActiveTimeTotals(3, 3), Totals("2026-11-18T12:00:00Z", sessions));
    }

    private static ActiveTimeTotals Totals(string now, params Session[] sessions) =>
        ActiveTimeTotals.Of(sessions.Select(ShareOf), Utc(now));

    private static ActiveTimeTotals Of(Session session, DateTime now) => ActiveTimeTotals.Of([ShareOf(session)], now);

    private static ActiveTimeShare ShareOf(Session session) =>
        new(session.LastActivityAt, new ActivePeriod(session.ActiveDayMilliseconds, session.ActiveWeekMilliseconds));

    // a signal every minute
    private static Session Learned(string start, int minutes)
    {
        var session = Start(start);
        foreach (var minute in Enumerable.Range(1, minutes))
        {
            session.RecordActivity(Utc(start).AddMinutes(minute));
        }

        return session;
    }

    private static Session Start(string start)
    {
        var day = SharedKernel.StudyDay.Of(Utc(start));
        var block = DayBlocks.WithIds("alice", Goal, day, [new Block(Guid.NewGuid(), 15)])[0];
        return Session.Start(Guid.NewGuid(), "alice", Goal, day, block, Utc(start));
    }

    private static DateTime Utc(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
}