using Edvaniq.Services.Planning.Domain;

using Microsoft.Extensions.Logging;

namespace Edvaniq.Services.Planning.Application;

// The result of an ended session of the current user (#403): the answers from Assessment, the mastery before and after
// from LearningEngine, both asked as queries with the caller's token (rule 4), and the daily goal and next block from
// today's plan as /plan/today shows it.
public sealed class SessionResults(
    ISessions sessions,
    ISessionAnswers answers,
    IMasteryChanges masteryChanges,
    ILearnedCards learnedCards,
    TodayPlans plans,
    IKnownTopics knownTopics,
    ILogger<SessionResults> logger)
{
    public async Task<SessionResultLookup> OfAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await sessions.FindAsync(id, cancellationToken) is not { } session)
        {
            return new(SessionResultStatus.NotFound);
        }

        if (session.IsActive)
        {
            return new(SessionResultStatus.Running, session);
        }

        var chain = SessionResult.ChainOf(session, await sessions.OnBlockAsync(session.BlockId, cancellationToken));

        // Gone from the goal since (#389, #406): LearningEngine won't name it any more, so no mastery would ever come. A
        // hidden topic is still known and gives a normal result, it tells what was.
        var topicRemoved = !await knownTopics.KnowsTopicOfAsync(session, cancellationToken);

        // No query touches the database, awaited together none stays unobserved when another fails
        var cards = CardsAsync(chain, cancellationToken);
        var learnt = LearntAsync(session.BlockId, chain, cards, cancellationToken);
        var plan = plans.TodayAsync(cancellationToken);
        await Task.WhenAll(learnt, plan, cards);
        var (result, masteryAvailable) = await learnt;
        var today = await plan;
        if (result is null)
        {
            PlanningLog.ResultWithoutAnswers(logger, session.Id);
            return new(SessionResultStatus.AnswersUnavailable, session);
        }

        if (!masteryAvailable)
        {
            PlanningLog.ResultWithoutMastery(logger, session.Id);
        }

        if (topicRemoved)
        {
            result = result with { Complete = false, Topics = null };
        }

        var next = today.Blocks.FirstOrDefault(block => block.Id == today.NextBlockId);
        return new(SessionResultStatus.Ready, session, result, masteryAvailable, today.DailyGoal, next, topicRemoved, (await cards)?.Cards);
    }

    private async Task<(SessionResult? Result, bool MasteryAvailable)> LearntAsync(
        Guid blockId, IReadOnlyList<Session> chain, Task<LearnedCards?> learned, CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> sessionIds = [.. chain.Select(session => session.Id)];
        if (await answers.OfBlockAsync(blockId, sessionIds, cancellationToken) is not { } all)
        {
            return (null, false);
        }

        var given = SessionResult.AnswersOf(chain, all);

        // Without Flashcards nobody knows if a review is still on its way
        if (await learned is not { } cards)
        {
            return (SessionResult.Of(chain, given, null), true);
        }

        var changes = await masteryChanges.BetweenAsync(
            SessionResult.TopicsOf(chain, given),
            SessionResult.WindowOf(chain, given, cards.LastReviewedAt),
            [.. given.Select(answer => answer.AnswerId)],
            new CardReviewsOfSessions(sessionIds, cards.Reviews),
            cancellationToken);
        return (SessionResult.Of(chain, given, changes), changes is not null);
    }

    private async Task<LearnedCards?> CardsAsync(IReadOnlyList<Session> chain, CancellationToken cancellationToken) =>
        chain.Any(session => session.Review is { CardLimit: > 0 })
            ? await learnedCards.InSessionsAsync([.. chain.Select(session => session.Id)], cancellationToken)
            : LearnedCards.None;
}

public enum SessionResultStatus
{
    Ready,
    NotFound,

    // The session runs, there is no result yet.
    Running,

    // Assessment couldn't be asked: without the answers there is nothing to show.
    AnswersUnavailable,
}

// NextBlock: the block "Jetzt lernen" goes on with, null when nothing is open (then a bonus review comes, #408).
// TopicRemoved: the session's topic is no longer in the goal, its result has no mastery and won't get one.
public sealed record SessionResultLookup(
    SessionResultStatus Status,
    Session? Session = null,
    SessionResult? Result = null,
    bool MasteryAvailable = false,
    DailyGoalState DailyGoal = DailyGoalState.None,
    DayBlock? NextBlock = null,
    bool TopicRemoved = false,

    // Null when Flashcards couldn't be asked
    int? Cards = 0);