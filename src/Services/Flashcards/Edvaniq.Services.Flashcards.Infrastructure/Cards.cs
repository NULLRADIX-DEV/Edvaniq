using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class Cards(FlashcardsDbContext db, ICurrentUser currentUser, TimeProvider time) : ICards
{
    private const int DuplicateKey = 1062;
    private const int Tries = 5;

    public Task<Card?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cards.AsNoTracking().FirstOrDefaultAsync(card => card.Id == id && card.FlaggedAt == null, cancellationToken);

    public async Task<AddedCards> AddAsync(TopicState topic, CardText text, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (await TakeOverAsync(topic, cancellationToken) is { } error)
            {
                return AddedCards.Fail(error);
            }

            var now = time.GetUtcNow().UtcDateTime;
            var cards = text.BothDirections
                ? Card.CreateBothDirections(currentUser.Id, topic.TopicId, text.Front, text.Back, now)
                : [Card.Create(Guid.NewGuid(), currentUser.Id, topic.TopicId, text.Front, text.Back, now)];
            db.Cards.AddRange(cards);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new AddedCards(cards, null);
            }
            catch (DbUpdateException exception) when (attempt < Tries && IsTopicConflict(exception))
            {
                // Another card or a TopicsChanged stored the topic first, look again.
                db.ChangeTracker.Clear();
            }
        }
    }

    // Knowledge may have sent a newer state while we asked. Then that one decides.
    private async Task<AddCardError?> TakeOverAsync(TopicState topic, CancellationToken cancellationToken)
    {
        var known = await db.KnownTopics.FirstOrDefaultAsync(entry => entry.TopicId == topic.TopicId, cancellationToken);
        if (known is null)
        {
            var snapshot = await db.TopicsSnapshots.AsNoTracking()
                .FirstOrDefaultAsync(entry => entry.LearningGoalId == topic.LearningGoalId, cancellationToken);
            if (snapshot is not null && !snapshot.IsOlderThan(topic.AsOf))
            {
                return AddCardError.TopicNotFound;
            }

            known = KnownTopic.Create(currentUser.Id, topic.TopicId, topic.LearningGoalId, topic.Hidden, topic.AsOf);
            db.KnownTopics.Add(known);
        }
        else
        {
            known.Update(topic.LearningGoalId, topic.Hidden, topic.AsOf);
        }

        return known.Hidden ? AddCardError.TopicHidden : null;
    }

    private static bool IsTopicConflict(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: DuplicateKey };
}