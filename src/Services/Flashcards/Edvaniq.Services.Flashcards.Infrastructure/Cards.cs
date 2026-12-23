using Edvaniq.BuildingBlocks.Application;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.SharedKernel;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class Cards(FlashcardsDbContext db, ICurrentUser currentUser, TimeProvider time) : ICards
{
    private const int DuplicateKey = 1062;
    private const int Deadlock = 1213;
    private const int Tries = 5;

    public Task<Card?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cards.AsNoTracking().FirstOrDefaultAsync(card => card.Id == id && card.FlaggedAt == null, cancellationToken);

    public async Task<IReadOnlyList<DueTopic>> CountDueAsync(CancellationToken cancellationToken) =>
        await db.DueCards(StudyDay.Of(time.GetUtcNow().UtcDateTime))
            .Join(db.KnownTopics, card => card.TopicId, topic => topic.TopicId, (card, topic) => new { topic.LearningGoalId, topic.TopicId, card.DueOn })
            .GroupBy(card => new { card.LearningGoalId, card.TopicId })
            .OrderBy(cards => cards.Key.LearningGoalId)
            .ThenBy(cards => cards.Key.TopicId)
            .Select(cards => new DueTopic(cards.Key.LearningGoalId, cards.Key.TopicId, cards.Count(), cards.Count(card => card.DueOn == null)))
            .ToListAsync(cancellationToken);

    public Task<AddedCards> AddAsync(TopicState topic, CardText text, CancellationToken cancellationToken) => RetryAsync(async () =>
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
        await db.SaveChangesAsync(cancellationToken);
        return new AddedCards(cards, null);
    });

    public Task<Guid?> TopicOfAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cards.Where(card => card.Id == id).Select(card => (Guid?)card.TopicId).FirstOrDefaultAsync(cancellationToken);

    public Task<EditedCard> EditAsync(Guid id, CardText text, TopicState? topic, CancellationToken cancellationToken) => RetryAsync(async () =>
    {
        if (await TrackAsync(id, cancellationToken) is not { } card)
        {
            return new EditedCard(null, null);
        }

        if (topic is not null)
        {
            if (await TakeOverAsync(topic, cancellationToken) is { } error)
            {
                return new EditedCard(null, error);
            }

            card.MoveTo(topic.TopicId);
        }

        card.ChangeText(text.Front, text.Back);
        await db.SaveChangesAsync(cancellationToken);
        return new EditedCard(card, null);
    });

    public Task<Card?> SetSuspendedAsync(Guid id, bool suspended, CancellationToken cancellationToken) => RetryAsync(async () =>
    {
        var card = await TrackAsync(id, cancellationToken);
        card?.SetSuspended(suspended);
        await db.SaveChangesAsync(cancellationToken);
        return card;
    });

    // The database deletes the card's answers along with it.
    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) => RetryAsync(async () =>
    {
        if (await TrackAsync(id, cancellationToken) is not { } card)
        {
            return false;
        }

        db.Cards.Remove(card);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    });

    private Task<Card?> TrackAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cards.FirstOrDefaultAsync(card => card.Id == id, cancellationToken);

    // Another request or a TopicsChanged was first, so look again.
    private async Task<T> RetryAsync<T>(Func<Task<T>> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await change();
            }
            catch (DbUpdateException exception) when (attempt < Tries && IsConflict(exception))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    // Knowledge may have sent a newer state while we asked. Then that one decides.
    private async Task<TopicError?> TakeOverAsync(TopicState topic, CancellationToken cancellationToken)
    {
        var known = await db.KnownTopics.FirstOrDefaultAsync(entry => entry.TopicId == topic.TopicId, cancellationToken);
        if (known is null)
        {
            var snapshot = await db.TopicsSnapshots.AsNoTracking()
                .FirstOrDefaultAsync(entry => entry.LearningGoalId == topic.LearningGoalId, cancellationToken);
            if (snapshot is not null && !snapshot.IsOlderThan(topic.AsOf))
            {
                return TopicError.NotFound;
            }

            known = KnownTopic.Create(currentUser.Id, topic.TopicId, topic.LearningGoalId, topic.Hidden, topic.AsOf);
            db.KnownTopics.Add(known);
        }
        else
        {
            known.Update(topic.LearningGoalId, topic.Hidden, topic.AsOf);
        }

        return known.Hidden ? TopicError.Hidden : null;
    }

    private static bool IsConflict(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: DuplicateKey or Deadlock };
}