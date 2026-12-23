using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.UnitTests;

// #472: only the first flag counts, a later one keeps its time and reason and says so.
public class QuestionFlagTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FirstFlag_SetsTimeAndReason_ASecondKeepsThem()
    {
        var question = Question.Create(
            Guid.NewGuid(), "alice", Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Vier.", 1,
            "simulated", "questions-1", Now);
        Assert.Null(question.FlaggedAt);

        Assert.True(question.Flag(Now, ReportReason.Wrong));
        Assert.False(question.Flag(Now.AddHours(1), ReportReason.Inappropriate));

        Assert.Equal(Now, question.FlaggedAt);
        Assert.Equal(ReportReason.Wrong, question.ReportReason);
        Assert.Equal(DateTimeKind.Utc, question.FlaggedAt!.Value.Kind);
    }

    [Fact]
    public void ReleasedQuestion_CanBeFlaggedAgain()
    {
        var question = Question.Create(
            Guid.NewGuid(), "alice", Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Vier.", 1,
            "simulated", "questions-1", Now);
        question.Flag(Now, ReportReason.Wrong);

        question.Release();

        Assert.Equal((null, null), (question.FlaggedAt, question.ReportReason));
        Assert.True(question.Flag(Now.AddHours(1)));
        Assert.Equal((Now.AddHours(1), null), (question.FlaggedAt, question.ReportReason));
    }

    // Seconds since the release, the clock may stand still or go back
    [Theory]
    [InlineData(5, 5_000_000)]
    [InlineData(0, 1)]
    [InlineData(-3600, 1)]
    public void FlagAfterARelease_IsAlwaysLater(int seconds, long expectedMicroseconds)
    {
        var releasedAt = Now;
        var question = Question.Create(
            Guid.NewGuid(), "alice", Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Vier.", 1,
            "simulated", "questions-1", Now);

        question.Flag(releasedAt.AddSeconds(seconds), releasedAt: releasedAt);
        var release = ReportDecision.Of(question, ReportVerdict.Released, releasedAt.AddSeconds(seconds));

        Assert.Equal(expectedMicroseconds, (question.FlaggedAt!.Value - releasedAt).Ticks / TimeSpan.TicksPerMicrosecond);
        Assert.True(release.DecidedAt > release.FlaggedAt);
        Assert.Equal(DateTimeKind.Utc, release.DecidedAt.Kind);
    }
}