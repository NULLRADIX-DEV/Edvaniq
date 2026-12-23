using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Application;

// Assessment, asked with the user's own token. It remembers that the question became a card.
public interface IAnswerSource
{
    // Someone else's answer is not found, like one that doesn't exist.
    Task<WrongAnswer> FindAsync(Guid answerId, CancellationToken cancellationToken);
}

// Either the question or why there is no card for it.
public sealed record WrongAnswer(AnsweredQuestion? Question, AnswerRefusal? Refusal = null);

public enum AnswerRefusal
{
    NotFound,

    // Still open or answered right.
    NotWrong,
    Flagged,
}

public sealed record AnsweredQuestion(
    Guid QuestionId, Guid TopicId, string Text, IReadOnlyList<string> Answers, string Explanation, CardSource Source);

public sealed class AnswerSourceUnavailableException(Exception inner) : Exception("Assessment did not answer.", inner);