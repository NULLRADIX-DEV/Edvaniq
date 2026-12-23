namespace Edvaniq.Services.Flashcards.Application;

// The daily budget in Planning, asked with the user's own token.
public interface IDailyMinutes
{
    // Null when Planning doesn't answer.
    Task<int?> FindAsync(DayOfWeek day, CancellationToken cancellationToken);
}