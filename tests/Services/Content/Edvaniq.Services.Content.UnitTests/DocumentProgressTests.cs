using Edvaniq.Services.Content.Application;
using Edvaniq.Services.Content.Domain;

namespace Edvaniq.Services.Content.UnitTests;

// #555: the step of a running document, and whether it waits for the AI right now
public class DocumentProgressTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);

    private static readonly TimeSpan[] Delays = [TimeSpan.FromMinutes(2)];

    [Fact]
    public void Steps_FollowTheAnalysis()
    {
        var document = Document.Paste("alice", Guid.NewGuid(), null, "Licht spaltet Wasser.", Now);
        Assert.Equal(new(DocumentProgress.Waiting, false), Of(document));

        document.Split();
        Assert.Equal(new(DocumentProgress.Topics, false), Of(document));

        document.ReportTopics(Now);
        Assert.Equal(new(DocumentProgress.Questions, false), Of(document));

        document.FinishAnalysis();
        Assert.Equal(new(null, false), Of(document));
    }

    [Theory]
    [InlineData(false, DocumentProgress.Topics)]
    [InlineData(true, DocumentProgress.Questions)]
    public void Outage_Waits_UntilTheNextAttemptIsDue(bool topicsOut, string step)
    {
        var document = Analyzing(topicsOut);

        document.Postpone(Now, Delays, null);

        Assert.Equal(new(step, true), Of(document));
        Assert.Equal(new(step, true), Of(document, Now.AddSeconds(119)));
        Assert.Equal(new(step, false), Of(document, Now.AddMinutes(2)));
    }

    [Fact]
    public void ShortOutageOfTheQuestions_IsOver_OnceTheyAreThere()
    {
        var document = Analyzing(topicsOut: true);
        document.Postpone(Now, Delays, null);

        document.FinishAnalysis();

        Assert.Equal(1, document.AiOutages);
        Assert.Equal(new(null, false), Of(document));
    }

    [Fact]
    public void ReportedTopics_EndTheWait()
    {
        var document = Analyzing(topicsOut: false);
        document.Postpone(Now, Delays, null);

        document.ReportTopics(Now);

        Assert.Equal(new(DocumentProgress.Questions, false), Of(document));
    }

    [Fact]
    public void FailedAfterTheLastDelay_WaitsNoMore()
    {
        var document = Analyzing(topicsOut: false);
        document.Postpone(Now, Delays, null);

        Assert.False(document.Postpone(Now, Delays, null));

        Assert.Equal(new(null, false), Of(document));
    }

    // A learning text waits before its analysis even starts, a used up day is no outage
    [Fact]
    public void LearningText_WaitsForTheAi_ButNotWhileItWaitsForTheQuota()
    {
        Assert.Equal(new(DocumentProgress.Waiting, true), DocumentProgress.Of(DocumentStatus.Uploaded, null, 1, Now.AddMinutes(2), Now));
        Assert.Equal(new(DocumentProgress.Waiting, false), DocumentProgress.Of(DocumentStatus.Uploaded, null, 0, Now.AddHours(18), Now));
    }

    private static DocumentProgress Of(Document document, DateTime? now = null) =>
        DocumentProgress.Of(document.Status, document.AnalyzedAt, document.AiOutages, document.NextAttemptAt, now ?? Now);

    private static Document Analyzing(bool topicsOut)
    {
        var document = Document.Paste("alice", Guid.NewGuid(), null, "Licht spaltet Wasser.", Now);
        document.Split();
        if (topicsOut)
        {
            document.ReportTopics(Now);
        }

        return document;
    }
}