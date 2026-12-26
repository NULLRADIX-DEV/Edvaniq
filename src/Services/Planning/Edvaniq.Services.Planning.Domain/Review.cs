using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// what the review of a session is made of, ids and numbers only
public sealed class Review : IOwnedByUser
{
    // Flashcards takes no more in one call
    public const int MaxSessions = 20;

    private Review(
        Guid sessionId,
        string ownerId,
        int budgetMinutes,
        int minutes,
        int cardLimit,
        IReadOnlyList<Guid> cardTopicIds,
        IReadOnlyList<Guid> questionIds,
        IReadOnlyList<ReviewRefresh> refresh,
        ReviewSources missing,
        IReadOnlyList<Guid> earlierSessionIds)
    {
        SessionId = sessionId;
        OwnerId = ownerId;
        BudgetMinutes = budgetMinutes;
        Minutes = minutes;
        CardLimit = cardLimit;
        CardTopicIds = cardTopicIds;
        QuestionIds = questionIds;
        Refresh = refresh;
        Missing = missing;
        EarlierSessionIds = earlierSessionIds;
    }

    public Guid SessionId { get; private set; }

    public string OwnerId { get; private set; }

    // the time it was given, 0 for one stored before #459
    public int BudgetMinutes { get; private set; }

    // the time its content takes, not that of the block
    public int Minutes { get; private set; }

    public int CardLimit { get; private set; }

    public IReadOnlyList<Guid> CardTopicIds { get; private set; }

    public IReadOnlyList<Guid> QuestionIds { get; private set; }

    public IReadOnlyList<ReviewRefresh> Refresh { get; private set; }

    // sources that gave no answer when the session started
    public ReviewSources Missing { get; private set; }

    // broken off sessions with this very review, oldest first
    public IReadOnlyList<Guid> EarlierSessionIds { get; private set; }

    // cards rated in any of them are off the limit
    public IReadOnlyList<Guid> SessionIds => [.. EarlierSessionIds, SessionId];

    public bool IsEmpty => CardLimit == 0 && QuestionIds.Count == 0 && Refresh.Count == 0;

    public bool CanBeRenewed => Missing != ReviewSources.None && BudgetMinutes > 0;

    public static Review Create(Guid sessionId, string ownerId, int budgetMinutes, ReviewContent content, ReviewSources missing)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        ArgumentNullException.ThrowIfNull(content);
        return new(
            sessionId, ownerId, budgetMinutes, content.Minutes, content.CardLimit, content.CardTopicIds, content.QuestionIds, content.Refresh, missing, []);
    }

    // a block started again keeps its review
    public Review For(Guid sessionId) =>
        new(
            sessionId, OwnerId, BudgetMinutes, Minutes, CardLimit, CardTopicIds, QuestionIds, Refresh, Missing, [.. SessionIds.TakeLast(MaxSessions - 1)]);

    // False when no source came back or another one went away
    internal bool TryRenew(Review next)
    {
        if (!CanBeRenewed || next.Missing == Missing || (next.Missing & ~Missing) != ReviewSources.None)
        {
            return false;
        }

        Minutes = next.Minutes;
        CardLimit = next.CardLimit;
        CardTopicIds = next.CardTopicIds;
        QuestionIds = next.QuestionIds;
        Refresh = next.Refresh;
        Missing = next.Missing;
        EarlierSessionIds = [];
        return true;
    }
}

[Flags]
public enum ReviewSources
{
    None = 0,
    Cards = 1,
    Mistakes = 2,
    Decayed = 4,
}