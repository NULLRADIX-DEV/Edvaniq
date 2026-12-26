using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.SharedKernel;

namespace Edvaniq.Services.Flashcards.Application;

// Suggests cards and stores nothing, the rest just stays due.
public sealed class CardsForToday(ICards cards, IDailyMinutes budget, ITopicMastery topics, ICompletedGoals goals, TimeProvider time)
{
    // Today's reviews only come off the daily budget, not off given minutes or a limit.
    public async Task<TodaysCards> PickAsync(CardsWanted wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);

        var today = StudyDay.Of(time.GetUtcNow().UtcDateTime);
        var given = wanted.Room;
        var minutes = given is null ? budget.FindAsync(today.DayOfWeek, cancellationToken) : Task.FromResult<int?>(null);
        var mastery = topics.FindAsync(cancellationToken);

        // Whoever names a topic wants its cards, completed goal or not.
        var completed = wanted.TopicIds.Count == 0 ? goals.FindAsync(cancellationToken) : Task.FromResult<IReadOnlyCollection<Guid>?>(null);
        await Task.WhenAll(minutes, mastery, completed);

        var done = await cards.CountReviewsAsync(today, cancellationToken);
        var room = given ?? DailyCards.CardsIn(await minutes ?? DailyCards.DefaultMinutes) - done.Reviews;
        var due = await cards.FindDueAsync(today, wanted.TopicIds, await completed ?? [], cancellationToken);
        var rated = wanted.SessionIds.Count > 0 ? await cards.FindRatedInAsync(wanted.SessionIds, cancellationToken) : null;
        var pick = DailyCards.Pick(due, await mastery, wanted.Left(room, due, rated), DailyCards.NewCardsLeft(done.NewCards), rated);
        var picked = await cards.LoadDueAsync(today, [.. pick.Cards.Select(card => card.Id)], cancellationToken);
        return new(picked, pick.RemainingDue, pick.NewCardLimitReached, await mastery is not null);
    }

    // Across all topics, the same number PickAsync goes by.
    public async Task<int> CountNewCardsLeftAsync(CancellationToken cancellationToken)
    {
        var done = await cards.CountReviewsAsync(StudyDay.Of(time.GetUtcNow().UtcDateTime), cancellationToken);
        return DailyCards.NewCardsLeft(done.NewCards);
    }
}

// No topics means all of them. Of minutes and limit the smaller one counts.
public sealed record CardsWanted(IReadOnlyCollection<Guid> TopicIds, int? Minutes = null, int? Limit = null)
{
    // #459: the limit is for all of these together
    public IReadOnlyCollection<Guid> SessionIds { get; init; } = [];

    internal int? Room => Minutes is { } minutes
        ? Math.Min(DailyCards.CardsIn(minutes), Limit ?? int.MaxValue)
        : Limit;

    internal int Left(int room, IReadOnlyList<DueCard> due, IReadOnlySet<Guid>? rated) =>
        Limit is { } limit && rated is not null
            ? Math.Min(room, limit - rated.Except(due.Select(card => card.Id)).Count())
            : room;
}

public sealed record TodaysCards(IReadOnlyList<Card> Cards, int RemainingDue, bool NewCardLimitReached, bool MasteryAvailable);

public sealed record ReviewsDone(int Reviews, int NewCards);