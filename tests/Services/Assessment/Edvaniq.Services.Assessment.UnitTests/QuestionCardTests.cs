using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.UnitTests;

// #456: a question made into a card keeps the time of the first card, in UTC.
public sealed class QuestionCardTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NewQuestion_IsNoCard()
    {
        Assert.Null(New().SavedAsCardAt);
    }

    [Fact]
    public void SecondCard_KeepsTheFirstTime()
    {
        var question = New();

        question.MarkSavedAsCard(Now);
        question.MarkSavedAsCard(Now.AddHours(1));

        Assert.Equal(Now, question.SavedAsCardAt);
        Assert.Equal(DateTimeKind.Utc, question.SavedAsCardAt!.Value.Kind);
    }

    private static Question New() =>
        Question.Create(
            Guid.NewGuid(), "alice", Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid(), "Was ist 2 + 2?", ["3", "4"], 1, "Zwei und zwei ist vier.", 1,
            "simulated", "questions-1", Now);
}