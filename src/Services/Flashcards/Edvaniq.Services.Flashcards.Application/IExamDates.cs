namespace Edvaniq.Services.Flashcards.Application;

// Planning, asked with the user's own token.
public interface IExamDates
{
    // Null without a date, for an unknown goal and when Planning doesn't answer.
    Task<DateOnly?> FindAsync(Guid learningGoalId, CancellationToken cancellationToken);
}