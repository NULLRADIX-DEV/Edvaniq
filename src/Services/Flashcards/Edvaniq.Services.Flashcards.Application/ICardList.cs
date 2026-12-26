using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// The current user's cards topic by topic. Suspended ones are in, flagged ones never.
public interface ICardList
{
    // Only topics with a card, hidden ones too.
    Task<IReadOnlyList<TopicCards>> CountAsync(CancellationToken cancellationToken);

    // Only this topic, not the ones below it. Null starts at the oldest card.
    Task<CardPage> PageAsync(Guid topicId, CardOrigin? origin, CardPosition? after, int size, CancellationToken cancellationToken);
}

// For Content's worker, no user is signed in there.
public interface ICardFronts
{
    // Many rounds of cards, and still a small answer
    public const int MaxFronts = 300;

    // Newest first. Never a front the user wrote or edited, Content passes these on to the AI provider.
    Task<IReadOnlyList<string>> OfTopicAsync(Guid topicId, CancellationToken cancellationToken);
}

public sealed record TopicCards(Guid TopicId, int Cards, int Suspended, int Mistakes);

// Next is null on the last page.
public sealed record CardPage(IReadOnlyList<Card> Cards, CardPosition? Next);

// The last card of a page. The id decides between cards made at the same moment.
public readonly record struct CardPosition(DateTime CreatedAt, Guid Id);