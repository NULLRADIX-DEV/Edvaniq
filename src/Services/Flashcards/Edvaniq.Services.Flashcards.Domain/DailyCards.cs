namespace Edvaniq.Services.Flashcards.Domain;

// Pure, the numbers are a proposal (docs/architecture.md#karten-für-heute).
public static class DailyCards
{
    public const int SecondsPerCard = 30;

    public const int NewCardsPerDay = 10;

    // Planning's own default, for when it doesn't answer.
    public const int DefaultMinutes = 30;

    // The largest daily budget Planning takes.
    public const int MaxMinutes = 720;

    // The most cards one request may ask for.
    public const int MaxLimit = 100;

    // Enough for a big learning goal, and the address still fits.
    public const int MaxTopics = 100;

    // Planning names no more for one review.
    public const int MaxSessions = 20;

    public static int CardsIn(int minutes) => minutes * 60 / SecondsPerCard;

    public static int NewCardsLeft(int learnedToday) => Math.Max(0, NewCardsPerDay - learnedToday);

    // Reviews first, new cards fill what is left. Without mastery only the due day counts.
    // begun: rated in this review already, still due after "again". The others don't push them out.
    public static DailyPick Pick(
        IReadOnlyCollection<DueCard> due, IReadOnlyDictionary<Guid, int>? mastery, int room, int newRoom, IReadOnlySet<Guid>? begun = null)
    {
        ArgumentNullException.ThrowIfNull(due);

        var reviews = due.Where(card => card.DueOn is not null)
            .OrderBy(card => begun?.Contains(card.Id) != true)
            .ThenBy(card => card.DueOn)
            .ThenBy(card => mastery?.GetValueOrDefault(card.TopicId) ?? 0)
            .ThenBy(card => card.Id)
            .Take(room)
            .ToList();
        var fresh = due.Where(card => card.DueOn is null).OrderBy(card => card.CreatedAt).ThenBy(card => card.Id).ToList();

        room = Math.Max(0, room - reviews.Count);
        List<DueCard> cards = [.. reviews, .. fresh.Take(Math.Min(room, newRoom))];
        return new(cards, due.Count - cards.Count, fresh.Count > newRoom && room >= newRoom);
    }
}

// Only what the order needs, thousands of them stay small.
public sealed record DueCard(Guid Id, Guid TopicId, DateOnly? DueOn, DateTime CreatedAt);

// RemainingDue stays due. NewCardLimitReached: more new cards would fit, but not today.
public sealed record DailyPick(IReadOnlyList<DueCard> Cards, int RemainingDue, bool NewCardLimitReached);