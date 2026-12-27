using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Contracts;
using Edvaniq.Services.Flashcards.Domain;
using Edvaniq.SharedKernel;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class Cards(
    FlashcardsDbContext db,
    IGeneratedCards generated,
    IDeletedTopics deletedTopics,
    ICurrentUser currentUser,
    IEventOutbox outbox,
    TimeProvider time) : ICards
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

    public async Task<IReadOnlyList<OwnCards>> CountOwnAsync(CancellationToken cancellationToken) =>
        await db.Cards.Where(card => card.Origin == CardOrigin.Own)
            .GroupBy(card => card.TopicId)
            .OrderBy(cards => cards.Key)
            .Select(cards => new OwnCards(cards.Key, cards.Count()))
            .ToListAsync(cancellationToken);

    public async Task<CardsWithoutTopic> WithoutTopicAsync(int limit, CancellationToken cancellationToken) => new(
        await db.CardsWithoutTopic.CountAsync(cancellationToken),
        await db.CardsWithoutTopic.AsNoTracking()
            .OrderBy(card => card.CreatedAt)
            .ThenBy(card => card.Id)
            .Take(limit)
            .ToListAsync(cancellationToken));

    public Task<AssignedCards> AssignWithoutTopicAsync(TopicState topic, CancellationToken cancellationToken) => RetryAsync(async () =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await TakeOverAsync(topic, cancellationToken) is { } error)
        {
            return new AssignedCards(0, error);
        }

        var cards = await db.CardsWithoutTopic.ToListAsync(cancellationToken);
        foreach (var card in cards)
        {
            card.MoveTo(topic.TopicId);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AssignedCards(cards.Count, null);
    });

    public async Task<IReadOnlyList<DueCard>> FindDueAsync(
        DateOnly studyDay, IReadOnlyCollection<Guid> topicIds, IReadOnlyCollection<Guid> withoutGoals, CancellationToken cancellationToken)
    {
        var due = db.DueCards(studyDay);
        if (topicIds.Count > 0)
        {
            due = due.Where(card => topicIds.Contains(card.TopicId));
        }

        if (withoutGoals.Count > 0)
        {
            due = due.Where(card => !db.KnownTopics.Any(topic => topic.TopicId == card.TopicId && withoutGoals.Contains(topic.LearningGoalId)));
        }

        return await due
            .Select(card => new DueCard(card.Id, card.TopicId, card.DueOn, card.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Card>> LoadDueAsync(DateOnly studyDay, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var cards = await db.DueCards(studyDay).AsNoTracking()
            .Where(card => ids.Contains(card.Id))
            .ToDictionaryAsync(card => card.Id, cancellationToken);
        return [.. ids.Where(cards.ContainsKey).Select(id => cards[id])];
    }

    public async Task<ReviewsDone> CountReviewsAsync(DateOnly today, CancellationToken cancellationToken)
    {
        // The longest study day has 25 hours, StudyDay sorts out the rest.
        var since = time.GetUtcNow().UtcDateTime.AddHours(-25);
        var recent = await db.Answers
            .Where(answer => answer.AnsweredAt >= since)
            .Select(answer => new { answer.AnsweredAt, answer.NewCard })
            .ToListAsync(cancellationToken);
        var done = recent.Where(answer => StudyDay.Of(answer.AnsweredAt) == today).ToList();
        return new(done.Count, done.Count(answer => answer.NewCard));
    }

    public async Task<IReadOnlySet<Guid>> FindRatedInAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken) =>
        (await db.Answers
            .Where(answer => answer.SessionId != null && sessionIds.Contains(answer.SessionId.Value))
            .Select(answer => answer.CardId)
            .Distinct()
            .ToListAsync(cancellationToken)).ToHashSet();

    public async Task<LearnedCards> CountLearnedAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var ratings = await db.Answers.AsNoTracking()
            .Where(answer => answer.SessionId != null && sessionIds.Contains(answer.SessionId.Value))
            .Select(answer => new
            {
                answer.CardId,
                answer.AnsweredAt,
                TopicDeleted = db.DeletedTopics.Any(topic => topic.TopicId == answer.TopicId),
            })
            .ToListAsync(cancellationToken);
        var counted = ratings.Where(rating => !rating.TopicDeleted).ToList();
        return new(
            ratings.Select(rating => rating.CardId).Distinct().Count(),
            counted.Count,
            counted.Count == 0 ? null : counted.Max(rating => rating.AnsweredAt));
    }

    public Task<AddedCards> AddAsync(TopicState topic, CardText text, CancellationToken cancellationToken) => RetryAsync(async () =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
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
        await transaction.CommitAsync(cancellationToken);
        return new AddedCards(cards, null);
    });

    public Task<SavedMistake> SaveMistakeAsync(AnsweredQuestion question, CancellationToken cancellationToken) => RetryAsync(async () =>
    {
        var existing = await db.Cards.AsNoTracking().FirstOrDefaultAsync(card => card.QuestionId == question.QuestionId, cancellationToken);
        if (existing is not null)
        {
            return existing.FlaggedAt is null ? new SavedMistake(MistakeOutcome.AlreadySaved, existing) : new(MistakeOutcome.Flagged);
        }

        // The team deleted this card, the same text must not come back.
        if (await db.ReportDecisions.AnyAsync(
            decision => decision.QuestionId == question.QuestionId && decision.Verdict == ReportVerdict.Deleted, cancellationToken))
        {
            return new(MistakeOutcome.Removed);
        }

        var (front, back) = (question.Text.Trim(), string.Join('\n', question.Answers.Select(answer => answer.Trim())));
        if (front.Length > Card.FrontMaxLength || back.Length > Card.BackMaxLength)
        {
            return new(MistakeOutcome.TooLong);
        }

        // Holds the locks on both markers until the card is stored.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var hash = DeletedUser.HashOf(currentUser.Id);
        if (await generated.IsDocumentDeletedAsync(currentUser.Id, question.Source.DocumentId, cancellationToken)
            || await deletedTopics.IsDeletedAsync(currentUser.Id, question.TopicId, cancellationToken)
            || await db.Set<DeletedUser>().AnyAsync(user => user.Hash == hash, cancellationToken))
        {
            return new(MistakeOutcome.NotFound);
        }

        var card = Card.CreateMistake(
            currentUser.Id, question.TopicId, question.QuestionId, front, back, question.Explanation, question.Source, time.GetUtcNow().UtcDateTime);
        db.Cards.Add(card);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(MistakeOutcome.Saved, card);
    });

    public Task<Guid?> TopicOfAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cards.Where(card => card.Id == id).Select(card => (Guid?)card.TopicId).FirstOrDefaultAsync(cancellationToken);

    public Task<EditedCard> EditAsync(Guid id, CardText text, string? explanation, TopicState? topic, CancellationToken cancellationToken) => RetryAsync(async () =>
    {
        if (await TrackAsync(id, cancellationToken) is not { } card)
        {
            return new EditedCard(null, null);
        }

        await using var transaction = topic is null ? null : await db.Database.BeginTransactionAsync(cancellationToken);
        if (topic is not null)
        {
            if (await TakeOverAsync(topic, cancellationToken) is { } error)
            {
                return new EditedCard(null, error);
            }

            card.MoveTo(topic.TopicId);
        }

        var reviewed = card.LastReviewOn is not null;
        card.ChangeText(text.Front, text.Back);
        if (reviewed && card.LastReviewOn is null)
        {
            await SendResetAsync(card, cancellationToken);
        }

        if (explanation is not null)
        {
            card.ChangeExplanation(explanation);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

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

        if (card.LastReviewOn is not null)
        {
            await SendResetAsync(card, cancellationToken);
        }

        db.Cards.Remove(card);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    });

    // Both report times are the card's creation, older than any real report
    private async Task SendResetAsync(Card card, CancellationToken cancellationToken)
    {
        var lastReview = await db.Answers
            .Where(answer => answer.CardId == card.Id)
            .OrderByDescending(answer => answer.AnsweredAt)
            .Select(answer => (DateTime?)answer.AnsweredAt)
            .FirstOrDefaultAsync(cancellationToken);
        var resetAt = ReportTime.After(time.GetUtcNow().UtcDateTime, lastReview);
        outbox.Add(new ItemFlagged(card.OwnerId, card.Id, card.TopicId, card.CreatedAt, card.CreatedAt, resetAt));
    }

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

    // A newer state sent while we asked decides. Needs a transaction for the lock.
    private async Task<TopicError?> TakeOverAsync(TopicState topic, CancellationToken cancellationToken)
    {
        if (await deletedTopics.IsDeletedAsync(currentUser.Id, topic.TopicId, cancellationToken))
        {
            return TopicError.NotFound;
        }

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