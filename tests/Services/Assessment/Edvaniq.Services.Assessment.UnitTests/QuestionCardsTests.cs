using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.UnitTests;

// #450: a flag that gets in between beats the card.
public sealed class QuestionCardsTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true, CardContentOutcome.Flagged)]
    [InlineData(false, CardContentOutcome.NotFound)]
    public async Task LostSave_LooksAgain(bool flagged, CardContentOutcome expected)
    {
        var question = AttemptTests.Question("alice");
        var attempts = new QuizTests.FakeAttempts();
        var attempt = Attempt.Ask(question, Guid.NewGuid(), Now);
        attempt.Reveal(question, 0, Now);
        attempts.Add(attempt);
        var questions = new LosingQuestions(question, flagged);

        var content = await new QuestionCards(attempts, questions, TimeProvider.System).SaveAsync(attempt.Id, TestContext.Current.CancellationToken);

        Assert.Equal(new CardContent(expected), content);
        Assert.Equal(1, questions.Saves);
    }

    // The first save loses to a flag or to the deletion of the document.
    private sealed class LosingQuestions(Question question, bool flagged) : IFlaggedQuestions
    {
        public int Saves { get; private set; }

        public Task<Question?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Saves == 0 || flagged ? question : null);

        public Task<DateTime?> LastReleaseAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<DateTime?>(null);

        public Task<bool> SaveAsync(CancellationToken cancellationToken)
        {
            Saves++;
            question.Flag(Now);
            return Task.FromResult(false);
        }
    }
}