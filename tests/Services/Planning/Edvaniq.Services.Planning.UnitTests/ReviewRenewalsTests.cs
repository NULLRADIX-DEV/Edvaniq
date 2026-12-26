using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Contracts;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging.Abstractions;

namespace Edvaniq.Services.Planning.UnitTests;

// #459: a source that was down at the start is asked again
public sealed class ReviewRenewalsTests
{
    private static readonly DateOnly Day = new(2026, 11, 16);

    private readonly PlanWorld world = new();
    private readonly Guid goal;
    private readonly Guid topic;
    private readonly Guid question = Guid.NewGuid();

    public ReviewRenewalsTests()
    {
        goal = world.AddGoal("Frei");
        topic = world.AddTopic(goal);
        world.Mistakes[goal] = [new(question, topic, false)];
        world.Due = null;
    }

    [Fact]
    public async Task SourceIsBack_FillsTheReviewWithTheSameTime()
    {
        var stored = new OneSession(await StartAsync(minutes: 3));
        world.Due = new([new(topic, 50, 0)], 10);

        var (result, session) = await RenewAsync(stored);

        Assert.Equal((ReviewRenewal.Renewed, 4, 3), (result, session!.Review!.CardLimit, session.Review.Minutes));
        Assert.Equal([question], session.Review.QuestionIds);
        Assert.Equal((ReviewSources.None, 1), (session.Review.Missing, stored.Saves));
    }

    [Fact]
    public async Task StillDown_ChangesNothing()
    {
        var (result, session) = await RenewAsync(new OneSession(await StartAsync()));

        Assert.Equal((ReviewRenewal.Unchanged, ReviewSources.Cards), (result, session!.Review!.Missing));
        Assert.Equal([question], session.Review.QuestionIds);
    }

    // the questions the user may see already never go for the cards
    [Fact]
    public async Task AnotherSourceIsGone_KeepsWhatIsThere()
    {
        var stored = new OneSession(await StartAsync());
        world.Due = new([new(topic, 5, 0)], 10);
        world.Mistakes[goal] = null;

        var (result, session) = await RenewAsync(stored);

        Assert.Equal((ReviewRenewal.Unchanged, 0), (result, session!.Review!.CardLimit));
        Assert.Equal([question], session.Review.QuestionIds);
    }

    [Fact]
    public async Task NothingWasMissing_NobodyIsAsked()
    {
        world.Due = DueCards.None;
        var stored = new OneSession(await StartAsync());
        var asked = world.CardCalls;

        var (result, _) = await RenewAsync(stored);

        Assert.Equal((ReviewRenewal.Unchanged, asked), (result, world.CardCalls));
    }

    [Theory]
    [InlineData(false, ReviewRenewal.Passed)]
    [InlineData(true, ReviewRenewal.Ended)]
    public async Task PastTheReviewOrEnded_IsRefused_AndNobodyIsAsked(bool ended, ReviewRenewal expected)
    {
        var session = await StartAsync();
        session.Advance(1, world.Now);
        if (ended)
        {
            session.Abort(world.Now);
        }

        var asked = world.CardCalls;

        var (result, _) = await RenewAsync(new OneSession(session));

        Assert.Equal((expected, asked), (result, world.CardCalls));
    }

    // the step is stored first and the save fails
    [Fact]
    public async Task MovedOnMeanwhile_KeepsTheReviewAsItWas()
    {
        var before = await StartAsync();
        var after = await StartAsync();
        after.Advance(1, world.Now.AddSeconds(1));
        world.Due = new([new(topic, 5, 0)], 10);

        var (result, session) = await RenewAsync(new OneSession(before) { StoredFirst = after });

        Assert.Equal((ReviewRenewal.Passed, 0, 1), (result, session!.Review!.CardLimit, session.CurrentStep));
    }

    [Fact]
    public async Task Renewed_MovesTheConcurrencyToken_AndForgetsTheSessionsBefore()
    {
        var first = await StartAsync();
        var session = NewSession();
        session.Attach(first.Review!.For(session.Id));
        Assert.Equal([first.Id, session.Id], session.Review!.SessionIds);
        var before = session.LastActivityAt;
        world.Due = new([new(topic, 5, 0)], 10);
        world.Now = world.Now.AddSeconds(5);

        await RenewAsync(new OneSession(session));

        Assert.Equal(before.AddSeconds(5), session.LastActivityAt);
        Assert.Equal([session.Id], session.Review.SessionIds);
    }

    [Fact]
    public async Task UnknownSession_IsNull() => Assert.Equal((null, null), await RenewAsync(new OneSession(null)));

    private Session NewSession() =>
        Session.Start(Guid.NewGuid(), PlanWorld.Owner, goal, Day, new DayBlock(Guid.NewGuid(), goal, new Block(topic, 5, BlockKind.Review), false), world.Now);

    private async Task<Session> StartAsync(int minutes = 5)
    {
        var session = NewSession();
        var today = await world.Plans().TodayWithCardsAsync(TestContext.Current.CancellationToken);
        session.Attach(await world.Reviews().ComposeAsync(session, minutes, today, TestContext.Current.CancellationToken));
        return session;
    }

    private Task<(ReviewRenewal? Result, Session? Session)> RenewAsync(OneSession stored)
    {
        var changes = new SessionChanges(stored, world, new NoOutbox(), world.Time, NullLogger<SessionChanges>.Instance);
        return new ReviewRenewals(stored, changes, world.Plans(), world.Reviews())
            .RenewAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
    }

    private sealed class OneSession(Session? session) : ISessions
    {
        private Session? current = session;

        // wins the race against the first save
        public Session? StoredFirst { get; set; }

        public int Saves { get; private set; }

        public Task<Session?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(current);

        public Task<Session?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(current);

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
        {
            if (StoredFirst is { } winner)
            {
                (current, StoredFirst) = (winner, null);
                return Task.FromResult(false);
            }

            Saves++;
            return Task.FromResult(true);
        }

        public Task<Session?> ActiveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Session?> LastAbortedAsync(Guid blockId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Session>> OnBlockAsync(Guid blockId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> AnyOfGoalAsync(Guid learningGoalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ReviewedBlock>> ReviewedOnAsync(DateOnly studyDay, Guid learningGoalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> TryAddAsync(Session session, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoOutbox : IEventOutbox
    {
        public void Add(IIntegrationEvent integrationEvent)
        {
        }
    }
}