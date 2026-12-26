using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Planning.UnitTests;

// #1317: cards beside the answers, and a block started very often
public sealed class SessionResultsTests
{
    private static readonly DateOnly Day = new(2026, 11, 16);

    private readonly PlanWorld world = new();
    private readonly Others others = new();
    private readonly Guid goal;
    private readonly Guid topic;
    private readonly DayBlock block;
    private readonly DateTime start;

    public SessionResultsTests()
    {
        goal = world.AddGoal("Frei");
        topic = world.AddTopic(goal);
        block = DayBlocks.WithIds(PlanWorld.Owner, goal, Day, [new Block(topic, 5, BlockKind.Review)])[0];
        start = world.Now.AddHours(-1);
    }

    [Fact]
    public async Task Cards_AreCountedApartFromTheAnswers()
    {
        others.Answers.AddRange([Answer(1, true), Answer(2, false)]);
        others.Cards = 4;

        var lookup = await ResultAsync([Ended(0, cards: 5)]);

        Assert.Equal((2, 1, 4), (lookup.Result!.Answered, lookup.Result.Correct, lookup.Cards));
    }

    [Fact]
    public async Task OnlyCards_GiveACompleteResultWithoutAnswers()
    {
        others.Cards = 3;

        var lookup = await ResultAsync([Ended(0, cards: 5)]);

        Assert.Equal((SessionResultStatus.Ready, 0, true, 3), (lookup.Status, lookup.Result!.Answered, lookup.Result.Complete, lookup.Cards));
    }

    [Fact]
    public async Task FlashcardsDown_LeavesTheRestAsItIs()
    {
        others.Answers.Add(Answer(1, true));
        others.Cards = null;

        var lookup = await ResultAsync([Ended(0, cards: 5)]);

        Assert.Equal((SessionResultStatus.Ready, 1, true, null), (lookup.Status, lookup.Result!.Answered, lookup.Result.Complete, lookup.Cards));
    }

    // An outage of Flashcards doesn't matter then
    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public async Task ReviewWithoutCards_AsksNobody(int? cards)
    {
        others.Cards = null;

        var lookup = await ResultAsync([Ended(0, cards)]);

        Assert.Equal((0, 0), (lookup.Cards, others.CardsAskedFor.Count));
    }

    [Fact]
    public async Task BrokenOffSessions_CountTheirCardsToo()
    {
        var (first, last) = (Ended(0, cards: 5), Ended(1, cards: 5));

        await ResultAsync([first, last]);

        Assert.Equal([first.Id, last.Id], Assert.Single(others.CardsAskedFor));
    }

    // Assessment and Flashcards refuse more than 20, that would leave no result at all
    [Fact]
    public async Task ManySessionsOnOneBlock_UseTheNewestTwentyForEverything()
    {
        var sessions = Enumerable.Range(0, 25).Select(minute => Ended(minute, cards: 5)).ToList();
        var newest = sessions.Skip(5).Select(session => session.Id).ToList();
        others.Answers.AddRange([Answer(4, true), Answer(5, true), Answer(24, false)]);

        var lookup = await ResultAsync(sessions);

        Assert.Equal(SessionResultStatus.Ready, lookup.Status);
        Assert.Equal(newest, Assert.Single(others.AnswersAskedFor));
        Assert.Equal(newest, Assert.Single(others.CardsAskedFor));
        Assert.Equal((start.AddMinutes(5), sessions[^1].EndedAt), (others.Window!.From, others.Window.To));
        Assert.Equal((2, 1), (lookup.Result!.Answered, lookup.Result.Correct));
        Assert.Equal(others.Answers.Skip(1).Select(answer => answer.AnswerId), others.MasteryAskedFor);
    }

    [Fact]
    public async Task TwentySessions_KeepEveryAnswer()
    {
        var sessions = Enumerable.Range(0, SessionResult.MaxSessions).Select(minute => Ended(minute, cards: 5)).ToList();
        others.Answers.AddRange([Answer(0, true), Answer(19, true)]);

        Assert.Equal(2, (await ResultAsync(sessions)).Result!.Answered);
    }

    private Task<SessionResultLookup> ResultAsync(List<Session> sessions) =>
        new SessionResults(new Sessions(sessions), others, others, others, world.Plans(), world, NullLogger<SessionResults>.Instance)
            .OfAsync(sessions[^1].Id, TestContext.Current.CancellationToken);

    // Cards null: a session from before the reviews
    private Session Ended(int minute, int? cards)
    {
        var at = start.AddMinutes(minute);
        var session = Session.Start(Guid.NewGuid(), PlanWorld.Owner, goal, Day, block, at);
        if (cards is { } limit)
        {
            session.Attach(Review.Create(session.Id, PlanWorld.Owner, 5, new(limit, limit > 0 ? [topic] : [], [], []), ReviewSources.None));
        }

        session.Abort(at.AddSeconds(50));
        return session;
    }

    private SessionAnswer Answer(int minute, bool correct) => new(Guid.NewGuid(), topic, correct, start.AddMinutes(minute).AddSeconds(20));

    // The three services a result asks
    private sealed class Others : ISessionAnswers, IMasteryChanges, ILearnedCards
    {
        public List<SessionAnswer> Answers { get; } = [];

        public int? Cards { get; set; } = 0;

        public List<IReadOnlyCollection<Guid>> AnswersAskedFor { get; } = [];

        public List<IReadOnlyCollection<Guid>> CardsAskedFor { get; } = [];

        public IReadOnlyCollection<Guid> MasteryAskedFor { get; private set; } = [];

        public SessionWindow? Window { get; private set; }

        public Task<IReadOnlyList<SessionAnswer>?> OfBlockAsync(
            Guid blockId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
        {
            AnswersAskedFor.Add(sessionIds);
            return Task.FromResult<IReadOnlyList<SessionAnswer>?>(Answers);
        }

        public Task<MasteryChanges?> BetweenAsync(
            IReadOnlyCollection<Guid> topicIds, SessionWindow window, IReadOnlyCollection<Guid> answerIds, CancellationToken cancellationToken)
        {
            (Window, MasteryAskedFor) = (window, answerIds);
            var standing = new TopicStanding(50, TopicState.Building);
            return Task.FromResult<MasteryChanges?>(new([.. topicIds.Select(id => new TopicChange(id, standing, standing, true))], 0));
        }

        public Task<int?> InSessionsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
        {
            CardsAskedFor.Add(sessionIds);
            return Task.FromResult(Cards);
        }
    }

    private sealed class Sessions(List<Session> sessions) : ISessions
    {
        public Task<Session?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(sessions.FirstOrDefault(session => session.Id == id));

        public Task<IReadOnlyList<Session>> OnBlockAsync(Guid blockId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Session>>(sessions);

        public Task<Session?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Session?> ActiveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Session?> LastAbortedAsync(Guid blockId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> AnyOfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ReviewedBlock>> ReviewedOnAsync(DateOnly studyDay, Guid learningGoalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> TryAddAsync(Session session, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}