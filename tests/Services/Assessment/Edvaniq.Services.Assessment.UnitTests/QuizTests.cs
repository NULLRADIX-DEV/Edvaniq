using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Assessment.Application;
using Edvaniq.Services.Assessment.Contracts;
using Edvaniq.Services.Assessment.Domain;


namespace Edvaniq.Services.Assessment.UnitTests;

public sealed class QuizTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeAttempts attempts = new();
    private readonly FakeOutbox outbox = new();
    private readonly Clock time = new();

    public QuizTests() => attempts.Outbox = outbox;

    private Quiz Quiz => new(attempts, outbox, time);

    [Fact]
    public async Task Ask_PicksAQuestionOfTheTopic()
    {
        var topicId = Guid.NewGuid();
        var question = AddTopicWithQuestion(topicId);

        var asked = await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken);

        Assert.Equal(AskOutcome.Asked, asked.Outcome);
        Assert.Equal((question.Id, topicId, Now), (asked.Attempt!.QuestionId, asked.Attempt.TopicId, asked.Attempt.AskedAt));
        Assert.Same(asked.Attempt, Assert.Single(attempts.Stored));
        Assert.Empty(outbox.Events);
    }

    [Fact]
    public async Task Ask_ForATopicTheUserDoesNotHave_IsUnknown()
    {
        var asked = await Quiz.AskAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal(AskOutcome.UnknownTopic, asked.Outcome);
        Assert.Empty(attempts.Stored);
    }

    [Fact]
    public async Task Ask_ForATopicWithoutQuestionsYet_SaysSo()
    {
        var topicId = Guid.NewGuid();
        attempts.KnownTopics.Add(topicId);

        Assert.Equal(AskOutcome.NoQuestions, (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task Check_AsksThreeEasiestInOneSave_AndRecordsNothingYet()
    {
        var topicId = CheckQuestionsTests.TopicId;
        attempts.KnownTopics.Add(topicId);
        attempts.Questions.AddRange(CheckQuestionsTests.Pool(3, 1, 2, 1));
        attempts.Questions.Add(AttemptTests.Question("alice"));

        var check = await Quiz.CheckAsync(topicId, TestContext.Current.CancellationToken);

        Assert.Equal(CheckOutcome.Ready, check.Outcome);
        Assert.Equal([1, 1, 2], check.Asked.Select(asked => asked.Question.Difficulty));
        Assert.Equal(check.Asked.Select(asked => asked.Attempt), attempts.Stored);
        Assert.All(check.Asked, asked => Assert.Equal((asked.Question.Id, topicId, Now), (asked.Attempt.QuestionId, asked.Attempt.TopicId, asked.Attempt.AskedAt)));
        Assert.Equal(1, attempts.Saves);
        Assert.Empty(outbox.Events);
    }

    // Each check question is an attempt, answered once with one learning record.
    [Fact]
    public async Task Check_EachAnswerIsRecordedOnce()
    {
        var topicId = CheckQuestionsTests.TopicId;
        attempts.KnownTopics.Add(topicId);
        attempts.Questions.AddRange(CheckQuestionsTests.Pool(1, 1));
        var check = await Quiz.CheckAsync(topicId, TestContext.Current.CancellationToken);

        foreach (var (attempt, _) in check.Asked)
        {
            await Quiz.AnswerAsync(attempt.Id, 1, 1_000, TestContext.Current.CancellationToken);
            await Quiz.RevealAsync(attempt.Id, 1_000, TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            check.Asked.Select(asked => (asked.Attempt.Id, true)),
            outbox.Events.Cast<AnswerRecorded>().Select(record => (record.AnswerId, record.Correct)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Check_WithFewerThanTwoQuestions_IsNotReady(int count)
    {
        var topicId = CheckQuestionsTests.TopicId;
        attempts.KnownTopics.Add(topicId);
        attempts.Questions.AddRange(CheckQuestionsTests.Pool([.. Enumerable.Repeat(1, count)]));

        var check = await Quiz.CheckAsync(topicId, TestContext.Current.CancellationToken);

        Assert.Equal(CheckOutcome.NotReady, check.Outcome);
        Assert.Empty(check.Asked);
        Assert.Empty(attempts.Stored);
    }

    [Fact]
    public async Task Check_ForATopicTheUserDoesNotHave_IsUnknown()
    {
        var check = await Quiz.CheckAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal(CheckOutcome.UnknownTopic, check.Outcome);
        Assert.Empty(attempts.Stored);
    }

    [Fact]
    public async Task Check_InASession_BringsTheSameSet()
    {
        var (topicId, session) = (AddCheckTopic(1, 1, 2, 3), Guid.NewGuid());
        var first = await CheckAsync(topicId, session);
        await Quiz.AnswerAsync(first.Asked[0].Attempt.Id, 1, 1_000, TestContext.Current.CancellationToken);

        var again = await CheckAsync(topicId, session);

        Assert.Equal(CheckOutcome.Ready, again.Outcome);
        Assert.Equal(first.Asked.Select(asked => asked.Attempt), again.Asked.Select(asked => asked.Attempt));
        Assert.Equal([true, false, false], again.Asked.Select(asked => asked.Attempt.Answered));
        Assert.Equal([0, 1, 2], first.Asked.Select(asked => asked.Attempt.CheckPosition!.Value));
        Assert.Equal(3, attempts.Stored.Count);
    }

    // EF inserts by id, the ids have to follow the positions
    [Fact]
    public async Task Check_InASession_HasAscendingIds()
    {
        var topicId = AddCheckTopic(1, 1, 1);
        for (var i = 0; i < 20; i++)
        {
            var ids = (await CheckAsync(topicId, Guid.NewGuid())).Asked.Select(asked => asked.Attempt.Id).ToList();
            Assert.Equal(ids.Order(), ids);
        }
    }

    [Fact]
    public async Task Check_InAnotherSession_IsANewSet()
    {
        var topicId = AddCheckTopic(1, 1);

        var first = await CheckAsync(topicId, Guid.NewGuid());
        var second = await CheckAsync(topicId, Guid.NewGuid());

        Assert.Empty(first.Asked.Select(asked => asked.Attempt.Id).Intersect(second.Asked.Select(asked => asked.Attempt.Id)));
    }

    [Fact]
    public async Task Check_WithoutASession_StaysANewSetEachTime()
    {
        var topicId = AddCheckTopic(1, 1);

        await CheckAsync(topicId, null);
        await CheckAsync(topicId, null);

        Assert.Equal(4, attempts.Stored.Count);
        Assert.All(attempts.Stored, attempt => Assert.Null(attempt.CheckPosition));
    }

    [Fact]
    public async Task Check_StartedOnly_MakesNothing_AndFindsWhatIsThere()
    {
        var (topicId, session) = (AddCheckTopic(1, 1), Guid.NewGuid());

        var before = await Quiz.CheckAsync(topicId, session, true, TestContext.Current.CancellationToken);
        Assert.Equal(CheckOutcome.NotStarted, before.Outcome);
        Assert.Empty(attempts.Stored);

        var made = await CheckAsync(topicId, session);
        var after = await Quiz.CheckAsync(topicId, session, true, TestContext.Current.CancellationToken);
        Assert.Equal(CheckOutcome.Ready, after.Outcome);
        Assert.Equal(made.Asked.Select(asked => asked.Attempt), after.Asked.Select(asked => asked.Attempt));
    }

    [Fact]
    public async Task Check_LostToAnotherCall_BringsTheWinner()
    {
        var (topicId, session) = (AddCheckTopic(1, 1), Guid.NewGuid());
        var winner = Attempt.AskChecks([.. attempts.Questions], topicId, Now, session);
        attempts.LoseNextChecksTo(winner);

        var check = await CheckAsync(topicId, session);

        Assert.Equal(CheckOutcome.Ready, check.Outcome);
        Assert.Equal(winner, check.Asked.Select(asked => asked.Attempt));
        Assert.Equal(winner, attempts.Stored);
    }

    private Task<Checked> CheckAsync(Guid topicId, Guid? sessionId) =>
        Quiz.CheckAsync(topicId, sessionId, false, TestContext.Current.CancellationToken);

    private Guid AddCheckTopic(params int[] difficulties)
    {
        attempts.KnownTopics.Add(CheckQuestionsTests.TopicId);
        attempts.Questions.AddRange(CheckQuestionsTests.Pool(difficulties));
        return CheckQuestionsTests.TopicId;
    }

    [Fact]
    public async Task Answer_IsGradedAndRecordedOnce()
    {
        var topicId = Guid.NewGuid();
        var question = AddTopicWithQuestion(topicId);
        var attempt = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;
        time.Advance(TimeSpan.FromSeconds(4));

        var graded = await Quiz.AnswerAsync(attempt.Id, 1, 3_000, TestContext.Current.CancellationToken);
        var again = await Quiz.AnswerAsync(attempt.Id, 0, 9_000, TestContext.Current.CancellationToken);

        Assert.Equal(GradeOutcome.Graded, graded.Outcome);
        Assert.True(graded.Attempt!.Correct);
        Assert.Equal((GradeOutcome.Graded, 1, true, 3_000), (again.Outcome, again.Attempt!.Option, again.Attempt.Correct, again.Attempt.ResponseTimeMs));
        var recorded = Assert.IsType<AnswerRecorded>(Assert.Single(outbox.Events));
        Assert.Equal(
            new AnswerRecorded(1, "alice", topicId, question.Id, null, attempt.Id, true, 2, 3_000, null, Mode.Practice, Now.AddSeconds(4)),
            recorded);
    }

    [Fact]
    public async Task Answer_WithAnOptionTheQuestionDoesNotHave_IsRejected()
    {
        var topicId = Guid.NewGuid();
        AddTopicWithQuestion(topicId);
        var attempt = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;

        var graded = await Quiz.AnswerAsync(attempt.Id, 5, 1_000, TestContext.Current.CancellationToken);

        Assert.Equal(GradeOutcome.InvalidOption, graded.Outcome);
        Assert.False(attempt.Answered);
        Assert.Empty(outbox.Events);
    }

    [Fact]
    public async Task Answer_ToAnUnknownAttempt_IsNotFound() =>
        Assert.Equal(GradeOutcome.NotFound, (await Quiz.AnswerAsync(Guid.NewGuid(), 0, 1_000, TestContext.Current.CancellationToken)).Outcome);

    // The other request saved first: its answer is what this one gets back.
    [Fact]
    public async Task Answer_ThatLosesTheRace_ReturnsTheStoredAnswer()
    {
        var topicId = Guid.NewGuid();
        var question = AddTopicWithQuestion(topicId);
        var attempt = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;
        var winner = Attempt.Ask(question, topicId, Now);
        typeof(Attempt).GetProperty(nameof(Attempt.Id))!.SetValue(winner, attempt.Id);
        winner.Answer(question, 0, 2_000, Now.AddSeconds(3));
        attempts.LoseNextSaveTo(winner);
        time.Advance(TimeSpan.FromSeconds(4));

        var graded = await Quiz.AnswerAsync(attempt.Id, 1, 3_000, TestContext.Current.CancellationToken);

        Assert.Equal((GradeOutcome.Graded, 0, false), (graded.Outcome, graded.Attempt!.Option, graded.Attempt.Correct));
    }

    // Showing the solution is recorded wrong with the measured time, once, and an answer after it changes nothing.
    [Fact]
    public async Task Reveal_IsRecordedWrongOnce_AndAnAnswerAfterItGetsItBack()
    {
        var topicId = Guid.NewGuid();
        var question = AddTopicWithQuestion(topicId);
        var attempt = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;
        time.Advance(TimeSpan.FromSeconds(6));

        var revealed = await Quiz.RevealAsync(attempt.Id, 5_000, TestContext.Current.CancellationToken);
        var answered = await Quiz.AnswerAsync(attempt.Id, 1, 1_000, TestContext.Current.CancellationToken);

        Assert.Equal((GradeOutcome.Graded, true, false), (revealed.Outcome, revealed.Attempt!.Revealed, revealed.Attempt.Correct));
        Assert.Equal((GradeOutcome.Graded, true, false, (int?)null), (answered.Outcome, answered.Attempt!.Revealed, answered.Attempt.Correct, answered.Attempt.Option));
        Assert.Equal(
            new AnswerRecorded(1, "alice", topicId, question.Id, null, attempt.Id, false, 2, 5_000, null, Mode.Practice, Now.AddSeconds(6)),
            Assert.IsType<AnswerRecorded>(Assert.Single(outbox.Events)));
    }

    [Fact]
    public async Task Reveal_AfterAnAnswer_GetsTheAnswerBack()
    {
        var topicId = Guid.NewGuid();
        AddTopicWithQuestion(topicId);
        var attempt = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;

        await Quiz.AnswerAsync(attempt.Id, 1, 1_000, TestContext.Current.CancellationToken);
        var revealed = await Quiz.RevealAsync(attempt.Id, 2_000, TestContext.Current.CancellationToken);

        Assert.Equal((false, true, 1), (revealed.Attempt!.Revealed, revealed.Attempt.Correct, revealed.Attempt.Option));
        Assert.Single(outbox.Events);
    }

    [Fact]
    public async Task MultipleChoice_IsGradedBySet()
    {
        var topicId = Guid.NewGuid();
        attempts.KnownTopics.Add(topicId);
        attempts.Questions.Add(AttemptTests.MultipleChoice("alice", topicId));
        var right = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;
        var half = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;

        var rightGrade = await Quiz.AnswerAsync(right.Id, [2, 0], 1_000, TestContext.Current.CancellationToken);
        var halfGrade = await Quiz.AnswerAsync(half.Id, [0], 1_000, TestContext.Current.CancellationToken);
        var empty = await Quiz.AnswerAsync(Guid.NewGuid(), [], 1_000, TestContext.Current.CancellationToken);

        Assert.True(rightGrade.Attempt!.Correct);
        Assert.False(halfGrade.Attempt!.Correct);
        Assert.Equal(GradeOutcome.NotFound, empty.Outcome);
        Assert.Equal([true, false], outbox.Events.Cast<AnswerRecorded>().Select(record => record.Correct));
    }

    [Fact]
    public async Task MultipleChoice_WithoutAnyOption_IsRejected()
    {
        var topicId = Guid.NewGuid();
        attempts.KnownTopics.Add(topicId);
        attempts.Questions.Add(AttemptTests.MultipleChoice("alice", topicId));
        var attempt = (await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken)).Attempt!;

        Assert.Equal(GradeOutcome.InvalidOption, (await Quiz.AnswerAsync(attempt.Id, [], 1_000, TestContext.Current.CancellationToken)).Outcome);
        Assert.False(attempt.Answered);
    }

    // #387: an answered question stays out while the topic has another, then comes back marked as repeated.
    [Fact]
    public async Task Ask_RepeatsAnAnsweredQuestion_OnlyWhenNoOtherIsLeft()
    {
        var topicId = Guid.NewGuid();
        attempts.KnownTopics.Add(topicId);
        attempts.Questions.AddRange([AttemptTests.Question("alice", topicId), AttemptTests.Question("alice", topicId)]);

        var first = await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken);
        await Quiz.AnswerAsync(first.Attempt!.Id, 0, 1_000, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(1));
        var second = await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken);
        await Quiz.AnswerAsync(second.Attempt!.Id, 0, 1_000, TestContext.Current.CancellationToken);
        var third = await Quiz.AskAsync(topicId, TestContext.Current.CancellationToken);

        Assert.NotEqual(first.Question!.Id, second.Question!.Id);
        Assert.False(first.Repeated || second.Repeated);
        Assert.Equal(first.Question.Id, third.Question!.Id);
        Assert.True(third.Repeated);
    }

    [Fact]
    public async Task WeaknessQuiz_AsksOnlyTheWeaknesses_TheSeverestFirst()
    {
        var severest = Guid.NewGuid();
        var lighter = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var topicId in new[] { severest, lighter, other })
        {
            attempts.KnownTopics.Add(topicId);
            attempts.Questions.AddRange([AttemptTests.Question("alice", topicId), AttemptTests.Question("alice", topicId)]);
        }

        var quiz = await WeaknessQuiz([severest, lighter]).AskAsync(Guid.NewGuid(), 4, TestContext.Current.CancellationToken);

        Assert.Equal(WeaknessQuizOutcome.Ready, quiz.Outcome);
        Assert.Equal([severest, lighter, severest, lighter], quiz.Questions!.Select(entry => entry.Attempt.TopicId));
        Assert.Equal(4, attempts.Stored.Count);
        Assert.False(quiz.PoolTooSmall);
    }

    [Fact]
    public async Task WeaknessQuiz_WithFewerQuestionsThanAskedFor_SaysSo()
    {
        var weakness = Guid.NewGuid();
        attempts.KnownTopics.Add(weakness);
        attempts.Questions.Add(AttemptTests.Question("alice", weakness));

        var quiz = await WeaknessQuiz([weakness]).AskAsync(Guid.NewGuid(), 3, TestContext.Current.CancellationToken);

        Assert.Single(quiz.Questions!);
        Assert.True(quiz.PoolTooSmall);
    }

    [Fact]
    public async Task WeaknessQuiz_WithoutWeaknessesOrQuestionsOrLearningEngine_SaysWhich()
    {
        var withoutQuestions = Guid.NewGuid();
        attempts.KnownTopics.Add(withoutQuestions);
        var unknown = Guid.NewGuid();
        attempts.Questions.Add(AttemptTests.Question("alice", unknown));

        Assert.Equal(WeaknessQuizOutcome.NoWeaknesses, (await WeaknessQuiz([]).AskAsync(Guid.NewGuid(), 3, TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(WeaknessQuizOutcome.NoQuestions, (await WeaknessQuiz([withoutQuestions, unknown]).AskAsync(Guid.NewGuid(), 3, TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(WeaknessQuizOutcome.Unavailable, (await WeaknessQuiz(null).AskAsync(Guid.NewGuid(), 3, TestContext.Current.CancellationToken)).Outcome);
        Assert.Empty(attempts.Stored);
    }

    private WeaknessQuiz WeaknessQuiz(IReadOnlyList<Guid>? weaknesses) => new(new FakeWeaknesses(weaknesses), attempts, time);

    private sealed class FakeWeaknesses(IReadOnlyList<Guid>? weaknesses) : IWeaknesses
    {
        public Task<IReadOnlyList<Guid>?> OfLearningGoalAsync(Guid learningGoalId, CancellationToken cancellationToken) => Task.FromResult(weaknesses);
    }

    private Question AddTopicWithQuestion(Guid topicId)
    {
        attempts.KnownTopics.Add(topicId);
        var question = AttemptTests.Question("alice", topicId);
        attempts.Questions.Add(question);
        attempts.Questions.Add(AttemptTests.Question("alice"));
        return question;
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = Now;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }

    internal sealed class FakeOutbox : IEventOutbox
    {
        private readonly List<IIntegrationEvent> pending = [];

        public List<IIntegrationEvent> Events { get; } = [];

        public void Add(IIntegrationEvent integrationEvent) => pending.Add(integrationEvent);

        public void Commit()
        {
            Events.AddRange(pending);
            pending.Clear();
        }

        public void Discard() => pending.Clear();
    }

    internal sealed class FakeAttempts : IAttempts
    {
        private Attempt? winner;

        public FakeOutbox? Outbox { get; set; }

        public List<Question> Questions { get; } = [];

        public List<Attempt> Stored { get; } = [];

        public void LoseNextSaveTo(Attempt attempt) => winner = attempt;

        public HashSet<Guid> KnownTopics { get; } = [];

        public Task<bool> AsksTopicAsync(Guid topicId, CancellationToken cancellationToken) => Task.FromResult(KnownTopics.Contains(topicId));

        public Task<IReadOnlyList<Question>> QuestionsOfAsync(Guid topicId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Question>>([.. Questions.Where(question => question.TopicId == topicId)]);

        public Task<IReadOnlyDictionary<Guid, DateTime>> LastAnsweredAsync(IReadOnlyCollection<Guid> topicIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, DateTime>>(Stored
                .Where(attempt => attempt.Answered && topicIds.Contains(attempt.TopicId))
                .GroupBy(attempt => attempt.QuestionId)
                .ToDictionary(group => group.Key, group => group.Max(attempt => attempt.AnsweredAt!.Value)));

        public Task<Question?> FindQuestionAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Questions.FirstOrDefault(question => question.Id == id));

        public Task<Attempt?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.FirstOrDefault(attempt => attempt.Id == id));

        public Task<IReadOnlyList<AnsweredAttempt>> AnsweredInAsync(Guid? blockId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Mistake>> MistakesAsync(Guid learningGoalId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private IReadOnlyList<Attempt>? winningChecks;

        public void LoseNextChecksTo(IReadOnlyList<Attempt> checks) => winningChecks = checks;

        public Task<IReadOnlyList<(Attempt Attempt, Question Question)>?> ChecksOfAsync(Guid sessionId, Guid topicId, CancellationToken cancellationToken)
        {
            var checks = Stored.Where(attempt => (attempt.SessionId, attempt.TopicId) == (sessionId, topicId) && attempt.CheckPosition is not null)
                .OrderBy(attempt => attempt.CheckPosition)
                .Select(attempt => (attempt, Questions.Single(question => question.Id == attempt.QuestionId)))
                .ToList();
            return Task.FromResult<IReadOnlyList<(Attempt, Question)>?>(checks.Count > 0 ? checks : null);
        }

        public Task<bool> TryAddChecksAsync(IReadOnlyList<Attempt> checks, CancellationToken cancellationToken)
        {
            var added = winningChecks is null;
            Stored.AddRange(winningChecks ?? checks);
            winningChecks = null;
            return Task.FromResult(added);
        }

        public void Add(Attempt attempt) => Stored.Add(attempt);

        public int Saves { get; private set; }

        public Task<bool> SaveAsync(CancellationToken cancellationToken)
        {
            Saves++;
            if (winner is { } stored)
            {
                Stored.RemoveAll(attempt => attempt.Id == stored.Id);
                Stored.Add(stored);
                winner = null;
                Outbox?.Discard();
                return Task.FromResult(false);
            }

            Outbox?.Commit();
            return Task.FromResult(true);
        }
    }
}