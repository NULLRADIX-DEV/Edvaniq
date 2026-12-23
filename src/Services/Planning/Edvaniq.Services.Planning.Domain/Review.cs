using Edvaniq.BuildingBlocks.Domain;

namespace Edvaniq.Services.Planning.Domain;

// what the review of a session is made of, ids and numbers only
public sealed class Review : IOwnedByUser
{
    private Review(
        Guid sessionId,
        string ownerId,
        int minutes,
        int cardLimit,
        IReadOnlyList<Guid> cardTopicIds,
        IReadOnlyList<Guid> questionIds,
        IReadOnlyList<ReviewRefresh> refresh,
        ReviewSources missing)
    {
        SessionId = sessionId;
        OwnerId = ownerId;
        Minutes = minutes;
        CardLimit = cardLimit;
        CardTopicIds = cardTopicIds;
        QuestionIds = questionIds;
        Refresh = refresh;
        Missing = missing;
    }

    public Guid SessionId { get; private set; }

    public string OwnerId { get; private set; }

    // the time its content takes, not that of the block
    public int Minutes { get; private set; }

    public int CardLimit { get; private set; }

    public IReadOnlyList<Guid> CardTopicIds { get; private set; }

    public IReadOnlyList<Guid> QuestionIds { get; private set; }

    public IReadOnlyList<ReviewRefresh> Refresh { get; private set; }

    // sources that gave no answer when the session started
    public ReviewSources Missing { get; private set; }

    public static Review Create(Guid sessionId, string ownerId, ReviewContent content, ReviewSources missing)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        ArgumentNullException.ThrowIfNull(content);
        return new(
            sessionId, ownerId, content.Minutes, content.CardLimit, content.CardTopicIds, content.QuestionIds, content.Refresh, missing);
    }

    // a block started again keeps its review
    public Review For(Guid sessionId) =>
        new(sessionId, OwnerId, Minutes, CardLimit, CardTopicIds, QuestionIds, Refresh, Missing);
}

[Flags]
public enum ReviewSources
{
    None = 0,
    Cards = 1,
    Mistakes = 2,
    Decayed = 4,
}