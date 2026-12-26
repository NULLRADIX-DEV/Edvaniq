using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Domain;

namespace Edvaniq.Services.Assessment.UnitTests;

// #549: when there is a short test, its length, and no solution on the normal routes
public sealed class PlacementQuizTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1, 2)]
    [InlineData(10, 2)]
    [InlineData(11, 1)]
    [InlineData(30, 1)]
    public void ManyTopics_GetOneQuestionEach_FewGetTwo(int topics, int expected) =>
        Assert.Equal(expected, PlacementQuizOpener.PerTopic(topics));

    [Theory]
    [InlineData(true, 2)]
    [InlineData(true, 2, 5)]
    [InlineData(false, 5, 1)]
    [InlineData(false, 5, 0)]
    [InlineData(false)]
    public void Available_OnlyWithEveryPoolReady(bool expected, params int[] questions) =>
        Assert.Equal(expected, PlacementQuizOpener.IsAvailable([.. questions.Select(count => new TopicPool(Guid.NewGuid(), count))]));

    [Fact]
    public void UnknownLevels_MakeItUnavailable() => Assert.False(PlacementQuizOpener.IsAvailable(null));

    [Fact]
    public async Task NormalAnswer_AndCard_DontFindAQuestionOfTheTest()
    {
        var question = AttemptTests.Question("alice");
        var attempt = Assert.Single(Attempt.AskPlacement(BlockQuiz.CreatePlacement("alice", Guid.NewGuid(), Now), [question], Now));
        var outbox = new QuizTests.FakeOutbox();
        var attempts = new QuizTests.FakeAttempts { Outbox = outbox };
        attempts.Questions.Add(question);
        attempts.Add(attempt);
        var quiz = new Quiz(attempts, outbox, TimeProvider.System);

        Assert.Equal(GradeOutcome.NotFound, (await quiz.AnswerAsync(attempt.Id, 0, 1_000, Cancel)).Outcome);
        Assert.Equal(GradeOutcome.NotFound, (await quiz.RevealAsync(attempt.Id, 1_000, Cancel)).Outcome);
        Assert.False(attempt.Answered);
        Assert.Empty(outbox.Events);

        attempt.Reveal(question, 0, Now);
        var card = await new QuestionCards(attempts, new NoQuestions(), TimeProvider.System).SaveAsync(attempt.Id, Cancel);
        Assert.Equal(CardContentOutcome.NotFound, card.Outcome);
    }

    [Fact]
    public void FinishedTest_TakesNoMoreAnswers_AndEndsOnce()
    {
        var question = AttemptTests.Question("alice");
        var test = BlockQuiz.CreatePlacement("alice", Guid.NewGuid(), Now);
        var attempt = Assert.Single(Attempt.AskPlacement(test, [question], Now));

        test.Finish(Now);
        attempt.Finish();

        Assert.Throws<InvalidOperationException>(() => attempt.Answer(question, 0, 0, Now));
        Assert.Throws<InvalidOperationException>(() => test.Finish(Now));
        Assert.Throws<InvalidOperationException>(() => BlockQuiz.CreateReview("alice", Guid.NewGuid(), Now).Finish(Now));
        Assert.Throws<InvalidOperationException>(() => Attempt.Ask(question, Guid.NewGuid(), Now).Finish());
    }

    private sealed class NoQuestions : IFlaggedQuestions
    {
        public Task<Question?> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DateTime?> LastReleaseAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> SaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}