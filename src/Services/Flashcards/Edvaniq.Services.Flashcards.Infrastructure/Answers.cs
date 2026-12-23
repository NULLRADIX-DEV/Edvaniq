using Edvaniq.Services.Flashcards.Application;
using Edvaniq.Services.Flashcards.Domain;

using Microsoft.EntityFrameworkCore;

using MySql.Data.MySqlClient;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class Answers(FlashcardsDbContext db) : IAnswers
{
    private const int DuplicateKey = 1062;
    private const int Deadlock = 1213;

    // The card was deleted in the meantime.
    private const int NoReferencedRow = 1452;

    public Task<Card?> FindCardAsync(Guid cardId, CancellationToken cancellationToken) =>
        db.Cards.FirstOrDefaultAsync(card => card.Id == cardId, cancellationToken);

    public Task<bool> IsLearnableAsync(Guid cardId, CancellationToken cancellationToken) =>
        db.LearnableCards.AnyAsync(card => card.Id == cardId, cancellationToken);

    public Task<Guid?> FindGoalAsync(Guid cardId, int number, CancellationToken cancellationToken) =>
        db.LearnableCards
            .Where(card => card.Id == cardId && card.ReviewCount == number - 1)
            .Join(db.KnownTopics, card => card.TopicId, topic => topic.TopicId, (card, topic) => (Guid?)topic.LearningGoalId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Answer?> FindAsync(Guid cardId, int number, CancellationToken cancellationToken) =>
        db.Answers.AsNoTracking().FirstOrDefaultAsync(answer => answer.CardId == cardId && answer.Number == number, cancellationToken);

    public void Add(Answer answer) => db.Answers.Add(answer);

    // The transaction rolled back the outbox row too, and the tracker has to forget it.
    public async Task<bool> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (IsConflict(exception))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private static bool IsConflict(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is MySqlException { Number: DuplicateKey or Deadlock or NoReferencedRow };
}